using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CurePlease.Settings;
using FFXI.Memory;

namespace CurePlease.Core.Modules
{
    public sealed partial class BardModule
    {
        private enum RecipientSongVisibility
        {
            Visible,
            Stale,
            Unavailable,
        }

        private sealed class RecipientSongState
        {
            public RecipientKey Key;
            public bool IsAlive;
            public bool IsInParty;
            public bool IsSelected;
            public int ZoneId;
            public double? DistanceYalms;
            public RecipientSongVisibility Visibility;
            public DateTime LastObservationUtc;
            public List<SungSong> Songs;
            public int ObservedSongCount;
            public bool DisplacementUncertain;
            public readonly List<string> IntentionalDisplaced = new List<string>();
        }

        private readonly Dictionary<RecipientKey, RecipientSongState> _recipients =
            new Dictionary<RecipientKey, RecipientSongState>();
        private RecipientKey _selfKey;
        private int _lastBaseSlots = 2;
        private int _lastEffectiveSlots = 2;
        private DateTime _partyDeficitSince = DateTime.MinValue;
        private bool _recipientRecoveryPending;
        private static readonly TimeSpan PartyDeficitSettle = TimeSpan.FromSeconds(2);

        private void ReconcileRecipients(GameSnapshot snapshot, CurePleaseSettings settings, SongAvailability availability)
        {
            _lastBaseSlots = availability.BaseSlots;
            _lastEffectiveSlots = availability.EffectiveSlots;
            _selfKey = new RecipientKey(snapshot.Player.ServerId, snapshot.Player.Name);
            var active = new HashSet<RecipientKey>();
            var activeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "<me>" };

            RecipientSongState self = GetOrCreateRecipient(_selfKey, SungFor("<me>"));
            UpdateRecipient(self, snapshot.Player.HP > 0, true, true, snapshot.Player.ZoneId, 0,
                snapshot.Player.Buffs, snapshot.Timestamp);
            active.Add(self.Key);

