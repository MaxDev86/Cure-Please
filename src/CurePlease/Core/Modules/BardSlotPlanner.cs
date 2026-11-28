using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CurePlease.Settings;

namespace CurePlease.Core.Modules
{
    public sealed class BardPlanCapabilities
    {
        public int BaseSlots { get; set; } = 2;
        public bool IsSubJob { get; set; }
        public bool HasUnresolvedInstrument { get; set; }
        public List<BardInstrumentDefinition> Instruments { get; } = new List<BardInstrumentDefinition>();

        public int BestBonus => Instruments.Count == 0 ? 0 : Instruments.Max(instrument => instrument.BonusSlots);
        public bool HasMarsyas => Instruments.Any(instrument => instrument.GrantsHonorMarch);
        public bool HasLoughnashadeII => Instruments.Any(instrument => instrument.Name == BardInstrumentCatalog.Loughnashade119II);
        public bool HasLoughnashadeIII => Instruments.Any(instrument => instrument.Name == BardInstrumentCatalog.Loughnashade119III);

        public static BardPlanCapabilities ForDeclared(params string[] names)
        {
            var capabilities = new BardPlanCapabilities();
            foreach (string name in names ?? Array.Empty<string>())
            {
                BardInstrumentDefinition instrument = BardInstrumentCatalog.ResolveDeclared(name);
                if (instrument == null)
                {
                    capabilities.HasUnresolvedInstrument = true;
                    continue;
                }

                capabilities.Instruments.Add(instrument);
                capabilities.BaseSlots = Math.Max(capabilities.BaseSlots, 2 + instrument.BonusSlots);
            }

            return capabilities;
        }
    }

    public sealed class BardJaPlanInput
    {
        public bool SoulVoiceReady { get; set; }
        public bool SoulVoiceActive { get; set; }
        public bool NightingaleReady { get; set; }
        public bool NightingaleActive { get; set; }
        public bool TroubadourReady { get; set; }
        public bool TroubadourActive { get; set; }
        public bool MarcatoReady { get; set; }
        public bool MarcatoActive { get; set; }
        public bool ClarionReady { get; set; }
        public bool ClarionActive { get; set; }
    }

    public static class BardSlotPlanner
    {
        private const double RealSongDuration = 100;
        private const double DummySongDuration = 0;

