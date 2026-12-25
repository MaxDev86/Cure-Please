using System;
using System.Collections.Generic;
using System.Linq;
using CurePlease.Settings;
using FFXI.Memory;

namespace CurePlease.Core.Modules
{
    /// <summary>
    /// PL Buff Upkeep, v2 — PL-ONLY (docs/modules/buff-upkeep-design.md): keeps the enabled
    /// <see cref="BuffSettings.Entries"/> on the character running Cure Please.
    /// Per-member party buffs (Haste on the tank, Refresh on the mage, Accession
    /// party Protect/Shell) belong to the separate Player Buffs feature.
    ///
    /// Behavior:
    ///  - the player's own buffs are always readable, so a missing buff is recast
    ///    immediately — dispel detection for free; the entry's DurationMinutes is
    ///    only a fallback for interrupted tracking;
    ///  - timestamps record on CONFIRMED cast success (OnActionExecuted), never at
    ///    cast initiation — failed casts retry after a short backoff;
    ///  - mutually exclusive families (bar-element, bar-status, enspell, storm):
    ///    a spell is not offered while a DIFFERENT buff of the same family is up —
    ///    recasting would silently overwrite it;
    ///  - Accession (SCH main or sub, catalog-gated to the BG-wiki Accession list)
    ///    preps before the cast — the self-cast then also lands on party members in
    ///    range;
    ///  - coverage repair (needs the addon's per-member buff feed): when the PL has
    ///    a party-wide buff (-ra spell or accessioned single) but an own-party member
    ///    lacks it — out of the 10' AoE at cast time or dispelled mid-cycle — the
    ///    module recasts native -ra spells on self, patches accessioned Protect/Shell
    ///    with a plain single, or recasts bar- lines (a fresh Accession charge when
    ///    the bar is an accessioned single);
    ///  - Perpetuance (SCH main 87+, catalog-gated to spells an SCH main can cast)
    ///    preps before the cast and the landing records the extended duration
    ///    (entry minutes x the Scholar-page multiplier).
    /// </summary>
    public sealed class BuffUpkeepModule : IDecisionModule
    {
        private const byte JobScholar = 20;

        /// <summary>After a cast attempt, wait this long before offering it again.</summary>
        private static readonly TimeSpan RetryBackoff = TimeSpan.FromSeconds(15);

        /// <summary>-ra / Accession AoE radius (yalms): a missed member inside it can be re-hit by recasting the AoE.</summary>
        private const float AoERadiusYalms = 10f;

        /// <summary>Party-targeted single-cast range (yalms) for Protect/Shell coverage patches.</summary>
        private const float SinglePatchRangeYalms = 21f;

        /// <summary>Buff packets lag a fresh AoE landing — wait before judging members as missed.</summary>
        private static readonly TimeSpan CoverageSettleWindow = TimeSpan.FromSeconds(6);

        /// <summary>Single-target patch lines for the -ra staples, highest tier first.</summary>
        private static readonly string[] ProtectSingles = { "Protect V", "Protect IV", "Protect III", "Protect II", "Protect" };
        private static readonly string[] ShellSingles = { "Shell V", "Shell IV", "Shell III", "Shell II", "Shell" };

        /// <summary>How long after execution before a stratagem JA may be offered again.</summary>
        private static readonly TimeSpan JaVerifyWindow = TimeSpan.FromSeconds(10);

        private sealed class Landing
        {
            public DateTime When;
            public double Minutes;
        }

        private sealed class MemberRepair
        {
            public DateTime When;
            public int ConfirmedCasts;
        }

        private static readonly TimeSpan MemberRepairWindow = TimeSpan.FromSeconds(60);

        private readonly GameStateService _state;

        /// <summary>spell -> last confirmed landing (UTC) + the duration it was cast under.</summary>
        private readonly Dictionary<string, Landing> _lastLanded = new Dictionary<string, Landing>(StringComparer.OrdinalIgnoreCase);

        /// <summary>spell -> last attempt (UTC), any outcome.</summary>
        private readonly Dictionary<string, DateTime> _lastAttempt = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        /// <summary>spell -> duration planned at offer time (captures Perpetuance before it is consumed).</summary>
        private readonly Dictionary<string, double> _plannedDuration = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        /// <summary>JA name -> last execution time (Perpetuance verify window).</summary>
        private readonly Dictionary<string, DateTime> _jaAttempted = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        private bool _settingsRecheckPending;
        private readonly HashSet<string> _familyRechecks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, MemberRepair> _memberRepairs =
            new Dictionary<string, MemberRepair>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _repairBackoffLogged = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public event Action<string> Log;

