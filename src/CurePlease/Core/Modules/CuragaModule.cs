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
    /// best-scoring verified cluster weights each member's urgency by that member's own
    /// priority. Extra recipients add at most one more equally injured member's worth,
    /// so two useful recipients can outscore a single cure but a crowd of scratches cannot.
    /// A cluster covering an emergency-HP member competes in the emergency tier, where
    /// only its emergency members count toward the score and set the spell tier. A self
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
        private static readonly TimeSpan DiagnosticInterval = TimeSpan.FromSeconds(15);

        private readonly GameStateService _state;
        private DateTime _lastDiagnosticUtc = DateTime.MinValue;

        public event Action<string> Log;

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
            List<PartyMemberState> injuredInZone = snapshot.PartyMembers
                .Where(m => m.Active
                            && snapshot.PartyMemberSelections.IsEnabled(m.Name)
                            && m.PartyIndex == 0
                            && m.CurrentHP > 0
                            && m.Zone == pl.ZoneId
                            && CureModule.HppFor(pl, m) <= settings.Curaga.CurePercentage)
                .OrderBy(m => CureModule.HppFor(pl, m))
                .ToList();
            List<PartyMemberState> injured = injuredInZone
                .Where(m => m.Name.Equals(pl.Name, StringComparison.OrdinalIgnoreCase)
                    || _state.GetEntityDistance(m.TargetIndex) <= CuragaRange)
                .ToList();

            int requiredMembers = Math.Max(1, settings.Curaga.RequiredMembers);
            if (injured.Count < requiredMembers)
            {
                if (injuredInZone.Count > 0)
                {
                    Diagnose("Curaga evaluation: " + injured.Count + "/" + requiredMembers
                        + " reachable injured below " + settings.Curaga.CurePercentage + "% ("
                        + injuredInZone.Count + " in zone); no candidate.");
                }
                return;
            }

            bool WithinAoE(PartyMemberState center, PartyMemberState member)
            {
                return center.Name.Equals(member.Name, StringComparison.OrdinalIgnoreCase)
                    || _state.GetDistanceBetweenEntities((int)center.TargetIndex, (int)member.TargetIndex)
                        <= CuragaAoERadius;
            }

            double PriorityFor(PartyMemberState member)
            {
                if (member.Name.Equals(snapshot.MonitoredName, StringComparison.OrdinalIgnoreCase))
                {
                    return settings.Priorities.MonitoredWeight;
                }
                return settings.Priorities.HighPriorityMembers?.Any(
                    name => name.Equals(member.Name, StringComparison.OrdinalIgnoreCase)) == true
                    ? settings.Priorities.HighPriorityWeight
                    : 1.0;
            }

            bool IsCritical(PartyMemberState member)
            {
                return CureModule.HppFor(pl, member) <= settings.Cures.IntentEmergencyHpPercent;
            }

            // The most valuable member counts in full; everyone else together adds at
            // most the worst raw urgency in the group (one more equally hurt recipient).
            double ScoreFor(List<PartyMemberState> members)
            {
                double total = 0;
                double lead = 0;
                double worstUrgency = 0;
                foreach (PartyMemberState member in members)
                {
                    double urgency = (100.0 - CureModule.HppFor(pl, member)) / 100.0;
                    double weighted = urgency * PriorityFor(member);
                    total += weighted;
                    lead = Math.Max(lead, weighted);
                    worstUrgency = Math.Max(worstUrgency, urgency);
                }
                return settings.Priorities.CuragaWeight * (lead + Math.Min(total - lead, worstUrgency));
            }

            PartyMemberState center = null;
            List<PartyMemberState> coveredInjured = null;
            List<PartyMemberState> critical = null;
            double score = double.MinValue;
            int bestCoverage = 0;
            string bestCoverageCenter = null;
            foreach (PartyMemberState possibleCenter in injured)
            {
                List<PartyMemberState> covered = injured.Where(m => WithinAoE(possibleCenter, m)).ToList();
                if (covered.Count > bestCoverage)
                {
                    bestCoverage = covered.Count;
                    bestCoverageCenter = possibleCenter.Name;
                }
                if (covered.Count < requiredMembers)
                {
                    continue;
                }

                // Emergency clusters first, then score, then coverage, then the lowest-HP center.
                List<PartyMemberState> coveredCritical = covered.Where(IsCritical).ToList();
                double coveredScore = ScoreFor(coveredCritical.Count > 0 ? coveredCritical : covered);
                int comparison = coveredInjured == null
                    ? 1
                    : (coveredCritical.Count > 0).CompareTo(critical.Count > 0);
                if (comparison == 0)
                {
                    comparison = coveredScore.CompareTo(score);
                }
                if (comparison == 0)
                {
                    comparison = covered.Count.CompareTo(coveredInjured.Count);
                }
                if (comparison == 0)
                {
                    comparison = CureModule.HppFor(pl, center).CompareTo(CureModule.HppFor(pl, possibleCenter));
                }
                if (comparison > 0)
                {
                    center = possibleCenter;
                    coveredInjured = covered;
                    critical = coveredCritical;
                    score = coveredScore;
                }
            }

            if (coveredInjured == null)
            {
                Diagnose("Curaga evaluation: " + injured.Count + " reachable injured; best center="
                    + bestCoverageCenter + " covers " + bestCoverage + "/" + requiredMembers
                    + " within " + CuragaAoERadius.ToString("0") + " yalms; no candidate.");
                return;
            }

            injured = coveredInjured;
            bool isEmergency = critical.Count > 0;
            bool isSerious = injured.Any(m => CureModule.HppFor(pl, m) <= settings.Cures.SeriousHpPercent);
            double emergencyScore = score;
            double routineScore = isEmergency ? ScoreFor(injured) : score;
            uint hpLoss = isEmergency
                ? critical.Max(m => CureModule.HpLossFor(pl, m))
                : CureModule.HpLossFor(pl, center);

            // An undersized fallback tier would not save the critical member, so it
            // must not outrank a full single cure as an emergency.
            EliteAPI.ISpell ResolveHeal(
                IReadOnlyList<string> tierNames, IReadOnlyList<CureTierSettings> tiers, out bool emergencyHeal)
            {
                EliteAPI.ISpell sized = isEmergency
                    ? SpellBook.ResolveTier(_state, tierNames, tiers, hpLoss, pl.MP,
                        undercure: false, overcure: settings.Cures.Overcure)
                    : null;
                emergencyHeal = sized != null;
                return sized ?? SpellBook.ResolveTier(_state, tierNames, tiers, hpLoss, pl.MP,
                    settings.Cures.Undercure, settings.Cures.Overcure);
            }

            Diagnose("Curaga evaluation: " + injuredInZone.Count + " injured in zone, "
                + injured.Count + " covered around " + center.Name + "; score="
                + score.ToString("0.0") + ", emergency=" + isEmergency + ".");

            // Accession path (SCH main or sub): Cure I–IV as the party heal. The
            // cure must actually be castable before a charge is prepped. Casting on
            // an outside player extends the effect to that target's party.
            bool accessionPending = false;
            if (accessionMode)
            {
                EliteAPI.ISpell cureSpell = ResolveHeal(
                    SpellBook.AccessionCureTierNames, SpellBook.AccessionCureTiers(settings.Cures.Tiers),
                    out bool cureIsEmergency);

                if (cureSpell != null)
                {
                    if (pl.HasBuff(StatusEffect.Accession))
                    {
                        candidates.Add(new ActionCandidate
                        {
                            Category = ActionCategory.Curaga,
                            Score = cureIsEmergency ? emergencyScore : routineScore,
                            ActionName = cureSpell.Name[0],
                            TargetName = center.Name,
                            IsEmergency = cureIsEmergency,
                            IsSeriousCure = isSerious,
                            Description = string.Format("{0} -> {1} (Accession, +{2} injured)",
                                cureSpell.Name[0], center.Name, injured.Count - 1),
                        });
                        return; // Accession is up: never fire a native Curaga under it.
                    }

                    // JA fired: hold the party heal until the buff lands, unless someone is dying.
                    accessionPending = RecentlyAttempted("Accession");
                    if (accessionPending && !isEmergency)
                    {
                        return;
                    }

                    if (!accessionPending && StratagemReady(pl))
                    {
                        // Never an emergency: a dying member gets a direct heal first.
                        candidates.Add(new ActionCandidate
                        {
                            Category = ActionCategory.JobAbility,
                            Score = routineScore + 5,
                            ActionName = "Accession",
                            TargetName = "<me>",
                            IsJobAbility = true,
                            PrepBuff = StatusEffect.Accession,
                            PrepForTarget = center.Name,
                            Description = snapshot.PartyFromMonitored
                                ? "Accession (before monitored-party cure)"
                                : "Accession (before party cure)",
                        });
                        if (!isEmergency)
                        {
                            return;
                        }
                        // Emergency: also offer the native Curaga, which needs no prep.
                    }
                }
                // No castable cure or no stratagem: only the PL's own party can
                // fall back to the native Curaga line.
            }

            if (snapshot.PartyFromMonitored)
            {
                return;
            }

            EliteAPI.ISpell spell = ResolveHeal(
                SpellBook.CuragaTierNames, settings.Curaga.Tiers, out bool curagaIsEmergency);

            if (spell == null || accessionPending && !curagaIsEmergency)
            {
                return;
            }

            candidates.Add(new ActionCandidate
            {
                Category = ActionCategory.Curaga,
                Score = curagaIsEmergency ? emergencyScore : routineScore,
                ActionName = spell.Name[0],
                TargetName = center.Name,
                IsEmergency = curagaIsEmergency,
                IsSeriousCure = isSerious,
                Description = string.Format("{0} -> {1} (+{2} injured)", spell.Name[0], center.Name, injured.Count - 1),
            });
        }

        private void Diagnose(string message)
        {
            DateTime now = DateTime.UtcNow;
            if (now - _lastDiagnosticUtc < DiagnosticInterval)
            {
                return;
            }

            _lastDiagnosticUtc = now;
            Log?.Invoke(message);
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