        public static BardPlanBuildResult BuildFreshRebuild(
            BardSettings settings,
            BardPlanCapabilities capabilities,
            BardJaPlanInput abilities)
        {
            var result = new BardPlanBuildResult();
            if (settings == null || capabilities == null)
            {
                result.Errors.Add("Bard settings and instrument capabilities are required.");
                return result;
            }

            abilities = abilities ?? new BardJaPlanInput();

            foreach (string issue in BardSettingsMigration.GetIssues(settings))
            {
                result.Errors.Add(issue);
            }

            List<string> configuredBase = DistinctSongs(settings.PartySongs);
            int baseSlots = capabilities.IsSubJob ? 2 : capabilities.BaseSlots;
            if (configuredBase.Count > baseSlots)
            {
                result.Warnings.Add("Using only the first " + baseSlots + " base party songs; excess entries will not be cast.");
            }

            List<string> baseSongs = configuredBase.Take(baseSlots).ToList();
            string clarionSong = settings.ClarionSong?.Trim();
            bool useClarion = !capabilities.IsSubJob && settings.UseClarionCall && clarionSong?.Length > 0
                && (abilities.ClarionActive || abilities.ClarionReady);
            var desired = new List<string>(baseSongs);
            if (useClarion)
            {
                if (baseSongs.Contains(clarionSong, StringComparer.OrdinalIgnoreCase))
                {
                    result.Errors.Add("Clarion Song duplicates a song in the active base rotation.");
                }
                else
                {
                    desired.Add(clarionSong);
                }
            }

            if (desired.Count == 0)
            {
                result.Errors.Add("No usable party songs are configured for the available slots.");
            }

            if (capabilities.HasUnresolvedInstrument && baseSlots > 2)
            {
                result.Errors.Add("Resolve ambiguous instrument versions before using multi-slot plans.");
            }

            foreach (string song in desired)
            {
                if (song.Equals("Honor March", StringComparison.OrdinalIgnoreCase) && !capabilities.HasMarsyas)
                {
                    result.Errors.Add("Honor March requires Marsyas (declared or equipped).");
                }

                if (song.Equals("Aria of Passion", StringComparison.OrdinalIgnoreCase)
                    && !capabilities.HasLoughnashadeII && !capabilities.HasLoughnashadeIII)
                {
                    result.Errors.Add("Aria of Passion requires Loughnashade 119 II or 119 III.");
                }
            }

            List<string> dummies = DistinctSongs(settings.DummySongs);
            foreach (string dummy in dummies)
            {
                if (desired.Contains(dummy, StringComparer.OrdinalIgnoreCase))
                {
                    result.Errors.Add("Dummy song \"" + dummy + "\" duplicates an active real song.");
                }
            }

            if (result.Errors.Count != 0)
            {
                return result;
            }

            bool first = string.Equals(settings.DummyPlacement, "First", StringComparison.OrdinalIgnoreCase)
                && capabilities.BestBonus > 0;
            if (first && dummies.Take(desired.Count).Distinct(StringComparer.OrdinalIgnoreCase).Count() < desired.Count)
            {
                result.Warnings.Add("Dummies-first needs " + desired.Count + " distinct dummy songs; using Middle placement instead.");
                first = false;
            }

            List<BardPlanStepDefinition> steps;
            if (!first && TryBuildZeroDummyPlan(settings, capabilities, abilities, baseSongs, useClarion, out steps))
            {
                InsertMarcato(steps, settings, capabilities, abilities);
                result.Plan = FinalizePlan(desired, steps);
                return result;
            }

            if (capabilities.BestBonus == 0)
            {
                result.Errors.Add("The configured songs cannot be reached without an unintended overwrite; check Honor March placement and instruments.");
                return result;
            }

            steps = first
                ? BuildDummiesFirstPlan(settings, capabilities, abilities, baseSongs, clarionSong, useClarion, dummies)
                : BuildMiddlePlan(settings, capabilities, abilities, baseSongs, clarionSong, useClarion, dummies);
            InsertMarcato(steps, settings, capabilities, abilities);
            ValidateSimulatedSteps(steps, desired, dummies, result.Errors);
            if (result.Errors.Count == 0)
            {
                result.Plan = FinalizePlan(desired, steps);
            }

            return result;
        }