        public BuffUpkeepModule(GameStateService state)
        {
            _state = state;
        }

        public string Name => "Buffs";

        public void OnLifecycleReset(string reason)
        {
            if (reason == "SettingsChanged")
            {
                _settingsRecheckPending = true;
                _lastAttempt.Clear();
                _memberRepairs.Clear();
                _repairBackoffLogged.Clear();
            }
        }

        /// <summary>Zoning strips every buff — drop all landing/attempt tracking.</summary>
        public void OnZoneChanged()
        {
            _lastLanded.Clear();
            _lastAttempt.Clear();
            _plannedDuration.Clear();
            _jaAttempted.Clear();
            _settingsRecheckPending = false;
            _familyRechecks.Clear();
            _memberRepairs.Clear();
            _repairBackoffLogged.Clear();
        }

        public void AddCandidates(GameSnapshot snapshot, CurePleaseSettings settings, List<ActionCandidate> candidates)
        {
            PlayerState pl = snapshot.Player;
            if (pl.HP == 0)
            {
                return;
            }

            uint spendableMp = MpReserve.SpendableForBuffs(_state, snapshot, settings);

            bool recheckAfterSettings = _settingsRecheckPending;
            _settingsRecheckPending = false;
            if (recheckAfterSettings)
            {
                _familyRechecks.Clear();
            }

            var priorityRanks = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (string spellName in settings.Buffs.PriorityOrder ?? Enumerable.Empty<string>())
            {
                if (!priorityRanks.ContainsKey(spellName))
                {
                    priorityRanks.Add(spellName, priorityRanks.Count);
                }
            }

            // Equal-scored candidates retain this order in the engine's stable score sort.
            // Unlisted entries preserve their existing catalog order below all ranked entries.
            foreach (BuffEntry entry in settings.Buffs.Entries.OrderBy(e =>
                         priorityRanks.TryGetValue(e.Spell, out int rank) ? rank : int.MaxValue))
            {
                if (!entry.Enabled)
                {
                    continue;
                }

                BuffCatalogEntry catalog = BuffCatalog.Find(entry.Spell);
                if (catalog == null)
                {
                    continue;
                }

                EliteAPI.ISpell spell = SpellBook.IsCastable(_state, entry.Spell,
                    MpReserve.RestoresPlMp(entry.Spell) ? pl.MP : spendableMp);
                if (spell == null)
                {
                    continue;
                }

                // The player's own buffs are always known: recast only when missing.
                bool present = HasBuff(pl.Buffs, catalog.BuffId);
                if (recheckAfterSettings && !present && catalog.Family != BuffFamily.None)
                {
                    _familyRechecks.Add(catalog.Spell);
                }

                // Family exclusivity normally prevents an automatic overwrite. Saving
                // settings explicitly rechecks selected missing buffs, allowing the new
                // selection to replace the old family member until the landing is observed.
                if (present)
                {
                    _familyRechecks.Remove(catalog.Spell);
                }
                else if (catalog.Family != BuffFamily.None && HasFamilyConflict(pl.Buffs, catalog)
                    && !_familyRechecks.Contains(catalog.Spell))
                {
                    continue;
                }

                // Stratagem preps: offer Accession (main or sub SCH) and/or
                // Perpetuance (SCH main 87+) first, hold the cast until the needed
                // buffs land. Accession turns the self-cast into a party-wide one
                // (10' radius, whoever is in range). Falls through to a plain cast
                // when a stratagem is unavailable.
                bool useAccession = entry.UseAccession && catalog.AccessionCompatible
                    && (pl.MainJob == JobScholar || pl.SubJob == JobScholar);
                bool usePerpetuance = entry.UsePerpetuance && catalog.PerpetuanceCompatible
                    && pl.MainJob == JobScholar && pl.MainJobLevel >= 87;

                if (present)
                {
                    // PL is covered — but a party-wide cast may have missed someone
                    // (out of range) or a member may have been dispelled mid-cycle.
                    if (settings.Buffs.CoverageRepairEnabled)
                    {
                        TryOfferCoverageRepair(snapshot, settings, catalog, useAccession, spendableMp, candidates);
                    }
                    continue;
                }

                if (_lastAttempt.TryGetValue(catalog.Spell, out DateTime attempted)
                    && DateTime.UtcNow - attempted < RetryBackoff)
                {
                    continue;
                }

                bool accessionUp = !useAccession || pl.HasBuff(StatusEffect.Accession);
                bool perpetuanceUp = !usePerpetuance || pl.HasBuff(StatusEffect.Perpetuance);

                if (!accessionUp || !perpetuanceUp)
                {
                    if ((useAccession && !accessionUp && RecentlyAttempted("Accession"))
                        || (usePerpetuance && !perpetuanceUp && RecentlyAttempted("Perpetuance")))
                    {
                        continue;
                    }

                    if (!accessionUp && StratagemReady(pl, "Accession"))
                    {
                        candidates.Add(StratagemJa(settings, "Accession", catalog.Spell));
                        continue;
                    }

                    if (accessionUp && !perpetuanceUp && StratagemReady(pl, "Perpetuance"))
                    {
                        candidates.Add(StratagemJa(settings, "Perpetuance", catalog.Spell));
                        continue;
                    }
                }

                double minutes = pl.HasBuff(StatusEffect.Perpetuance)
                    ? entry.DurationMinutes * settings.Sch.PerpetuanceMultiplier
                    : entry.DurationMinutes;
                _plannedDuration[catalog.Spell] = minutes;

                candidates.Add(new ActionCandidate
                {
                    Category = ActionCategory.BuffUpkeep,
                    Score = settings.Priorities.BuffWeight,
                    ActionName = spell.Name[0],
                    TargetName = pl.Name,
                    Description = catalog.Spell
                        + (accessionUp && useAccession ? " (Accession)" : "")
                        + (minutes > entry.DurationMinutes ? " (Perpetuance)" : ""),
                });
            }
        }

