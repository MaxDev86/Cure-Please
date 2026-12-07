using System;
using System.Collections.Generic;
using System.Linq;
using CurePlease.Settings;
using FFXI.Memory;

namespace CurePlease.Core.Modules
{
    public sealed partial class BardModule
    {
        private static readonly TimeSpan FreshPlanBackoff = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan PlanObservationWindow = TimeSpan.FromSeconds(15);
        private BardSongPlanExecution _plan;
        private BardSongPlanExecution _interruptedFreshPlan;
        private DateTime _lastFreshPlanAttemptUtc = DateTime.MinValue;
        private DateTime _lastFreshPlanCompletedUtc = DateTime.MinValue;

        public void OnActionDispatched(ActionCandidate candidate)
        {
            if (PlanMatches(candidate))
            {
                _plan.Phase = BardExecutionPhase.AwaitExecutionResult;
            }
        }

        public void OnActionExecuted(ActionCandidate candidate, CastResult result)
        {
            if (candidate.PlanId != Guid.Empty)
            {
                if (!PlanMatches(candidate))
                {
                    return;
                }

                if (candidate.IsJobAbility)
                {
                    _jaAttempted[candidate.ActionName] = DateTime.UtcNow;
                    HandlePlanResult(result);
                    return;
                }

            }

            if (candidate.Category == ActionCategory.Song && candidate.TargetName != "<me>" && candidate.TargetName != "<t>")
            {
                RecordPianissimoDisplacement(candidate, result);
            }

            OnActionExecutedCore(candidate, result);
            if (candidate.PlanId != Guid.Empty)
            {
                HandlePlanResult(result);
            }
        }

        public void OnLifecycleReset(string reason)
        {
            ResetPlanExecution(reason);
            lock (_actionEventGate)
            {
                _actionEvents.Clear();
            }

            if (reason == "BRDDeath")
            {
                ClearSelfSongsOnDeath();
            }
            else if (reason == "Stop" || reason == "Detach" || reason == "Shutdown"
                || reason == "MonitoredCharChanged" || reason == "ProfileLoad")
            {
                _recipients.Clear();
                _sung.Clear();
                _enemySongs.Clear();
                _enemyCastHistory.Clear();
                _landings.Clear();
                _partyDeficitSince = DateTime.MinValue;
            }
        }

        private bool PlanMatches(ActionCandidate candidate)
        {
            return candidate != null && _plan != null && _plan.Definition.PlanId == candidate.PlanId
                && _plan.CurrentStep != null && _plan.CurrentStep.StepId == candidate.StepId
                && _plan.ActiveAttemptId == candidate.AttemptId;
        }