        public static BardSimulatedRecipientState SimulateStep(
            BardSimulatedRecipientState current,
            string songName,
            int family,
            int instrumentBonus,
            bool clarionActive,
            double relativeRemaining,
            int? currentCapacity = null)
        {
            var next = current.Clone();
            var songs = next.Songs.ToList();
            next.Songs = songs;
            int capacity = currentCapacity ?? (2 + instrumentBonus + (clarionActive ? 1 : 0));
            capacity = Math.Max(2, Math.Min(5, capacity));

            BardSimulatedSong existing = songs.FirstOrDefault(song =>
                song.SongName.Equals(songName, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                existing.RelativeRemaining = relativeRemaining;
                next.RefreshedSong = true;
                return next;
            }

            var added = new BardSimulatedSong
            {
                SongName = songName,
                Family = family,
                RelativeRemaining = relativeRemaining,
            };
            next.AddedSong = true;
            if (songs.Count < capacity)
            {
                if (songs.Count < 2)
                {
                    added.SlotSource = BardSlotSource.Base;
                }
                else if (clarionActive && songs.Count == 2
                    && !songs.Any(song => song.SlotSource == BardSlotSource.Clarion))
                {
                    added.SlotSource = BardSlotSource.Clarion;
                }
                else
                {
                    added.SlotSource = BardSlotSource.Instrument;
                }

                songs.Add(added);
                return next;
            }

            BardSimulatedSong removed = songs.OrderBy(song => song.RelativeRemaining).First();
            added.SlotSource = removed.SlotSource;
            next.RemovedSong = removed;
            songs.Remove(removed);
            songs.Add(added);
            return next;
        }

        private static bool TryBuildZeroDummyPlan(
            BardSettings settings,
            BardPlanCapabilities capabilities,
            BardJaPlanInput abilities,
            List<string> baseSongs,
            bool useClarion,
            out List<BardPlanStepDefinition> steps)
        {
            steps = new List<BardPlanStepDefinition>();
            AddAbility(steps, "Clarion Call", useClarion && abilities.ClarionReady && !abilities.ClarionActive);
            AddOpeningAbilities(steps, settings, capabilities, abilities);
            var state = new BardSimulatedRecipientState();
            foreach (string song in baseSongs.Concat(useClarion ? new[] { settings.ClarionSong.Trim() } : Array.Empty<string>()))
            {
                AddSong(steps, state, capabilities, song, RoleForRealSong(song, capabilities, state.Songs.Count), abilities.ClarionActive || useClarion,
                    RealSongDuration, false);
            }

            return HasExactFinalState(state, baseSongs.Concat(useClarion ? new[] { settings.ClarionSong.Trim() } : Array.Empty<string>()).ToList());
        }

        private static List<BardPlanStepDefinition> BuildMiddlePlan(
            BardSettings settings,
            BardPlanCapabilities capabilities,
            BardJaPlanInput abilities,
            List<string> baseSongs,
            string clarionSong,
            bool useClarion,
            List<string> dummies)
        {
            var steps = new List<BardPlanStepDefinition>();
            AddOpeningAbilities(steps, settings, capabilities, abilities);
            var state = new BardSimulatedRecipientState();
            int initialReal = Math.Min(2, baseSongs.Count);
            for (int i = 0; i < initialReal; i++)
            {
                AddSong(steps, state, capabilities, baseSongs[i], RoleForRealSong(baseSongs[i], capabilities, state.Songs.Count),
                    abilities.ClarionActive, RealSongDuration, false);
            }

            int dummyCount = Math.Max(0, baseSongs.Count - initialReal);
            if (dummies.Count < dummyCount)
            {
                steps.Add(InvalidStep("Need " + dummyCount + " distinct dummy songs for the Middle rebuild."));
                return steps;
            }

            for (int i = 0; i < dummyCount; i++)
            {
                AddSong(steps, state, capabilities, dummies[i], BardInstrumentRole.ExtraSlot, abilities.ClarionActive, DummySongDuration, true);
            }

            for (int i = initialReal; i < baseSongs.Count; i++)
            {
                AddSong(steps, state, capabilities, baseSongs[i], RoleForRealSong(baseSongs[i], capabilities, state.Songs.Count),
                    abilities.ClarionActive, RealSongDuration, false);
            }

            if (useClarion)
            {
                AddAbility(steps, "Clarion Call", abilities.ClarionReady && !abilities.ClarionActive);
                if (dummies.Count == 0)
                {
                    steps.Add(InvalidStep("The post-Clarion slot requires one reusable dummy song."));
                    return steps;
                }

                AddSong(steps, state, capabilities, dummies[0], BardInstrumentRole.ExtraSlot, true, DummySongDuration, true);
                AddSong(steps, state, capabilities, clarionSong, RoleForRealSong(clarionSong, capabilities, state.Songs.Count), true, RealSongDuration, false);
            }

            return steps;
        }

        private static List<BardPlanStepDefinition> BuildDummiesFirstPlan(
            BardSettings settings,
            BardPlanCapabilities capabilities,
            BardJaPlanInput abilities,
            List<string> baseSongs,
            string clarionSong,
            bool useClarion,
            List<string> dummies)
        {
            var steps = new List<BardPlanStepDefinition>();
            var state = new BardSimulatedRecipientState();
            int initialDummies = baseSongs.Count;
            for (int i = 0; i < initialDummies; i++)
            {
                AddSong(steps, state, capabilities, dummies[i], BardInstrumentRole.ExtraSlot, abilities.ClarionActive, DummySongDuration, true);
            }

            if (useClarion)
            {
                AddAbility(steps, "Clarion Call", abilities.ClarionReady && !abilities.ClarionActive);
                AddSong(steps, state, capabilities, dummies[baseSongs.Count], BardInstrumentRole.ExtraSlot, true, DummySongDuration, true);
            }

            AddOpeningAbilities(steps, settings, capabilities, abilities);
            foreach (string song in baseSongs.Concat(useClarion ? new[] { clarionSong } : Array.Empty<string>()))
            {
                AddSong(steps, state, capabilities, song, RoleForRealSong(song, capabilities, state.Songs.Count), useClarion, RealSongDuration, false);
            }

            return steps;
        }

        private static void AddOpeningAbilities(
            List<BardPlanStepDefinition> steps,
            BardSettings settings,
            BardPlanCapabilities capabilities,
            BardJaPlanInput abilities)
        {
            if (capabilities.IsSubJob)
            {
                return;
            }

            bool soulVoice = settings.UseSoulVoice && (abilities.SoulVoiceActive || abilities.SoulVoiceReady);
            AddAbility(steps, "Soul Voice", soulVoice && abilities.SoulVoiceReady && !abilities.SoulVoiceActive);
            bool nightingale = settings.UseNitro && (abilities.NightingaleActive || abilities.NightingaleReady);
            bool troubadour = settings.UseNitro && (abilities.TroubadourActive || abilities.TroubadourReady);
            if (nightingale && troubadour)
            {
                AddAbility(steps, "Nightingale", abilities.NightingaleReady && !abilities.NightingaleActive);
                AddAbility(steps, "Troubadour", abilities.TroubadourReady && !abilities.TroubadourActive);
            }
        }

        private static BardInstrumentRole RoleForRealSong(
            string song,
            BardPlanCapabilities capabilities,
            int currentSongCount)
        {
            if (song.Equals("Honor March", StringComparison.OrdinalIgnoreCase))
            {
                return BardInstrumentRole.Marsyas;
            }

            if (song.Equals("Aria of Passion", StringComparison.OrdinalIgnoreCase))
            {
                return capabilities.HasLoughnashadeIII ? BardInstrumentRole.LoughnashadeIII : BardInstrumentRole.LoughnashadeII;
            }

            if (capabilities.HasLoughnashadeIII && currentSongCount >= 2)
            {
                return BardInstrumentRole.LoughnashadeIII;
            }

            return BardInstrumentRole.Potency;
        }

        private static int InstrumentBonus(BardInstrumentRole role, BardPlanCapabilities capabilities)
        {
            switch (role)
            {
                case BardInstrumentRole.ExtraSlot: return capabilities.BestBonus;
                case BardInstrumentRole.LoughnashadeII: return capabilities.HasLoughnashadeII ? 1 : 0;
                case BardInstrumentRole.LoughnashadeIII: return capabilities.HasLoughnashadeIII ? 2 : 0;
                default: return 0;
            }
        }

        private static void AddSong(
            List<BardPlanStepDefinition> steps,
            BardSimulatedRecipientState state,
            BardPlanCapabilities capabilities,
            string song,
            BardInstrumentRole role,
            bool clarionActive,
            double duration,
            bool dummy)
        {
            BardSimulatedRecipientState next = SimulateStep(state, song, (int)BardModule.FamilyOf(song),
                InstrumentBonus(role, capabilities), clarionActive, duration);
            steps.Add(new BardPlanStepDefinition
            {
                ActionKind = dummy ? BardPlanActionKind.DummyAoE : BardPlanActionKind.AoESong,
                ActionName = song,
                InstrumentRole = role,
                SimulatedNextState = next,
            });
            state.Songs = next.Songs;
            state.RemovedSong = next.RemovedSong;
            state.AddedSong = next.AddedSong;
            state.RefreshedSong = next.RefreshedSong;
        }

        private static void InsertMarcato(
            List<BardPlanStepDefinition> steps,
            BardSettings settings,
            BardPlanCapabilities capabilities,
            BardJaPlanInput abilities)
        {
            bool soulVoice = settings.UseSoulVoice && (abilities.SoulVoiceActive || abilities.SoulVoiceReady);
            if (capabilities.IsSubJob || !settings.UseMarcato || soulVoice
                || !abilities.MarcatoActive && !abilities.MarcatoReady)
            {
                return;
            }

            string paired = settings.MarcatoSong?.Trim();
            int index = steps.FindIndex(step => !step.IsDummy && !step.IsJobAbility
                && step.ActionName.Equals(paired, StringComparison.OrdinalIgnoreCase));
            if (index >= 0 && abilities.MarcatoReady && !abilities.MarcatoActive)
            {
                steps.Insert(index, new BardPlanStepDefinition
                {
                    ActionKind = BardPlanActionKind.JobAbility,
                    ActionName = "Marcato",
                });
            }
        }

        private static void AddAbility(List<BardPlanStepDefinition> steps, string name, bool condition)
        {
            if (condition)
            {
                steps.Add(new BardPlanStepDefinition { ActionKind = BardPlanActionKind.JobAbility, ActionName = name });
            }
        }

        private static BardPlanStepDefinition InvalidStep(string error)
        {
            return new BardPlanStepDefinition { ActionKind = BardPlanActionKind.JobAbility, ActionName = "Invalid: " + error };
        }

        private static List<string> DistinctSongs(IEnumerable<string> configured)
        {
            var songs = new List<string>();
            foreach (string value in configured ?? Enumerable.Empty<string>())
            {
                string song = value?.Trim();
                if (!string.IsNullOrWhiteSpace(song) && BardModule.FamilyOf(song) != 0
                    && !songs.Contains(song, StringComparer.OrdinalIgnoreCase))
                {
                    songs.Add(song);
                }
            }

            return songs;
        }

        private static bool HasExactFinalState(BardSimulatedRecipientState state, List<string> desired)
        {
            return state.Songs.Count == desired.Count
                && desired.All(song => state.Songs.Count(active => active.SongName.Equals(song, StringComparison.OrdinalIgnoreCase)) == 1);
        }

        private static void ValidateSimulatedSteps(
            List<BardPlanStepDefinition> steps,
            List<string> desired,
            List<string> dummies,
            List<string> errors)
        {
            BardPlanStepDefinition invalid = steps.FirstOrDefault(step => step.ActionName.StartsWith("Invalid: ", StringComparison.Ordinal));
            if (invalid != null)
            {
                errors.Add(invalid.ActionName.Substring("Invalid: ".Length));
                return;
            }

            BardPlanStepDefinition last = steps.LastOrDefault(step => step.SimulatedNextState != null);
            if (last == null || !HasExactFinalState(last.SimulatedNextState, desired))
            {
                errors.Add("The simulated plan does not produce the exact desired song set.");
            }

            foreach (BardPlanStepDefinition step in steps)
            {
                BardSimulatedSong removed = step.SimulatedNextState?.RemovedSong;
                if (removed != null && !dummies.Contains(removed.SongName, StringComparer.OrdinalIgnoreCase))
                {
                    errors.Add("Song step \"" + step.ActionName + "\" would overwrite real song \"" + removed.SongName + "\".");
                }
            }
        }

        private static BardSongPlanDefinition FinalizePlan(List<string> desired, List<BardPlanStepDefinition> steps)
        {
            for (int i = 0; i < steps.Count; i++)
            {
                steps[i].StepId = i;
            }

            return new BardSongPlanDefinition
            {
                PlanId = Guid.NewGuid(),
                Kind = BardPlanKind.FreshRebuild,
                CreatedUtc = DateTime.UtcNow,
                DesiredAoESongs = new ReadOnlyCollection<string>(desired.ToList()),
                AoETargetSlotCount = desired.Count,
                Steps = new ReadOnlyCollection<BardPlanStepDefinition>(steps),
            };
        }
    }
}
