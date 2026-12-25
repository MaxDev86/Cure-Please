using System;
using System.Collections.Generic;
using System.Linq;
using CurePlease.Settings;
using FFXI.Memory;

namespace CurePlease.Core
{
    /// <summary>Selected PL job abilities and the shared buff/ability upkeep order.</summary>
    public static class PlActionPriority
    {
        /// <summary>Every ability that can be selected in settings, in default append order.</summary>
        public static readonly IReadOnlyList<string> ManagedAbilities = new[]
        {
            "Divine Seal", "Majesty", "Divine Caress",
            "Afflatus Solace", "Afflatus Misery", "Devotion",
            "Composure", "Convert",
            "Light Arts", "Addendum: White", "Dark Arts", "Addendum: Black", "Sublimation",
            "Accession", "Perpetuance", "Rapture",
            "Soul Voice", "Nightingale", "Troubadour", "Marcato", "Clarion Call", "Pianissimo",
            "Entrust", "Blaze of Glory", "Ecliptic Attrition", "Dematerialize",
            "Life Cycle", "Full Circle", "Radial Arcana",
        };

        private static readonly HashSet<string> SpellConsumedBuffs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Divine Seal", "Majesty", "Divine Caress",
            "Accession", "Perpetuance", "Rapture",
            "Marcato", "Pianissimo",
            "Entrust", "Blaze of Glory", "Ecliptic Attrition",
        };

        /// <summary>One-spell preparation buffs follow their dependent spell, not an independent upkeep order.</summary>
        public static bool IncludeInPriority(string name)
        {
            return !SpellConsumedBuffs.Contains(name);
        }

        /// <summary>
        /// Returns explicitly selected abilities. With a known job combo, unavailable
        /// off-job/main-only abilities and sub-job 1-hour abilities are omitted.
        /// </summary>
        public static HashSet<string> SelectedAbilities(CurePleaseSettings settings, byte mainJob = 0, byte subJob = 0)
        {
            var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Add(selected, settings.Cures.Enabled && settings.Cures.UseDivineSeal
                || settings.Debuffs.GroupRemovalUseDivineSeal, "Divine Seal", mainJob, subJob);
            Add(selected, settings.Cures.Enabled && settings.Cures.UseMajesty, "Majesty", mainJob, subJob);
            Add(selected, settings.Debuffs.UseDivineCaress, "Divine Caress", mainJob, subJob);

            Add(selected, settings.Whm.UseAfflatusSolace, "Afflatus Solace", mainJob, subJob);
            Add(selected, settings.Whm.UseAfflatusMisery, "Afflatus Misery", mainJob, subJob);
            Add(selected, settings.Whm.UseDevotion, "Devotion", mainJob, subJob);
            Add(selected, settings.Rdm.UseComposure, "Composure", mainJob, subJob);
            Add(selected, settings.Rdm.UseConvert, "Convert", mainJob, subJob);

            Add(selected, settings.Sch.LightArts, "Light Arts", mainJob, subJob);
            Add(selected, settings.Sch.AddendumWhite, "Addendum: White", mainJob, subJob);
            Add(selected, settings.Sch.DarkArts, "Dark Arts", mainJob, subJob);
            Add(selected, settings.Sch.AddendumBlack, "Addendum: Black", mainJob, subJob);
            Add(selected, settings.Sch.Sublimation, "Sublimation", mainJob, subJob);
            Add(selected, settings.Cures.Enabled && settings.Sch.UseRapture, "Rapture", mainJob, subJob);

            bool accession = settings.Cures.Enabled && settings.Curaga.Enabled && settings.Curaga.UseAccession
                || settings.Debuffs.GroupRemovalUseAccession
                || settings.Buffs.Entries.Any(e => e.Enabled && e.UseAccession);
            Add(selected, accession, "Accession", mainJob, subJob);
            Add(selected, settings.Buffs.Entries.Any(e => e.Enabled && e.UsePerpetuance),
                "Perpetuance", mainJob, subJob);

            Add(selected, settings.Bard.UseSoulVoice, "Soul Voice", mainJob, subJob);
            Add(selected, settings.Bard.UseNitro, "Nightingale", mainJob, subJob);
            Add(selected, settings.Bard.UseNitro, "Troubadour", mainJob, subJob);
            Add(selected, settings.Bard.UseMarcato, "Marcato", mainJob, subJob);
            Add(selected, settings.Bard.UseClarionCall, "Clarion Call", mainJob, subJob);
            Add(selected, settings.Bard.PianissimoTargets.Any(p => !string.IsNullOrWhiteSpace(p.Song)
                && !string.IsNullOrWhiteSpace(p.Target)), "Pianissimo", mainJob, subJob);

            Add(selected, settings.Geo.UseEntrust, "Entrust", mainJob, subJob);
            Add(selected, settings.Geo.UseBlazeOfGlory, "Blaze of Glory", mainJob, subJob);
            Add(selected, settings.Geo.UseEclipticAttrition, "Ecliptic Attrition", mainJob, subJob);
            Add(selected, settings.Geo.UseDematerialize, "Dematerialize", mainJob, subJob);
            Add(selected, settings.Geo.UseLifeCycle, "Life Cycle", mainJob, subJob);
            Add(selected, settings.Geo.UseFullCircle, "Full Circle", mainJob, subJob);
            Add(selected, settings.Geo.UseRadialArcana, "Radial Arcana", mainJob, subJob);
            return selected;
        }

