using System.Collections.Generic;
using CurePlease.Settings;
using FFXI.Memory;

namespace CurePlease.Core
{
    /// <summary>
    /// Data-driven replacement for the legacy CureTiers ladder: picks the best
    /// available spell from a tier table given MP, recast, and known spells, with
    /// explicit undercure/overcure fallback policy. MP floors come from the spell's
    /// real MPCost in the resource database, not hardcoded magic numbers.
    /// </summary>
    public static class SpellBook
    {
        /// <summary>
        /// Selects a spell from a tier list (highest tier first) for the given HP loss:
        /// the highest enabled tier whose threshold is met wins. If that tier cannot
        /// be cast right now (unknown, on recast, insufficient MP), falls back down
        /// the list (undercure) or up the list (overcure) per policy.
        /// Returns null when no threshold is met or nothing is castable. The optional
        /// allowBelowMinimum path selects the lowest enabled tier for positive, gear-capped
        /// self-healing deficits; ordinary cure calls retain the legacy threshold rule.
        /// </summary>
        public static EliteAPI.ISpell ResolveTier(
            GameStateService state,
            IReadOnlyList<string> tierNames,
            IReadOnlyList<CureTierSettings> tiers,
            uint hpLoss,
            uint availableMp,
            bool undercure,
            bool overcure,
            bool allowBelowMinimum = false)
        {
            int count = tierNames.Count < tiers.Count ? tierNames.Count : tiers.Count;

            // Highest tier whose threshold the loss satisfies (legacy behavior:
            // below every threshold means no cure at all).
            int matched = -1;
            for (int i = 0; i < count; i++)
            {
                if (tiers[i].Enabled && hpLoss >= tiers[i].MinimumHpLoss)
                {
                    matched = i;
                    break;
                }
            }

            if (matched < 0)
            {
                if (!allowBelowMinimum || hpLoss == 0) return null;
                for (int i = count - 1; i >= 0; i--)
                {
                    if (tiers[i].Enabled)
                    {
                        matched = i;
                        break;
                    }
                }
                if (matched < 0) return null;
            }

            EliteAPI.ISpell direct = IsCastable(state, tierNames[matched], availableMp);
            if (direct != null)
            {
                return direct;
            }

            if (undercure)
            {
                for (int i = matched + 1; i < count; i++)
                {
                    EliteAPI.ISpell spell = IsCastable(state, tierNames[i], availableMp);
                    if (spell != null)
                    {
                        return spell;
                    }
                }
            }

            if (overcure)
            {
                for (int i = matched - 1; i >= 0; i--)
                {
                    EliteAPI.ISpell spell = IsCastable(state, tierNames[i], availableMp);
                    if (spell != null)
                    {
                        return spell;
                    }
                }
            }

            return null;
        }

        /// <summary>Resolves a spell and validates known + recast ready + enough MP. Null otherwise.</summary>
        public static EliteAPI.ISpell IsCastable(GameStateService state, string spellName, uint availableMp)
        {
            EliteAPI.ISpell spell = state.FindSpell(spellName);
            if (spell == null)
            {
                return null;
            }

            // NB: ISpell.Index is the real spell id (known-mask/recast key); ISpell.ID is a
            // different identifier for songs (e.g. Minuet V: Index 398, ID 763).
            if (!state.KnowsSpell(spell.Index))
            {
                return null;
            }

            // The known-spell mask is account-wide ("ever learned"); this is the
            // current-job/level gate that keeps a BRD/NIN from attempting Cure III.
            if (!state.MeetsSpellLevelRequirement(spell))
            {
                return null;
            }

            if (availableMp < spell.MPCost)
            {
                return null;
            }

            if (state.GetSpellRecast(spell.Index) != 0)
            {
                return null;
            }

            return spell;
        }

        public static readonly string[] CureTierNames = { "Cure VI", "Cure V", "Cure IV", "Cure III", "Cure II", "Cure" };
        public static readonly string[] CuragaTierNames = { "Curaga V", "Curaga IV", "Curaga III", "Curaga II", "Curaga" };

        /// <summary>
        /// Cure tiers with V/VI dropped: they are not Accession-compatible (BG-wiki),
        /// so while Accession is up cures resolve from Cure IV down — a Cure V/VI cast
        /// would waste the stratagem on a single target.
        /// </summary>
        public static readonly string[] AccessionCureTierNames = { "Cure IV", "Cure III", "Cure II", "Cure" };

        /// <summary>Drops the Cure VI/V threshold entries to match <see cref="AccessionCureTierNames"/>.</summary>
        public static IReadOnlyList<CureTierSettings> AccessionCureTiers(IReadOnlyList<CureTierSettings> tiers)
        {
            if (tiers.Count <= 2)
            {
                return tiers;
            }

            var sliced = new List<CureTierSettings>(tiers.Count - 2);
            for (int i = 2; i < tiers.Count; i++)
            {
                sliced.Add(tiers[i]);
            }

            return sliced;
        }
    }
}
