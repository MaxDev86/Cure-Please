using System;
using System.Collections.Generic;
using System.Linq;
using CurePlease.Settings;
using FFXI.Memory;

namespace CurePlease.Core.Modules
{
    /// <summary>
    /// Debuff removal for the local and monitored characters from memory, plus
    /// own-party members from the addon's 0x076 buff reports. Alliance parties
    /// receive no buff reports from the server; see docs/research/legacy-assessment.md
    /// section 3.
    ///
    /// Legacy parity, four removal classes:
    ///  - ailments removable with -na spells (Poisona, Silena, Paralyna, Blindna,
    ///    Stona, Viruna, Cursna);
    ///  - status effects removable only with Erase (stat-downs, elemental DoTs,
    ///    Dia/Bio, Helix, Elegy/Threnody/Requiem, ...);
    ///  - Sleep/Sleep2, woken with a plain cure spell (Cure/Cura/Curaga — user
    ///    setting). Sleep is never woken on the PL: a sleeping PL cannot cast;
    ///  - Zombie/Curse (Recovery), status 20, removed from another own-party member
    ///    with Sacrifice under Afflatus Solace. Legacy's Cursna mapping was wrong.
    ///
    /// PL self-removal while silenced falls to ITEMS (Echo Drops / Catholicon /
    /// Remedy / Vicar's Drink) since the PL cannot cast Silena on themselves;
    /// doomed PL can use Holy Water / Hallowed Water when Cursna is not trusted.
    /// Mute and Amnesia are intentionally not handled — neither can be removed
    /// by any means (Amnesia was Esuna-removable once; SE removed that).
    ///
    /// Group removals (N+ members sharing an ailment within 10 yalms of the target)
    /// are handled by one AoE cast; uncovered recipients remain single-target casts.
    /// Sacrifice is excluded: it is incompatible with Accession and Divine Seal.
    /// The mechanism is picked automatically: Yagrush's always-on Divine Veil (free) when
    /// enabled on WHM main and equipped/owned (GearSwap equips it), then Accession
    /// (SCH, 1 stratagem charge), then Divine Seal (WHM
    /// main 50+ Divine Veil trait, 10-minute recast shared with the critical-cure
    /// use in CureModule).
    ///
    /// SCH main note: every -na/Erase spell is Addendum: White-gated (BG-wiki) —
    /// the resource DB lists them with SCH levels, so the level gate alone would
    /// attempt them and fail in-game. The module preps Addendum: White first and
    /// holds the removals (unless the sub job provides the spell natively).
    ///
    /// Unlike legacy, severity is scored and competes with cures directly, so a
    /// Doom outranks a medium cure instead of only being checked before small ones.
    /// Minor removals (severity below <see cref="CriticalSeverity"/>) wait while a
    /// badly hurt member can be cured; see CureSettings.SeriousHpPercent.
    /// Also unlike legacy, each Erase debuff is gated by its OWN checkbox (legacy
    /// copy-pasted `&amp;&amp; plAttackDown` onto nearly every Erase branch).
    /// </summary>
    public sealed class DebuffModule : IDecisionModule
    {
        private const byte JobWhiteMage = 3;
        private const byte JobScholar = 20;

        /// <summary>Doom, Petrification, Paralysis, Silence and Zombie never wait for serious cures.</summary>
        private const double CriticalSeverity = 0.80;

        private sealed class Removal
        {
            public StatusEffect Debuff;
            public string Spell;
            public double Severity;
        }

        private sealed class PendingRemoval
        {
            public string Key;
            public DateTime VerifyUntil;
            public DateTime RetryUntil;
            public DateTime ClearedAtUtc;
            public int RemainingReports;
            public bool Reported;
            public string SpellName;
            public int AttemptId;
            public string[] Recipients = Array.Empty<string>();
        }

        private sealed class AuraState
        {
            public string SpellName;
            public DateTime FirstReportUtc;
            public int ReportedAttempts;
            public int LastAttemptId;
            public DateTime SuppressUntil;
        }