        /// <summary>
        /// Stratagem availability: Light Arts up (White Grimoire), ability known, and
        /// a charge free. Charges come from the shared stratagem timer (id 231) —
        /// the name-based recast lookup resolves to that same timer and would read
        /// "on recast" whenever charges are merely not full. Charge count uses the
        /// main OR sub SCH level; the 550 JP recharge bonus is main-job only.
        /// </summary>
        private bool StratagemReady(PlayerState pl, string stratagemName)
        {
            if (!pl.HasBuff(StatusEffect.Light_Arts) || !_state.HasAbilityForUse(stratagemName))
            {
                return false;
            }

            int schLevel = pl.MainJob == JobScholar ? pl.MainJobLevel : pl.SubJobLevel;
            int maxCharges = Stratagems.MaxChargesForLevel(schLevel);
            bool reduced = pl.MainJob == JobScholar
                && _state.GetSpentJobPoints(JobScholar) >= Stratagems.ReducedRechargeJobPoints;
            int charges = Stratagems.AvailableCharges(
                _state.GetAbilityRecastByTimerId(Stratagems.TimerId), maxCharges, reduced);

            return charges > 0;
        }

        private static ActionCandidate StratagemJa(CurePleaseSettings settings, string name, string spell)
        {
            return new ActionCandidate
            {
                Category = ActionCategory.JobAbility,
                Score = settings.Priorities.BuffWeight + 5,
                ActionName = name,
                TargetName = "<me>",
                IsJobAbility = true,
                PrepBuff = name == "Accession" ? StatusEffect.Accession : StatusEffect.Perpetuance,
                PrepForSpell = spell,
                Description = name + " (before " + spell + ")",
            };
        }