        private bool TryAddPlanCandidates(
            GameSnapshot snapshot,
            CurePleaseSettings settings,
            SongAvailability availability,
            List<ActionCandidate> candidates)
        {
            PlayerState pl = snapshot.Player;
            _currentPlanBaseDuration = settings.Bard.BaseDurationSeconds;
            _currentMarcatoSong = settings.Bard.MarcatoSong?.Trim() ?? string.Empty;
            _lastKnownPlayerBuffs = pl.Buffs ?? Array.Empty<short>();
            int observedSongCount = CountSongBuffs(pl.Buffs);
            if (_plan == null && _interruptedFreshPlan != null)
            {
                BardSongPlanExecution interrupted = _interruptedFreshPlan;
                _interruptedFreshPlan = null;
                if (observedSongCount > 0
                    && interrupted.BardSettingsJson == BardSettingsFingerprint(settings.Bard))
                {
                    _plan = ResumeFreshPlan(interrupted);
                    LogSkip("plan-resume", "Bard: resuming interrupted rebuild at step "
                        + (_plan.CurrentStepIndex + 1) + "/" + _plan.Definition.Steps.Count);
                }
                else if (observedSongCount > 0)
                {
                    LogSkip("plan-resume-settings", "Bard: interrupted rebuild was not resumed because its Bard settings changed");
                }
            }

            if (_plan == null && observedSongCount == 0 && HasConfiguredPartySongs(settings.Bard))
            {
                if (DateTime.UtcNow - _lastFreshPlanCompletedUtc < FreshPlanBackoff
                    || DateTime.UtcNow - _lastFreshPlanAttemptUtc < FreshPlanBackoff)
                {
                    return true;
                }

                _lastFreshPlanAttemptUtc = DateTime.UtcNow;
                BardPlanBuildResult built = BardSlotPlanner.BuildFreshRebuild(
                    settings.Bard, CapabilitiesFor(availability, settings.Bard, pl), JaPlanInput(pl));
                foreach (string warning in built.Warnings)
                {
                    LogSkip("plan-warning|" + warning, "Bard: " + warning);
                }

                if (!built.Succeeded)
                {
                    foreach (string error in built.Errors)
                    {
                        LogSkip("plan-error|" + error, "Bard plan rejected: " + error);
                    }

                    return true;
                }

                built.Plan.ContinuationPlan = BuildPianissimoContinuations(snapshot, settings, availability, built.Plan);
                _plan = new BardSongPlanExecution(built.Plan)
                {
                    Phase = BardExecutionPhase.OfferAction,
                    BardSettingsJson = BardSettingsFingerprint(settings.Bard),
                };
                _interruptedFreshPlan = null;
            }
            else if (_plan == null && observedSongCount > 0 && HasConfiguredPartySongs(settings.Bard))
            {
                _recipientRecoveryPending = FindDeficientRecipients(snapshot, settings).Count != 0;
                if (TryStartRecipientRecovery(snapshot, settings, availability) || _recipientRecoveryPending)
                {
                    if (_plan == null)
                    {
                        return true;
                    }
                }

                if (_plan == null && !_recipientRecoveryPending)
                {
                    TryStartMaintenancePlan(snapshot, settings, availability);
                    if (_plan == null && _maintenanceBlocked)
                    {
                        return true;
                    }
                }
            }

            if (_plan == null)
            {
                return false;
            }

            IsPartyRotationActive = _plan.Phase != BardExecutionPhase.Complete
                && _plan.Phase != BardExecutionPhase.Cancelled && _plan.Phase != BardExecutionPhase.Degraded;
            ProcessPlanWait(snapshot);
            if (_plan == null)
            {
                return true;
            }

            OfferPlanStep(snapshot, settings, candidates);
            IsPartyRotationActive = _plan != null;
            return true;
        }

        private static string BardSettingsFingerprint(BardSettings settings)
        {
            return System.Text.Json.JsonSerializer.Serialize(settings ?? new BardSettings());
        }

        private static BardSongPlanExecution ResumeFreshPlan(BardSongPlanExecution interrupted)
        {
            BardSongPlanDefinition source = interrupted.Definition;
            var definition = new BardSongPlanDefinition
            {
                PlanId = Guid.NewGuid(),
                Kind = source.Kind,
                CreatedUtc = DateTime.UtcNow,
                DesiredAoESongs = source.DesiredAoESongs,
                AoETargetSlotCount = source.AoETargetSlotCount,
                Steps = source.Steps,
                ContinuationPlan = source.ContinuationPlan,
            };
            bool awaitObservation = interrupted.Phase == BardExecutionPhase.VerifyStep
                || interrupted.Phase == BardExecutionPhase.WaitForAbility
                || interrupted.Phase == BardExecutionPhase.Retry;
            return new BardSongPlanExecution(definition)
            {
                CurrentStepIndex = interrupted.CurrentStepIndex,
                Phase = awaitObservation ? interrupted.Phase : BardExecutionPhase.OfferAction,
                ExecutionResult = interrupted.ExecutionResult,
                RetryCount = interrupted.RetryCount,
                NextEligibleUtc = interrupted.NextEligibleUtc,
                WaitStartedUtc = interrupted.WaitStartedUtc,
                BardSettingsJson = interrupted.BardSettingsJson,
            };
        }