        private static readonly Removal[] Removals =
        {
            // --- Ailments (-na spells, Cursna) ---
            new Removal { Debuff = StatusEffect.Doom,           Spell = "Cursna",   Severity = 1.00 },
            new Removal { Debuff = StatusEffect.Petrification,  Spell = "Stona",    Severity = 0.95 },
            new Removal { Debuff = StatusEffect.Paralysis,      Spell = "Paralyna", Severity = 0.90 },
            new Removal { Debuff = StatusEffect.Silence,        Spell = "Silena",   Severity = 0.80 },
            new Removal { Debuff = StatusEffect.Curse,          Spell = "Cursna",   Severity = 0.75 },
            new Removal { Debuff = StatusEffect.Curse2,         Spell = "Sacrifice", Severity = 0.85 },
            new Removal { Debuff = StatusEffect.Bane,           Spell = "Cursna",   Severity = 0.75 },
            new Removal { Debuff = StatusEffect.Disease,        Spell = "Viruna",   Severity = 0.70 },
            new Removal { Debuff = StatusEffect.Plague,         Spell = "Viruna",   Severity = 0.70 },
            new Removal { Debuff = StatusEffect.Blindness,      Spell = "Blindna",  Severity = 0.60 },
            new Removal { Debuff = StatusEffect.Poison,         Spell = "Poisona",  Severity = 0.50 },

            // --- Status effects (Erase only) ---
            new Removal { Debuff = StatusEffect.Slow,           Spell = "Erase",    Severity = 0.40 },
            new Removal { Debuff = StatusEffect.Addle,          Spell = "Erase",    Severity = 0.38 },
            new Removal { Debuff = StatusEffect.Bind,           Spell = "Erase",    Severity = 0.35 },
            new Removal { Debuff = StatusEffect.Weight,         Spell = "Erase",    Severity = 0.35 },
            new Removal { Debuff = StatusEffect.Bio,            Spell = "Erase",    Severity = 0.35 },
            new Removal { Debuff = StatusEffect.Dia,            Spell = "Erase",    Severity = 0.35 },
            new Removal { Debuff = StatusEffect.Attack_Down,    Spell = "Erase",    Severity = 0.33 },
            new Removal { Debuff = StatusEffect.Accuracy_Down,  Spell = "Erase",    Severity = 0.33 },
            new Removal { Debuff = StatusEffect.Evasion_Down,   Spell = "Erase",    Severity = 0.33 },
            new Removal { Debuff = StatusEffect.Defense_Down,   Spell = "Erase",    Severity = 0.33 },
            new Removal { Debuff = StatusEffect.Magic_Acc_Down, Spell = "Erase",    Severity = 0.33 },
            new Removal { Debuff = StatusEffect.Magic_Atk_Down, Spell = "Erase",    Severity = 0.33 },
            new Removal { Debuff = StatusEffect.Magic_Def_Down, Spell = "Erase",    Severity = 0.33 },
            new Removal { Debuff = StatusEffect.Burn,           Spell = "Erase",    Severity = 0.30 },
            new Removal { Debuff = StatusEffect.Frost,          Spell = "Erase",    Severity = 0.30 },
            new Removal { Debuff = StatusEffect.Choke,          Spell = "Erase",    Severity = 0.30 },
            new Removal { Debuff = StatusEffect.Rasp,           Spell = "Erase",    Severity = 0.30 },
            new Removal { Debuff = StatusEffect.Shock,          Spell = "Erase",    Severity = 0.30 },
            new Removal { Debuff = StatusEffect.Drown,          Spell = "Erase",    Severity = 0.30 },
            new Removal { Debuff = StatusEffect.Flash,          Spell = "Erase",    Severity = 0.30 },
            new Removal { Debuff = StatusEffect.Helix,          Spell = "Erase",    Severity = 0.30 },
            new Removal { Debuff = StatusEffect.Max_HP_Down,    Spell = "Erase",    Severity = 0.28 },
            new Removal { Debuff = StatusEffect.Max_MP_Down,    Spell = "Erase",    Severity = 0.28 },
            new Removal { Debuff = StatusEffect.Max_TP_Down,    Spell = "Erase",    Severity = 0.28 },
            new Removal { Debuff = StatusEffect.STR_Down,       Spell = "Erase",    Severity = 0.25 },
            new Removal { Debuff = StatusEffect.DEX_Down,       Spell = "Erase",    Severity = 0.25 },
            new Removal { Debuff = StatusEffect.VIT_Down,       Spell = "Erase",    Severity = 0.25 },
            new Removal { Debuff = StatusEffect.AGI_Down,       Spell = "Erase",    Severity = 0.25 },
            new Removal { Debuff = StatusEffect.INT_Down,       Spell = "Erase",    Severity = 0.25 },
            new Removal { Debuff = StatusEffect.MND_Down,       Spell = "Erase",    Severity = 0.25 },
            new Removal { Debuff = StatusEffect.CHR_Down,       Spell = "Erase",    Severity = 0.25 },
            new Removal { Debuff = StatusEffect.Requiem,        Spell = "Erase",    Severity = 0.25 },
            new Removal { Debuff = StatusEffect.Elegy,          Spell = "Erase",    Severity = 0.25 },
            new Removal { Debuff = StatusEffect.Threnody,       Spell = "Erase",    Severity = 0.25 },
        };

        /// <summary>
        /// Windower items.lua ids of every Yagrush carrying the always-on Divine Veil
        /// ("Enhances Divine Veil effect" — every status-removal spell lands AoE,
        /// 100% per BG-wiki). Covers level 75 through 119 III; the Incomplete version
        /// (18973) has no Divine Veil line and is deliberately excluded.
        /// </summary>
        private static readonly HashSet<int> YagrushItemIds = new HashSet<int>
        {
            18993, 19062, 19082, 19614, 19712, 19821, 19950, 21062, 21063, 21078,
        };

        /// <summary>
        /// Spells an SCH main can only cast under Addendum: White
        /// (https://www.bg-wiki.com/ffxi/Addendum:_White). Raise/Reraise tiers are
        /// listed for completeness — no module raises yet.
        /// </summary>
        public static readonly IReadOnlyCollection<string> AddendumWhiteSpells =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "Poisona", "Paralyna", "Blindna", "Silena", "Cursna", "Viruna", "Stona", "Erase",
                "Reraise", "Raise II", "Raise III", "Reraise II", "Reraise III",
            };

