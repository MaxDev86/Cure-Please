using System;
using System.Collections.Generic;
using System.Linq;
using CurePlease.Settings;
using FFXI.Memory;

namespace CurePlease.Core.Modules
{
    /// <summary>
    /// Party-wide cures. Fires when enough reachable, same-zone party members
    /// are below the Curaga threshold within 10 yalms of the selected center. The
    /// best-scoring verified cluster competes with single-target cures, so it does
    /// not pre-empt an emergency heal the way the legacy fixed order did. A self
    /// center uses direct local HP/HPP/HPMax rather than the party slot.
    ///
    /// Two ways to heal the PL's party: the native Curaga line (WHM), or — on SCH main
    /// or sub — Accession + Cure I–IV (Cure V/VI are not Accession-compatible).
    /// The Accession path preps the JA first and holds the cast until the buff
    /// lands (10s verify window), then casts the cure on the center member;
    /// whoever is in range gets healed. An opt-in extends this to the monitored
    /// party when the PL is outside it, since Accession follows the named target's
    /// party. Native Curaga remains own-party-only and is the no-charge fallback
    /// only when the PL has a party of their own.
    /// </summary>
    public sealed class CuragaModule : IDecisionModule
    {
        private const float CuragaRange = 21f;
        private const float CuragaAoERadius = 10f;

        private const byte JobScholar = 20;

        /// <summary>How long after execution before a prep JA may be offered again.</summary>
        private static readonly TimeSpan JaVerifyWindow = TimeSpan.FromSeconds(10);

        private readonly GameStateService _state;

        /// <summary>JA name -> last execution time (Accession verify window).</summary>
        private readonly Dictionary<string, DateTime> _jaAttempted = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        public CuragaModule(GameStateService state)
        {
            _state = state;
        }

        public string Name => "Curaga";

        /// <summary>Zone hygiene: the JA verify window (seconds) never survives a zone anyway.</summary>
        public void OnZoneChanged()
        {
            _jaAttempted.Clear();
        }

        public void OnActionExecuted(ActionCandidate candidate, CastResult result)
        {
            if (candidate.IsJobAbility)
            {
                _jaAttempted[candidate.ActionName] = DateTime.UtcNow;
            }
        }