            foreach (PartyMemberState member in snapshot.PartyMembers)
            {
                if (!member.Active || member.PartyIndex != 0 || string.IsNullOrWhiteSpace(member.Name)
                    || member.Name.Equals(snapshot.Player.Name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var key = new RecipientKey(member.ServerId, member.Name);
                RecipientSongState state = GetOrCreateRecipient(key, SungFor(member.Name));
                double? distance = member.TargetIndex != 0
                    ? _state.GetEntityDistance(member.TargetIndex)
                    : (double?)null;
                short[] buffs = BuffsFor(snapshot, member.Name);
                UpdateRecipient(state, member.CurrentHP != 0, !snapshot.PartyFromMonitored,
                    snapshot.PartyMemberSelections.IsEnabled(member.Name), member.Zone, distance, buffs, snapshot.Timestamp);
                active.Add(key);
                activeNames.Add(member.Name);
            }

            if (!string.IsNullOrWhiteSpace(snapshot.MonitoredName)
                && !active.Any(key => key.DisplayName.Equals(snapshot.MonitoredName, StringComparison.OrdinalIgnoreCase)))
            {
                var key = new RecipientKey(0, snapshot.MonitoredName);
                RecipientSongState monitored = GetOrCreateRecipient(key, SungFor(snapshot.MonitoredName));
                UpdateRecipient(monitored, true, false, snapshot.PartyMemberSelections.IsEnabled(snapshot.MonitoredName),
                    snapshot.Player.ZoneId, null, snapshot.MonitoredBuffs, snapshot.Timestamp);
                active.Add(key);
                activeNames.Add(snapshot.MonitoredName);
            }

            foreach (RecipientKey key in _recipients.Keys.Where(key => !active.Contains(key)).ToList())
            {
                _recipients.Remove(key);
            }

            foreach (string name in _sung.Keys.Where(name => !activeNames.Contains(name)).ToList())
            {
                _sung.Remove(name);
            }
        }

        private RecipientSongState GetOrCreateRecipient(RecipientKey key, List<SungSong> songs)
        {
            if (!_recipients.TryGetValue(key, out RecipientSongState state))
            {
                state = new RecipientSongState { Key = key, Songs = songs };
                _recipients.Add(key, state);
            }

            return state;
        }

        private void UpdateRecipient(
            RecipientSongState state,
            bool alive,
            bool inParty,
            bool selected,
            int zone,
            double? distance,
            short[] buffs,
            DateTime observedUtc)
        {
            state.IsAlive = alive;
            state.IsInParty = inParty;
            state.IsSelected = selected;
            state.ZoneId = zone;
            state.DistanceYalms = distance;
            if (buffs == null)
            {
                state.Visibility = RecipientSongVisibility.Unavailable;
            }
            else
            {
                state.Visibility = RecipientSongVisibility.Visible;
                state.LastObservationUtc = observedUtc;
                state.ObservedSongCount = CountSongBuffs(buffs);
                foreach (StatusEffect family in state.Songs.Select(song => song.Family).Distinct().ToList())
                {
                    bool awaitingObservation = _plan != null
                        && (_plan.Phase == BardExecutionPhase.VerifyStep || _plan.Phase == BardExecutionPhase.Retry)
                        && _plan.CurrentStep != null && !_plan.CurrentStep.IsJobAbility
                        && FamilyOf(_plan.CurrentStep.ActionName) == family
                        && (_plan.CurrentStep.TargetName == "<me>" && state.Key.Equals(_selfKey)
                            || _plan.CurrentStep.TargetId != 0 && _plan.CurrentStep.TargetId == state.Key.ServerId
                            || _plan.CurrentStep.TargetName.Equals(state.Key.DisplayName, StringComparison.OrdinalIgnoreCase));
                    if (!awaitingObservation && !RecentlyLandedOn(family, state.Key.DisplayName))
                    {
                        TrimSungToObserved(state.Songs, family, CountFamily(buffs, family));
                    }
                }
            }

            if (!alive)
            {
                state.Songs.Clear();
                state.IntentionalDisplaced.Clear();
                state.DisplacementUncertain = false;
                state.ObservedSongCount = 0;
            }
        }

        private bool TryStartRecipientRecovery(
            GameSnapshot snapshot,
            CurePleaseSettings settings,
            SongAvailability availability)
        {
            if (snapshot.Player.MainJob != JobBard)
            {
                return false;
            }

            List<RecipientSongState> deficient = FindDeficientRecipients(snapshot, settings);
            if (deficient.Count == 0)
            {
                _partyDeficitSince = DateTime.MinValue;
                return false;
            }

            if (deficient.Count >= 3)
            {
                if (_partyDeficitSince == DateTime.MinValue)
                {
                    _partyDeficitSince = DateTime.UtcNow;
                    return false;
                }

                if (DateTime.UtcNow - _partyDeficitSince < PartyDeficitSettle)
                {
                    return false;
                }

                LogSkip("party-deficit", "Bard: " + deficient.Count
                    + " recipients have persistent song deficits; automatic AoE rebuilding is blocked unless the per-recipient simulator proves it safe");
                _partyDeficitSince = DateTime.UtcNow;
                return false;
            }

            _partyDeficitSince = DateTime.MinValue;
            BardSongPlanDefinition continuation = null;
            for (int i = deficient.Count - 1; i >= 0; i--)
            {
                BardSongPlanDefinition plan = BuildRecipientRecovery(snapshot, settings, availability, deficient[i]);
                if (plan == null)
                {
                    LogSkip("recipient-unknown|" + deficient[i].Key.DisplayName,
                        "Bard: " + deficient[i].Key.DisplayName + " has uncertain song/slot identity; destructive recovery is blocked");
                    continue;
                }

                plan.ContinuationPlan = continuation;
                continuation = plan;
            }

            if (continuation == null)
            {
                return false;
            }

            _plan = new BardSongPlanExecution(continuation) { Phase = BardExecutionPhase.OfferAction };
            return true;
        }

        private List<RecipientSongState> FindDeficientRecipients(GameSnapshot snapshot, CurePleaseSettings settings)
        {
            var deficient = new List<RecipientSongState>();
            List<string> desired = DesiredBaseSongs(settings.Bard);
            if (desired.Count == 0)
            {
                return deficient;
            }

            if (settings.Bard.UseClarionCall && !string.IsNullOrWhiteSpace(settings.Bard.ClarionSong)
                && SungFor("<me>").Any(song => song.Name.Equals(settings.Bard.ClarionSong, StringComparison.OrdinalIgnoreCase))
                && CountFamily(snapshot.Player.Buffs, FamilyOf(settings.Bard.ClarionSong)) > 0)
            {
                desired.Add(settings.Bard.ClarionSong.Trim());
            }

            foreach (RecipientSongState state in _recipients.Values)
            {
                if (state.Key.Equals(_selfKey) || !state.IsAlive || !state.IsInParty || !state.IsSelected
                    || state.Visibility != RecipientSongVisibility.Visible || state.ZoneId != snapshot.Player.ZoneId
                    || !state.DistanceYalms.HasValue || state.DistanceYalms.Value > settings.Bard.SongRangeYalms)
                {
                    continue;
                }

                short[] buffs = BuffsFor(snapshot, state.Key.DisplayName);
                if (buffs == null)
                {
                    continue;
                }

                bool missing = false;
                foreach (IGrouping<StatusEffect, string> group in desired.GroupBy(FamilyOf))
                {
                    int displaced = state.IntentionalDisplaced.Count(song => FamilyOf(song) == group.Key);
                    int expected = Math.Max(0, group.Count() - displaced);
                    if (CountFamily(buffs, group.Key) < expected && !RecentlyLandedOn(group.Key, state.Key.DisplayName))
                    {
                        missing = true;
                        break;
                    }
                }

                if (missing)
                {
                    deficient.Add(state);
                }
            }

            return deficient;
        }

        private BardSongPlanDefinition BuildRecipientRecovery(
            GameSnapshot snapshot,
            CurePleaseSettings settings,
            SongAvailability availability,
            RecipientSongState state)
        {
            if (state.ObservedSongCount == 0)
            {
                return BuildZeroSongRecovery(snapshot, settings, availability, state);
            }

            return BuildPartialRecovery(snapshot, settings, state);
        }

        private BardSongPlanDefinition BuildZeroSongRecovery(
            GameSnapshot snapshot,
            CurePleaseSettings settings,
            SongAvailability availability,
            RecipientSongState state)
        {
            var targetedSettings = new BardSettings
            {
                Enabled = true,
                PartySongs = DesiredBaseSongs(settings.Bard),
                DummySongs = new List<string>(settings.Bard.DummySongs),
                DummyPlacement = settings.Bard.DummyPlacement,
                OwnedInstruments = new List<string>(settings.Bard.OwnedInstruments),
                UseClarionCall = settings.Bard.UseClarionCall,
                ClarionSong = settings.Bard.ClarionSong,
            };
            BardPlanBuildResult built = BardSlotPlanner.BuildFreshRebuild(targetedSettings,
                CapabilitiesFor(availability, settings.Bard, snapshot.Player), new BardJaPlanInput
                {
                    ClarionReady = _state.HasAbility("Clarion Call") && _state.GetAbilityRecast("Clarion Call") == 0,
                    ClarionActive = snapshot.Player.HasBuff(StatusEffect.Clarion_Call),
                });
            if (!built.Succeeded)
            {
                return null;
            }

            return ConvertToTargetedPlan(built.Plan, state, BardPlanKind.SingleMemberRecovery);
        }

        private BardSongPlanDefinition BuildPartialRecovery(
            GameSnapshot snapshot,
            CurePleaseSettings settings,
            RecipientSongState state)
        {
            if (state.DisplacementUncertain || state.Songs.Count != state.ObservedSongCount)
            {
                return null;
            }

            List<string> desired = DesiredBaseSongs(settings.Bard);
            foreach (string displaced in state.IntentionalDisplaced)
            {
                desired.RemoveAll(song => song.Equals(displaced, StringComparison.OrdinalIgnoreCase));
            }

            if (settings.Bard.UseClarionCall && !string.IsNullOrWhiteSpace(settings.Bard.ClarionSong)
                && (snapshot.Player.HasBuff(StatusEffect.Clarion_Call)
                    || state.Songs.Any(song => song.Name.Equals(settings.Bard.ClarionSong, StringComparison.OrdinalIgnoreCase))))
            {
                desired.Add(settings.Bard.ClarionSong.Trim());
            }

            List<string> missing = desired.Where(song => !state.Songs.Any(active =>
                active.Name.Equals(song, StringComparison.OrdinalIgnoreCase))).ToList();
            if (missing.Count == 0)
            {
                return null;
            }

            string dummy = (settings.Bard.DummySongs ?? new List<string>()).FirstOrDefault(song =>
                !desired.Contains(song, StringComparer.OrdinalIgnoreCase));
            var simulated = new BardSimulatedRecipientState
            {
                Songs = state.Songs.Select(SimulatedSong).ToList(),
            };
            var songSteps = new List<BardPlanStepDefinition>();
            foreach (string song in missing)
            {
                if (song.Equals(settings.Bard.ClarionSong, StringComparison.OrdinalIgnoreCase)
                    && !snapshot.Player.HasBuff(StatusEffect.Clarion_Call))
                {
                    return null;
                }

                if (!TrySimulateTargetedSong(simulated, song, settings.Bard, snapshot.Player, dummy, songSteps))
                {
                    return null;
                }
            }

            return CreateTargetedPlan(songSteps, state, desired, BardPlanKind.SingleMemberRecovery);
        }

        private bool TrySimulateTargetedSong(
            BardSimulatedRecipientState state,
            string song,
            BardSettings settings,
            PlayerState pl,
            string dummy,
            List<BardPlanStepDefinition> steps)
        {
            BardInstrumentRole role = InstrumentRoleFor(song);
            int openCapacity = 2 + state.Songs.Count(active => active.SlotSource == BardSlotSource.Instrument)
                + state.Songs.Count(active => active.SlotSource == BardSlotSource.Clarion);
            bool clarion = pl.HasBuff(StatusEffect.Clarion_Call);
            int capacity = Math.Max(openCapacity, 2 + InstrumentBonusFor(role) + (clarion ? 1 : 0));
            BardSimulatedRecipientState next = BardSlotPlanner.SimulateStep(state, song, (int)FamilyOf(song),
                InstrumentBonusFor(role), clarion, 100, capacity);
            if (next.RemovedSong != null && dummy != null)
            {
                BardSimulatedRecipientState withDummy = BardSlotPlanner.SimulateStep(state, dummy, (int)FamilyOf(dummy),
                    _lastBaseSlots - 2, clarion, 0, Math.Max(openCapacity, _lastEffectiveSlots));
                if (withDummy.RemovedSong != null)
                {
                    return false;
                }

                next = BardSlotPlanner.SimulateStep(withDummy, song, (int)FamilyOf(song), InstrumentBonusFor(role), clarion, 100);
                if (next.RemovedSong != null && !next.RemovedSong.SongName.Equals(dummy, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                AddTargetedSongStep(steps, dummy, nextInstrument: BardInstrumentRole.ExtraSlot, simulated: withDummy, dummyStep: true);
            }
            else if (next.RemovedSong != null)
            {
                return false;
            }

            AddTargetedSongStep(steps, song, role, next, false);
            state.Songs = next.Songs;
            return true;
        }

        private BardInstrumentRole InstrumentRoleFor(string song)
        {
            if (song.Equals("Honor March", StringComparison.OrdinalIgnoreCase))
            {
                return BardInstrumentRole.Marsyas;
            }

            return song.Equals("Aria of Passion", StringComparison.OrdinalIgnoreCase)
                ? BardInstrumentRole.LoughnashadeII
                : BardInstrumentRole.Potency;
        }

        private int InstrumentBonusFor(BardInstrumentRole role)
        {
            switch (role)
            {
                case BardInstrumentRole.ExtraSlot: return Math.Max(0, _lastBaseSlots - 2);
                case BardInstrumentRole.LoughnashadeII: return 1;
                case BardInstrumentRole.LoughnashadeIII: return 2;
                default: return 0;
            }
        }

        private static BardSimulatedSong SimulatedSong(SungSong song)
        {
            return new BardSimulatedSong
            {
                SongName = song.Name,
                Family = (int)song.Family,
                RelativeRemaining = (song.LandedUtc.AddSeconds(song.DurationSeconds) - DateTime.UtcNow).TotalSeconds,
                SlotSource = song.SlotSource,
            };
        }

        private static BardSongPlanDefinition ConvertToTargetedPlan(
            BardSongPlanDefinition source,
            RecipientSongState state,
            BardPlanKind kind)
        {
            var songs = new List<BardPlanStepDefinition>();
            foreach (BardPlanStepDefinition step in source.Steps)
            {
                if (!step.IsJobAbility || step.ActionName == "Clarion Call")
                {
                    songs.Add(step);
                }
            }

            return CreateTargetedPlan(songs, state, source.DesiredAoESongs, kind);
        }

        private static BardSongPlanDefinition CreateTargetedPlan(
            List<BardPlanStepDefinition> songs,
            RecipientSongState state,
            IReadOnlyList<string> desired,
            BardPlanKind kind)
        {
            var steps = new List<BardPlanStepDefinition>();
            foreach (BardPlanStepDefinition song in songs)
            {
                if (song.IsJobAbility)
                {
                    song.StepId = steps.Count;
                    steps.Add(song);
                    continue;
                }

                steps.Add(new BardPlanStepDefinition
                {
                    StepId = steps.Count,
                    ActionKind = BardPlanActionKind.JobAbility,
                    ActionName = "Pianissimo",
                    TargetName = "<me>",
                });
                song.StepId = steps.Count;
                song.ActionKind = song.IsDummy ? BardPlanActionKind.DummyPianissimo : BardPlanActionKind.PianissimoSong;
                song.TargetName = state.Key.DisplayName;
                song.TargetId = state.Key.ServerId;
                steps.Add(song);
            }

            return new BardSongPlanDefinition
            {
                PlanId = Guid.NewGuid(),
                Kind = kind,
                CreatedUtc = DateTime.UtcNow,
                DesiredAoESongs = new ReadOnlyCollection<string>(desired.ToList()),
                Steps = new ReadOnlyCollection<BardPlanStepDefinition>(steps),
            };
        }

        private static void AddTargetedSongStep(
            List<BardPlanStepDefinition> steps,
            string song,
            BardInstrumentRole nextInstrument,
            BardSimulatedRecipientState simulated,
            bool dummyStep)
        {
            steps.Add(new BardPlanStepDefinition
            {
                ActionKind = dummyStep ? BardPlanActionKind.DummyPianissimo : BardPlanActionKind.PianissimoSong,
                ActionName = song,
                InstrumentRole = nextInstrument,
                SimulatedNextState = simulated,
            });
        }

        private List<string> DesiredBaseSongs(BardSettings bard)
        {
            var songs = new List<string>();
            foreach (string configured in bard.PartySongs ?? new List<string>())
            {
                string song = configured?.Trim();
                if (!string.IsNullOrWhiteSpace(song) && FamilyOf(song) != 0
                    && !songs.Contains(song, StringComparer.OrdinalIgnoreCase))
                {
                    songs.Add(song);
                }
            }

            return songs.Take(_lastBaseSlots).ToList();
        }

        private bool TargetedRecipientEligible(
            GameSnapshot snapshot,
            CurePleaseSettings settings,
            BardPlanStepDefinition step)
        {
            RecipientSongState state = _recipients.Values.FirstOrDefault(recipient =>
                step.TargetId != 0 && recipient.Key.ServerId == step.TargetId
                || recipient.Key.DisplayName.Equals(step.TargetName, StringComparison.OrdinalIgnoreCase));
            if (state == null || !state.IsAlive || !state.IsInParty || !state.IsSelected
                || state.Visibility != RecipientSongVisibility.Visible || state.ZoneId != snapshot.Player.ZoneId
                || !state.DistanceYalms.HasValue || state.DistanceYalms.Value > settings.Bard.SongRangeYalms)
            {
                LogSkip("recipient-eligibility|" + step.TargetName,
                    "Bard: targeted song for " + step.TargetName + " is deferred until the recipient is alive, selected, visible, and in range");
                return false;
            }

            if (_plan.Definition.Kind == BardPlanKind.PianissimoOverride
                && state.ObservedSongCount < _plan.Definition.DesiredAoESongs.Count)
            {
                LogSkip("recipient-override-state|" + step.TargetName,
                    "Bard: Pianissimo restoration for " + step.TargetName + " is waiting for its post-AoE song observation");
                return false;
            }

            return true;
        }

        private BardSongPlanDefinition BuildPianissimoContinuations(
            GameSnapshot snapshot,
            CurePleaseSettings settings,
            SongAvailability availability,
            BardSongPlanDefinition aoEPlan)
        {
            if (snapshot.Player.MainJob != JobBard || settings.Bard.PianissimoTargets == null)
            {
                return null;
            }

            var simulated = new Dictionary<RecipientKey, BardSimulatedRecipientState>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var plans = new List<BardSongPlanDefinition>();
            foreach (PianissimoTarget pair in settings.Bard.PianissimoTargets)
            {
                string songName = pair.Song?.Trim();
                string targetName = pair.Target?.Trim();
                if (string.IsNullOrWhiteSpace(songName) || string.IsNullOrWhiteSpace(targetName)
                    || FamilyOf(songName) == 0 || targetName.Equals(snapshot.Player.Name, StringComparison.OrdinalIgnoreCase)
                    || !seen.Add(targetName + "|" + songName))
                {
                    continue;
                }

                RecipientSongState recipient = _recipients.Values.FirstOrDefault(state =>
                    state.Key.DisplayName.Equals(targetName, StringComparison.OrdinalIgnoreCase));
                if (recipient == null || !recipient.IsAlive || !recipient.IsInParty || !recipient.IsSelected
                    || recipient.Visibility != RecipientSongVisibility.Visible
                    || recipient.ZoneId != snapshot.Player.ZoneId || !recipient.DistanceYalms.HasValue
                    || recipient.DistanceYalms.Value > settings.Bard.SongRangeYalms)
                {
                    continue;
                }

                if (!simulated.TryGetValue(recipient.Key, out BardSimulatedRecipientState current))
                {
                    if (aoEPlan.Kind == BardPlanKind.FullMaintenance)
                    {
                        current = new BardSimulatedRecipientState
                        {
                            Songs = recipient.Songs.Select(SimulatedSong).ToList(),
                        };
                        bool clarionAfterPlan = snapshot.Player.HasBuff(StatusEffect.Clarion_Call)
                            || aoEPlan.DesiredAoESongs.Contains(settings.Bard.ClarionSong, StringComparer.OrdinalIgnoreCase);
                        int maintenanceCapacity = Math.Max(_lastEffectiveSlots,
                            Math.Max(aoEPlan.DesiredAoESongs.Count, current.Songs.Count));
                        foreach (BardPlanStepDefinition step in aoEPlan.Steps.Where(step => !step.IsJobAbility))
                        {
                            BardInstrumentRole aoERole = InstrumentRoleFor(step.ActionName);
                            current = BardSlotPlanner.SimulateStep(current, step.ActionName, (int)FamilyOf(step.ActionName),
                                InstrumentBonusFor(aoERole), clarionAfterPlan, 100, maintenanceCapacity);
                        }
                    }
                    else
                    {
                        BardPlanStepDefinition last = aoEPlan.Steps.LastOrDefault(step => step.SimulatedNextState != null);
                        current = last?.SimulatedNextState?.Clone() ?? new BardSimulatedRecipientState();
                    }
                }

                if (aoEPlan.Kind == BardPlanKind.FullMaintenance
                    && (!recipient.Songs.Any(song => song.Name.Equals(songName, StringComparison.OrdinalIgnoreCase))
                        || current.Songs.Any(song => song.SongName.Equals(songName, StringComparison.OrdinalIgnoreCase))))
                {
                    continue;
                }

                bool clarion = aoEPlan.DesiredAoESongs.Contains(settings.Bard.ClarionSong, StringComparer.OrdinalIgnoreCase);
                int capacity = Math.Max(_lastBaseSlots, aoEPlan.DesiredAoESongs.Count);
                BardInstrumentRole role = InstrumentRoleFor(songName);
                BardSimulatedRecipientState next = BardSlotPlanner.SimulateStep(current, songName,
                    (int)FamilyOf(songName), InstrumentBonusFor(role), clarion, 100, capacity);
                var songSteps = new List<BardPlanStepDefinition>();
                AddTargetedSongStep(songSteps, songName, role, next, false);
                plans.Add(CreateTargetedPlan(songSteps, recipient,
                    aoEPlan.DesiredAoESongs, BardPlanKind.PianissimoOverride));
                simulated[recipient.Key] = next;
            }

            BardSongPlanDefinition continuation = null;
            for (int i = plans.Count - 1; i >= 0; i--)
            {
                plans[i].ContinuationPlan = continuation;
                continuation = plans[i];
            }

            return continuation;
        }

        private void RecordPianissimoDisplacement(ActionCandidate candidate, CastResult result)
        {
            if (!result.Succeeded || candidate.Category != ActionCategory.Song
                || candidate.TargetName == "<me>" || candidate.TargetName == "<t>")
            {
                return;
            }

            RecipientSongState state = _recipients.Values.FirstOrDefault(recipient =>
                recipient.Key.DisplayName.Equals(candidate.TargetName, StringComparison.OrdinalIgnoreCase));
            if (state == null || state.Songs.Any(song => song.Name.Equals(candidate.ActionName, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            if (state.ObservedSongCount < _lastEffectiveSlots)
            {
                return;
            }

            if (state.Songs.Count != state.ObservedSongCount || state.Songs.Count == 0)
            {
                state.DisplacementUncertain = true;
                return;
            }

            SungSong displaced = state.Songs.OrderBy(song => song.LandedUtc.AddSeconds(song.DurationSeconds)).First();
            if (!state.IntentionalDisplaced.Contains(displaced.Name, StringComparer.OrdinalIgnoreCase))
            {
                state.IntentionalDisplaced.Add(displaced.Name);
            }
        }

        private void TrackRecipientLanding(
            GameSnapshot snapshot,
            CurePleaseSettings settings,
            RecipientSongState recipient,
            string songName)
        {
            if (recipient.Key.Equals(_selfKey))
            {
                return;
            }

            StatusEffect family = FamilyOf(songName);
            if (family == 0)
            {
                return;
            }

            bool troubadour = snapshot.Player.HasBuff(StatusEffect.Troubadour);
            bool soulVoice = snapshot.Player.HasBuff(StatusEffect.Soul_Voice);
            bool marcato = snapshot.Player.HasBuff(StatusEffect.Marcato)
                && songName.Equals(settings.Bard.MarcatoSong, StringComparison.OrdinalIgnoreCase);
            BardPlanStepDefinition current = _plan?.CurrentStep;
            BardSimulatedSong simulated = current != null && current.ActionName.Equals(songName, StringComparison.OrdinalIgnoreCase)
                ? current.SimulatedNextState?.Songs.FirstOrDefault(song => song.SongName.Equals(songName, StringComparison.OrdinalIgnoreCase))
                : null;
            SungSong existing = recipient.Songs.FirstOrDefault(song => song.Name.Equals(songName, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                existing.LandedUtc = DateTime.UtcNow;
                existing.DurationSeconds = EstimateSongDurationSeconds(songName, settings.Bard.BaseDurationSeconds, troubadour, soulVoice, marcato);
                existing.WithTroubadour = troubadour;
                existing.WithSoulVoice = soulVoice;
                if (simulated != null)
                {
                    existing.SlotSource = simulated.SlotSource;
                }
                return;
            }

            BardSimulatedSong removed = current != null && current.ActionName.Equals(songName, StringComparison.OrdinalIgnoreCase)
                ? current.SimulatedNextState?.RemovedSong : null;
            if (removed != null)
            {
                SungSong expected = recipient.Songs.FirstOrDefault(song =>
                    song.Name.Equals(removed.SongName, StringComparison.OrdinalIgnoreCase));
                if (expected != null)
                {
                    recipient.Songs.Remove(expected);
                }
            }

            recipient.Songs.Add(new SungSong
            {
                Name = songName,
                Family = family,
                LandedUtc = DateTime.UtcNow,
                DurationSeconds = EstimateSongDurationSeconds(songName, settings.Bard.BaseDurationSeconds, troubadour, soulVoice, marcato),
                WithTroubadour = troubadour,
                WithSoulVoice = soulVoice,
                SlotSource = simulated?.SlotSource ?? BardSlotSource.Unknown,
            });
            if (recipient.Songs.Count > 5)
            {
                recipient.DisplacementUncertain = true;
            }
        }

        private void ClearSelfSongsOnDeath()
        {
            List<SungSong> self = SungFor("<me>");
            self.Clear();
            if (_recipients.TryGetValue(_selfKey, out RecipientSongState state))
            {
                state.IntentionalDisplaced.Clear();
                state.DisplacementUncertain = false;
                state.ObservedSongCount = 0;
            }
        }
    }
}