        /// <summary>
        /// Emergency cures outrank every non-emergency action, including optional
        /// preparation JAs. Convert comes next (only Doom removal goes before it), and
        /// minor removals wait while a badly hurt member can be cured. Otherwise applies the shared order to eligible PL upkeep
        /// candidates. A PL candidate must still meet the best non-PL candidate's score,
        /// so this cannot make a routine buff displace a more urgent cure, removal,
        /// song, or other action. Prep-JA score boosts protect non-emergency sequences.
        /// </summary>
        public static ActionCandidate SelectBest(CurePleaseSettings settings, List<ActionCandidate> candidates)
        {
            ActionCandidate bestEmergency = null;
            foreach (ActionCandidate candidate in candidates)
            {
                if (candidate.IsEmergency
                    && (bestEmergency == null || candidate.Score > bestEmergency.Score))
                {
                    bestEmergency = candidate;
                }
            }

            if (bestEmergency != null)
            {
                return bestEmergency;
            }

            ActionCandidate mpRecovery = candidates.FirstOrDefault(c => c.IsMpRecovery);
            if (mpRecovery != null)
            {
                if (!candidates.Any(c => c.RemovalBuff == StatusEffect.Doom || c.CoversDoom))
                {
                    return mpRecovery;
                }

                // Convert waits whatever the weights say; the rest still compete by score,
                // so a prep JA such as Divine Caress keeps its place before the removal.
                candidates = candidates.Where(c => !c.IsMpRecovery).ToList();
            }

            if (candidates.Any(c => c.IsSeriousCure))
            {
                candidates = candidates.Where(c => !c.YieldsToSeriousCure).ToList();
            }

            HashSet<string> abilities = SelectedAbilities(settings);
            var ranks = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in settings.Buffs.PriorityOrder ?? Enumerable.Empty<string>())
            {
                if (!ranks.ContainsKey(name))
                {
                    ranks.Add(name, ranks.Count);
                }
            }

            ActionCandidate bestExternal = null;
            foreach (ActionCandidate candidate in candidates)
            {
                if (IsPlAction(candidate, abilities)
                    || bestExternal != null && candidate.Score <= bestExternal.Score)
                {
                    continue;
                }

                bestExternal = candidate;
            }

            double externalScore = bestExternal == null ? double.NegativeInfinity : bestExternal.Score;
            ActionCandidate bestPl = null;
            int bestRank = int.MaxValue;
            foreach (ActionCandidate candidate in candidates)
            {
                if (!IsPlAction(candidate, abilities) || candidate.Score < externalScore)
                {
                    continue;
                }

                int rank = ranks.TryGetValue(candidate.ActionName, out int value) ? value : int.MaxValue;
                if (bestPl == null || rank < bestRank || rank == bestRank && candidate.Score > bestPl.Score)
                {
                    bestPl = candidate;
                    bestRank = rank;
                }
            }

            return bestPl ?? bestExternal ?? candidates.OrderByDescending(c => c.Score).First();
        }

        private static bool IsPlAction(ActionCandidate candidate, HashSet<string> abilities)
        {
            return candidate.Category == ActionCategory.BuffUpkeep && candidate.OwnerModule != "PlayerBuffs"
                || candidate.IsJobAbility && abilities.Contains(candidate.ActionName);
        }

        private static void Add(HashSet<string> selected, bool enabled, string name, byte mainJob, byte subJob)
        {
            if (enabled && IsAvailableForCombo(name, mainJob, subJob))
            {
                selected.Add(name);
            }
        }

        private static bool IsAvailableForCombo(string name, byte mainJob, byte subJob)
        {
            if (mainJob == 0 && subJob == 0)
            {
                return true;
            }

            AbilityCatalogEntry ability = AbilityCatalog.FindByName(name);
            if (ability == null || ability.JobId == mainJob)
            {
                return true;
            }

            return ability.JobId == subJob && !ability.MainOnly && !ability.MeritGated && ability.Level != 1;
        }
    }
}
