using System;
using System.Collections.Generic;
using System.Linq;
using CurePlease.Settings;
using FFXI.Memory;

namespace CurePlease.Core.Modules
{
    /// <summary>
    /// Bard song engine (docs/modules/bard-design-notes.md).
    ///
    /// Key mechanics implemented:
    ///  - Songs are tracked per recipient as ordered (name, family, landed-at, duration,
    ///    slot-source) records. Observed family counts reconcile expiry/dispel; the pure
    ///    slot planner must prove every different-song overwrite. Unknown provenance or
    ///    uncertain capacity blocks destructive maintenance rather than guessing.
    ///  - Persistent plan definitions own rebuild, maintenance, recipient recovery, and
    ///    Pianissimo continuation steps. Dispatch/execution correlation, observed JA buffs,
    ///    action3 landings, retries, and lifecycle cancellation drive the shared executor.
    ///  - Detection is presence-based, not cast-bar-based. Local exact remaining times come
    ///    from client memory with the addon 0x63 feed as fallback; other recipients use
    ///    configured landing-time estimates. Duplicate-family timers associate by expiry order.
    ///  - Real songs are capped to the available slots; Clarion enables one overflow song.
    ///    Dummies occur only in rebuild/recovery plans. Maintenance NiTro requires a full
    ///    refresh/upgrade anchor and both component abilities ready.
    ///  - Declared stage-aware instruments define GearSwap capability; an empty list reads
    ///    only the currently equipped range item. Cure-Please sends /ma and /ja, never gear
    ///    commands. Honor March requires Marsyas and Aria of Passion requires Loughnashade.
    ///  - Troubadour doubles duration. Soul Voice/Marcato duration scaling applies only to
    ///    Hymnus/Mazurka/Scherzo; Soul Voice potency upgrades suppress Marcato.
    ///  - Enemy family state persists per mob across target switches. Per-spell action3
    ///    outcomes distinguish landed, resisted, no-effect, immune, and unknown results.
    ///  - The singing BRD's cures stay suppressed until the party rotation completes.
    ///
    /// Songs the resource DB cannot resolve (Honor March without Marsyas data) are still
    /// offered, but three consecutive failures disable that song for the session.
    /// </summary>
    public sealed partial class BardModule : IDecisionModule
    {
        private const byte JobBard = 10;

        /// <summary>After a failed song cast, wait this long before offering it again.</summary>
        private static readonly TimeSpan RetryBackoff = TimeSpan.FromSeconds(15);

        /// <summary>How long to wait for a JA buff to appear before singing without it.</summary>
        private static readonly TimeSpan JaVerifyWindow = TimeSpan.FromSeconds(10);

        /// <summary>Consecutive cast failures after which a song is given up on (session).</summary>
        private const int MaxConsecutiveFailures = 3;

        private enum AbilityState
        {
            /// <summary>Buff is on the PL right now.</summary>
            Active,

            /// <summary>Off recast and known — can be offered.</summary>
            Ready,

            /// <summary>Recently executed; waiting for the buff to appear.</summary>
            PendingVerify,

            /// <summary>On recast or not learned — sing without it.</summary>
            Unavailable,
        }

        private sealed class SungSong
        {
            public string Name;
            public StatusEffect Family;
            public DateTime LandedUtc;
            public double DurationSeconds;
            public BardSlotSource SlotSource;

            /// <summary>Sung while Troubadour was up (double duration locked in).</summary>
            public bool WithTroubadour;

            /// <summary>Sung while Soul Voice was up (potency locked in; duration only for Hymnus/Mazurka/Scherzo).</summary>
            public bool WithSoulVoice;
        }

        /// <summary>Candidate context carried to OnActionExecuted (engine passes the same object back).</summary>
        private sealed class SongContext
        {
            public StatusEffect Family;
            public double DurationSeconds;
            public bool WithTroubadour;
            public bool WithSoulVoice;
            public BardSlotSource SlotSource;

            /// <summary>Enemy-song target server id (0 for party/pianissimo songs).</summary>
            public uint TargetId;
            public int SongId;
            public string TargetName;
        }

        /// <summary>One confirmed active family tier on one mob.</summary>
        private sealed class EnemySongState
        {
            public int ActiveTierSongId;
            public string SongName;
            public string MobName;
            public DateTime ExpiresUtc;
            public DateTime LastConfirmedUtc;
            public int PotencyEvidence;
        }

        /// <summary>Per-tick song availability derived from the instrument model.</summary>
        private struct SongAvailability
        {
            /// <summary>Base slots from the detected/declared instrument (2 + instrument bonus).</summary>
            public int BaseSlots;

            /// <summary>BaseSlots + 1 while Clarion Call is active.</summary>
            public int EffectiveSlots;

            public bool HonorMarch;
            public bool AriaOfPassion;
            public bool HasUnresolvedInstrument;
            public string InstrumentName;
        }

        private readonly GameStateService _state;

        /// <summary>Scope ("&lt;me&gt;" or pianissimo target name) -> ordered songs believed active.</summary>
        private readonly Dictionary<string, List<SungSong>> _sung = new Dictionary<string, List<SungSong>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Transient outcomes (rejected cast, interrupted) retry this soon — no failure strike.</summary>
        private static readonly TimeSpan TransientRetry = TimeSpan.FromSeconds(3);

        /// <summary>"song|target" -> last genuine failure, for backoff.</summary>
        private readonly Dictionary<string, DateTime> _lastAttempt = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        /// <summary>"song|target" -> last transient failure (NotStarted/Interrupted): short retry, never strikes.</summary>
        private readonly Dictionary<string, DateTime> _shortRetry = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        /// <summary>"song|target" -> consecutive failure count.</summary>
        private readonly Dictionary<string, int> _failures = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        /// <summary>JA name -> last execution time.</summary>
        private readonly Dictionary<string, DateTime> _jaAttempted = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        private readonly Dictionary<ActionCandidate, SongContext> _pending = new Dictionary<ActionCandidate, SongContext>();

        /// <summary>Confirmed active family state, retained independently for each mob.</summary>
        private readonly Dictionary<(uint MobId, StatusEffect Family), EnemySongState> _enemySongs =
            new Dictionary<(uint MobId, StatusEffect Family), EnemySongState>();

        private sealed class SongLanding
        {
            public DateTime ReceivedUtc;
            public HashSet<string> Recipients = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>Exact family/spell landings retained independently for plan verification.</summary>
        private readonly Dictionary<(StatusEffect Family, int SpellId), SongLanding> _landings =
            new Dictionary<(StatusEffect Family, int SpellId), SongLanding>();

        private readonly object _actionEventGate = new object();
        private readonly Queue<ActionLanding> _actionEvents = new Queue<ActionLanding>();
        private const int MaxActionEvents = 64;

        private readonly object _spellLandingGate = new object();
        private readonly Queue<KeyValuePair<int, SongLanding>> _spellLandingEvents =
            new Queue<KeyValuePair<int, SongLanding>>();
        private const int MaxSpellLandingEvents = 64;