        public void AddCandidates(GameSnapshot snapshot, CurePleaseSettings settings, List<ActionCandidate> candidates)
        {
            if (!settings.Cures.Enabled || !settings.Curaga.Enabled)
            {
                return;
            }

            PlayerState pl = snapshot.Player;
            bool accessionMode = settings.Curaga.UseAccession
                && (pl.MainJob == JobScholar || pl.SubJob == JobScholar)
                && (!snapshot.PartyFromMonitored || settings.Curaga.UseAccessionOnMonitoredParty);
            if (snapshot.PartyFromMonitored && !accessionMode)
            {
                return;
            }

            // Native Curaga only lands on the PL's own party. With the opt-in
            // cross-party Accession path, party index 0 is the target's party instead.
            List<PartyMemberState> injured = snapshot.PartyMembers
                .Where(m => m.Active
                            && snapshot.PartyMemberSelections.IsEnabled(m.Name)
                            && m.PartyIndex == 0
                            && m.CurrentHP > 0
                            && m.Zone == pl.ZoneId
                            && CureModule.HppFor(pl, m) <= settings.Curaga.CurePercentage
                            && (m.Name.Equals(pl.Name, StringComparison.OrdinalIgnoreCase)
                                || _state.GetEntityDistance(m.TargetIndex) <= CuragaRange))
                .OrderBy(m => CureModule.HppFor(pl, m))
                .ToList();

            int requiredMembers = Math.Max(1, settings.Curaga.RequiredMembers);
            if (injured.Count < requiredMembers)
            {
                return;
            }

            bool WithinAoE(PartyMemberState center, PartyMemberState member)
            {
                return center.Name.Equals(member.Name, StringComparison.OrdinalIgnoreCase)
                    || _state.GetDistanceBetweenEntities((int)center.TargetIndex, (int)member.TargetIndex)
                        <= CuragaAoERadius;
            }

            PartyMemberState center = null;
            List<PartyMemberState> coveredInjured = null;
            double score = double.MinValue;
            foreach (PartyMemberState possibleCenter in injured)
            {
                List<PartyMemberState> covered = injured.Where(m => WithinAoE(possibleCenter, m)).ToList();
                if (covered.Count < requiredMembers)
                {
                    continue;
                }

                double avgUrgency = covered.Average(m => (100.0 - CureModule.HppFor(pl, m)) / 100.0);
                double coverage = (double)covered.Count / requiredMembers;
                double coveredScore = settings.Priorities.CuragaWeight * avgUrgency * Math.Min(coverage, 2.0);
                if (coveredInjured == null || coveredScore > score
                    || coveredScore == score && CureModule.HppFor(pl, possibleCenter) < CureModule.HppFor(pl, center))
                {
                    center = possibleCenter;
                    coveredInjured = covered;
                    score = coveredScore;
                }
            }

            if (coveredInjured == null)
            {
                return;
            }

            injured = coveredInjured;

            // Accession path (SCH main or sub): Cure I–IV as the party heal. The
            // cure must actually be castable before a charge is prepped. Casting on
            // an outside player extends the effect to that target's party.
            if (accessionMode)
            {
                EliteAPI.ISpell cureSpell = SpellBook.ResolveTier(
                    _state, SpellBook.AccessionCureTierNames, SpellBook.AccessionCureTiers(settings.Cures.Tiers),
                    CureModule.HpLossFor(pl, center), pl.MP,
                    settings.Cures.Undercure, settings.Cures.Overcure);

                if (cureSpell != null)
                {
                    if (pl.HasBuff(StatusEffect.Accession))
                    {
                        candidates.Add(new ActionCandidate
                        {
                            Category = ActionCategory.Curaga,
                            Score = score,
                            ActionName = cureSpell.Name[0],
                            TargetName = center.Name,
                            Description = string.Format("{0} -> {1} (Accession, +{2} injured)",
                                cureSpell.Name[0], center.Name, injured.Count - 1),
                        });
                        return; // Accession is up: never fire a native Curaga under it.
                    }

                    if (RecentlyAttempted("Accession"))
                    {
                        return; // JA fired — hold the party heal until the buff lands.
                    }

                    if (StratagemReady(pl))
                    {
                        candidates.Add(new ActionCandidate
                        {
                            Category = ActionCategory.JobAbility,
                            Score = score + 5,
                            ActionName = "Accession",
                            TargetName = "<me>",
                            IsJobAbility = true,
                            PrepBuff = StatusEffect.Accession,
                            Description = snapshot.PartyFromMonitored
                                ? "Accession (before monitored-party cure)"
                                : "Accession (before party cure)",
                        });
                        return;
                    }
                }
                // No castable cure or no stratagem: only the PL's own party can
                // fall back to the native Curaga line.
            }

            if (snapshot.PartyFromMonitored)
            {
                return;
            }

            EliteAPI.ISpell spell = SpellBook.ResolveTier(
                _state, SpellBook.CuragaTierNames, settings.Curaga.Tiers,
                CureModule.HpLossFor(pl, center), pl.MP,
                settings.Cures.Undercure, settings.Cures.Overcure);

            if (spell == null)
            {
                return;
            }

            candidates.Add(new ActionCandidate
            {
                Category = ActionCategory.Curaga,
                Score = score,
                ActionName = spell.Name[0],
                TargetName = center.Name,
                Description = string.Format("{0} -> {1} (+{2} injured)", spell.Name[0], center.Name, injured.Count - 1),
            });
        }

        /// <summary>
        /// Stratagem availability: White Grimoire up, ability known, and a charge
        /// free on the shared stratagem timer (id 231).
        /// </summary>
        private bool StratagemReady(PlayerState pl)
        {
            bool whiteGrimoire = pl.HasBuff(StatusEffect.Light_Arts)
                || pl.HasBuff(StatusEffect.Addendum_White);
            if (!whiteGrimoire || !_state.HasAbilityForUse("Accession"))
            {
                return false;
            }

            return Stratagems.AvailableCharges(_state, pl) > 0;
        }

        private bool RecentlyAttempted(string abilityName)
        {
            return _jaAttempted.TryGetValue(abilityName, out DateTime attempted)
                && DateTime.UtcNow - attempted < JaVerifyWindow;
        }
    }
}