        private void ProcessPlanWait(GameSnapshot snapshot)
        {
            if (_plan == null)
            {
                return;
            }

            if (_plan.Phase == BardExecutionPhase.Retry)
            {
                StatusEffect buff = _plan.CurrentStep.IsJobAbility ? BuffForAbility(_plan.CurrentStep.ActionName) : 0;
                if (buff != 0 && snapshot.Player.HasBuff(buff)
                    || !_plan.CurrentStep.IsJobAbility && SongStepProven(snapshot, _plan.CurrentStep))
                {
                    AdvancePlan();
                    return;
                }

                if (DateTime.UtcNow >= _plan.NextEligibleUtc)
                {
                    _plan.Phase = BardExecutionPhase.OfferAction;
                    _plan.OfferedCandidate = null;
                }

                return;
            }

            if (_plan.Phase == BardExecutionPhase.WaitForAbility)
            {
                string ability = _plan.CurrentStep.ActionName;
                StatusEffect buff = BuffForAbility(ability);
                if (buff != 0 && snapshot.Player.HasBuff(buff))
                {
                    AdvancePlan();
                }
                else if (DateTime.UtcNow - _plan.WaitStartedUtc >= JaVerifyWindow)
                {
                    if (ability == "Pianissimo")
                    {
                        LogSkip("plan-ja|Pianissimo", "Bard: Pianissimo was not observed; its target song remains deferred");
                        _plan.Phase = BardExecutionPhase.OfferAction;
                        _plan.OfferedCandidate = null;
                        _plan.ActiveAttemptId = Guid.Empty;
                    }
                    else
                    {
                        LogSkip("plan-ja|" + ability, "Bard: " + ability + " was not observed; continuing without it");
                        AdvancePlan();
                    }
                }

                return;
            }

            if (_plan.Phase != BardExecutionPhase.VerifyStep)
            {
                return;
            }

            if (SongStepProven(snapshot, _plan.CurrentStep))
            {
                AdvancePlan();
            }
            else if (DateTime.UtcNow - _plan.WaitStartedUtc >= PlanObservationWindow)
            {
                CastResult unresolved = _plan.ExecutionResult
                    ?? new CastResult { Outcome = CastOutcome.Unknown, SpellName = _plan.CurrentStep.ActionName };
                SchedulePlanRetry(unresolved);
            }
        }

        private void OfferPlanStep(
            GameSnapshot snapshot,
            CurePleaseSettings settings,
            List<ActionCandidate> candidates)
        {
            if (_plan == null)
            {
                return;
            }

            BardPlanStepDefinition targeted = CurrentTargetedStep();
            if (targeted != null && !TargetedRecipientEligible(snapshot, settings, targeted))
            {
                return;
            }

            if (_plan.Phase == BardExecutionPhase.AwaitDispatch && _plan.OfferedCandidate != null)
            {
                RestorePlanContext(_plan.OfferedCandidate, snapshot.Player);
                candidates.Add(_plan.OfferedCandidate);
                return;
            }

            if (_plan.Phase != BardExecutionPhase.OfferAction)
            {
                return;
            }

            BardPlanStepDefinition step = _plan.CurrentStep;
            if (step == null)
            {
                CompletePlan();
                return;
            }

            if (step.IsJobAbility)
            {
                StatusEffect buff = BuffForAbility(step.ActionName);
                AbilityState state = buff == 0 ? AbilityStateOf(snapshot.Player, step.ActionName, 0) : AbilityStateOf(snapshot.Player, step.ActionName, buff);
                if (state == AbilityState.Active && step.ActionName == "Pianissimo")
                {
                    AdvancePlan();
                    return;
                }

                if (state == AbilityState.Unavailable)
                {
                    if (step.ActionName == "Clarion Call")
                    {
                        LogSkip("plan-clarion-unavailable", "Bard: Clarion Call unavailable; completing the base rotation and deferring the overflow song");
                        CompletePlan();
                    }
                    else if (step.ActionName == "Pianissimo")
                    {
                        LogSkip("plan-ja-unavailable|Pianissimo", "Bard: Pianissimo unavailable ("
                            + JaUnavailableReason(step.ActionName) + "); its target song remains deferred");
                    }
                    else
                    {
                        LogSkip("plan-ja-unavailable|" + step.ActionName,
                            "Bard: " + step.ActionName + " unavailable (" + JaUnavailableReason(step.ActionName) + "); skipping the prep step");
                        AdvancePlan();
                    }

                    return;
                }

                AddPlanCandidate(snapshot, settings, step, true, candidates);
                return;
            }

            if (step.IsPianissimo && !snapshot.Player.HasBuff(StatusEffect.Pianissimo))
            {
                ReturnToPianissimoPrep();
                return;
            }

            if (RequiresUnavailableClarion(settings.Bard, step))
            {
                LogSkip("plan-clarion-expired", "Bard: Clarion Call is no longer active; deferring the overflow steps");
                CompletePlan();
                return;
            }

            string key = step.ActionName + "|" + step.TargetName;
            if (IsDisabled(key))
            {
                LogSkip("plan-disabled|" + key, "Bard: " + step.ActionName + " is disabled after repeated failures; cancelling the plan");
                ResetPlanExecution("SongDisabled");
                return;
            }

            if (OnBackoff(key))
            {
                return;
            }

            if (!IsSongCastable(availability: ComputeAvailability(settings.Bard, snapshot.Player), songName: step.ActionName, out string reason))
            {
                if (!reason.StartsWith("on recast", StringComparison.OrdinalIgnoreCase))
                {
                    LogSkip("plan-cast|" + key, "Bard: " + step.ActionName + " is unavailable: " + reason);
                    ResetPlanExecution("SongUnavailable");
                }

                return;
            }

            AddPlanCandidate(snapshot, settings, step, false, candidates);
        }

