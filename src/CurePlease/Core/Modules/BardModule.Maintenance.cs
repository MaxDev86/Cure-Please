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
        private bool _maintenanceBlocked;

        private bool TryStartMaintenancePlan(
            GameSnapshot snapshot,
            CurePleaseSettings settings,
            SongAvailability availability)
        {
            _maintenanceBlocked = false;
            PlayerState pl = snapshot.Player;
            var rotation = DesiredBaseSongs(settings.Bard);
            if (settings.Bard.UseClarionCall && !string.IsNullOrWhiteSpace(settings.Bard.ClarionSong)
                && !rotation.Contains(settings.Bard.ClarionSong.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                rotation.Add(settings.Bard.ClarionSong.Trim());
            }

            if (rotation.Count == 0)
            {
                return false;
            }

            string song = FindNeededSong(snapshot, settings, rotation, out int missingIndex);
            if (song == null)
            {
                return false;
            }

            List<SungSong> tracked = SungFor("<me>");
            bool exactActive = tracked.Any(active => active.Name.Equals(song, StringComparison.OrdinalIgnoreCase))
                && CountFamily(pl.Buffs, FamilyOf(song)) > 0;
            int observed = CountSongBuffs(pl.Buffs);
            bool clarionActive = pl.HasBuff(StatusEffect.Clarion_Call);
            bool clarionPlanned = false;
            if (settings.Bard.UseClarionCall && missingIndex >= availability.BaseSlots && !clarionActive)
            {
                if (AbilityStateOf(pl, "Clarion Call", StatusEffect.Clarion_Call) != AbilityState.Ready)
                {
                    _maintenanceBlocked = true;
                    LogSkip("maintenance-clarion", "Bard: Clarion overflow maintenance is deferred until Clarion Call is available");
                    return false;
                }

                clarionPlanned = true;
            }

            int capacity = availability.BaseSlots + (clarionActive || clarionPlanned ? 1 : 0);
            BardInstrumentRole role = InstrumentRoleFor(song);
            int castingCapacity = Math.Min(capacity,
                2 + InstrumentBonusFor(role) + (clarionActive || clarionPlanned ? 1 : 0));
            if (!exactActive && observed >= castingCapacity)
            {
                _maintenanceBlocked = true;
                LogSkip("maintenance-slot-prep|" + song,
                    "Bard: " + song + " requires dummy-slot preparation; no overwrite will be guessed");
                return false;
            }

            var steps = new List<BardPlanStepDefinition>();
            bool fullMaintenance = IsFullMaintenance(snapshot, settings, rotation, tracked);
            if (settings.Bard.UseSoulVoice && fullMaintenance
                && AbilityStateOf(pl, "Soul Voice", StatusEffect.Soul_Voice) == AbilityState.Ready)
            {
                steps.Add(new BardPlanStepDefinition { ActionKind = BardPlanActionKind.JobAbility, ActionName = "Soul Voice" });
            }

            if (settings.Bard.UseNitro && fullMaintenance
                && AbilityStateOf(pl, "Nightingale", StatusEffect.Nightingale) == AbilityState.Ready
                && AbilityStateOf(pl, "Troubadour", StatusEffect.Troubadour) == AbilityState.Ready)
            {
                steps.Add(new BardPlanStepDefinition { ActionKind = BardPlanActionKind.JobAbility, ActionName = "Nightingale" });
                steps.Add(new BardPlanStepDefinition { ActionKind = BardPlanActionKind.JobAbility, ActionName = "Troubadour" });
            }

            bool soulVoice = pl.HasBuff(StatusEffect.Soul_Voice) || steps.Any(step => step.ActionName == "Soul Voice");
            if (settings.Bard.UseMarcato && !soulVoice
                && song.Equals(settings.Bard.MarcatoSong?.Trim(), StringComparison.OrdinalIgnoreCase)
                && AbilityStateOf(pl, "Marcato", StatusEffect.Marcato) == AbilityState.Ready)
            {
                steps.Add(new BardPlanStepDefinition { ActionKind = BardPlanActionKind.JobAbility, ActionName = "Marcato" });
            }

            if (clarionPlanned)
            {
                steps.Add(new BardPlanStepDefinition { ActionKind = BardPlanActionKind.JobAbility, ActionName = "Clarion Call" });
            }

            var current = new BardSimulatedRecipientState { Songs = tracked.Select(SimulatedSong).ToList() };
            BardSimulatedRecipientState next = BardSlotPlanner.SimulateStep(current, song, (int)FamilyOf(song),
                InstrumentBonusFor(role), clarionActive || clarionPlanned, 100, capacity);
            if (next.RemovedSong != null)
            {
                _maintenanceBlocked = true;
                LogSkip("maintenance-overwrite|" + song,
                    "Bard: maintenance simulation rejected an unintended overwrite of " + next.RemovedSong.SongName);
                return false;
            }

            steps.Add(new BardPlanStepDefinition
            {
                ActionKind = BardPlanActionKind.AoESong,
                ActionName = song,
                TargetName = "<me>",
                InstrumentRole = role,
                SimulatedNextState = next,
            });
            for (int i = 0; i < steps.Count; i++)
            {
                steps[i].StepId = i;
            }

            var definition = new BardSongPlanDefinition
            {
                PlanId = Guid.NewGuid(),
                Kind = BardPlanKind.FullMaintenance,
                CreatedUtc = DateTime.UtcNow,
                DesiredAoESongs = new ReadOnlyCollection<string>(rotation.ToList()),
                Steps = new ReadOnlyCollection<BardPlanStepDefinition>(steps),
            };
            definition.ContinuationPlan = BuildPianissimoContinuations(snapshot, settings, availability, definition);
            _plan = new BardSongPlanExecution(definition) { Phase = BardExecutionPhase.OfferAction };
            return true;
        }

        private bool IsFullMaintenance(
            GameSnapshot snapshot,
            CurePleaseSettings settings,
            List<string> rotation,
            List<SungSong> tracked)
        {
            foreach (IGrouping<StatusEffect, string> group in rotation.GroupBy(FamilyOf))
            {
                if (CountFamily(snapshot.Player.Buffs, group.Key) < group.Count())
                {
                    return false;
                }
            }

            bool soulVoiceUpgrade = snapshot.Player.HasBuff(StatusEffect.Soul_Voice)
                && tracked.Any(song => rotation.Contains(song.Name, StringComparer.OrdinalIgnoreCase) && !song.WithSoulVoice);
            if (soulVoiceUpgrade)
            {
                return true;
            }

            var relevant = tracked.Where(song => rotation.Contains(song.Name, StringComparer.OrdinalIgnoreCase)).ToList();
            return relevant.Count == rotation.Count && relevant.All(song =>
                RemainingSongSeconds(snapshot, "<me>", tracked, song) < settings.Bard.RefreshMarginSeconds);
        }

        private double RemainingSongSeconds(
            GameSnapshot snapshot,
            string scope,
            List<SungSong> tracked,
            SungSong song)
        {
            double estimated = (song.LandedUtc.AddSeconds(song.DurationSeconds) - DateTime.UtcNow).TotalSeconds;
            if (scope != "<me>")
            {
                return estimated;
            }

            List<int> exact = snapshot.PlayerBuffTimes.Where(buff => buff.BuffId == (short)song.Family)
                .Select(buff => buff.Seconds).OrderBy(seconds => seconds).ToList();
            if (exact.Count == 0)
            {
                return estimated;
            }

            List<SungSong> associated = tracked.Where(active => active.Family == song.Family)
                .OrderBy(active => active.LandedUtc.AddSeconds(active.DurationSeconds)).ToList();
            int index = associated.IndexOf(song);
            if (index < 0)
            {
                return estimated;
            }

            if (exact.Count == associated.Count)
            {
                return exact[index];
            }

            return index == 0 ? exact[0] : estimated;
        }
    }
}