        /// <summary>Item ids (Windower items.lua) for the PL self-removal options.</summary>
        public static readonly IReadOnlyDictionary<string, int> RemovalItemIds =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                { "Echo Drops", 4151 },
                { "Catholicon", 4206 },
                { "Remedy", 4155 },
                { "Vicar's Drink", 5439 },
                { "Holy Water", 4154 },
                { "Hallowed Water", 5306 },
            };

        /// <summary>Dropdown content for the PL silence item setting.</summary>
        public static readonly IReadOnlyList<string> SilenceItems =
            new[] { "Echo Drops", "Catholicon", "Remedy", "Vicar's Drink" };

        /// <summary>Dropdown content for the PL doom item setting.</summary>
        public static readonly IReadOnlyList<string> DoomItems =
            new[] { "Holy Water", "Hallowed Water" };

        /// <summary>Dropdown content for the wake-sleep spell setting.</summary>
        public static readonly IReadOnlyList<string> WakeSleepSpells =
            new[] { "Cure", "Cura", "Curaga" };

        /// <summary>
        /// (settings name, removal spell) for every removal the module can perform —
        /// drives the settings-page checkboxes. Names match <see cref="DebuffSettings.EnabledRemovals"/>.
        /// </summary>
        public static readonly IReadOnlyList<(string Name, string Spell)> KnownRemovals = BuildKnownRemovals();

        private static string SettingName(Removal removal)
        {
            return removal.Debuff == StatusEffect.Curse2 ? "Zombie" : removal.Debuff.ToString();
        }

        private static IReadOnlyList<(string Name, string Spell)> BuildKnownRemovals()
        {
            var list = new List<(string Name, string Spell)>(Removals.Length + 1)
            {
                ("Sleep", "Cure/Cura/Curaga"),
            };
            foreach (Removal removal in Removals)
            {
                list.Add((SettingName(removal), removal.Spell));
            }

            return list;
        }

        private const float RemovalRange = 21f;

        private static readonly TimeSpan RetryBackoff = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan TransientRetry = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan SpellVerificationWindow = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan ItemVerificationWindow = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan MaximumRepeatedBackoff = TimeSpan.FromSeconds(12);
        private static readonly TimeSpan AuraObservationWindow = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan AuraSuppressionWindow = TimeSpan.FromSeconds(30);
        private const int AuraAttemptThreshold = 3;

        private readonly GameStateService _state;

        /// <summary>How long after execution before a JA may be offered again.</summary>
        private static readonly TimeSpan JaVerifyWindow = TimeSpan.FromSeconds(10);

        /// <summary>JA name -> last execution time (prep verify windows).</summary>
        private readonly Dictionary<string, DateTime> _jaAttempted = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<string, DateTime> _lastFailure = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _shortRetry = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, PendingRemoval> _pendingRemovals = new Dictionary<string, PendingRemoval>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, AuraState> _auraStates = new Dictionary<string, AuraState>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, AuraState> _partyAuraStates = new Dictionary<string, AuraState>(StringComparer.OrdinalIgnoreCase);
        private int _nextRemovalAttemptId;
        private string _selfName = string.Empty;

        public event Action<string> Log;

        public DebuffModule(GameStateService state)
        {
            _state = state;
        }

        public string Name => "Debuffs";

        /// <summary>Zone hygiene: JA verify windows and failed-removal retries never survive a zone.</summary>
        public void OnZoneChanged()
        {
            _jaAttempted.Clear();
            _lastFailure.Clear();
            _shortRetry.Clear();
            _pendingRemovals.Clear();
            _auraStates.Clear();
            _partyAuraStates.Clear();
            _nextRemovalAttemptId = 0;
        }

        public void AddCandidates(GameSnapshot snapshot, CurePleaseSettings settings, List<ActionCandidate> candidates)
        {
            if (!settings.Debuffs.Enabled)
            {
                return;
            }

            PlayerState pl = snapshot.Player;
            _selfName = pl.Name;

            // Stage removal candidates so the addendum/Solace gates and the group-AoE
            // pass can rewrite them before they join the shared list.
            var staged = new List<ActionCandidate>();
            var addendumBlocked = new List<ActionCandidate>();
            var solaceBlocked = new List<ActionCandidate>();

            ScanTarget(snapshot, settings, staged, addendumBlocked, solaceBlocked, pl.Name, pl.Buffs, isMonitored: false);

            if (!string.IsNullOrEmpty(snapshot.MonitoredName) && snapshot.MonitoredBuffs.Length > 0)
            {
                ScanTarget(snapshot, settings, staged, addendumBlocked, solaceBlocked, snapshot.MonitoredName, snapshot.MonitoredBuffs, isMonitored: true);
            }

            // Addon-provided party buffs (own party only). Skip names already scanned
            // from memory to avoid duplicate candidates.
            foreach (KeyValuePair<string, short[]> pair in snapshot.PartyBuffs)
            {
                if (pair.Key.Equals(pl.Name, StringComparison.OrdinalIgnoreCase)
                    || pair.Key.Equals(snapshot.MonitoredName ?? string.Empty, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                ScanTarget(snapshot, settings, staged, addendumBlocked, solaceBlocked, pair.Key, pair.Value, isMonitored: false);
            }

            bool plSafetyGate = pl.HP > 0 && pl.HPP <= settings.Cures.PlSafetyHpPercent
                && candidates.Any(c => !c.IsJobAbility && c.Category == ActionCategory.Cure
                    && (c.TargetName == "<me>" || c.TargetName.Equals(pl.Name, StringComparison.OrdinalIgnoreCase)));
            if (plSafetyGate)
            {
                staged.RemoveAll(c => c.ActionName.Equals("Erase", StringComparison.OrdinalIgnoreCase));
                addendumBlocked.RemoveAll(c => c.ActionName.Equals("Erase", StringComparison.OrdinalIgnoreCase));
            }

            // Addendum: White gate (SCH main only, and only when the sub job does not
            // provide the spell natively): without the buff the cast fails in-game.
            // Prep it (Light Arts + a charge) and hold the blocked removals.
            if (addendumBlocked.Count > 0
                && pl.HasBuff(StatusEffect.Light_Arts)
                && !RecentlyAttempted("Addendum: White")
                && _state.HasAbility("Addendum: White")
                && Stratagems.AvailableCharges(_state, pl) > 0)
            {
                // Any critical removal behind the gate keeps the prep from waiting.
                bool minorOnly = addendumBlocked.All(c => c.YieldsToSeriousCure);
                double best = addendumBlocked.Where(c => minorOnly || !c.YieldsToSeriousCure).Max(c => c.Score);
                candidates.Add(new ActionCandidate
                {
                    Category = ActionCategory.JobAbility,
                    Score = best + 5,
                    ActionName = "Addendum: White",
                    TargetName = "<me>",
                    IsJobAbility = true,
                    YieldsToSeriousCure = minorOnly,
                    CoversDoom = addendumBlocked.Any(c => c.RemovalBuff == StatusEffect.Doom),
                    Description = "Addendum: White (before -na removal)",
                });
            }

            if (solaceBlocked.Count > 0
                && pl.MainJob == JobWhiteMage
                && !RecentlyAttempted("Afflatus Solace")
                && _state.HasAbility("Afflatus Solace")
                && _state.GetAbilityRecast("Afflatus Solace") == 0)
            {
                double best = solaceBlocked.Max(c => c.Score);
                candidates.Add(new ActionCandidate
                {
                    Category = ActionCategory.JobAbility,
                    Score = best + 5,
                    ActionName = "Afflatus Solace",
                    TargetName = "<me>",
                    IsJobAbility = true,
                    PrepBuff = StatusEffect.Afflatus_Solace,
                    PrepForSpell = "Sacrifice",
                    Description = "Afflatus Solace (before Zombie Sacrifice)",
                });
            }

            ApplyGroupRemoval(snapshot, settings, pl, staged, candidates);
            candidates.AddRange(staged);

            // PL self-removal items: usable while silenced/doomed, when nothing the
            // PL could cast would work (a silenced PL cannot cast Silena on itself).
            if (pl.HasBuff(StatusEffect.Silence) && settings.Debuffs.PlSilenceItemEnabled)
            {
                OfferItem(snapshot, settings, candidates, settings.Debuffs.PlSilenceItem, 1.10,
                    "Silence", StatusEffect.Silence);
            }
            else if (pl.HasBuff(StatusEffect.Doom) && settings.Debuffs.PlDoomItemEnabled)
            {
                OfferItem(snapshot, settings, candidates, settings.Debuffs.PlDoomItem, 1.05,
                    "Doom", StatusEffect.Doom);
            }

            // Divine Caress (WHM JA): fire before a removal so the cured target also
            // gains immunity. Offered just above the best removal candidate so it
            // executes first; the removal is offered again next tick. Presence-gated
            // on the buff, so it does not stack or spam.
            if (settings.Debuffs.UseDivineCaress)
            {
                ActionCandidate best = null;
                foreach (ActionCandidate c in candidates)
                {
                    if (c.Category == ActionCategory.DebuffRemoval && (best == null || c.Score > best.Score))
                    {
                        best = c;
                    }
                }

                if (best != null
                    && !pl.HasBuff(StatusEffect.Divine_Caress)
                    && _state.HasAbility("Divine Caress")
                    && _state.GetAbilityRecast("Divine Caress") == 0
                    && !RecentlyAttempted("Divine Caress"))
                {
                    candidates.Add(new ActionCandidate
                    {
                        Category = ActionCategory.JobAbility,
                        Score = best.Score + 5,
                        ActionName = "Divine Caress",
                        TargetName = "<me>",
                        IsJobAbility = true,
                        YieldsToSeriousCure = best.YieldsToSeriousCure,
                        Description = "Divine Caress (before removal)",
                    });
                }
            }
        }

        public void OnActionExecuted(ActionCandidate candidate, CastResult result)
        {
            if (candidate.IsJobAbility)
            {
                _jaAttempted[candidate.ActionName] = DateTime.UtcNow;
                return;
            }

            if (candidate.Category != ActionCategory.DebuffRemoval && candidate.Category != ActionCategory.Item)
            {
                return;
            }

            string key = candidate.ActionName + "|" + candidate.TargetName;
            if (result.Succeeded)
            {
                _lastFailure.Remove(key);
                _shortRetry.Remove(key);
                if (candidate.RemovalBuff != 0)
                {
                    MarkRemovalPending(candidate, result);
                }
            }
            else if (result.Outcome == CastOutcome.NotStarted || result.Outcome == CastOutcome.Interrupted
                || result.Outcome == CastOutcome.Unknown)
            {
                _lastFailure.Remove(key);
                _shortRetry[key] = DateTime.UtcNow;
            }
            else
            {
                _shortRetry.Remove(key);
                _lastFailure[key] = DateTime.UtcNow;
            }
        }

        private bool RecentlyAttempted(string abilityName)
        {
            return _jaAttempted.TryGetValue(abilityName, out DateTime attempted)
                && DateTime.UtcNow - attempted < JaVerifyWindow;
        }

        private bool RemovalOnBackoff(string spellName, string targetName)
        {
            string key = spellName + "|" + targetName;
            if (_lastFailure.TryGetValue(key, out DateTime failed)
                && DateTime.UtcNow - failed < RetryBackoff)
            {
                return true;
            }

            return _shortRetry.TryGetValue(key, out DateTime retry)
                && DateTime.UtcNow - retry < TransientRetry;
        }

        private string RemovalKey(string targetName, StatusEffect effect)
        {
            string target = targetName == "<me>" ? _selfName : targetName;
            return target + "|" + (int)effect;
        }

        private void MarkRemovalPending(ActionCandidate candidate, CastResult result)
        {
            string key = RemovalKey(candidate.TargetName, candidate.RemovalBuff);
            if (!_pendingRemovals.TryGetValue(key, out PendingRemoval pending))
            {
                pending = new PendingRemoval { Key = key };
                _pendingRemovals[key] = pending;
            }

            TimeSpan window = candidate.Category == ActionCategory.Item
                ? ItemVerificationWindow
                : SpellVerificationWindow;
            pending.VerifyUntil = DateTime.UtcNow + window;
            pending.RetryUntil = DateTime.MinValue;
            pending.ClearedAtUtc = DateTime.MinValue;
            pending.Reported = false;
            pending.SpellName = candidate.ActionName;
            pending.AttemptId = ++_nextRemovalAttemptId;
            pending.Recipients = result.Recipients ?? Array.Empty<string>();
        }

        private void ObserveRemovalAbsent(string targetName, StatusEffect effect)
        {
            string key = RemovalKey(targetName, effect);
            if (!_pendingRemovals.TryGetValue(key, out PendingRemoval pending))
            {
                return;
            }

            DateTime now = DateTime.UtcNow;
            if (pending.ClearedAtUtc == DateTime.MinValue)
            {
                pending.ClearedAtUtc = now;
            }
            else if (now - pending.ClearedAtUtc > AuraObservationWindow)
            {
                _pendingRemovals.Remove(key);
            }
        }

        private bool RemovalPending(string targetName, StatusEffect effect, string spellName)
        {
            DateTime now = DateTime.UtcNow;
            string key = RemovalKey(targetName, effect);
            if (_pendingRemovals.TryGetValue(key, out PendingRemoval pending)
                && pending.ClearedAtUtc != DateTime.MinValue)
            {
                if (now - pending.ClearedAtUtc <= AuraObservationWindow)
                {
                    TrackAuraReport(pending, now, targetName, effect);
                }

                pending.ClearedAtUtc = DateTime.MinValue;
                pending.Reported = true; // The clear/reapply observation already accounts for this attempt.
            }

            if (RemovalSuppressed(key, spellName, now))
            {
                return true;
            }

            if (pending == null)
            {
                return false;
            }

            if (now < pending.VerifyUntil || now < pending.RetryUntil)
            {
                return true;
            }

            if (!pending.Reported)
            {
                pending.Reported = true;
                pending.RemainingReports++;
                double delay = Math.Min(MaximumRepeatedBackoff.TotalSeconds, pending.RemainingReports * 3);
                pending.RetryUntil = now + TimeSpan.FromSeconds(delay);
                string recipients = pending.Recipients.Length == 0 ? "none reported" : string.Join(",", pending.Recipients);
                Log?.Invoke("Debuffs: " + effect + " still present on "
                    + (targetName == "<me>" ? _selfName : targetName)
                    + " after a completed removal; retry delay " + delay.ToString("0")
                    + "s; landing targets: " + recipients + ".");
                TrackAuraReport(pending, now, targetName, effect);
            }

            return pending.RetryUntil > now;
        }

        private bool RemovalSuppressed(string key, string spellName, DateTime now)
        {
            if (spellName == null)
            {
                return false;
            }

            string partyKey = PartyAuraKey(key, spellName);
            return _auraStates.TryGetValue(key, out AuraState state)
                    && state.SpellName.Equals(spellName, StringComparison.OrdinalIgnoreCase)
                    && now < state.SuppressUntil
                || _partyAuraStates.TryGetValue(partyKey, out AuraState partyState)
                    && now < partyState.SuppressUntil;
        }

        private static string PartyAuraKey(string removalKey, string spellName)
        {
            int separator = removalKey.LastIndexOf('|');
            return spellName + "|" + removalKey.Substring(separator + 1);
        }

        private void TrackAuraReport(PendingRemoval pending, DateTime now, string targetName, StatusEffect effect)
        {
            if (string.IsNullOrEmpty(pending.SpellName))
            {
                return;
            }

            bool localTriggered = TrackAuraAttempt(_auraStates, pending.Key, pending, now);
            bool partyTriggered = TrackAuraAttempt(
                _partyAuraStates, PartyAuraKey(pending.Key, pending.SpellName), pending, now);
            if (localTriggered)
            {
                Log?.Invoke("Debuffs: " + pending.SpellName + " suppressed for "
                    + AuraSuppressionWindow.TotalSeconds.ToString("0") + "s on "
                    + (targetName == "<me>" ? _selfName : targetName) + " (" + effect + ") after "
                    + AuraAttemptThreshold + " persistent or quickly reapplied removals; aura suspected. "
                    + "Removal resumes after the cooldown.");
            }

            if (partyTriggered && !localTriggered)
            {
                Log?.Invoke("Debuffs: " + pending.SpellName + " suppressed party-wide for "
                    + AuraSuppressionWindow.TotalSeconds.ToString("0") + "s (" + effect + ") after "
                    + AuraAttemptThreshold + " persistent or quickly reapplied removals across the party; "
                    + "aura suspected. Removal resumes after the cooldown.");
            }
        }

        private static bool TrackAuraAttempt(
            Dictionary<string, AuraState> states, string key, PendingRemoval pending, DateTime now)
        {
            if (!states.TryGetValue(key, out AuraState state))
            {
                state = new AuraState { SpellName = pending.SpellName, FirstReportUtc = now };
                states[key] = state;
            }

            if (now - state.FirstReportUtc > AuraObservationWindow)
            {
                state.FirstReportUtc = now;
                state.ReportedAttempts = 0;
                state.LastAttemptId = 0;
            }

            if (state.LastAttemptId == pending.AttemptId)
            {
                return false;
            }

            state.LastAttemptId = pending.AttemptId;
            state.ReportedAttempts++;
            if (state.ReportedAttempts < AuraAttemptThreshold || now < state.SuppressUntil)
            {
                return false;
            }

            state.SuppressUntil = now + AuraSuppressionWindow;
            state.ReportedAttempts = 0;
            return true;
        }

        /// <summary>
        /// Group removals: when enough distinct members share an ailment removable by
        /// the same -na/Erase spell, one AoE cast clears them all. Mechanism order:
        /// Yagrush (free) -> Accession (1 stratagem charge) -> Divine Seal (WHM main
        /// 50+, 10-minute recast). While a prep JA is pending the individual casts
        /// for that spell are held; with no mechanism available they fall back to
        /// plain per-member removal.
        /// </summary>
        private void ApplyGroupRemoval(
            GameSnapshot snapshot,
            CurePleaseSettings settings,
            PlayerState pl,
            List<ActionCandidate> staged,
            List<ActionCandidate> candidates)
        {
            int min = settings.Debuffs.GroupRemovalMinCount;
            if (min < 2 || snapshot.PartyFromMonitored)
            {
                return;
            }

            const float groupAoERadius = 10f;
            bool WithinAoE(string centerName, string memberName)
            {
                if (centerName.Equals(memberName, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                PartyMemberState center = snapshot.PartyMembers.FirstOrDefault(m => m.Active
                    && m.Name.Equals(centerName, StringComparison.OrdinalIgnoreCase));
                PartyMemberState member = snapshot.PartyMembers.FirstOrDefault(m => m.Active
                    && m.Name.Equals(memberName, StringComparison.OrdinalIgnoreCase));
                return center != null && member != null && center.Zone == member.Zone
                    && _state.GetDistanceBetweenEntities((int)center.TargetIndex, (int)member.TargetIndex)
                        <= groupAoERadius;
            }

            foreach (IGrouping<string, ActionCandidate> group in staged
                .Where(c => AddendumWhiteSpells.Contains(c.ActionName))
                .GroupBy(c => c.ActionName, StringComparer.OrdinalIgnoreCase)
                .ToList())
            {
                ActionCandidate best = null;
                List<ActionCandidate> bestGroup = null;
                double bestGroupScore = double.MinValue;
                foreach (ActionCandidate possibleCenter in group)
                {
                    List<ActionCandidate> covered = group
                        .Where(c => WithinAoE(possibleCenter.TargetName, c.TargetName))
                        .ToList();
                    if (covered.Select(c => c.TargetName).Distinct(StringComparer.OrdinalIgnoreCase).Count() < min)
                    {
                        continue;
                    }

                    double groupScore = covered.Max(c => c.Score);
                    if (bestGroup == null || groupScore > bestGroupScore
                        || groupScore == bestGroupScore && covered.Count > bestGroup.Count
                        || groupScore == bestGroupScore && covered.Count == bestGroup.Count
                            && possibleCenter.Score > best.Score)
                    {
                        best = possibleCenter;
                        bestGroup = covered;
                        bestGroupScore = groupScore;
                    }
                }

                if (bestGroup == null)
                {
                    continue;
                }

                // One critical ailment in the group keeps the whole cast from waiting.
                bool minorOnly = bestGroup.All(c => c.YieldsToSeriousCure);
                bool coversDoom = bestGroup.Any(c => c.RemovalBuff == StatusEffect.Doom);

                // Yagrush: always-on Divine Veil, no JA — the plain cast is the AoE.
                if (HasYagrush(pl, settings))
                {
                    DropGroup(staged, bestGroup, best, " (AoE: Yagrush)");
                    continue;
                }

                bool hasScholar = pl.MainJob == JobScholar || pl.SubJob == JobScholar;
                if (settings.Debuffs.GroupRemovalUseAccession && hasScholar)
                {
                    if (pl.HasBuff(StatusEffect.Accession))
                    {
                        DropGroup(staged, bestGroup, best, " (Accession)");
                        continue;
                    }

                    if (RecentlyAttempted("Accession"))
                    {
                        // JA fired — hold the covered group until the buff lands.
                        staged.RemoveAll(c => bestGroup.Contains(c));
                        continue;
                    }

                    if (AccessionReady(pl))
                    {
                        staged.RemoveAll(c => bestGroup.Contains(c));
                        candidates.Add(new ActionCandidate
                        {
                            Category = ActionCategory.JobAbility,
                            Score = bestGroupScore + 5,
                            ActionName = "Accession",
                            TargetName = "<me>",
                            IsJobAbility = true,
                            PrepBuff = StatusEffect.Accession,
                            YieldsToSeriousCure = minorOnly,
                            CoversDoom = coversDoom,
                            PrepForSpell = best.ActionName,
                            Description = "Accession (before group " + best.ActionName + ")",
                        });
                        continue;
                    }

                    continue; // no charge: plain per-member removals
                }

                if (settings.Debuffs.GroupRemovalUseDivineSeal
                    && pl.MainJob == JobWhiteMage && pl.MainJobLevel >= 50
                    && !CureCriticalPending(snapshot, settings))
                {
                    if (pl.HasBuff(StatusEffect.Divine_Seal))
                    {
                        DropGroup(staged, bestGroup, best, " (Divine Seal)");
                        continue;
                    }

                    if (RecentlyAttempted("Divine Seal"))
                    {
                        // JA fired — hold the covered group until the buff lands.
                        staged.RemoveAll(c => bestGroup.Contains(c));
                        continue;
                    }

                    if (_state.HasAbility("Divine Seal")
                        && _state.GetAbilityRecast("Divine Seal") == 0)
                    {
                        staged.RemoveAll(c => bestGroup.Contains(c));
                        candidates.Add(new ActionCandidate
                        {
                            Category = ActionCategory.JobAbility,
                            Score = bestGroupScore + 5,
                            ActionName = "Divine Seal",
                            TargetName = "<me>",
                            IsJobAbility = true,
                            PrepBuff = StatusEffect.Divine_Seal,
                            YieldsToSeriousCure = minorOnly,
                            CoversDoom = coversDoom,
                            PrepForSpell = best.ActionName,
                            Description = "Divine Seal (before group " + best.ActionName + ")",
                        });
                    }
                }
            }
        }

        /// <summary>Keeps the verified AoE center and its covered group; uncovered candidates remain.</summary>
        private static void DropGroup(
            List<ActionCandidate> staged, IEnumerable<ActionCandidate> group, ActionCandidate keep, string note)
        {
            staged.RemoveAll(c => group.Contains(c));
            keep.YieldsToSeriousCure = group.All(c => c.YieldsToSeriousCure);
            keep.CoversDoom = group.Any(c => c.RemovalBuff == StatusEffect.Doom);
            keep.Description += note;
            staged.Add(keep);
        }

        /// <summary>WHM main with Yagrush equipped or in a portable container; GearSwap owns the cast-time swap.</summary>
        private bool HasYagrush(PlayerState pl, CurePleaseSettings settings)
        {
            if (!settings.Debuffs.UseYagrush || pl.MainJob != JobWhiteMage)
            {
                return false;
            }

            foreach (int id in _state.GetEquippedItemIds().Values)
            {
                if (YagrushItemIds.Contains(id))
                {
                    return true;
                }
            }

            return _state.GetOwnedItemIds().Any(id => YagrushItemIds.Contains(id));
        }

        private bool AccessionReady(PlayerState pl)
        {
            bool whiteGrimoire = pl.HasBuff(StatusEffect.Light_Arts)
                || pl.HasBuff(StatusEffect.Addendum_White);
            return whiteGrimoire
                && _state.HasAbility("Accession")
                && Stratagems.AvailableCharges(_state, pl) > 0;
        }

        /// <summary>
        /// True when the spell is Addendum: White-gated for this player: SCH main,
        /// the spell is on the BG-wiki addendum list, and the sub job does not
        /// provide it natively (SCH/WHM gets -na spells from /WHM, no addendum).
        /// </summary>
        private static bool NeedsAddendum(PlayerState pl, EliteAPI.ISpell spell)
        {
            if (pl.MainJob != JobScholar || !AddendumWhiteSpells.Contains(spell.Name[0]))
            {
                return false;
            }

            short[] levels = spell.LevelRequired;
            if (levels == null)
            {
                return true; // unreadable levels: treat as gated (a wrong cast fails in-game)
            }

            int sub = pl.SubJob;
            bool subProvides = sub >= 0 && sub < levels.Length
                && levels[sub] > 0 && levels[sub] <= pl.SubJobLevel;
            return !subProvides;
        }

        /// <summary>
        /// Divine Seal's 10-minute recast is shared between group removal and the
        /// critical-cure doubling — the life-saver wins: when a cure target is at or
        /// below the critical threshold, group removal does not spend it.
        /// </summary>
        private static bool CureCriticalPending(GameSnapshot snapshot, CurePleaseSettings settings)
        {
            if (!settings.Cures.UseDivineSeal)
            {
                return false;
            }

            byte threshold = settings.Cures.DivineSealHpBelowPercent;
            if (snapshot.Player.HPP <= threshold)
            {
                return true;
            }

            foreach (PartyMemberState member in snapshot.PartyMembers)
            {
                if (member.Active && member.CurrentHP > 0 && member.CurrentHPP <= threshold
                    && snapshot.PartyMemberSelections.IsEnabled(member.Name))
                {
                    return true;
                }
            }

            return false;
        }

        private void OfferItem(
            GameSnapshot snapshot,
            CurePleaseSettings settings,
            List<ActionCandidate> candidates,
            string itemName,
            double severity,
            string debuff,
            StatusEffect effect)
        {
            if (!RemovalItemIds.TryGetValue(itemName, out int itemId)
                || !_state.GetOwnedItemIds().Contains(itemId)
                || RemovalPending(snapshot.Player.Name, effect, itemName)
                || RemovalOnBackoff(itemName, "<me>"))
            {
                return;
            }

            candidates.Add(new ActionCandidate
            {
                Category = ActionCategory.Item,
                Score = settings.Priorities.DebuffWeight * severity,
                ActionName = itemName,
                TargetName = "<me>",
                RemovalBuff = effect,
                Description = string.Format("{0} -> <me> ({1})", itemName, debuff),
            });
        }

        private void ScanTarget(
            GameSnapshot snapshot,
            CurePleaseSettings settings,
            List<ActionCandidate> candidates,
            List<ActionCandidate> addendumBlocked,
            List<ActionCandidate> solaceBlocked,
            string targetName,
            short[] buffs,
            bool isMonitored)
        {
            PlayerState pl = snapshot.Player;
            if (!snapshot.PartyMemberSelections.IsEnabled(targetName))
            {
                return;
            }

            bool isSelf = targetName.Equals(pl.Name, StringComparison.OrdinalIgnoreCase);
            if (!isSelf && !InRemovalRange(snapshot, targetName))
            {
                return;
            }

            double priority = isMonitored ? settings.Priorities.MonitoredWeight : 1.0;

            // Sleep/Sleep2: woken by any cure landing on the target. Never on the
            // PL — a sleeping PL cannot cast (the rest of the scan is pointless
            // then too: asleep means no spells at all).
            bool sleep = HasBuff(buffs, StatusEffect.Sleep);
            bool sleep2 = HasBuff(buffs, StatusEffect.Sleep2);
            StatusEffect sleepEffect = sleep2 ? StatusEffect.Sleep2 : StatusEffect.Sleep;
            if (!sleep && !sleep2)
            {
                ObserveRemovalAbsent(targetName, StatusEffect.Sleep);
                ObserveRemovalAbsent(targetName, StatusEffect.Sleep2);
            }

            if (!isSelf
                && settings.Debuffs.WakeSleepEnabled
                && settings.Debuffs.EnabledRemovals.Contains("Sleep")
                && (sleep || sleep2))
            {
                EliteAPI.ISpell wake = SpellBook.IsCastable(_state, settings.Debuffs.WakeSleepSpell, pl.MP);
                if (wake != null && !RemovalOnBackoff(wake.Name[0], targetName)
                    && !RemovalPending(targetName, sleepEffect, wake.Name[0]))
                {
                    candidates.Add(new ActionCandidate
                    {
                        Category = ActionCategory.DebuffRemoval,
                        Score = settings.Priorities.DebuffWeight * 0.92 * priority,
                        ActionName = wake.Name[0],
                        TargetName = targetName,
                        RemovalBuff = sleepEffect,
                        Description = string.Format("{0} -> {1} (wake)", wake.Name[0], targetName),
                    });
                }
            }

            foreach (Removal removal in Removals)
            {
                if (!HasBuff(buffs, removal.Debuff))
                {
                    ObserveRemovalAbsent(targetName, removal.Debuff);
                    continue;
                }

                if (!settings.Debuffs.EnabledRemovals.Contains(SettingName(removal))
                    || RemovalPending(targetName, removal.Debuff, removal.Spell))
                {
                    continue;
                }

                // A silenced PL cannot cast Silena on themselves — the item path
                // (or another healer) covers it. Don't offer a doomed-to-fail cast.
                if (isSelf && removal.Debuff == StatusEffect.Silence)
                {
                    continue;
                }

                if (removal.Debuff == StatusEffect.Curse2
                    && (isSelf || snapshot.PartyFromMonitored || !snapshot.PartyMembers.Any(m => m.Active
                        && m.PartyIndex == 0 && m.Name.Equals(targetName, StringComparison.OrdinalIgnoreCase))))
                {
                    continue;
                }

                // Correct spell gate (legacy bug: Poisona branch checked JobChecker("Erase")).
                EliteAPI.ISpell spell = SpellBook.IsCastable(_state, removal.Spell, pl.MP);
                if (spell == null || RemovalOnBackoff(spell.Name[0], targetName))
                {
                    continue;
                }

                var candidate = new ActionCandidate
                {
                    Category = ActionCategory.DebuffRemoval,
                    Score = settings.Priorities.DebuffWeight * removal.Severity * priority,
                    ActionName = spell.Name[0],
                    TargetName = targetName,
                    RemovalBuff = removal.Debuff,
                    YieldsToSeriousCure = removal.Severity < CriticalSeverity,
                    Description = string.Format("{0} -> {1} ({2})", spell.Name[0], targetName, SettingName(removal)),
                };

                // SCH main without the sub job providing the spell: Addendum: White
                // must be up or the cast fails in-game (the resource DB lists -na
                // spells with SCH levels, so the level gate alone cannot tell).
                if (!pl.HasBuff(StatusEffect.Addendum_White) && NeedsAddendum(pl, spell))
                {
                    addendumBlocked.Add(candidate);
                    continue;
                }

                if (removal.Debuff == StatusEffect.Curse2 && !pl.HasBuff(StatusEffect.Afflatus_Solace))
                {
                    solaceBlocked.Add(candidate);
                    continue;
                }

                candidates.Add(candidate);
            }
        }

        private bool InRemovalRange(GameSnapshot snapshot, string targetName)
        {
            foreach (PartyMemberState member in snapshot.PartyMembers)
            {
                if (member.Active && member.Name.Equals(targetName, StringComparison.OrdinalIgnoreCase))
                {
                    return member.CurrentHP > 0 && member.Zone == snapshot.Player.ZoneId
                        && _state.GetEntityDistance(member.TargetIndex) <= RemovalRange;
                }
            }

            EntityInfo entity = _state.FindEntityByName(targetName);
            return entity != null && _state.GetEntityDistance((uint)entity.Index) <= RemovalRange;
        }

        private static bool HasBuff(short[] buffs, StatusEffect effect)
        {
            foreach (short buff in buffs)
            {
                if (buff == (short)effect)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