        private BardPlanStepDefinition CurrentTargetedStep()
        {
            if (_plan?.CurrentStep == null)
            {
                return null;
            }

            if (_plan.CurrentStep.IsPianissimo)
            {
                return _plan.CurrentStep;
            }

            if (_plan.CurrentStep.IsJobAbility && _plan.CurrentStep.ActionName == "Pianissimo"
                && _plan.CurrentStepIndex + 1 < _plan.Definition.Steps.Count)
            {
                BardPlanStepDefinition next = _plan.Definition.Steps[_plan.CurrentStepIndex + 1];
                return next.IsPianissimo ? next : null;
            }

            return null;
        }

        private void ReturnToPianissimoPrep()
        {
            if (_plan.CurrentStepIndex > 0
                && _plan.Definition.Steps[_plan.CurrentStepIndex - 1].ActionName == "Pianissimo")
            {
                _plan.CurrentStepIndex--;
                _plan.Phase = BardExecutionPhase.OfferAction;
                _plan.OfferedCandidate = null;
                _plan.ActiveAttemptId = Guid.Empty;
                _plan.ExecutionResult = null;
                return;
            }

            LogSkip("plan-pianissimo-missing", "Bard: Pianissimo is not active; cancelling the unprotected target step");
            ResetPlanExecution("PianissimoExpired");
        }

        private void AddPlanCandidate(
            GameSnapshot snapshot,
            CurePleaseSettings settings,
            BardPlanStepDefinition step,
            bool ability,
            List<ActionCandidate> candidates)
        {
            _plan.ActiveAttemptId = Guid.NewGuid();
            var candidate = new ActionCandidate
            {
                Category = ability ? ActionCategory.JobAbility : ActionCategory.Song,
                Score = settings.Priorities.SongWeight + (ability ? 10 : 0.05),
                ActionName = step.ActionName,
                TargetName = step.TargetName,
                IsJobAbility = ability,
                Description = step.ActionName + " (Bard plan " + (step.StepId + 1) + "/" + _plan.Definition.Steps.Count + ")",
                PlanId = _plan.Definition.PlanId,
                StepId = step.StepId,
                AttemptId = _plan.ActiveAttemptId,
            };

            if (ability && step.ActionName == "Marcato")
            {
                candidate.PrepBuff = StatusEffect.Marcato;
                candidate.PrepForSpell = NextSongName();
                _plan.PrepIntentHeld = "Marcato";
            }
            else if (ability && step.ActionName == "Pianissimo")
            {
                candidate.PrepBuff = StatusEffect.Pianissimo;
                candidate.PrepForSpell = NextSongName();
                _plan.PrepIntentHeld = "Pianissimo";
            }

            _plan.OfferedCandidate = candidate;
            _plan.Phase = BardExecutionPhase.AwaitDispatch;
            RestorePlanContext(candidate, snapshot.Player);
            candidates.Add(candidate);
        }

        private void RestorePlanContext(ActionCandidate candidate, PlayerState pl)
        {
            if (candidate.IsJobAbility || candidate.Category != ActionCategory.Song || _plan == null)
            {
                return;
            }

            bool troubadour = pl.HasBuff(StatusEffect.Troubadour);
            bool soulVoice = pl.HasBuff(StatusEffect.Soul_Voice);
            bool marcato = pl.HasBuff(StatusEffect.Marcato)
                && candidate.ActionName.Equals(_currentMarcatoSong, StringComparison.OrdinalIgnoreCase);
            BardSimulatedSong simulated = _plan.CurrentStep?.SimulatedNextState?.Songs.FirstOrDefault(song =>
                song.SongName.Equals(candidate.ActionName, StringComparison.OrdinalIgnoreCase));
            _pending[candidate] = new SongContext
            {
                Family = FamilyOf(candidate.ActionName),
                DurationSeconds = EstimateSongDurationSeconds(candidate.ActionName, _currentPlanBaseDuration, troubadour, soulVoice, marcato),
                WithTroubadour = troubadour,
                WithSoulVoice = soulVoice,
                SlotSource = simulated?.SlotSource ?? BardSlotSource.Unknown,
            };
        }

        private double _currentPlanBaseDuration;
        private string _currentMarcatoSong = string.Empty;