        /// <summary>Family and time of the last song this module executed (correlates addon landings).</summary>
        private StatusEffect _lastSongFamily;
        private DateTime _lastSongCastUtc = DateTime.MinValue;

        /// <summary>Skip-reason dedup: reason key -> last time it was logged.</summary>
        private readonly Dictionary<string, DateTime> _skipLogged = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        private static readonly TimeSpan SkipLogInterval = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Cold-start pass state: the full song structure was lost (death/zone/full
        /// dispel) and is being rebuilt with sacrificial dummies placed per
        /// <see cref="BardSettings.DummyPlacement"/>. Cleared once every real rotation
        /// family is observed on the PL. <see cref="_coldStartDummiesDone"/> latches
        /// once all dummies were simultaneously observed — they are then retired from
        /// the rotation so the remaining real songs overwrite them (GearSwap sings
        /// dummies without the duration midcast set, so they are always the
        /// lowest-duration song on the player).
        /// </summary>
        private bool _coldStartPass;
        private bool _coldStartDummiesDone;
        private bool _delayNitroForColdStart;

        /// <summary>True while the party rotation is active; the engine suppresses this BRD's cures.</summary>
        public bool IsPartyRotationActive { get; private set; }

        /// <summary>Optional diagnostic output (why a configured song is NOT being sung). Wired by the UI.</summary>
        public event Action<string> Log;

        public BardModule(GameStateService state)
        {
            _state = state;
        }

        /// <summary>Logs a skip reason at most once per 30 s per reason — the engine ticks twice a second.</summary>
        private void LogSkip(string key, string message)
        {
            if (Log == null)
            {
                return;
            }

            if (_skipLogged.TryGetValue(key, out DateTime logged) && DateTime.UtcNow - logged < SkipLogInterval)
            {
                return;
            }

            _skipLogged[key] = DateTime.UtcNow;
            Log.Invoke(message);
        }

        public string Name => "Bard";

        /// <summary>
        /// Zoning wipes all songs (legacy: song_casting = 0 + ForceSongRecast).
        /// Clearing the tracking makes every configured song missing again, which
        /// re-engages the cold-start pass for the rebuild.
        /// </summary>
        public void OnZoneChanged()
        {
            ResetPlanExecution("Zone");
            _sung.Clear();
            _lastAttempt.Clear();
            _shortRetry.Clear();
            _failures.Clear();
            _jaAttempted.Clear();
            _pending.Clear();
            _enemySongs.Clear();
            _enemyCastHistory.Clear();
            _configuredEnemySongs.Clear();
            _recipients.Clear();
            _landings.Clear();
            _tickActionEvents = Array.Empty<ActionLanding>();
            _partyDeficitSince = DateTime.MinValue;
            lock (_actionEventGate)
            {
                _actionEvents.Clear();
            }
            lock (_spellLandingGate)
            {
                _spellLandingEvents.Clear();
            }

            _lastSongFamily = 0;
            _lastSongCastUtc = DateTime.MinValue;
            _coldStartPass = false;
            _coldStartDummiesDone = false;
            _delayNitroForColdStart = false;
            IsPartyRotationActive = false;
        }

        public void AddCandidates(GameSnapshot snapshot, CurePleaseSettings settings, List<ActionCandidate> candidates)
        {
            // One action executes per engine tick; any contexts left from the previous
            // collection belonged to candidates that were not selected.
            _pending.Clear();
            IsPartyRotationActive = false;
            _tickActionEvents = DrainActionEvents();
            DrainSpellLandings();

            BardSettings bard = settings.Bard;
            PlayerState pl = snapshot.Player;

            if (!bard.Enabled || (pl.MainJob != JobBard && pl.SubJob != JobBard))
            {
                return;
            }

            SongAvailability availability = ComputeAvailability(bard, pl);
            RefreshEnemySongCatalog(bard);
            PruneEnemySongs(snapshot);
            ProcessObservedActions(snapshot, settings);
            ReconcileRecipients(snapshot, settings, availability);
            if (TryAddPlanCandidates(snapshot, settings, availability, candidates))
            {
                return;
            }

            // Single-target top-ups and enemy debuffs interleave freely with the party
            // rotation; the engine picks one action per tick by score.
            AddPianissimoCandidates(snapshot, settings, availability, candidates);
            AddEnemySongCandidates(snapshot, settings, availability, candidates);

            List<string> rotation = BuildRotation(bard, pl, availability.EffectiveSlots, availability.InstrumentName);
            IsPartyRotationActive = _coldStartPass;
            if (rotation.Count == 0)
            {
                return;
            }

            int missingIndex;
            string refreshSong = FindNeededSong(snapshot, settings, rotation, out missingIndex);
            if (refreshSong == null)
            {
                return;
            }

            IsPartyRotationActive = true;
            bool delayNitro = _coldStartPass && _delayNitroForColdStart && !_coldStartDummiesDone;
            OfferPrepAbilities(settings, pl, candidates, missingIndex, availability.BaseSlots, refreshSong, !delayNitro);

            AbilityState nightingale = AbilityStateOf(pl, "Nightingale", StatusEffect.Nightingale);
            AbilityState troubadour = AbilityStateOf(pl, "Troubadour", StatusEffect.Troubadour);
            AbilityState soulVoice = AbilityStateOf(pl, "Soul Voice", StatusEffect.Soul_Voice);
            bool holdForJa = (bard.UseNitro && !delayNitro
                    && (nightingale == AbilityState.Ready || nightingale == AbilityState.PendingVerify
                        || troubadour == AbilityState.Ready || troubadour == AbilityState.PendingVerify))
                || (bard.UseSoulVoice
                    && (soulVoice == AbilityState.Ready || soulVoice == AbilityState.PendingVerify));

            if (!holdForJa)
            {
                OfferSong(settings, availability, rotation, missingIndex, refreshSong, pl, candidates);
            }
        }

        private void OfferSong(
            CurePleaseSettings settings,
            SongAvailability availability,
            List<string> rotation,
            int index,
            string songName,
            PlayerState pl,
            List<ActionCandidate> candidates)
        {
            BardSettings bard = settings.Bard;

            if (bard.UseClarionCall && index >= availability.BaseSlots
                && !pl.HasBuff(StatusEffect.Clarion_Call))
            {
                return; // Never overwrite a real song while the overflow slot is unavailable.
            }

            // Marcato pairing: hold the song until Marcato is up (or known unavailable).
            if (bard.UseMarcato && !pl.HasBuff(StatusEffect.Soul_Voice)
                && songName.Equals(bard.MarcatoSong?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                AbilityState marcato = AbilityStateOf(pl, "Marcato", StatusEffect.Marcato);
                if (marcato == AbilityState.Ready || marcato == AbilityState.PendingVerify)
                {
                    return;
                }
            }

            string key = songName + "|<me>";
            if (OnBackoff(key) || IsDisabled(key))
            {
                return;
            }

            if (!IsSongCastable(availability, songName, out string reason))
            {
                LogSkip("cast|" + songName, "Bard: skipping \"" + songName + "\" — " + reason);
                return;
            }

            var candidate = new ActionCandidate
            {
                Category = ActionCategory.Song,
                Score = settings.Priorities.SongWeight + (rotation.Count - index) * 0.05,
                ActionName = songName,
                TargetName = "<me>",
                Description = songName + " (song " + (index + 1) + "/" + rotation.Count + ")",
            };

            bool troubadour = pl.HasBuff(StatusEffect.Troubadour);
            bool soulVoice = pl.HasBuff(StatusEffect.Soul_Voice);
            bool marcatoActive = pl.HasBuff(StatusEffect.Marcato);
            _pending[candidate] = new SongContext
            {
                Family = FamilyOf(songName),
                DurationSeconds = EstimateSongDurationSeconds(songName, bard.BaseDurationSeconds, troubadour, soulVoice, marcatoActive),
                WithTroubadour = troubadour,
                WithSoulVoice = soulVoice,
            };

            candidates.Add(candidate);
        }

        private void OfferPrepAbilities(CurePleaseSettings settings, PlayerState pl, List<ActionCandidate> candidates,
            int missingIndex, int baseSlots, string refreshSong, bool allowNitro)
        {
            BardSettings bard = settings.Bard;
            double jaScore = settings.Priorities.SongWeight + 10;

            // Soul Voice first: it multiplies everything sung after it (Singer parity).
            if (bard.UseSoulVoice && missingIndex >= 0
                && AbilityStateOf(pl, "Soul Voice", StatusEffect.Soul_Voice) == AbilityState.Ready)
            {
                candidates.Add(Ja("Soul Voice", jaScore));
                return;
            }

            if (allowNitro && bard.UseNitro)
            {
                AbilityState nightingale = AbilityStateOf(pl, "Nightingale", StatusEffect.Nightingale);
                AbilityState troubadour = AbilityStateOf(pl, "Troubadour", StatusEffect.Troubadour);

                if (nightingale == AbilityState.Ready)
                {
                    candidates.Add(Ja("Nightingale", jaScore));
                    return;
                }

                if ((pl.HasBuff(StatusEffect.Nightingale) || nightingale == AbilityState.Unavailable)
                    && troubadour == AbilityState.Ready)
                {
                    candidates.Add(Ja("Troubadour", jaScore));
                    return;
                }

                if (nightingale == AbilityState.Unavailable)
                {
                    LogSkip("ja|Nightingale", "Bard: Nightingale unavailable (" + JaUnavailableReason("Nightingale") + ") — continuing with Troubadour alone when available");
                }
                else if (nightingale == AbilityState.Active && troubadour == AbilityState.Unavailable)
                {
                    LogSkip("ja|Troubadour", "Bard: Troubadour unavailable (" + JaUnavailableReason("Troubadour") + ") — singing without it");
                }
            }

            // Marcato is weaker than Soul Voice and does not stack with it. Otherwise
            // reserve it centrally so no Pianissimo/enemy song can consume it first.
            if (bard.UseMarcato && !pl.HasBuff(StatusEffect.Soul_Voice) && missingIndex >= 0
                && refreshSong.Equals(bard.MarcatoSong?.Trim(), StringComparison.OrdinalIgnoreCase)
                && AbilityStateOf(pl, "Marcato", StatusEffect.Marcato) == AbilityState.Ready)
            {
                ActionCandidate marcato = Ja("Marcato", jaScore);
                marcato.PrepBuff = StatusEffect.Marcato;
                marcato.PrepForSpell = refreshSong;
                candidates.Add(marcato);
                return;
            }

            // Clarion Call is only needed when the rotation overflows the instrument's slots.
            if (bard.UseClarionCall && missingIndex >= baseSlots
                && AbilityStateOf(pl, "Clarion Call", StatusEffect.Clarion_Call) == AbilityState.Ready)
            {
                candidates.Add(Ja("Clarion Call", jaScore));
                return;
            }
        }

        private string JaUnavailableReason(string abilityName)
        {
            int recast = _state.GetAbilityRecast(abilityName);
            if (recast != 0)
            {
                return "on recast (" + recast + " s)";
            }

            return _state.HasAbility(abilityName)
                ? "state temporarily unreadable"
                : "not learned at this job level" + _state.AbilityDebugProbe(abilityName);
        }

        /// <summary>
        /// Finds the first rotation song that needs (re)singing.
        /// Returns null when everything is up and fresh. A member missing the song
        /// triggers a re-sing too — AnyMemberMissingFamily applies the range gate.
        /// During a cold-start pass the walk is POSITIONAL (first rotation song not
        /// yet sung or observed this pass) so the configured order is honored exactly —
        /// observed buffs prove progress when an outcome packet was lost, and the
        /// family-deficit view would otherwise let a later same-family song jump the queue.
        /// </summary>
        private string FindNeededSong(
            GameSnapshot snapshot,
            CurePleaseSettings settings,
            List<string> rotation,
            out int missingIndex)
        {
            BardSettings bard = settings.Bard;
            PlayerState pl = snapshot.Player;

            // Group rotation songs by family, preserving order; index of first song of each group.
            List<SungSong> sung = SungFor("<me>");

            if (_coldStartPass)
            {
                var familyOrdinal = new Dictionary<StatusEffect, int>();
                for (int i = 0; i < rotation.Count; i++)
                {
                    // A session-disabled song (3 genuine failures) must not freeze the
                    // whole pass; a transient backoff still waits so the dummy contract
                    // order is preserved.
                    if (IsDisabled(rotation[i] + "|<me>"))
                    {
                        continue;
                    }

                    StatusEffect family = FamilyOf(rotation[i]);
                    int ordinal = familyOrdinal.TryGetValue(family, out int previous) ? previous + 1 : 1;
                    familyOrdinal[family] = ordinal;

                    bool tracked = false;
                    foreach (SungSong s in sung)
                    {
                        if (s.Name.Equals(rotation[i], StringComparison.OrdinalIgnoreCase))
                        {
                            tracked = true;
                            break;
                        }
                    }

                    // A confirmed landing or observed family count proves initial progress.
                    // After the dummies are complete, a tracked song whose buff was overwritten
                    // (including the reused post-Clarion dummy) must be sung again.
                    if (CountFamily(pl.Buffs, family) < ordinal && (!tracked || _coldStartDummiesDone))
                    {
                        missingIndex = i;
                        return rotation[i];
                    }
                }

                // Every pass song was sung at least once — fall through to normal
                // detection (BuildRotation clears the pass once families are observed).
            }

            for (int i = 0; i < rotation.Count; i++)
            {
                string name = rotation[i];
                StatusEffect family = FamilyOf(name);
                if (family == 0)
                {
                    continue;
                }

                int configuredCount = CountInRotation(rotation, family);
                int observed = CountFamily(pl.Buffs, family);
                TrimSungToObserved(sung, family, observed);

                if (observed < configuredCount)
                {
                    string needed = SongToResing(sung, rotation, family) ?? name;
                    if (Offerable(needed))
                    {
                        missingIndex = i;
                        return needed;
                    }

                    continue; // backed off / disabled: do not freeze the rotation behind it
                }

                // PL is covered — but an addon-visible member may have lost it.
                if (AnyMemberMissingFamily(snapshot, pl, bard, family, configuredCount))
                {
                    string needed = SongToResing(sung, rotation, family) ?? name;
                    if (Offerable(needed))
                    {
                        missingIndex = i;
                        return needed;
                    }

                    continue;
                }

                // Upgrade pass: while Soul Voice / Troubadour is up, re-sing tracked
                // rotation songs that were not sung under it (Singer's sv/nt flags).
                SungSong upgrade = NeedsUpgrade(sung, rotation, family, pl);
                if (upgrade != null && Offerable(upgrade.Name))
                {
                    missingIndex = i;
                    return upgrade.Name;
                }

                // All present: refresh the tracked song closest to expiry when inside the margin.
                SungSong expiring = EarliestExpiring(snapshot, "<me>", sung, rotation, family, bard.RefreshMarginSeconds);
                if (expiring != null && Offerable(expiring.Name))
                {
                    missingIndex = i;
                    return expiring.Name;
                }
            }

            missingIndex = -1;
            return null;
        }

        private void AddPianissimoCandidates(GameSnapshot snapshot, CurePleaseSettings settings, SongAvailability availability, List<ActionCandidate> candidates)
        {
            BardSettings bard = settings.Bard;
            PlayerState pl = snapshot.Player;
            double score = settings.Priorities.SongWeight;

            foreach (PianissimoTarget pair in bard.PianissimoTargets)
            {
                if (string.IsNullOrWhiteSpace(pair.Song) || string.IsNullOrWhiteSpace(pair.Target))
                {
                    continue;
                }

                string songName = pair.Song.Trim();
                string targetName = pair.Target.Trim();
                if (!snapshot.PartyMemberSelections.IsEnabled(targetName))
                {
                    continue;
                }

                StatusEffect family = FamilyOf(songName);
                if (family == 0)
                {
                    continue;
                }

                short[] buffs = BuffsFor(snapshot, targetName);
                if (buffs == null)
                {
                    // No buff visibility on this target (not self/monitored/own party) — skip.
                    continue;
                }

                List<SungSong> sung = SungFor(targetName);
                int observed = CountFamily(buffs, family);
                TrimSungToObserved(sung, family, observed);

                SungSong expiring = null;
                if (observed >= 1)
                {
                    expiring = EarliestExpiring(snapshot, targetName, sung, new List<string> { songName }, family, bard.RefreshMarginSeconds);
                    if (expiring == null)
                    {
                        continue; // present and fresh
                    }
                }

                if (!InRangeOf(snapshot, pl, targetName, bard.SongRangeYalms))
                {
                    continue;
                }

                if (!pl.HasBuff(StatusEffect.Pianissimo))
                {
                    if (AbilityStateOf(pl, "Pianissimo", StatusEffect.Pianissimo) == AbilityState.Ready)
                    {
                        candidates.Add(Ja("Pianissimo", score + 10));
                    }

                    continue;
                }

                string key = songName + "|" + targetName;
                if (OnBackoff(key) || IsDisabled(key))
                {
                    continue;
                }

                if (!IsSongCastable(availability, songName, out string reason))
                {
                    LogSkip("cast|" + key, "Bard: skipping \"" + songName + "\" -> " + targetName + " — " + reason);
                    continue;
                }

                var candidate = new ActionCandidate
                {
                    Category = ActionCategory.Song,
                    Score = score + 2,
                    ActionName = songName,
                    TargetName = targetName,
                    Description = songName + " -> " + targetName + " (pianissimo)",
                };

                _pending[candidate] = new SongContext
                {
                    Family = family,
                    DurationSeconds = bard.BaseDurationSeconds,
                };

                candidates.Add(candidate);
            }
        }

        /// <summary>
        /// Offensive songs on the battle target. Enemy buffs/debuffs cannot be read from
        /// memory, so tracking is a conservative timer (base durations, no gear/JA mods)
        /// reset whenever the target id changes. Instant effects (Magic Finale) have no
        /// family and are ignored here.
        /// </summary>
        private void AddEnemySongCandidates(GameSnapshot snapshot, CurePleaseSettings settings, SongAvailability availability, List<ActionCandidate> candidates)
        {
            BardSettings bard = settings.Bard;
            PlayerState pl = snapshot.Player;
            if (pl.EntityStatus != EntityStatus.Engaged || snapshot.TargetId == 0 || snapshot.TargetHpp == 0)
            {
                return;
            }

            var offeredFamilies = new HashSet<StatusEffect>();
            foreach (string configured in bard.EnemyDebuffSongs ?? new List<string>())
            {
                if (string.IsNullOrWhiteSpace(configured))
                {
                    continue;
                }

                string songName = configured.Trim();
                StatusEffect family = FamilyOf(songName);
                if (family == 0)
                {
                    LogSkip("enemyfam|" + songName, "Bard: enemy song \"" + songName + "\" has no trackable debuff (dispels like Magic Finale are unsupported) — skipping");
                    continue;
                }

                if (_enemySongs.TryGetValue((snapshot.TargetId, family), out EnemySongState state)
                    && DateTime.UtcNow < state.ExpiresUtc.AddSeconds(-10))
                {
                    continue;
                }

                int spellId = SpellIdFor(songName);
                if (spellId == 0)
                {
                    continue;
                }

                if (_enemyCastHistory.TryGetValue((snapshot.TargetId, spellId), out EnemyCastHistory history)
                    && (history.ImmuneConfirmed || DateTime.UtcNow < history.NextRetryUtc))
                {
                    continue;
                }

                string key = songName + "|" + snapshot.TargetId;
                if (IsDisabled(key))
                {
                    continue;
                }

                if (!IsSongCastable(availability, songName, out string reason))
                {
                    LogSkip("cast|" + key, "Bard: skipping \"" + songName + "\" -> " + snapshot.TargetName + " — " + reason);
                    continue;
                }

                var candidate = new ActionCandidate
                {
                    Category = ActionCategory.Song,
                    Score = settings.Priorities.SongWeight - 10,
                    ActionName = songName,
                    TargetName = "<t>",
                    Description = songName + " -> " + snapshot.TargetName + " (enemy song)",
                };

                _pending[candidate] = new SongContext
                {
                    Family = family,
                    DurationSeconds = EnemySongDurationSeconds(songName, family),
                    TargetId = snapshot.TargetId,
                    TargetName = snapshot.TargetName,
                    SongId = spellId,
                };

                if (offeredFamilies.Add(family))
                {
                    candidates.Add(candidate);
                }
            }
        }

        private static double EstimateSongDurationSeconds(
            string songName,
            double baseDuration,
            bool troubadour,
            bool soulVoice,
            bool marcato)
        {
            bool durationSong = songName.IndexOf("Hymnus", StringComparison.OrdinalIgnoreCase) >= 0
                || songName.IndexOf("Mazurka", StringComparison.OrdinalIgnoreCase) >= 0
                || songName.IndexOf("Scherzo", StringComparison.OrdinalIgnoreCase) >= 0;
            if (durationSong && soulVoice)
            {
                baseDuration *= 2;
            }
            else if (durationSong && marcato)
            {
                baseDuration *= 1.5;
            }

            return troubadour ? baseDuration * 2 : baseDuration;
        }

        /// <summary>Base (unmodified) durations; underestimates only cause an early re-sing, which is safe.</summary>
        private static double EnemySongDurationSeconds(string songName, StatusEffect family)
        {
            if (songName.IndexOf("Carnage", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return 180;
            }

            if (songName.IndexOf("Lullaby", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return songName.IndexOf("II", StringComparison.OrdinalIgnoreCase) >= 0 ? 60 : 30;
            }

            if (family == StatusEffect.Threnody)
            {
                return 60;
            }

            return 120; // Elegy (Battlefield), Nocturne, Requiem
        }

        /// <summary>Retains bounded, ordered action3 events until the plan executor reconciles them.</summary>
        public void OnActionObserved(ActionLanding action)
        {
            if (action == null)
            {
                return;
            }

            lock (_actionEventGate)
            {
                _actionEvents.Enqueue(action);
                while (_actionEvents.Count > MaxActionEvents)
                {
                    _actionEvents.Dequeue();
                }
            }
        }

        private ActionLanding[] DrainActionEvents()
        {
            lock (_actionEventGate)
            {
                ActionLanding[] events = _actionEvents.ToArray();
                _actionEvents.Clear();
                return events;
            }
        }

        /// <summary>
        /// Queues an addon-confirmed action landing (0x028). UDP callbacks only touch
        /// the bounded queue; all module state is reconciled on the engine thread.
        /// </summary>
        public void OnSpellLanded(int spellId, IReadOnlyList<string> recipientNames)
        {
            var landing = new SongLanding
            {
                ReceivedUtc = DateTime.UtcNow,
                Recipients = new HashSet<string>(recipientNames ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase),
            };
            lock (_spellLandingGate)
            {
                _spellLandingEvents.Enqueue(new KeyValuePair<int, SongLanding>(spellId, landing));
                while (_spellLandingEvents.Count > MaxSpellLandingEvents)
                {
                    _spellLandingEvents.Dequeue();
                }
            }
        }

        private void DrainSpellLandings()
        {
            KeyValuePair<int, SongLanding>[] events;
            lock (_spellLandingGate)
            {
                events = _spellLandingEvents.ToArray();
                _spellLandingEvents.Clear();
            }

            foreach (KeyValuePair<int, SongLanding> pair in events)
            {
                ApplySpellLanding(pair.Key, pair.Value);
            }
        }

        private void ApplySpellLanding(int spellId, SongLanding landing)
        {
            StatusEffect family = 0;
            foreach (KeyValuePair<ActionCandidate, SongContext> pair in _pending)
            {
                EliteAPI.ISpell spell = _state.FindSpell(pair.Key.ActionName);
                if (spell != null && spell.Index == spellId)
                {
                    family = pair.Value.Family;
                    break;
                }
            }

            if (family == 0)
            {
                if (_lastSongFamily == 0 || DateTime.UtcNow - _lastSongCastUtc > TimeSpan.FromSeconds(3))
                {
                    return;
                }

                family = _lastSongFamily;
            }

            _landings[(family, spellId)] = landing;
        }

        /// <summary>True when this exact song (or any family song when id is zero) recently landed.</summary>
        private bool RecentlyLandedOn(StatusEffect family, string memberName, int spellId = 0)
        {
            if (spellId != 0)
            {
                return _landings.TryGetValue((family, spellId), out SongLanding landing)
                    && LandingMatches(landing, memberName);
            }

            foreach (KeyValuePair<(StatusEffect Family, int SpellId), SongLanding> pair in _landings)
            {
                if (pair.Key.Family == family && LandingMatches(pair.Value, memberName))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool LandingMatches(SongLanding landing, string memberName)
        {
            return DateTime.UtcNow - landing.ReceivedUtc <= TimeSpan.FromSeconds(15)
                && landing.Recipients.Contains(memberName);
        }

        private void OnActionExecutedCore(ActionCandidate candidate, CastResult result)
        {
            if (candidate.IsJobAbility)
            {
                _jaAttempted[candidate.ActionName] = DateTime.UtcNow;
                return;
            }

            if (candidate.Category != ActionCategory.Song)
            {
                return;
            }

            SongContext ctx = _pending.TryGetValue(candidate, out SongContext c) ? c : null;
            _pending.Remove(candidate);
            bool enemy = ctx != null && ctx.TargetId != 0;
            string key = candidate.ActionName + "|" + (enemy ? ctx.TargetId.ToString() : candidate.TargetName);
            if (enemy)
            {
                RecordEnemyCastResult(candidate, ctx, result);
            }

            if (!result.Succeeded)
            {
                if (result.Outcome == CastOutcome.NotStarted || result.Outcome == CastOutcome.Interrupted
                    || result.Outcome == CastOutcome.Unknown || result.Outcome == CastOutcome.Timeout)
                {
                    // Transient: the game rejected the command, the song was interrupted,
                    // or no matching completion arrived. Live buffs/recasts reconcile
                    // an Unknown result without striking the song toward session-disable.
                    _lastAttempt.Remove(key);
                    _shortRetry[key] = DateTime.UtcNow;
                    return;
                }

                _lastAttempt[key] = DateTime.UtcNow;
                _failures[key] = (_failures.TryGetValue(key, out int f) ? f : 0) + 1;
                return;
            }

            _lastAttempt.Remove(key);
            _shortRetry.Remove(key);
            _failures.Remove(key);

            // Completion alone is not landing evidence for enemy debuffs. action3 decides
            // whether to create/replace the active family state or apply result backoff.
            if (enemy)
            {
                return;
            }

            _lastSongFamily = ctx != null ? ctx.Family : FamilyOf(candidate.ActionName);
            _lastSongCastUtc = DateTime.UtcNow;

            List<SungSong> sung = SungFor(candidate.TargetName);

            SungSong existing = null;
            foreach (SungSong s in sung)
            {
                if (s.Name.Equals(candidate.ActionName, StringComparison.OrdinalIgnoreCase))
                {
                    existing = s;
                    break;
                }
            }

            if (existing != null)
            {
                // Overwrite-same rule: re-singing refreshes that song in place.
                existing.LandedUtc = DateTime.UtcNow;
                if (ctx != null)
                {
                    existing.DurationSeconds = ctx.DurationSeconds;
                    existing.WithTroubadour = ctx.WithTroubadour;
                    existing.WithSoulVoice = ctx.WithSoulVoice;
                    existing.SlotSource = ctx.SlotSource;
                }
            }
            else
            {
                sung.Add(new SungSong
                {
                    Name = candidate.ActionName,
                    Family = ctx != null ? ctx.Family : FamilyOf(candidate.ActionName),
                    LandedUtc = DateTime.UtcNow,
                    DurationSeconds = ctx != null ? ctx.DurationSeconds : 180,
                    WithTroubadour = ctx != null && ctx.WithTroubadour,
                    WithSoulVoice = ctx != null && ctx.WithSoulVoice,
                    SlotSource = ctx != null ? ctx.SlotSource : BardSlotSource.Unknown,
                });

                // Overwrite-lowest-duration rule: the oldest estimate drops past the
                // maximum trackable set (5 song slots + 2 cold-start dummies).
                if (sung.Count > 7)
                {
                    sung.RemoveAt(0);
                }
            }
        }

        // ---------- rotation / slot model ----------

        /// <summary>
        /// Effective rotation, capped to the available slots. Cold starts use sacrificial
        /// dummies: Middle sings two real songs, fills the remaining base slots with
        /// dummies, then replaces them; a Clarion song gets one additional dummy first.
        /// First fills every base slot with dummies; a Clarion song adds a fifth dummy,
        /// then the real-song pass begins. Dummies must use the multi-song instrument and
        /// no duration gear so real songs overwrite them.
        /// </summary>
        private List<string> BuildRotation(BardSettings bard, PlayerState pl, int slots, string instrumentName)
        {
            var real = new List<string>();
            AddValid(real, bard.PartySongs);
            if (bard.UseClarionCall && !string.IsNullOrWhiteSpace(bard.ClarionSong))
            {
                AddValid(real, bard.ClarionSong);
            }

            bool clarionActive = pl.HasBuff(StatusEffect.Clarion_Call);
            int baseSlots = Math.Max(2, slots - (clarionActive ? 1 : 0));
            int maxReal = baseSlots + (bard.UseClarionCall || clarionActive ? 1 : 0);
            if (real.Count > maxReal)
            {
                LogSkip("slots", "Bard: using only the first " + maxReal + " configured party song(s); "
                    + "entries beyond the available slots will not be cast (instrument: " + instrumentName + ").");
                real.RemoveRange(maxReal, real.Count - maxReal);
            }

            var dummies = new List<string>();
            AddValid(dummies, bard.DummySongs);

            int songBuffs = CountSongBuffs(pl.Buffs);
            if (songBuffs == 0)
            {
                _coldStartPass = dummies.Count > 0 && slots > 2 && real.Count >= slots;
                _coldStartDummiesDone = false;
            }

            bool middle = !string.Equals(bard.DummyPlacement, "First", StringComparison.OrdinalIgnoreCase);
            if (_coldStartPass && !middle && real.Count > baseSlots)
            {
                if (dummies.Count < baseSlots + 1)
                {
                    middle = true;
                    LogSkip("dummy-count", "Bard: a dummies-first Clarion rebuild needs "
                        + (baseSlots + 1) + " dummy songs; using Middle placement instead.");
                }
                else if (!clarionActive
                    && AbilityStateOf(pl, "Clarion Call", StatusEffect.Clarion_Call) == AbilityState.Unavailable)
                {
                    real.RemoveRange(baseSlots, real.Count - baseSlots);
                    LogSkip("clarion-fallback", "Bard: Clarion Call unavailable — completing the "
                        + baseSlots + "-song rotation without the overflow song.");
                }
            }

            _delayNitroForColdStart = _coldStartPass && !middle;

            var rotation = new List<string>();
            var initialDummies = new List<string>();
            if (_coldStartPass)
            {
                int initialDummyCount = middle
                    ? Math.Min(dummies.Count, baseSlots - 2)
                    : Math.Min(dummies.Count, baseSlots + (real.Count > baseSlots ? 1 : 0));
                initialDummies = dummies.Take(initialDummyCount).ToList();

                if (!_coldStartDummiesDone && AllFamiliesObserved(initialDummies, pl.Buffs))
                {
                    _coldStartDummiesDone = true;
                }

                if (AllFamiliesObserved(real, pl.Buffs))
                {
                    _coldStartPass = false;
                }
            }

            if (_coldStartPass)
            {
                if (middle)
                {
                    rotation.Add(real[0]);
                    rotation.Add(real[1]);
                }

                if (!_coldStartDummiesDone)
                {
                    rotation.AddRange(initialDummies);
                }

                for (int i = middle ? 2 : 0; i < real.Count; i++)
                {
                    if (middle && i == baseSlots && _coldStartDummiesDone)
                    {
                        rotation.Add(initialDummies[0]);
                    }

                    rotation.Add(real[i]);
                }
            }
            else if (slots > real.Count)
            {
                rotation.AddRange(dummies.Take(slots - real.Count));
                rotation.AddRange(real);
            }
            else
            {
                rotation.AddRange(real);
            }

            return rotation;
        }

        /// <summary>Every song family in the list is observed on the PL at its configured count.</summary>
        private static bool AllFamiliesObserved(List<string> songs, short[] buffs)
        {
            if (songs.Count == 0)
            {
                return false;
            }

            var seen = new HashSet<StatusEffect>();
            foreach (string name in songs)
            {
                StatusEffect family = FamilyOf(name);
                if (family == 0 || !seen.Add(family))
                {
                    continue;
                }

                if (CountFamily(buffs, family) < CountInRotation(songs, family))
                {
                    return false;
                }
            }

            return true;
        }

        private static void AddValid(List<string> rotation, List<string> songs)
        {
            foreach (string song in songs)
            {
                AddValid(rotation, song);
            }
        }

        private static void AddValid(List<string> rotation, string song)
        {
            if (string.IsNullOrWhiteSpace(song))
            {
                return;
            }

            string trimmed = song.Trim();
            if (FamilyOf(trimmed) == 0)
            {
                return;
            }

            if (!rotation.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
            {
                rotation.Add(trimmed);
            }
        }

        private List<SungSong> SungFor(string scope)
        {
            if (!_sung.TryGetValue(scope, out List<SungSong> sung))
            {
                sung = new List<SungSong>();
                _sung[scope] = sung;
            }

            return sung;
        }

        /// <summary>Dispel/expiry removes the lowest-duration song: drop oldest tracked entries past the observed count.</summary>
        private static void TrimSungToObserved(List<SungSong> sung, StatusEffect family, int observed)
        {
            for (int i = sung.Count - 1; i >= 0 && CountSung(sung, family) > observed; i--)
            {
                if (sung[i].Family == family)
                {
                    sung.RemoveAt(i);
                }
            }
        }

        /// <summary>First configured family song not believed active; null when all are tracked.</summary>
        private static string SongToResing(List<SungSong> sung, List<string> rotation, StatusEffect family)
        {
            foreach (string name in rotation)
            {
                if (FamilyOf(name) != family)
                {
                    continue;
                }

                bool tracked = false;
                foreach (SungSong s in sung)
                {
                    if (s.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    {
                        tracked = true;
                        break;
                    }
                }

                if (!tracked)
                {
                    return name;
                }
            }

            return null;
        }

        /// <summary>
        /// First tracked rotation song of this family that predates the currently active
        /// Soul Voice / Troubadour buff. Duration and potency are locked in at cast time,
        /// so re-singing under the JA is a straight upgrade (overwrite-same refreshes it).
        /// </summary>
        private static SungSong NeedsUpgrade(List<SungSong> sung, List<string> rotation, StatusEffect family, PlayerState pl)
        {
            bool soulVoice = pl.HasBuff(StatusEffect.Soul_Voice);
            bool troubadour = pl.HasBuff(StatusEffect.Troubadour);
            if (!soulVoice && !troubadour)
            {
                return null;
            }

            foreach (SungSong s in sung)
            {
                if (s.Family != family || !rotation.Contains(s.Name, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                if ((soulVoice && !s.WithSoulVoice) || (troubadour && !s.WithTroubadour))
                {
                    return s;
                }
            }

            return null;
        }

        private SungSong EarliestExpiring(
            GameSnapshot snapshot,
            string scope,
            List<SungSong> sung,
            List<string> rotation,
            StatusEffect family,
            double marginSeconds)
        {
            SungSong earliest = null;
            foreach (SungSong s in sung)
            {
                if (s.Family != family || !rotation.Contains(s.Name, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                double remaining = RemainingSongSeconds(snapshot, scope, sung, s);
                if (remaining < marginSeconds && (earliest == null || remaining < RemainingSongSeconds(snapshot, scope, sung, earliest)))
                {
                    earliest = s;
                }
            }

            return earliest;
        }

        // ---------- abilities ----------

        private AbilityState AbilityStateOf(PlayerState pl, string abilityName, StatusEffect buff)
        {
            if (pl.HasBuff(buff))
            {
                return AbilityState.Active;
            }

            if (_state.GetAbilityRecast(abilityName) != 0 || !_state.HasAbility(abilityName))
            {
                return AbilityState.Unavailable;
            }

            if (_jaAttempted.TryGetValue(abilityName, out DateTime attempted)
                && DateTime.UtcNow - attempted < JaVerifyWindow)
            {
                return AbilityState.PendingVerify;
            }

            return AbilityState.Ready;
        }

        private static ActionCandidate Ja(string name, double score)
        {
            return new ActionCandidate
            {
                Category = ActionCategory.JobAbility,
                Score = score,
                ActionName = name,
                TargetName = "<me>",
                IsJobAbility = true,
                Description = name + " (bard JA)",
            };
        }

        // ---------- helpers ----------

        // Songs cost no MP — only known + recast gate them.
        private bool IsSongCastable(SongAvailability availability, string songName, out string reason)
        {
            bool instrumentGranted = songName.Equals("Honor March", StringComparison.OrdinalIgnoreCase)
                || songName.Equals("Aria of Passion", StringComparison.OrdinalIgnoreCase);

            if (songName.Equals("Honor March", StringComparison.OrdinalIgnoreCase) && !availability.HonorMarch)
            {
                reason = "requires Marsyas (not declared in settings or currently equipped)";
                return false;
            }

            if (songName.Equals("Aria of Passion", StringComparison.OrdinalIgnoreCase) && !availability.AriaOfPassion)
            {
                reason = "requires Loughnashade (not declared in settings or currently equipped)";
                return false;
            }

            EliteAPI.ISpell spell = _state.FindSpell(songName);
            if (spell == null)
            {
                // Honor March is missing from some resource DB versions (legacy special-cased
                // its recast the same way). Offer it; repeated failures disable it.
                if (instrumentGranted)
                {
                    reason = null;
                    return true;
                }

                reason = "not in the resource database (check the spelling)";
                return false;
            }

            if (!instrumentGranted)
            {
                // NB: ISpell.Index is the real spell id (known-mask/recast key); ISpell.ID is a
                // different identifier for songs (e.g. Minuet V: Index 398, ID 763).
                // Instrument-granted songs skip this: the client only "knows" Honor March /
                // Aria of Passion while Marsyas / Loughnashade is equipped, and GearSwap only
                // equips the instrument mid-cast — the mask is never set at decision time.
                // The instrument gate above already vouched for availability.
                if (!_state.KnowsSpell(spell.Index) || !_state.MeetsSpellLevelRequirement(spell))
                {
                    reason = "not learned at this job level";
                    return false;
                }
            }

            int recast = _state.GetSpellRecast(spell.Index);
            if (recast != 0)
            {
                reason = "on recast (" + recast + ")";
                return false;
            }

            reason = null;
            return true;
        }

        // ---------- instrument / slot model ----------

        /// <summary>Backward-compatible picker alias; canonical names resolve through <see cref="BardInstrumentCatalog"/>.</summary>
        public static readonly IReadOnlyList<string> KnownInstrumentNames = BardInstrumentCatalog.KnownNames;

        /// <summary>
        /// Declared instruments are the GearSwap capability contract. With no declaration,
        /// only the currently equipped instrument is used; inventory ownership does not prove
        /// that GearSwap is configured to swap it. Ambiguous legacy versions never guess slots.
        /// </summary>
        private SongAvailability ComputeAvailability(BardSettings bard, PlayerState pl)
        {
            var availability = new SongAvailability { BaseSlots = 2, InstrumentName = "none (2 slots)" };
            if (pl.MainJob != JobBard && pl.SubJob == JobBard)
            {
                availability.InstrumentName = "subjob BRD (2 slots)";
                availability.EffectiveSlots = 2;
                return availability;
            }

            if (bard.OwnedInstruments != null && bard.OwnedInstruments.Count > 0)
            {
                int bestBonus = 0;
                var matchedNames = new List<string>();
                foreach (string declared in bard.OwnedInstruments)
                {
                    string trimmed = declared?.Trim();
                    if (string.IsNullOrEmpty(trimmed))
                    {
                        continue;
                    }

                    BardInstrumentDefinition instrument = BardInstrumentCatalog.ResolveDeclared(trimmed);
                    if (instrument == null)
                    {
                        availability.HasUnresolvedInstrument = true;
                        LogSkip("instr|" + trimmed, BardInstrumentCatalog.IsAmbiguousLegacyName(trimmed)
                            ? "Bard: select the exact " + trimmed + " version in settings; multi-slot plans are disabled"
                            : "Bard: declared instrument \"" + trimmed + "\" is not known — ignored");
                        continue;
                    }

                    bestBonus = Math.Max(bestBonus, instrument.BonusSlots);
                    availability.HonorMarch |= instrument.GrantsHonorMarch;
                    availability.AriaOfPassion |= instrument.GrantsAria;
                    if (!matchedNames.Contains(instrument.Name))
                    {
                        matchedNames.Add(instrument.Name);
                    }
                }

                availability.BaseSlots = 2 + bestBonus;
                availability.InstrumentName = matchedNames.Count > 0
                    ? string.Join("+", matchedNames) + " (declared, +" + bestBonus + ")"
                    : "unresolved (2 slots)";
            }
            else
            {
                BardInstrumentDefinition equipped = BardInstrumentCatalog.ResolveItem(EquippedRangeItemId());
                if (equipped != null)
                {
                    availability.BaseSlots = 2 + equipped.BonusSlots;
                    availability.InstrumentName = equipped.Name + " (equipped, +" + equipped.BonusSlots + ")";
                    availability.HonorMarch = equipped.GrantsHonorMarch;
                    availability.AriaOfPassion = equipped.GrantsAria;
                }
            }

            availability.EffectiveSlots = availability.BaseSlots + (pl.HasBuff(StatusEffect.Clarion_Call) ? 1 : 0);
            return availability;
        }

        /// <summary>Item id in the Range equipment slot, or 0 when empty, unknown, or unreadable.</summary>
        private int EquippedRangeItemId()
        {
            IReadOnlyDictionary<int, int> equipped = _state.GetEquippedItemIds();
            return equipped.TryGetValue((int)EquipmentSlot.Range, out int id) ? id : 0;
        }

        private bool OnBackoff(string key)
        {
            if (_lastAttempt.TryGetValue(key, out DateTime attempted)
                && DateTime.UtcNow - attempted < RetryBackoff)
            {
                return true;
            }

            return _shortRetry.TryGetValue(key, out DateTime retry)
                && DateTime.UtcNow - retry < TransientRetry;
        }

        /// <summary>Not on any backoff and not session-disabled — OfferSong would accept it.</summary>
        private bool Offerable(string songName)
        {
            string key = songName + "|<me>";
            return !OnBackoff(key) && !IsDisabled(key);
        }

        private bool IsDisabled(string key)
        {
            return _failures.TryGetValue(key, out int f) && f >= MaxConsecutiveFailures;
        }

        private bool AnyMemberMissingFamily(GameSnapshot snapshot, PlayerState pl, BardSettings bard, StatusEffect family, int configuredCount)
        {
            if (snapshot.PartyFromMonitored)
            {
                return false;
            }

            foreach (PartyMemberState member in snapshot.PartyMembers)
            {
                if (!member.Active || member.CurrentHP == 0 || member.Zone != pl.ZoneId
                    || !snapshot.PartyMemberSelections.IsEnabled(member.Name))
                {
                    continue;
                }

                short[] buffs = BuffsFor(snapshot, member.Name);
                if (buffs == null || CountFamily(buffs, family) >= configuredCount)
                {
                    continue;
                }

                // The addon may have confirmed a landing whose buff packet hasn't arrived yet.
                if (RecentlyLandedOn(family, member.Name))
                {
                    continue;
                }

                if (_state.GetEntityDistance(member.TargetIndex) <= bard.SongRangeYalms)
                {
                    return true;
                }
            }

            return false;
        }

        private bool InRangeOf(GameSnapshot snapshot, PlayerState pl, string targetName, double range)
        {
            if (targetName.Equals(pl.Name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            foreach (PartyMemberState member in snapshot.PartyMembers)
            {
                if (member.Active && member.Name.Equals(targetName, StringComparison.OrdinalIgnoreCase))
                {
                    return member.Zone == pl.ZoneId && _state.GetEntityDistance(member.TargetIndex) <= range;
                }
            }

            // An out-of-party monitored character has no verified party-entity distance.
            return false;
        }

        private static short[] BuffsFor(GameSnapshot snapshot, string name)
        {
            if (name.Equals(snapshot.Player.Name, StringComparison.OrdinalIgnoreCase))
            {
                return snapshot.Player.Buffs;
            }

            if (!string.IsNullOrEmpty(snapshot.MonitoredName)
                && name.Equals(snapshot.MonitoredName, StringComparison.OrdinalIgnoreCase))
            {
                return snapshot.MonitoredBuffs;
            }

            return snapshot.PartyBuffs.TryGetValue(name, out short[] buffs) ? buffs : null;
        }

        private static int CountFamily(short[] buffs, StatusEffect family)
        {
            int count = 0;
            foreach (short buff in buffs)
            {
                if (buff == (short)family)
                {
                    count++;
                }
            }

            return count;
        }

        private static int CountSung(List<SungSong> sung, StatusEffect family)
        {
            int count = 0;
            foreach (SungSong s in sung)
            {
                if (s.Family == family)
                {
                    count++;
                }
            }

            return count;
        }

        private static int CountInRotation(List<string> rotation, StatusEffect family)
        {
            int count = 0;
            foreach (string name in rotation)
            {
                if (FamilyOf(name) == family)
                {
                    count++;
                }
            }

            return count;
        }

        private static int CountSongBuffs(short[] buffs)
        {
            int count = 0;
            foreach (short buff in buffs)
            {
                if (buff >= 192 && buff <= 222)
                {
                    count++;
                }
            }

            return count;
        }

        private static readonly (string Keyword, StatusEffect Family)[] Families =
        {
            ("Requiem", StatusEffect.Requiem),
            ("Lullaby", StatusEffect.Lullaby),
            ("Elegy", StatusEffect.Elegy),
            ("Nocturne", StatusEffect.Nocturne),
            ("Aria", StatusEffect.Aria),
            ("Paeon", StatusEffect.Paeon),
            ("Ballad", StatusEffect.Ballad),
            ("Minne", StatusEffect.Minne),
            ("Minuet", StatusEffect.Minuet),
            ("Madrigal", StatusEffect.Madrigal),
            ("Prelude", StatusEffect.Prelude),
            ("Mambo", StatusEffect.Mambo),
            ("March", StatusEffect.March),
            ("Etude", StatusEffect.Etude),
            ("Carol", StatusEffect.Carol),
            ("Threnody", StatusEffect.Threnody),
            ("Hymnus", StatusEffect.Hymnus),
            ("Mazurka", StatusEffect.Mazurka),
            ("Sirvente", StatusEffect.Sirvente),
            ("Dirge", StatusEffect.Dirge),
            ("Scherzo", StatusEffect.Scherzo),
        };

        /// <summary>Song buff family for a song name (e.g. "Valor Minuet V" -> Minuet). 0 when not a song.</summary>
        public static StatusEffect FamilyOf(string songName)
        {
            if (string.IsNullOrWhiteSpace(songName))
            {
                return 0;
            }

            foreach ((string keyword, StatusEffect family) in Families)
            {
                if (songName.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return family;
                }
            }

            return 0;
        }
    }
}