        /// <summary>
        /// Party-wide entries (-ra spells, or singles running under Accession) can
        /// miss a member — they were out of the 10' AoE at cast time, or were
        /// dispelled mid-cycle. Detects the gap from the addon's per-member buff
        /// feed and repairs it:
        ///  - native -ra lines: recast the original AoE on self, including Protectra/
        ///    Shellra whether or not their single-target rows are enabled;
        ///  - accessioned Protect/Shell singles: patch the missed member with a plain
        ///    party-targetable single, spending no additional stratagem;
        ///  - accessioned bar singles: spend another charge and recast the single;
        ///  - native AoE repair requires a missed member inside 10'; a plain single
        ///    patch can reach 21'.
        /// Alliance members are never covered: -ra/Accession only hit the own party.
        /// Without the addon there is no per-member visibility and no repair.
        /// </summary>
        private void TryOfferCoverageRepair(GameSnapshot snapshot, CurePleaseSettings settings,
            BuffCatalogEntry catalog, bool useAccession, uint spendableMp, List<ActionCandidate> candidates)
        {
            bool isRa = catalog.Group == "Protectra" || catalog.Group == "Shellra"
                || catalog.Group == "Bar-ra (element)" || catalog.Group == "Bar-ra (status)";
            if (!isRa && !useAccession)
            {
                return; // self-only buff — no party coverage to repair
            }

            if (snapshot.PartyFromMonitored)
            {
                return; // the PL cannot AoE a party they are not in
            }

            if (snapshot.PartyBuffs.Count == 0)
            {
                return; // no addon feed: members' buffs are invisible
            }

            // Settle window after a confirmed landing, and the shared per-spell
            // attempt backoff (which also covers the seconds right after the cast).
            if (_lastLanded.TryGetValue(catalog.Spell, out Landing landing)
                && DateTime.UtcNow - landing.When < CoverageSettleWindow)
            {
                return;
            }

            if (_lastAttempt.TryGetValue(catalog.Spell, out DateTime attempted)
                && DateTime.UtcNow - attempted < RetryBackoff)
            {
                return;
            }

            PlayerState pl = snapshot.Player;
            var missing = new List<KeyValuePair<PartyMemberState, float>>();
            foreach (PartyMemberState member in snapshot.PartyMembers)
            {
                if (!member.Active || member.PartyIndex != 0 || member.CurrentHP == 0
                    || !snapshot.PartyMemberSelections.IsEnabled(member.Name)
                    || member.Zone != pl.ZoneId
                    || member.Name.Equals(pl.Name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!snapshot.PartyBuffs.TryGetValue(member.Name, out short[] buffs))
                {
                    continue;
                }

                if (HasBuff(buffs, catalog.BuffId))
                {
                    ClearMemberRepair(catalog.Spell, member.Name);
                    continue;
                }

                float distance = member.TargetIndex != 0
                    ? _state.GetEntityDistance(member.TargetIndex)
                    : float.MaxValue;
                missing.Add(new KeyValuePair<PartyMemberState, float>(member, distance));
            }

            missing.RemoveAll(pair => RepairBackoffActive(catalog.Spell, pair.Key.Name));
            if (missing.Count == 0)
            {
                return;
            }

            missing.Sort((a, b) => a.Value.CompareTo(b.Value));
            string repairDetail = missing[0].Key.Name + ", " + missing[0].Value.ToString("0.0") + " yalms";

            // Accessioned Protect/Shell singles: patch the nearest missed member
            // with a plain single, spending no stratagem. Native -ra rows instead
            // recast their original AoE below, even when the singles are disabled.
            string[] patchLine = !isRa && catalog.Group == "Protect" ? ProtectSingles
                : !isRa && catalog.Group == "Shell" ? ShellSingles
                : null;
            if (patchLine != null)
            {
                EliteAPI.ISpell patch = FirstCastable(pl, patchLine);
                if (patch != null)
                {
                    if (patch.MPCost > spendableMp)
                    {
                        return; // wait for MP rather than patching with a weaker tier
                    }

                    KeyValuePair<PartyMemberState, float> nearest = missing[0];
                    if (nearest.Value <= SinglePatchRangeYalms
                        && !RecentlyAttemptedSpell(patch.Name[0]))
                    {
                        candidates.Add(new ActionCandidate
                        {
                            Category = ActionCategory.BuffUpkeep,
                            Score = settings.Priorities.BuffWeight - 1,
                            ActionName = patch.Name[0],
                            TargetName = nearest.Key.Name,
                            CoverageRepairTarget = nearest.Key.Name,
                            Description = patch.Name[0] + " → " + nearest.Key.Name
                                + " (coverage repair, " + nearest.Value.ToString("0.0") + " yalms)",
                        });
                    }

                    return; // a patch line exists: never recast the AoE for coverage
                }
            }

            // AoE recast. Needs at least one missed member inside the radius.
            if (missing[0].Value > AoERadiusYalms)
            {
                return;
            }

            if (isRa)
            {
                candidates.Add(new ActionCandidate
                {
                    Category = ActionCategory.BuffUpkeep,
                    Score = settings.Priorities.BuffWeight - 1,
                    ActionName = catalog.Spell,
                    TargetName = pl.Name,
                    CoverageRepairTarget = missing[0].Key.Name,
                    Description = catalog.Spell + " (coverage repair: " + repairDetail
                        + (missing.Count > 1 ? " +" + (missing.Count - 1) : "") + ")",
                });
                return;
            }

            // Accessioned single (e.g. a bar- spell): the repair costs another
            // stratagem charge — the single is self-only, so the AoE extension is
            // the only way to reach the missed member.
            if (!pl.HasBuff(StatusEffect.Accession))
            {
                if (!RecentlyAttempted("Accession") && StratagemReady(pl, "Accession"))
                {
                    ActionCandidate ja = StratagemJa(settings, "Accession", catalog.Spell);
                    ja.Score = settings.Priorities.BuffWeight + 4;
                    ja.Description = "Accession (coverage repair for " + catalog.Spell + ": " + repairDetail + ")";
                    candidates.Add(ja);
                }

                return;
            }

            EliteAPI.ISpell selfCast = SpellBook.IsCastable(_state, catalog.Spell, spendableMp);
            if (selfCast != null)
            {
                candidates.Add(new ActionCandidate
                {
                    Category = ActionCategory.BuffUpkeep,
                    Score = settings.Priorities.BuffWeight - 1,
                    ActionName = selfCast.Name[0],
                    TargetName = pl.Name,
                    CoverageRepairTarget = missing[0].Key.Name,
                    Description = catalog.Spell + " (Accession coverage repair: " + repairDetail + ")",
                });
            }
        }

        private EliteAPI.ISpell FirstCastable(PlayerState pl, string[] names)
        {
            foreach (string name in names)
            {
                EliteAPI.ISpell spell = SpellBook.IsCastable(_state, name, pl.MP);
                if (spell != null)
                {
                    return spell;
                }
            }

            return null;
        }

        private bool RecentlyAttemptedSpell(string spellName)
        {
            return _lastAttempt.TryGetValue(spellName, out DateTime attempted)
                && DateTime.UtcNow - attempted < RetryBackoff;
        }

        private bool RecentlyAttempted(string abilityName)
        {
            return _jaAttempted.TryGetValue(abilityName, out DateTime attempted)
                && DateTime.UtcNow - attempted < JaVerifyWindow;
        }

        private bool RepairBackoffActive(string spellName, string memberName)
        {
            string key = spellName + "|" + memberName;
            if (!_memberRepairs.TryGetValue(key, out MemberRepair repair))
            {
                return false;
            }

            if (DateTime.UtcNow - repair.When >= MemberRepairWindow)
            {
                ClearMemberRepair(spellName, memberName);
                return false;
            }

            if (repair.ConfirmedCasts < 2)
            {
                return false;
            }

            if (_repairBackoffLogged.Add(key))
            {
                Log?.Invoke("Coverage repair paused for 60s: " + spellName + " -> " + memberName
                    + " remains missing after two confirmed casts");
            }

            return true;
        }

        private void ClearMemberRepair(string spellName, string memberName)
        {
            string key = spellName + "|" + memberName;
            _memberRepairs.Remove(key);
            _repairBackoffLogged.Remove(key);
        }

        private void RecordMemberRepair(BuffCatalogEntry catalog, ActionCandidate candidate, CastResult result)
        {
            if (!result.Succeeded || string.IsNullOrEmpty(candidate.CoverageRepairTarget))
            {
                return;
            }

            string key = catalog.Spell + "|" + candidate.CoverageRepairTarget;
            if (_memberRepairs.TryGetValue(key, out MemberRepair existing)
                && DateTime.UtcNow - existing.When < MemberRepairWindow)
            {
                existing.ConfirmedCasts++;
                existing.When = DateTime.UtcNow;
                return;
            }

            _memberRepairs[key] = new MemberRepair { When = DateTime.UtcNow, ConfirmedCasts = 1 };
        }

        public void OnActionExecuted(ActionCandidate candidate, CastResult result)
        {
            if (candidate.IsJobAbility)
            {
                _jaAttempted[candidate.ActionName] = DateTime.UtcNow;
                return;
            }

            if (candidate.Category != ActionCategory.BuffUpkeep)
            {
                return;
            }

            BuffCatalogEntry catalog = BuffCatalog.Find(candidate.ActionName);
            if (catalog == null)
            {
                return;
            }

            _lastAttempt[catalog.Spell] = DateTime.UtcNow;
            RecordMemberRepair(catalog, candidate, result);

            if (result.Succeeded)
            {
                _plannedDuration.TryGetValue(catalog.Spell, out double minutes);
                _lastLanded[catalog.Spell] = new Landing
                {
                    When = DateTime.UtcNow,
                    Minutes = minutes > 0 ? minutes : catalog.DefaultMinutes,
                };
            }
        }

        /// <summary>True when a DIFFERENT buff of the same mutually exclusive family is present.</summary>
        private static bool HasFamilyConflict(short[] buffs, BuffCatalogEntry catalog)
        {
            HashSet<short> familyIds = BuffCatalog.BuffIdsOfFamily(catalog.Family);
            foreach (short id in buffs)
            {
                if (id != catalog.BuffId && familyIds.Contains(id))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasBuff(short[] buffs, short effect)
        {
            foreach (short buff in buffs)
            {
                if (buff == effect)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