        private string NextSongName()
        {
            if (_plan == null)
            {
                return string.Empty;
            }

            for (int i = _plan.CurrentStepIndex + 1; i < _plan.Definition.Steps.Count; i++)
            {
                if (!_plan.Definition.Steps[i].IsJobAbility)
                {
                    return _plan.Definition.Steps[i].ActionName;
                }
            }

            return string.Empty;
        }

        private void HandlePlanResult(CastResult result)
        {
            if (_plan == null)
            {
                return;
            }

            _plan.ExecutionResult = result;
            if (result.Succeeded)
            {
                _plan.WaitStartedUtc = DateTime.UtcNow;
                _plan.Phase = _plan.CurrentStep.IsJobAbility
                    ? BardExecutionPhase.WaitForAbility
                    : BardExecutionPhase.VerifyStep;
                return;
            }

            SchedulePlanRetry(result);
        }

        private void SchedulePlanRetry(CastResult result)
        {
            if (_plan == null)
            {
                return;
            }

            _plan.RetryCount++;
            if (_plan.RetryCount > 3)
            {
                LogSkip("plan-retry-exhausted|" + _plan.CurrentStep.ActionName,
                    "Bard: retry budget exhausted for " + _plan.CurrentStep.ActionName + "; cancelling the plan");
                ResetPlanExecution("RetryBudget");
                return;
            }

            bool transient = result.Outcome == CastOutcome.NotStarted || result.Outcome == CastOutcome.Interrupted
                || result.Outcome == CastOutcome.Unknown || result.Outcome == CastOutcome.Timeout;
            _plan.NextEligibleUtc = DateTime.UtcNow.AddSeconds(transient ? 3 : 15);
            _plan.Phase = BardExecutionPhase.Retry;
        }

