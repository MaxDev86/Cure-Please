using System;
using System.Collections.Generic;
using CurePlease.Settings;
using FFXI.Memory;

namespace CurePlease.Core.Modules
{
    /// <summary>
    /// Single-target cures. Replaces the legacy monitored-veto + high-priority-first +
    /// everyone-else ordering with scored candidates: urgency (how low the target is)
    /// times priority weight (monitored / high-priority / normal). Highest score wins,
    /// so a dying normal member outranks a scratched monitored one — no starvation.
    /// Self-targeting always uses direct local HP/HPP/HPMax reads instead of party-slot
    /// estimates. Completed self-cures also learn the healing set's max HP; after a
    /// gear-capped result, later non-emergency tier selection uses that lower ceiling.
    /// A low-progress result still waits for at least 100 HP or 5% of max HP in additional
    /// damage. Emergencies always use the direct deficit and bypass the guard.
    /// </summary>
    public sealed class CureModule : IDecisionModule
    {
        private const float CureRange = 21f;

        private const byte JobPaladin = 7;
        private const byte JobScholar = 20;
        private const byte JobWhiteMage = 3;

        /// <summary>How long after execution before a prep JA may be offered again.</summary>
        private static readonly TimeSpan JaVerifyWindow = TimeSpan.FromSeconds(10);

        private readonly GameStateService _state;
        private ActionCandidate _pendingSelfCure;
        private uint _pendingSelfHp;
        private uint _pendingSelfHpLoss;
        private bool _selfCureNeedsDamage;
        private uint _selfCureHpAfter;
        private uint _selfCureDamageRequired;
        private uint _selfCureHpMax;

        /// <summary>
        /// How long a finished self-cure may take to show up in the HP we read. Judged too early,
        /// a good cure looks like it restored nothing and holds back the next one.
        /// </summary>
        private static readonly TimeSpan SelfCureSettleWindow = TimeSpan.FromSeconds(2);

        private readonly Func<DateTime> _utcNow;
        private bool _selfCureSettling;
        private DateTime _selfCureSettleUntil;
        private uint _selfCureHpBefore;
        private uint _selfCureHpPeak;
        private uint _selfCureHpLoss;

        public event Action<string> Log;

        /// <summary>JA name -> last execution time (Majesty verify window).</summary>
        private readonly Dictionary<string, DateTime> _jaAttempted = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        public CureModule(GameStateService state, Func<DateTime> utcNow = null)
        {
            _state = state;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
        }

        public string Name => "Cures";

        /// <summary>Zone hygiene: the JA verify window (seconds) never survives a zone anyway.</summary>
        public void OnZoneChanged()
        {
            _jaAttempted.Clear();
            _pendingSelfCure = null;
            _selfCureSettling = false;
            _selfCureNeedsDamage = false;
            _selfCureHpAfter = 0;
            _selfCureDamageRequired = 0;
            _selfCureHpMax = 0;
        }

        public void AddCandidates(GameSnapshot snapshot, CurePleaseSettings settings, List<ActionCandidate> candidates)
        {
            if (!settings.Cures.Enabled)
            {
                _pendingSelfCure = null;
                return;
            }

            PlayerState pl = snapshot.Player;
            string monitored = snapshot.MonitoredName ?? string.Empty;
            _pendingSelfCure = null;
            SettleSelfCure(pl.HP);

            int cureCandidates = 0;
            double bestCureScore = 0;
            bool bestCureQualifiesForRapture = false;
            byte bestCureTargetHpp = 100;

            foreach (PartyMemberState member in snapshot.PartyMembers)
            {
                if (!member.Active || member.CurrentHP == 0
                    || !snapshot.PartyMemberSelections.IsEnabled(member.Name))
                {
                    continue;
                }

                // Alliance parties: cures only (buffs unreadable), and only when enabled.
                if (member.PartyIndex > 0 && !settings.Cures.CureAllianceEnabled)
                {
                    continue;
                }

                // Same-zone check mirrors legacy semantics (Zone equals player zone when in-zone).
                if (member.Zone != pl.ZoneId && !member.Name.Equals(pl.Name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                bool isSelf = member.Name.Equals(pl.Name, StringComparison.OrdinalIgnoreCase);
                byte hpp = HppFor(pl, member);
                if (isSelf && hpp > settings.Cures.IntentEmergencyHpPercent
                    && SuppressSelfCureUntilDamaged(pl.HP))
                {
                    continue;
                }

                uint hpLoss = isSelf
                    ? SelfHpLossFor(pl, hpp <= settings.Cures.IntentEmergencyHpPercent)
                    : HpLossFor(pl, member);

                bool isMonitored = monitored.Length != 0
                                   && member.Name.Equals(monitored, StringComparison.OrdinalIgnoreCase);
                bool isHighPriority = ContainsName(settings.Priorities.HighPriorityMembers, member.Name);

                if (hpp > ThresholdFor(snapshot, settings, member.Name))
                {
                    continue;
                }

                if (_state.GetEntityDistance(member.TargetIndex) > CureRange && !isSelf)
                {
                    continue;
                }

                EliteAPI.ISpell spell = ResolveCure(_state, pl, settings, hpLoss, pl.MP,
                    OvercureAllowed(settings, member.Name));

                if (spell == null)
                {
                    continue;
                }

                double priority = isMonitored
                    ? settings.Priorities.MonitoredWeight
                    : isHighPriority
                        ? settings.Priorities.HighPriorityWeight
                        : 1.0;

                double urgency = (100.0 - hpp) / 100.0;
                double score = settings.Priorities.CureWeight * urgency * priority;

                if (member.PartyIndex == 0 && !snapshot.PartyFromMonitored)
                {
                    cureCandidates++; // Majesty only reaches the PL's own party.
                }

                if (score > bestCureScore)
                {
                    bestCureScore = score;
                    bestCureTargetHpp = hpp;
                    bestCureQualifiesForRapture = hpp <= settings.Sch.RaptureCureHpBelowPercent
                        && hpLoss >= settings.Sch.RaptureMinimumHpLoss;
                }

                var cureCandidate = new ActionCandidate
                {
                    Category = ActionCategory.Cure,
                    Score = score,
                    ActionName = spell.Name[0],
                    TargetName = member.Name,
                    IsEmergency = hpp <= settings.Cures.IntentEmergencyHpPercent,
                    IsSeriousCure = hpp <= settings.Cures.SeriousHpPercent,
                    Description = string.Format("{0} -> {1} ({2}% HP, ~{3} missing)",
                        spell.Name[0], member.Name, hpp, hpLoss),
                };
                if (isSelf)
                {
                    TrackSelfCure(cureCandidate, pl.HP, hpLoss);
                }
                candidates.Add(cureCandidate);
            }

            // Out-of-party self-heal (PL not in the party list).
            if (settings.General.EnableOutOfPartyHealing && pl.HP > 0 && !IsInParty(snapshot, pl.Name)
                && (pl.HPP <= settings.Cures.IntentEmergencyHpPercent || !SuppressSelfCureUntilDamaged(pl.HP)))
            {
                if (pl.HPP <= settings.Cures.MonitoredCurePercentage)
                {
                    uint hpLoss = SelfHpLossFor(pl, pl.HPP <= settings.Cures.IntentEmergencyHpPercent);
                    EliteAPI.ISpell spell = ResolveCure(_state, pl, settings, hpLoss, pl.MP, settings.Cures.Overcure);

                    if (spell != null)
                    {
                        double urgency = (100.0 - pl.HPP) / 100.0;
                        double score = settings.Priorities.CureWeight * urgency * settings.Priorities.MonitoredWeight;
                        if (score > bestCureScore)
                        {
                            bestCureScore = score;
                            bestCureTargetHpp = (byte)Math.Min(pl.HPP, 100);
                            bestCureQualifiesForRapture = pl.HPP <= settings.Sch.RaptureCureHpBelowPercent
                                && hpLoss >= settings.Sch.RaptureMinimumHpLoss;
                        }

                        var cureCandidate = new ActionCandidate
                        {
                            Category = ActionCategory.Cure,
                            Score = score,
                            ActionName = spell.Name[0],
                            TargetName = pl.Name,
                            IsEmergency = pl.HPP <= settings.Cures.IntentEmergencyHpPercent,
                            IsSeriousCure = pl.HPP <= settings.Cures.SeriousHpPercent,
                            Description = string.Format("{0} -> self ({1}% HP)", spell.Name[0], pl.HPP),
                        };
                        TrackSelfCure(cureCandidate, pl.HP, hpLoss);
                        candidates.Add(cureCandidate);
                    }
                }
            }

            // Rapture (SCH stratagem) before a qualifying cure. Regular use leaves
            // the configured reserve untouched; at maximum charges the optional
            // harvest pre-charges it instead of wasting recharge progress.
            if (settings.Sch.Enabled && settings.Sch.UseRapture
                && !pl.HasBuff(StatusEffect.Rapture)
                && RaptureReady(pl, settings.Sch, out int maxCharges, out int charges)
                && !RecentlyAttempted("Rapture"))
            {
                bool harvest = settings.Sch.RaptureHarvestAtFullCharge && maxCharges > 0 && charges == maxCharges;
                if (bestCureQualifiesForRapture || harvest)
                {
                    candidates.Add(new ActionCandidate
                    {
                        Category = ActionCategory.JobAbility,
                        Score = bestCureScore > 0 ? bestCureScore + 5 : settings.Priorities.SchWeight + 1,
                        ActionName = "Rapture",
                        TargetName = "<me>",
                        IsJobAbility = true,
                        PrepBuff = StatusEffect.Rapture,
                        Description = harvest && !bestCureQualifiesForRapture
                            ? "Rapture (full-charge harvest)"
                            : "Rapture (before cure)",
                    });
                }
            }

            // Divine Seal (WHM 15, sub-job accessible): doubles the next cure. Fires
            // when the best cure target is critically low. Shares the 10-minute
            // recast with the group-removal use — DebuffModule suppresses its side
            // while a cure target is critical, so the life-saver use wins.
            if (settings.Cures.UseDivineSeal && bestCureScore > 0
                && bestCureTargetHpp <= settings.Cures.DivineSealHpBelowPercent
                && (pl.MainJob == JobWhiteMage || pl.SubJob == JobWhiteMage)
                && !pl.HasBuff(StatusEffect.Divine_Seal)
                && _state.HasAbility("Divine Seal")
                && _state.GetAbilityRecast("Divine Seal") == 0
                && !RecentlyAttempted("Divine Seal"))
            {
                candidates.Add(new ActionCandidate
                {
                    Category = ActionCategory.JobAbility,
                    Score = bestCureScore + 5,
                    ActionName = "Divine Seal",
                    TargetName = "<me>",
                    IsJobAbility = true,
                    PrepBuff = StatusEffect.Divine_Seal,
                    Description = "Divine Seal (doubled cure)",
                });
            }

            // Majesty (PLD JA): the next cure lands AoE, so fire it when at least 2
            // members are cure candidates. Offered just above the best cure so it
            // executes first; the cure is offered again next tick. Presence-gated on
            // the buff, so it does not stack or spam. (Majesty also makes Protect and
            // Shell AoE — the buff upkeep module does not sequence it deliberately.)
            if (settings.Cures.UseMajesty
                && cureCandidates >= 2
                && (pl.MainJob == JobPaladin || pl.SubJob == JobPaladin)
                && !pl.HasBuff(StatusEffect.Majesty)
                && _state.HasAbility("Majesty")
                && _state.GetAbilityRecast("Majesty") == 0
                && !RecentlyAttempted("Majesty"))
            {
                candidates.Add(new ActionCandidate
                {
                    Category = ActionCategory.JobAbility,
                    Score = bestCureScore + 5,
                    ActionName = "Majesty",
                    TargetName = "<me>",
                    IsJobAbility = true,
                    PrepBuff = StatusEffect.Majesty,
                    Description = "Majesty (before AoE cure)",
                });
            }
        }

        public void OnActionExecuted(ActionCandidate candidate, CastResult result)
        {
            if (candidate.IsJobAbility)
            {
                _jaAttempted[candidate.ActionName] = DateTime.UtcNow;
                return;
            }

            if (!result.Succeeded || candidate.Category != ActionCategory.Cure
                || !ReferenceEquals(candidate, _pendingSelfCure))
            {
                return;
            }

            _pendingSelfCure = null;
            uint currentHp = _state.GetCurrentHp();
            if (currentHp == 0)
            {
                return;
            }

            uint hpMax = result.MinimumObservedHpMax > 0
                ? result.MinimumObservedHpMax
                : _state.GetCurrentHpMax();
            if (hpMax > 0)
            {
                _selfCureHpMax = hpMax;
            }

            // Damage taken during the cast must not count against the cure.
            _selfCureHpBefore = Math.Min(_pendingSelfHp, currentHp);
            _selfCureHpPeak = currentHp;
            _selfCureHpLoss = _pendingSelfHpLoss;
            _selfCureDamageRequired = (uint)Math.Max(100, Math.Ceiling(hpMax * 0.05));
            _selfCureNeedsDamage = false;
            _selfCureSettling = true;
            _selfCureSettleUntil = _utcNow() + SelfCureSettleWindow;
            SettleSelfCure(currentHp);
        }

        /// <summary>True while the result of the last self-cure is not visible in the PL's HP yet.</summary>
        public bool IsSelfCureSettling => _selfCureSettling;

        /// <summary>
        /// Judges the last self-cure once its result is known: it restored enough, HP reached
        /// the healing set's maximum, or the HP had its time to update.
        /// </summary>
        private void SettleSelfCure(uint currentHp)
        {
            if (!_selfCureSettling)
            {
                return;
            }

            _selfCureHpPeak = Math.Max(_selfCureHpPeak, currentHp);
            uint healed = _selfCureHpPeak - _selfCureHpBefore;
            bool restoredEnough = (ulong)healed * 2 >= _selfCureHpLoss;
            bool hurtAgain = (ulong)currentHp + _selfCureDamageRequired <= _selfCureHpBefore;
            if (currentHp == 0 || restoredEnough || hurtAgain)
            {
                _selfCureSettling = false;
                return;
            }

            bool atHealingSetMax = _selfCureHpMax > 0 && _selfCureHpPeak >= _selfCureHpMax;
            if (!atHealingSetMax && _utcNow() < _selfCureSettleUntil)
            {
                return;
            }

            _selfCureSettling = false;
            _selfCureNeedsDamage = true;
            _selfCureHpAfter = _selfCureHpPeak;
            Log?.Invoke("Cures: self-cure restored " + healed + " HP against a " + _selfCureHpLoss
                + " HP deficit; waiting for " + _selfCureDamageRequired
                + " additional damage before another self-cure.");
        }

        /// <summary>
        /// Rapture is usable on SCH main at 55+, or from /SCH only when the effective
        /// sub level is 55+ and the main job is master-leveled. It also needs White
        /// Grimoire active and enough stratagem charges to leave the configured reserve.
        /// </summary>
        private bool RaptureReady(PlayerState pl, SchSettings sch, out int maxCharges, out int charges)
        {
            maxCharges = 0;
            charges = 0;

            bool hasScholar = pl.MainJob == JobScholar || pl.SubJob == JobScholar;
            if (!hasScholar)
            {
                return false;
            }

            bool levelOk = pl.MainJob == JobScholar
                ? pl.MainJobLevel >= 55
                : pl.SubJobLevel >= 55 && pl.MainJobMasterLevel > 0;
            if (!levelOk)
            {
                return false;
            }

            bool whiteGrimoire = pl.HasBuff(StatusEffect.Light_Arts)
                || pl.HasBuff(StatusEffect.Addendum_White);
            if (!whiteGrimoire || !_state.HasAbilityForUse("Rapture"))
            {
                return false;
            }

            maxCharges = Stratagems.MaxChargesForLevel(Stratagems.ScholarLevel(pl));
            charges = Stratagems.AvailableCharges(_state, pl);
            return charges > sch.RaptureReserveCharges;
        }

        private bool RecentlyAttempted(string abilityName)
        {
            return _jaAttempted.TryGetValue(abilityName, out DateTime attempted)
                && DateTime.UtcNow - attempted < JaVerifyWindow;
        }

        /// <summary>Uses the direct local-player read for self instead of a potentially stale party slot.</summary>
        internal static byte HppFor(PlayerState pl, PartyMemberState member)
        {
            return member.Name.Equals(pl.Name, StringComparison.OrdinalIgnoreCase)
                ? (byte)Math.Min(pl.HPP, 100)
                : member.CurrentHPP;
        }

        /// <summary>
        /// The HPP at or below which this module cures the PL. False when it never would
        /// (healing off, PL unticked, or out-of-party healing off).
        /// </summary>
        internal static bool TryGetSelfCureThreshold(GameSnapshot snapshot, CurePleaseSettings settings, out byte threshold)
        {
            string self = snapshot.Player.Name;
            bool inParty = IsInParty(snapshot, self);
            threshold = inParty ? ThresholdFor(snapshot, settings, self) : settings.Cures.MonitoredCurePercentage;
            return settings.Cures.Enabled
                && (inParty ? snapshot.PartyMemberSelections.IsEnabled(self) : settings.General.EnableOutOfPartyHealing);
        }

        /// <summary>True when the PL would be offered a self-cure at the given HP and MP (used before Convert).</summary>
        internal static bool WouldCureSelfAt(GameStateService state, GameSnapshot snapshot, CurePleaseSettings settings,
            uint hp, uint mp)
        {
            PlayerState pl = snapshot.Player;
            if (pl.HPMax == 0 || !TryGetSelfCureThreshold(snapshot, settings, out byte threshold)
                || (ulong)hp * 100 > (ulong)pl.HPMax * threshold)
            {
                return false;
            }

            bool overcure = IsInParty(snapshot, pl.Name) ? OvercureAllowed(settings, pl.Name) : settings.Cures.Overcure;
            return ResolveCure(state, pl, settings, pl.HPMax > hp ? pl.HPMax - hp : 0, mp, overcure) != null;
        }

        private static byte ThresholdFor(GameSnapshot snapshot, CurePleaseSettings settings, string name)
        {
            return name.Equals(snapshot.MonitoredName, StringComparison.OrdinalIgnoreCase)
                ? settings.Cures.MonitoredCurePercentage
                : ContainsName(settings.Priorities.HighPriorityMembers, name)
                    ? settings.Cures.PriorityCurePercentage
                    : settings.Cures.CurePercentage;
        }

        private static bool OvercureAllowed(CurePleaseSettings settings, string name)
        {
            return settings.Cures.Overcure
                && (!settings.Cures.OvercureOnHighPriority || ContainsName(settings.Priorities.HighPriorityMembers, name));
        }

        /// <summary>
        /// Cure V/VI are not Accession-compatible: while the buff is up, resolve
        /// from Cure IV down so any cure the engine picks spreads to the party
        /// instead of wasting the stratagem on a single target.
        /// </summary>
        private static EliteAPI.ISpell ResolveCure(GameStateService state, PlayerState pl, CurePleaseSettings settings,
            uint hpLoss, uint mp, bool overcure)
        {
            return pl.HasBuff(StatusEffect.Accession)
                ? SpellBook.ResolveTier(state, SpellBook.AccessionCureTierNames,
                    SpellBook.AccessionCureTiers(settings.Cures.Tiers), hpLoss, mp,
                    settings.Cures.Undercure, overcure)
                : SpellBook.ResolveTier(state, SpellBook.CureTierNames,
                    settings.Cures.Tiers, hpLoss, mp,
                    settings.Cures.Undercure, overcure);
        }

        /// <summary>Self uses actual HPMax-HP, avoiding HPP rounding and cure-set/idle-set HP swings.</summary>
        internal static uint HpLossFor(PlayerState pl, PartyMemberState member)
        {
            return member.Name.Equals(pl.Name, StringComparison.OrdinalIgnoreCase)
                ? DirectHpLoss(pl)
                : member.EstimatedHpLoss;
        }

        private static uint DirectHpLoss(PlayerState pl)
        {
            return pl.HP == 0 || pl.HPMax <= pl.HP ? 0 : pl.HPMax - pl.HP;
        }

        private uint SelfHpLossFor(PlayerState pl, bool emergency)
        {
            uint direct = DirectHpLoss(pl);
            if (emergency || _selfCureHpMax == 0 || _selfCureHpMax >= pl.HPMax)
            {
                return direct;
            }

            return _selfCureHpMax <= pl.HP ? 0 : Math.Min(direct, _selfCureHpMax - pl.HP);
        }

        private void TrackSelfCure(ActionCandidate candidate, uint hp, uint hpLoss)
        {
            _pendingSelfCure = candidate;
            _pendingSelfHp = hp;
            _pendingSelfHpLoss = hpLoss;
        }

        private bool SuppressSelfCureUntilDamaged(uint currentHp)
        {
            if (_selfCureSettling)
            {
                return true;
            }

            if (!_selfCureNeedsDamage)
            {
                return false;
            }

            if (currentHp >= _selfCureHpAfter)
            {
                return true;
            }

            uint damage = _selfCureHpAfter - currentHp;
            if (damage < _selfCureDamageRequired)
            {
                return true;
            }

            _selfCureNeedsDamage = false;
            Log?.Invoke("Cures: self-cure re-enabled after " + damage
                + " additional damage (required " + _selfCureDamageRequired + ").");
            return false;
        }

        /// <summary>
        /// Explains why a self-cure is deliberately withheld even though the PL's HP% is
        /// under the threshold (idle gear raises max HP above what a cure can restore).
        /// Null when nothing is being withheld on purpose. Diagnostic only: never changes state.
        /// </summary>
        public string SelfCureSkipReason(PlayerState pl, CurePleaseSettings settings)
        {
            if (pl.HPP <= settings.Cures.IntentEmergencyHpPercent)
            {
                return null;
            }

            if (_selfCureNeedsDamage)
            {
                uint damage = _selfCureHpAfter > pl.HP ? _selfCureHpAfter - pl.HP : 0;
                if (damage < _selfCureDamageRequired)
                {
                    return "the last self-cure restored little; waiting for "
                        + (_selfCureDamageRequired - damage) + " more damage";
                }
            }

            uint missing = SelfHpLossFor(pl, false);
            uint minimum = uint.MaxValue;
            foreach (CureTierSettings tier in pl.HasBuff(StatusEffect.Accession)
                ? SpellBook.AccessionCureTiers(settings.Cures.Tiers)
                : settings.Cures.Tiers)
            {
                if (tier.Enabled)
                {
                    minimum = Math.Min(minimum, (uint)tier.MinimumHpLoss);
                }
            }

            if (minimum == uint.MaxValue || missing >= minimum)
            {
                return null;
            }

            return "a cure can restore only about " + missing + " HP"
                + (missing < DirectHpLoss(pl) ? " (max HP while curing is " + _selfCureHpMax + ")" : string.Empty)
                + "; the smallest enabled cure needs " + minimum + " missing";
        }

        private static bool ContainsName(List<string> names, string name)
        {
            foreach (string entry in names)
            {
                if (entry.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsInParty(GameSnapshot snapshot, string name)
        {
            foreach (PartyMemberState member in snapshot.PartyMembers)
            {
                if (member.Active && member.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