        private bool SongStepProven(GameSnapshot snapshot, BardPlanStepDefinition step)
        {
            StatusEffect family = FamilyOf(step.ActionName);
            bool targeted = step.IsPianissimo && step.TargetName != "<me>";
            short[] buffs = targeted ? BuffsFor(snapshot, step.TargetName) : snapshot.Player.Buffs;
            uint targetId = targeted ? step.TargetId : snapshot.Player.ServerId;
            string targetName = targeted ? step.TargetName : snapshot.Player.Name;
            int expected = step.SimulatedNextState == null ? 1
                : step.SimulatedNextState.Songs.Count(song => song.Family == (int)family);
            int spellId = SpellIdFor(step.ActionName);
            if (buffs != null && (CountFamily(buffs, family) >= expected
                || RecentlyLandedOn(family, targetName, spellId)))
            {
                return true;
            }
            foreach (ActionLanding action in _tickActionEvents)
            {
                if (action.SpellId != spellId)
                {
                    continue;
                }

                foreach (ActionTargetResult target in action.Targets)
                {
                    if (target.TargetId == targetId && targetId != 0
                        && (target.ResultCode == (int)family || target.Outcome == ActionTargetOutcome.Landed))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private int SpellIdFor(string songName)
        {
            EliteAPI.ISpell spell = _state.FindSpell(songName);
            if (spell != null)
            {
                return (int)spell.Index;
            }

            if (songName.Equals("Honor March", StringComparison.OrdinalIgnoreCase))
            {
                return 417;
            }

            return songName.Equals("Aria of Passion", StringComparison.OrdinalIgnoreCase) ? 418 : 0;
        }

        private bool RequiresUnavailableClarion(BardSettings settings, BardPlanStepDefinition step)
        {
            if (!_plan.Definition.DesiredAoESongs.Contains(settings.ClarionSong, StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }

            int clarionIndex = _plan.Definition.Steps.ToList().FindIndex(item =>
                item.IsJobAbility && item.ActionName == "Clarion Call");
            return clarionIndex >= 0 && _plan.CurrentStepIndex > clarionIndex
                && (step.IsDummy || step.ActionName.Equals(settings.ClarionSong, StringComparison.OrdinalIgnoreCase))
                && !_lastKnownPlayerBuffs.Contains((short)StatusEffect.Clarion_Call);
        }

        private short[] _lastKnownPlayerBuffs = Array.Empty<short>();

        private void AdvancePlan()
        {
            if (_plan == null)
            {
                return;
            }

            _plan.CurrentStepIndex++;
            _plan.RetryCount = 0;
            _plan.ActiveAttemptId = Guid.Empty;
            _plan.OfferedCandidate = null;
            _plan.ExecutionResult = null;
            _plan.PrepIntentHeld = null;
            _plan.Phase = BardExecutionPhase.OfferAction;
            if (_plan.CurrentStep == null)
            {
                CompletePlan();
            }
        }

        private void CompletePlan()
        {
            if (_plan == null)
            {
                return;
            }

            BardSongPlanDefinition continuation = _plan.Definition.ContinuationPlan;
            _lastFreshPlanCompletedUtc = DateTime.UtcNow;
            if (continuation != null)
            {
                _plan = new BardSongPlanExecution(continuation) { Phase = BardExecutionPhase.OfferAction };
            }
            else
            {
                _plan = null;
                IsPartyRotationActive = false;
            }
        }

        private void ResetPlanExecution(string reason)
        {
            if (_plan != null && reason != "Zone")
            {
                LogSkip("plan-cancelled|" + reason, "Bard plan cancelled: " + reason);
            }

            if (_plan != null && _plan.Definition.Kind == BardPlanKind.FreshRebuild
                && (reason == "Pause" || reason == "SettingsChanged"))
            {
                _interruptedFreshPlan = _plan;
            }
            else if (reason != "Pause" && reason != "SettingsChanged")
            {
                _interruptedFreshPlan = null;
            }

            _plan = null;
            IsPartyRotationActive = false;
            _lastFreshPlanAttemptUtc = DateTime.MinValue;
            _lastFreshPlanCompletedUtc = DateTime.MinValue;
        }

        private static bool HasConfiguredPartySongs(BardSettings bard)
        {
            return (bard.PartySongs ?? new List<string>()).Any(song => FamilyOf(song) != 0)
                || bard.UseClarionCall && FamilyOf(bard.ClarionSong) != 0;
        }

        private BardPlanCapabilities CapabilitiesFor(SongAvailability availability, BardSettings bard, PlayerState pl)
        {
            var capabilities = new BardPlanCapabilities
            {
                BaseSlots = availability.BaseSlots,
                IsSubJob = pl.MainJob != JobBard && pl.SubJob == JobBard,
                HasUnresolvedInstrument = availability.HasUnresolvedInstrument,
            };
            if (bard.OwnedInstruments != null && bard.OwnedInstruments.Count > 0)
            {
                foreach (string declared in bard.OwnedInstruments)
                {
                    BardInstrumentDefinition instrument = BardInstrumentCatalog.ResolveDeclared(declared);
                    if (instrument != null)
                    {
                        capabilities.Instruments.Add(instrument);
                    }
                }
            }
            else
            {
                BardInstrumentDefinition equipped = BardInstrumentCatalog.ResolveItem(EquippedRangeItemId());
                if (equipped != null)
                {
                    capabilities.Instruments.Add(equipped);
                }
            }

            return capabilities;
        }

        private BardJaPlanInput JaPlanInput(PlayerState pl)
        {
            return new BardJaPlanInput
            {
                SoulVoiceReady = AbilityStateOf(pl, "Soul Voice", StatusEffect.Soul_Voice) == AbilityState.Ready,
                SoulVoiceActive = pl.HasBuff(StatusEffect.Soul_Voice),
                NightingaleReady = AbilityStateOf(pl, "Nightingale", StatusEffect.Nightingale) == AbilityState.Ready,
                NightingaleActive = pl.HasBuff(StatusEffect.Nightingale),
                TroubadourReady = AbilityStateOf(pl, "Troubadour", StatusEffect.Troubadour) == AbilityState.Ready,
                TroubadourActive = pl.HasBuff(StatusEffect.Troubadour),
                MarcatoReady = AbilityStateOf(pl, "Marcato", StatusEffect.Marcato) == AbilityState.Ready,
                MarcatoActive = pl.HasBuff(StatusEffect.Marcato),
                ClarionReady = AbilityStateOf(pl, "Clarion Call", StatusEffect.Clarion_Call) == AbilityState.Ready,
                ClarionActive = pl.HasBuff(StatusEffect.Clarion_Call),
            };
        }

        private static StatusEffect BuffForAbility(string ability)
        {
            switch (ability)
            {
                case "Soul Voice": return StatusEffect.Soul_Voice;
                case "Nightingale": return StatusEffect.Nightingale;
                case "Troubadour": return StatusEffect.Troubadour;
                case "Marcato": return StatusEffect.Marcato;
                case "Clarion Call": return StatusEffect.Clarion_Call;
                case "Pianissimo": return StatusEffect.Pianissimo;
                default: return 0;
            }
        }
    }
}
