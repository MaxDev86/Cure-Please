using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CurePlease.Core.Modules;
using CurePlease.Settings;
using FFXI.Memory;

namespace CurePlease.Core
{
    public enum ActionCategory
    {
        Cure,
        Curaga,
        DebuffRemoval,
        BuffUpkeep,
        Song,
        Geo,
        JobAbility,
        Item,
    }

    /// <summary>One action the engine could take this tick, with its computed priority.</summary>
    public sealed class ActionCandidate
    {
        public ActionCategory Category { get; set; }
        public double Score { get; set; }
        public string Description { get; set; } = string.Empty;

        /// <summary>Spell or ability name to send.</summary>
        public string ActionName { get; set; } = string.Empty;

        /// <summary>Chat-command target (&lt;me&gt;, a player name, etc.).</summary>
        public string TargetName { get; set; } = string.Empty;

        public bool IsJobAbility { get; set; }

        /// <summary>Module that offered this candidate (tagged by the engine during collection).</summary>
        public string OwnerModule { get; set; }

        /// <summary>For prep JAs: the "next spell" buff this JA grants (0 = not a prep).</summary>
        public StatusEffect PrepBuff { get; set; }

        /// <summary>For prep JAs: the spell the buff is intended for (empty = not fixed at prep time).</summary>
        public string PrepForSpell { get; set; }

        /// <summary>
        /// For prep JAs whose follow-up spell is already planned: that spell's target
        /// (null = no planned spell). The prep is dropped while that spell cannot be sent.
        /// </summary>
        public string PrepForTarget { get; set; }

        public Guid PlanId { get; set; }
        public int StepId { get; set; } = -1;
        public Guid AttemptId { get; set; }

        /// <summary>Stable entity ID for opt-in fresh pre-dispatch validation; zero disables validation.</summary>
        public uint TargetServerId { get; set; }

        /// <summary>Zone in which the target was resolved; negative disables the zone check.</summary>
        public int ExpectedZoneId { get; set; } = -1;

        /// <summary>Maximum fresh 3D target distance in yalms.</summary>
        public float MaxRangeYalms { get; set; }

        /// <summary>Resource valid-target bitmask used to verify the resolved entity category.</summary>
        public int ValidTargetsMask { get; set; }

        /// <summary>Optional related entity for module-specific dispatch correlation (GEO hate enemy, luopan, or Entrust recipient).</summary>
        public uint RelatedTargetServerId { get; set; }

        /// <summary>Display name associated with <see cref="RelatedTargetServerId"/>.</summary>
        public string RelatedTargetName { get; set; }

        /// <summary>
        /// Life-or-death candidate (single cure target or Curaga cluster covering a member at/below
        /// CureSettings.IntentEmergencyHpPercent): wins arbitration over non-emergency actions and may consume another module's
        /// claimed stratagem buff — the claim owner re-preps.
        /// </summary>
        public bool IsEmergency { get; set; }

        /// <summary>Cure covering a member at/below CureSettings.SeriousHpPercent; minor removals wait for it.</summary>
        public bool IsSeriousCure { get; set; }

        /// <summary>Minor debuff removal (or its prep JA) that waits while a serious cure is available.</summary>
        public bool YieldsToSeriousCure { get; set; }

        /// <summary>Prep JA or group cast that leads to a Doom removal, so Convert waits for it.</summary>
        public bool CoversDoom { get; set; }

        /// <summary>Convert: goes before every non-emergency action except Doom removal.</summary>
        public bool IsMpRecovery { get; set; }

        /// <summary>Debuff this action is intended to remove (0 = not a removal).</summary>
        public StatusEffect RemovalBuff { get; set; }

        /// <summary>Member whose missing buff prompted a coverage-repair cast.</summary>
        public string CoverageRepairTarget { get; set; }
    }

    /// <summary>
    /// A feature module (cures, curaga, debuffs, buff upkeep, songs, ...).
    /// Each tick it inspects the immutable snapshot and offers scored candidates.
    /// </summary>
    public interface IDecisionModule
    {
        string Name { get; }

        void AddCandidates(GameSnapshot snapshot, CurePleaseSettings settings, List<ActionCandidate> candidates);

        /// <summary>Called after arbitration selects an action but before CastingService executes it.</summary>
        void OnActionDispatched(ActionCandidate candidate)
        {
        }

        /// <summary>
        /// Called after the engine executes an action, so modules can confirm state
        /// (e.g. record a buff's landing time only when the cast actually succeeded).
        /// Default no-op for modules that do not need feedback.
        /// </summary>
        void OnActionExecuted(ActionCandidate candidate, CastResult result)
        {
        }

        /// <summary>Cancels persistent plans and prep locks on Pause/Stop/detach/settings changes.</summary>
        void OnLifecycleReset(string reason)
        {
        }

        /// <summary>
        /// Called when the player zones: all buffs/songs/luopons are gone, so modules
        /// must drop their landing timers and tracking state. Default no-op.
        /// </summary>
        void OnZoneChanged()
        {
        }
    }

    /// <summary>
    /// The single decision loop. Replaces the legacy async-void 500 ms timer and its
    /// BackgroundWorker soup: one cancellable background loop, one snapshot per tick,
    /// one scored action per tick. Priority is explicit (highest score wins) and
    /// inspectable (every decision is logged with its score).
    /// </summary>
    public sealed class Engine
    {
        private readonly GameStateService _state;
        private readonly CastingService _casting;
        private readonly SettingsService _settings;
        private readonly List<IDecisionModule> _modules = new List<IDecisionModule>();
        private readonly StratagemIntents _intents = new StratagemIntents();

        /// <summary>Auto-follow; ticked once per cycle and suspended while an action executes.</summary>
        public FollowService Follow { get; private set; }

        /// <summary>Optional addon data provider; when set, party buffs are merged into each snapshot.</summary>
        public AddonListener Addon { get; set; }

        /// <summary>Session-only per-character enable selections shared with the party UI.</summary>
        public PartyMemberSelections PartyMemberSelections { get; set; } = new PartyMemberSelections();

        /// <summary>Floor for the inter-tick delay — a faster spin only burns CPU, the snapshot can't refresh sooner.</summary>
        private const int MinTickDelayMs = 50;

        private readonly object _lifecycleGate = new object();
        private CancellationTokenSource _cts;
        private Task _loop;
        private bool _resetRequested;

        // Zone tracking: a tick that was logged in followed by LoginStatus.Loading
        // (or a zone-id change between two valid snapshots) is a zone transition.
        // _wasLoggedIn/_lastZoneId are loop-thread only; _pausedByZone is also
        // read/written from the UI thread (ResumeFromZone/Stop), hence volatile.
        private bool _wasLoggedIn;
        private int _lastZoneId = -1;
        private volatile bool _pausedByZone;
        private volatile bool _pausedByDeath;
        private CurePleaseSettings _auditedSettings;
        private CurePleaseSettings _observedSettings;
        private string _auditContextKey;
        private ActionCandidate _unresolvedEmergency;
        private bool _wasPaused;
        private bool _wasDead;
        private bool _deferredForMovement;
        private DateTime _lastMovementDeferralLogUtc = DateTime.MinValue;
        private DateTime _lastIncapacitationLogUtc = DateTime.MinValue;
        private DateTime _lastMissingCureLogUtc = DateTime.MinValue;
        private DateTime _lastCuragaDeferralLogUtc = DateTime.MinValue;
        private readonly Dictionary<string, DateTime> _targetValidationLogs =
            new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private static readonly TimeSpan TargetValidationLogInterval = TimeSpan.FromSeconds(15);
        private readonly SpellCircuitBreaker _spellCircuitBreaker = new SpellCircuitBreaker();
        private readonly StanceWatch _stances;

        public Engine(GameStateService state, CastingService casting, SettingsService settings)
        {
            _state = state;
            _casting = casting;
            _settings = settings;
            _intents.ClaimAdded += RaiseLog;
            _spellCircuitBreaker.Log += RaiseLog;
            _stances = new StanceWatch(state);
            _stances.Log += RaiseLog;
            Follow = new FollowService(state);
            Follow.Log += RaiseLog;
        }

        public bool IsRunning
        {
            get
            {
                lock (_lifecycleGate)
                {
                    return _loop != null && !_loop.IsCompleted
                        && _cts != null && !_cts.IsCancellationRequested;
                }
            }
        }

        /// <summary>Diagnostic log line for the UI (loop started, action chosen, errors).</summary>
        public event Action<string> Log;

        /// <summary>Raised just before an action is sent to the game (for the status bar).</summary>
        public event Action<ActionCandidate> ActionStarted;

        /// <summary>Raised after every executed action with its outcome, except a cancelled one.</summary>
        public event Action<CastResult> ActionExecuted;

        /// <summary>
        /// Raised when stopping cut an action short. Kept apart from <see cref="ActionExecuted"/>
        /// because its outcome in the game is not known.
        /// </summary>
        public event Action<CastResult> ActionCancelled;

        /// <summary>Raised once per tick with the snapshot (for the party UI), even when idle.</summary>
        public event Action<GameSnapshot> SnapshotReady;

        /// <summary>
        /// True when zoning latched a pause (General.PauseOnZone). Actions stay
        /// suspended after zone-in until <see cref="ResumeFromZone"/> is called.
        /// </summary>
        public bool PausedByZone => _pausedByZone;

        /// <summary>Raised when the zone-pause latch engages or clears (for the UI button).</summary>
        public event Action<bool> ZonePauseChanged;

        /// <summary>Clears the zone-pause latch; the engine resumes acting next tick.</summary>
        public void ResumeFromZone()
        {
            if (!_pausedByZone)
            {
                return;
            }

            _pausedByZone = false;
            RaiseLog("Resumed after zoning");
            ZonePauseChanged?.Invoke(false);
        }

        /// <summary>True when death latched a pause (General.PauseOnDeath); resume is manual.</summary>
        public bool PausedByDeath => _pausedByDeath;

        /// <summary>Raised when the death-pause latch engages or clears.</summary>
        public event Action<bool> DeathPauseChanged;

        /// <summary>Clears the death-pause latch; a still-dead PL pauses again on the next tick.</summary>
        public void ResumeFromDeath()
        {
            if (!_pausedByDeath)
            {
                return;
            }

            _pausedByDeath = false;
            RaiseLog("Resumed after death");
            DeathPauseChanged?.Invoke(false);
        }

        private void OnZoneTransition(CurePleaseSettings settings)
        {
            RaiseLog("Zoned — clearing buff/song tracking");
            _stances.RestartWait();
            _intents.Clear();
            _unresolvedEmergency = null;
            _spellCircuitBreaker.Reset();
            _targetValidationLogs.Clear();
            Follow.Reset();
            foreach (IDecisionModule module in _modules)
            {
                try
                {
                    module.OnZoneChanged();
                }
                catch (Exception ex)
                {
                    RaiseLog(module.Name + " zone-reset error: " + ex.GetType().Name + ": " + ex.Message);
                    _state.Logger.Error(ex, "Module {Module} OnZoneChanged failed", module.Name);
                }
            }

            if (settings.General.PauseOnZone && !_pausedByZone)
            {
                _pausedByZone = true;
                RaiseLog("Paused (zoned) — press Resume to continue");
                ZonePauseChanged?.Invoke(true);
            }
        }

        private void ResetModules(string reason)
        {
            _intents.Clear();
            _unresolvedEmergency = null;
            _spellCircuitBreaker.Reset();
            _targetValidationLogs.Clear();
            foreach (IDecisionModule module in _modules)
            {
                try
                {
                    module.OnLifecycleReset(reason);
                }
                catch (Exception ex)
                {
                    RaiseLog(module.Name + " lifecycle-reset error: " + ex.GetType().Name + ": " + ex.Message);
                    _state.Logger.Error(ex, "Module {Module} lifecycle reset failed for {Reason}", module.Name, reason);
                }
            }
        }

        public void RegisterModule(IDecisionModule module)
        {
            lock (_lifecycleGate)
            {
                if (_loop != null && !_loop.IsCompleted)
                {
                    throw new InvalidOperationException("Modules must be registered before Start().");
                }

                _modules.Add(module);
            }
        }

        public void Start()
        {
            lock (_lifecycleGate)
            {
                if (IsRunning)
                {
                    return;
                }

                CancellationTokenSource previousCts = _cts;
                Task previousLoop = _loop;
                bool chain = previousLoop != null && !previousLoop.IsCompleted;

                _cts = new CancellationTokenSource();
                CancellationToken token = _cts.Token;
                _loop = chain
                    ? ChainAfterAsync(previousLoop, previousCts, token)
                    : Task.Run(() => RunAsync(token));
                if (!chain)
                {
                    previousCts?.Dispose();
                }
            }
        }

        private async Task ChainAfterAsync(Task previousLoop, CancellationTokenSource previousCts, CancellationToken token)
        {
            try
            {
                await previousLoop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }

            previousCts?.Dispose();
            await RunAsync(token).ConfigureAwait(false);
        }

        public void Stop()
        {
            CancellationTokenSource cts;
            bool resetNow;
            lock (_lifecycleGate)
            {
                _resetRequested = true;
                cts = _cts;
                resetNow = _loop == null || _loop.IsCompleted;
            }

            cts?.Cancel();
            if (resetNow)
            {
                ResetAfterStop();
            }

            if (_pausedByZone)
            {
                _pausedByZone = false;
                ZonePauseChanged?.Invoke(false);
            }

            if (_pausedByDeath)
            {
                _pausedByDeath = false;
                DeathPauseChanged?.Invoke(false);
            }
        }

        public async Task StopAsync()
        {
            CancellationTokenSource cts;
            Task loop;
            lock (_lifecycleGate)
            {
                cts = _cts;
                loop = _loop;
            }

            Stop();
            if (loop != null)
            {
                try
                {
                    await loop.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }

            // The CTS is only safe to dispose once the loop using it has finished —
            // and only if no new loop has taken over in the meantime (a Start during
            // our await chains the old CTS's disposal onto the old loop instead).
            lock (_lifecycleGate)
            {
                if (ReferenceEquals(_cts, cts))
                {
                    _cts = null;
                    _loop = null;
                    cts?.Dispose();
                }
            }
        }

        private async Task RunAsync(CancellationToken ct)
        {
            _auditedSettings = null;
            _auditContextKey = null;
            _observedSettings = null;
            _unresolvedEmergency = null;
            _wasLoggedIn = false;
            _lastZoneId = -1;
            _wasPaused = false;
            _wasDead = false;
            _stances.Reset();

            try
            {
                RaiseLog("Engine started");

                while (!ct.IsCancellationRequested)
                {
                    int tickStart = Environment.TickCount;

                    try
                    {
                        await Tick(ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        // One bad tick must never kill the loop (legacy: unhandled = crash).
                        RaiseLog("Tick error: " + ex.GetType().Name + ": " + ex.Message);
                        _state.Logger.Error(ex, "Engine tick failed");
                    }

                    CurePleaseSettings settings = _settings.Current;
                    int elapsed = Environment.TickCount - tickStart;
                    int delay = Math.Max(MinTickDelayMs, settings.General.TickIntervalMs - elapsed);

                    try
                    {
                        await Task.Delay(delay, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
            finally
            {
                ResetAfterStop();
                RaiseLog("Engine stopped");
            }
        }

        private void ResetAfterStop()
        {
            lock (_lifecycleGate)
            {
                if (!_resetRequested)
                {
                    return;
                }

                _resetRequested = false;
            }

            ResetModules("Stop");
            Follow.Reset();
        }

        private async Task Tick(CancellationToken ct)
        {
            GameSnapshot snapshot = _state.TakeSnapshot();

            if (snapshot == null)
            {
                if (_state.PlayerDataUnavailable)
                {
                    _spellCircuitBreaker.Reset();
                    _targetValidationLogs.Clear();
                    SnapshotReady?.Invoke(null);
                    return;
                }

                // Logged-in -> Loading is the zone edge (legacy watched the same flag).
                if (_wasLoggedIn && _state.LastLoginStatus == (int)LoginStatus.Loading)
                {
                    OnZoneTransition(_settings.Current);
                }

                _wasLoggedIn = false;
                SnapshotReady?.Invoke(null);
                return;
            }

            // Belt-and-braces: a zone change without an observed Loading tick
            // (e.g. warp between two valid snapshots) still resets module state.
            if (_wasLoggedIn && _lastZoneId != -1 && snapshot.Player.ZoneId != _lastZoneId)
            {
                OnZoneTransition(_settings.Current);
            }

            _wasLoggedIn = true;
            _lastZoneId = snapshot.Player.ZoneId;
            snapshot.PartyMemberSelections = PartyMemberSelections;

            CurePleaseSettings settings = _settings.Current;
            if (_observedSettings == null)
            {
                _observedSettings = settings;
            }
            else if (!ReferenceEquals(_observedSettings, settings))
            {
                _observedSettings = settings;
                ResetModules("SettingsChanged");
            }

            AuditCapabilities(snapshot.Player, settings);

            // Merge only this instance's addon-provided party buffs. The listener is
            // shared, so pruning its table with one tab's roster would erase other tabs.
            if (Addon != null && Addon.IsRunning && settings.Addon.Enabled)
            {
                List<string> roster = new List<string>();
                foreach (PartyMemberState member in snapshot.PartyMembers)
                {
                    if (member.Active)
                    {
                        roster.Add(member.Name);
                    }
                }

                roster.Add(snapshot.Player.Name);
                TimeSpan staleAfter = TimeSpan.FromSeconds(settings.Addon.StaleSeconds);
                snapshot.PartyBuffs = Addon.GetBuffSnapshot(staleAfter, roster);
                if (!snapshot.PlayerBuffTimesAvailable)
                {
                    snapshot.PlayerBuffTimes = Addon.GetBuffTimeSnapshot(snapshot.Player.Name, staleAfter);
                }
            }

            SnapshotReady?.Invoke(snapshot);

            bool dead = snapshot.Player.HP == 0;
            if (dead && !_wasDead)
            {
                ResetModules("BRDDeath");
            }

            _wasDead = dead;
            if (dead && settings.General.PauseOnDeath && !_pausedByDeath)
            {
                _pausedByDeath = true;
                RaiseLog("PL died — actions paused; press Resume after being raised");
                DeathPauseChanged?.Invoke(true);
            }

            bool paused = settings.General.PauseActions || _pausedByZone || _pausedByDeath;
            if (paused && !_wasPaused)
            {
                ResetModules("Pause");
            }

            _wasPaused = paused;

            // Full incapacitation: no actions of any kind are possible.
            bool fullyLocked = HasAnyBuff(snapshot.Player, StatusEffect.Sleep, StatusEffect.Petrification, StatusEffect.Stun,
                    StatusEffect.Charm1, StatusEffect.Charm2, StatusEffect.Terror);

            // Follow runs every tick — including paused/locked ones, so it can stand
            // the character down the moment a gate closes. It never blocks.
            Follow.Tick(snapshot, settings, !paused && !dead && !fullyLocked,
                _casting.IsCasting || _deferredForMovement);

            _stances.Update(snapshot, settings, HeldReason(settings, fullyLocked));

            if (paused || dead || fullyLocked)
            {
                if (fullyLocked && !paused && !dead
                    && DateTime.UtcNow - _lastIncapacitationLogUtc >= TargetValidationLogInterval)
                {
                    _lastIncapacitationLogUtc = DateTime.UtcNow;
                    RaiseLog("Actions held by PL incapacitation: " + ActiveLocks(snapshot.Player)
                        + "; PL HP=" + snapshot.Player.HP + "/" + snapshot.Player.HPMax
                        + " (" + snapshot.Player.HPP + "%)");
                }

                return;
            }

            List<ActionCandidate> candidates = new List<ActionCandidate>();
            _intents.Prune(snapshot.Player.Buffs);
            foreach (IDecisionModule module in _modules)
            {
                try
                {
                    int before = candidates.Count;
                    module.AddCandidates(snapshot, settings, candidates);
                    for (int i = before; i < candidates.Count; i++)
                    {
                        candidates[i].OwnerModule = module.Name;
                        if (module.Name == "Geomancer")
                        {
                            candidates[i].AttemptId = Guid.NewGuid();
                        }
                    }
                }
                catch (Exception ex)
                {
                    RaiseLog(module.Name + " module error: " + ex.GetType().Name + ": " + ex.Message);
                    _state.Logger.Error(ex, "Module {Module} AddCandidates failed", module.Name);
                }
            }

            // A singing BRD finishes its party rotation before casting any cure,
            // including BRD/WHM and Cure-based sleep recovery.
            if (_modules.OfType<BardModule>().Any(m => m.IsPartyRotationActive))
            {
                candidates.RemoveAll(c => c.OwnerModule == "Cures" || c.OwnerModule == "Curaga"
                    || c.IsMpRecovery // needs a self-cure right after, which the rotation blocks
                    || (!c.IsJobAbility
                        && (c.ActionName.StartsWith("Cure", StringComparison.OrdinalIgnoreCase)
                            || c.ActionName.StartsWith("Cura", StringComparison.OrdinalIgnoreCase))));
            }

            // Partial incapacitation gates: silence/mute/Omerta block spells (items stay
            // usable), amnesia/impairment block job abilities.
            bool spellsLocked = HasAnyBuff(snapshot.Player, StatusEffect.Silence, StatusEffect.Mute, StatusEffect.Omerta);
            bool abilitiesLocked = HasAnyBuff(snapshot.Player, StatusEffect.Amnesia, StatusEffect.Impairment);
            if (spellsLocked || abilitiesLocked)
            {
                candidates.RemoveAll(c =>
                    (spellsLocked && (!c.IsJobAbility && c.Category != ActionCategory.Item || c.PrepForTarget != null))
                    || (abilitiesLocked && c.IsJobAbility));
            }

            // Capability is the hard stop: an unlearned/off-job action must never
            // become an in-game command error. The audit explains these at context
            // changes; the per-tick filter stays silent.
            candidates.RemoveAll(c => !CapabilityAudit.IsAvailable(_state, c, snapshot.Player));

            // Stratagem intents: a claimed "next spell" buff (Accession, Divine
            // Seal, ...) is reserved for the claiming module. Suppress other
            // modules' spells that would consume it (emergencies exempt) and
            // competing prep JAs for the same buff.
            if (_intents.Count > 0)
            {
                candidates.RemoveAll(c =>
                    !c.IsEmergency
                    && ((c.IsJobAbility && c.PrepBuff != 0 && _intents.IsHeldByOther(c.PrepBuff, c.OwnerModule))
                        || (!c.IsJobAbility && c.Category != ActionCategory.Item
                            && _intents.BlocksSpell(c.ActionName, c.OwnerModule))));
            }

            _spellCircuitBreaker.FilterCandidates(snapshot, candidates);
            TrackUnresolvedEmergency(snapshot, settings, candidates);
            LogMissingPlCure(snapshot, settings, candidates);
            if (candidates.Count == 0)
            {
                _deferredForMovement = false;
                return;
            }

            ActionCandidate best = PlActionPriority.SelectBest(settings, candidates);
            ActionCandidate deferredCuraga = candidates.FirstOrDefault(
                c => c.Category == ActionCategory.Curaga && !ReferenceEquals(c, best));
            if (best.IsEmergency && deferredCuraga != null
                && DateTime.UtcNow - _lastCuragaDeferralLogUtc >= TargetValidationLogInterval)
            {
                _lastCuragaDeferralLogUtc = DateTime.UtcNow;
                RaiseLog("Curaga candidate "
                    + (deferredCuraga.IsEmergency ? "outscored by" : "suppressed by")
                    + " an emergency action: " + deferredCuraga.Description
                    + " (score=" + deferredCuraga.Score.ToString("0.0")
                    + ", emergency=" + deferredCuraga.IsEmergency + "); selected="
                    + best.Description + " (score=" + best.Score.ToString("0.0") + ").");
            }

            bool isSpell = !best.IsJobAbility && best.Category != ActionCategory.Item;
            if (isSpell && snapshot.Player.IsMoving)
            {
                Follow.SuspendForAction();
                DateTime now = DateTime.UtcNow;
                if (now - _lastMovementDeferralLogUtc >= TimeSpan.FromSeconds(15))
                {
                    RaiseLog("Casting deferred while PL is moving: " + best.Description);
                    _lastMovementDeferralLogUtc = now;
                }

                _deferredForMovement = true;
                return;
            }

            _deferredForMovement = false;

            if (!TryValidateCandidateTarget(best, out string validationReason))
            {
                LogTargetValidationSkipped(best, validationReason);
                return;
            }

            if (!TrySelectExactEnemyTarget(best, out validationReason))
            {
                LogTargetValidationSkipped(best, validationReason);
                return;
            }

            if (best.IsEmergency)
            {
                RaiseLog("Emergency dispatch: " + best.ActionName + " -> " + best.TargetName
                    + "; PL HP=" + snapshot.Player.HP + "/" + snapshot.Player.HPMax
                    + " (" + snapshot.Player.HPP + "%), MP=" + snapshot.Player.MP
                    + "; locks=" + ActiveLocks(snapshot.Player)
                    + "; cures=" + CureReadiness(snapshot.Player, settings));
            }

            foreach (IDecisionModule module in _modules)
            {
                try
                {
                    module.OnActionDispatched(best);
                }
                catch (Exception ex)
                {
                    RaiseLog(module.Name + " dispatch error: " + ex.GetType().Name + ": " + ex.Message);
                    _state.Logger.Error(ex, "Module {Module} OnActionDispatched failed", module.Name);
                }
            }

            // Movement interrupts casts — stand still before the command goes out.
            Follow.SuspendForAction();

            ActionStarted?.Invoke(best);
            CastResult result = best.Category == ActionCategory.Item
                ? await _casting.UseItemAsync(best.ActionName, best.TargetName, ct).ConfigureAwait(false)
                : best.IsJobAbility
                    ? await _casting.JobAbilityAsync(best.ActionName, best.TargetName, ct, best.PrepBuff).ConfigureAwait(false)
                    : await _casting.CastAsync(best.ActionName,
                        RequiresExactEnemyTarget(best) ? "<t>" : best.TargetName, ct,
                        TimeSpan.FromSeconds(settings.General.CastGracePeriodSeconds)).ConfigureAwait(false);
            result.PlanId = best.PlanId;
            result.StepId = best.StepId;
            result.AttemptId = best.AttemptId;
            if (ct.IsCancellationRequested || result.Outcome == CastOutcome.Cancelled)
            {
                result.Outcome = CastOutcome.Cancelled;
                NotifyGeoCancelled(best, result);
                RaiseLog(string.Format("[{0:0.0}] {1} — {2}", best.Score, best.Description, result.Outcome));
                ActionCancelled?.Invoke(result);
                return;
            }

            RaiseLog(string.Format("[{0:0.0}] {1} — {2}{3}", best.Score, best.Description, result.Outcome,
                result.Detail.Length > 0 ? " (" + result.Detail + ")" : string.Empty));
            if (NeedsCastDiagnostics(result))
            {
                LogCastDiagnostics(snapshot, best, result);
            }

            _spellCircuitBreaker.Observe(snapshot, best, result);
            _unresolvedEmergency = result.Outcome == CastOutcome.Unknown && best.IsEmergency && !best.IsJobAbility
                ? best
                : null;

            if (result.Succeeded && best.IsJobAbility && best.PrepBuff != 0)
            {
                _intents.Add(best.PrepBuff, best.OwnerModule, best.PrepForSpell, best.Description);
            }

            _stances.OnActionExecuted(best, result);
            foreach (IDecisionModule module in _modules)
            {
                try
                {
                    module.OnActionExecuted(best, result);
                }
                catch (Exception ex)
                {
                    RaiseLog(module.Name + " feedback error: " + ex.GetType().Name + ": " + ex.Message);
                    _state.Logger.Error(ex, "Module {Module} OnActionExecuted failed", module.Name);
                }
            }

            ActionExecuted?.Invoke(result);
        }

        private static bool RequiresExactEnemyTarget(ActionCandidate candidate)
        {
            return candidate.OwnerModule == "Geomancer" && !candidate.IsJobAbility
                && candidate.Category != ActionCategory.Item && (candidate.ValidTargetsMask & 32) != 0;
        }

        private bool TrySelectExactEnemyTarget(ActionCandidate candidate, out string reason)
        {
            reason = null;
            if (!RequiresExactEnemyTarget(candidate))
            {
                return true;
            }

            if (candidate.TargetServerId == 0)
            {
                reason = "TargetSelectionMissingServerId";
                return false;
            }

            if (_state.GetCurrentTargetServerId() == candidate.TargetServerId)
            {
                return true;
            }

            EntityInfo target = _state.FindEntityByServerId(candidate.TargetServerId);
            if (target == null || target.Index <= 0)
            {
                reason = "TargetSelectionUnavailable";
                return false;
            }

            if (!_state.SetTargetByIndex(target.Index))
            {
                reason = "TargetSelectionFailed";
                return false;
            }

            if (_state.GetCurrentTargetServerId() != candidate.TargetServerId)
            {
                reason = "TargetSelectionMismatch";
                return false;
            }

            return true;
        }

        private bool TryValidateCandidateTarget(ActionCandidate candidate, out string reason)
        {
            reason = null;
            if (candidate.TargetServerId == 0)
            {
                return true;
            }

            if (candidate.MaxRangeYalms <= 0 || float.IsNaN(candidate.MaxRangeYalms)
                || float.IsInfinity(candidate.MaxRangeYalms))
            {
                reason = "InvalidTargetValidationMetadata";
                return false;
            }

            if (!_state.TryGetLocalPlayerPosition(out int zoneId, out float px, out float py, out float pz))
            {
                reason = "PlayerPositionUnavailable";
                return false;
            }

            if (candidate.ExpectedZoneId >= 0 && zoneId != candidate.ExpectedZoneId)
            {
                reason = "TargetZoneChanged";
                return false;
            }

            EntityInfo target = _state.FindEntityByServerId(candidate.TargetServerId);
            if (target == null || target.ServerId != candidate.TargetServerId)
            {
                reason = "TargetUnavailable";
                return false;
            }

            if (!IsAliveAndActive(target))
            {
                reason = "TargetNotAlive";
                return false;
            }

            if (candidate.ValidTargetsMask != 0 && !MatchesValidTargets(target, candidate.ValidTargetsMask))
            {
                reason = "TargetTypeMismatch";
                return false;
            }

            float distance = Distance3D(px, py, pz, target.X, target.Y, target.Z);
            if (float.IsNaN(distance) || float.IsInfinity(distance))
            {
                reason = "TargetPositionUnavailable";
                return false;
            }

            if (distance > candidate.MaxRangeYalms)
            {
                reason = "TargetOutOfRange (" + distance.ToString("0.0") + " > "
                    + candidate.MaxRangeYalms.ToString("0.0") + " yalms)";
                return false;
            }

            if (!candidate.IsJobAbility && candidate.Category != ActionCategory.Item
                && (candidate.ValidTargetsMask & 32) != 0
                && !candidate.TargetName.StartsWith("<", StringComparison.Ordinal))
            {
                IReadOnlyList<EntityInfo> namesakes = _state.FindEntitiesByName(candidate.TargetName);
                if (namesakes == null)
                {
                    reason = "TargetReadFailed";
                    return false;
                }

                int ambiguousCount = 0;
                foreach (EntityInfo other in namesakes)
                {
                    if (!IsAliveAndActive(other)
                        || (other.SpawnFlags & (int)EntitySpawnFlags.Monster) == 0)
                    {
                        continue;
                    }

                    float namesakeDistance = Distance3D(px, py, pz, other.X, other.Y, other.Z);
                    if (float.IsNaN(namesakeDistance) || float.IsInfinity(namesakeDistance))
                    {
                        reason = "TargetReadFailed";
                        return false;
                    }

                    if (namesakeDistance <= candidate.MaxRangeYalms)
                    {
                        ambiguousCount++;
                    }
                }

                if (ambiguousCount > 1)
                {
                    reason = "AmbiguousDuplicateEnemyName";
                    return false;
                }
            }

            return true;
        }

        private static bool IsAliveAndActive(EntityInfo entity)
        {
            return entity.HealthPercent > 0
                && entity.Status != (uint)EntityStatus.Dead
                && entity.Status != (uint)EntityStatus.DeadEngaged;
        }

        private static bool MatchesValidTargets(EntityInfo target, int validTargets)
        {
            bool monster = (target.SpawnFlags & (int)EntitySpawnFlags.Monster) != 0;
            if (monster)
            {
                return (validTargets & 32) != 0;
            }

            bool player = target.Type == (byte)EntityTypes.Player
                || (target.SpawnFlags & (int)EntitySpawnFlags.Player) != 0;
            if (player)
            {
                return (validTargets & 15) != 0;
            }

            if ((target.SpawnFlags & (int)EntitySpawnFlags.Npc) != 0)
            {
                return (validTargets & 16) != 0;
            }

            return (target.SpawnFlags & (int)EntitySpawnFlags.Object) != 0 && (validTargets & 64) != 0;
        }

        private static float Distance3D(float ax, float ay, float az, float bx, float by, float bz)
        {
            double dx = ax - bx;
            double dy = ay - by;
            double dz = az - bz;
            return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        private void LogTargetValidationSkipped(ActionCandidate candidate, string reason)
        {
            string key = candidate.ActionName + "|" + candidate.TargetName + "|" + candidate.TargetServerId + "|" + reason;
            DateTime now = DateTime.UtcNow;
            if (_targetValidationLogs.TryGetValue(key, out DateTime logged)
                && now - logged < TargetValidationLogInterval)
            {
                return;
            }

            _targetValidationLogs[key] = now;
            RaiseLog("Pre-dispatch validation skipped " + candidate.Description + ": " + reason);
        }

        private void NotifyGeoCancelled(ActionCandidate candidate, CastResult result)
        {
            if (candidate.OwnerModule != "Geomancer")
            {
                return;
            }

            foreach (IDecisionModule module in _modules)
            {
                if (module.Name != candidate.OwnerModule)
                {
                    continue;
                }

                try
                {
                    module.OnActionExecuted(candidate, result);
                }
                catch (Exception ex)
                {
                    RaiseLog(module.Name + " cancellation feedback error: " + ex.GetType().Name + ": " + ex.Message);
                    _state.Logger.Error(ex, "Module {Module} cancellation feedback failed", module.Name);
                }
            }
        }

        private static bool NeedsCastDiagnostics(CastResult result)
        {
            return result.Outcome == CastOutcome.Unknown || result.Outcome == CastOutcome.Timeout
                || result.Outcome == CastOutcome.SendFailed
                || result.Outcome == CastOutcome.NotStarted && result.ActionEventObserved;
        }

        private void LogCastDiagnostics(GameSnapshot snapshot, ActionCandidate action, CastResult result)
        {
            GameSnapshot fresh = _state.TakeSnapshot();
            if (fresh?.Player != null)
            {
                snapshot = fresh;
            }

            PlayerState pl = snapshot.Player;
            string targetName = action.TargetName == "<me>" ? pl.Name : action.TargetName;
            PartyMemberState member = snapshot.PartyMembers.FirstOrDefault(m =>
                m.Name.Equals(targetName, StringComparison.OrdinalIgnoreCase));
            bool self = targetName.Equals(pl.Name, StringComparison.OrdinalIgnoreCase);
            EntityInfo entity = self
                ? null
                : member != null
                    ? _state.FindEntityByIndex((int)member.TargetIndex)
                    : _state.FindEntityByName(targetName);
            float distance = member != null ? _state.GetEntityDistance(member.TargetIndex)
                : entity != null ? _state.GetEntityDistance((uint)entity.Index) : 0;
            string targetPosition = self
                ? ", XYZ=(" + pl.X.ToString("0.00") + ", " + pl.Y.ToString("0.00") + ", "
                    + pl.Z.ToString("0.00") + "), cached distance=0.00 yalms"
                : entity != null
                    ? ", XYZ=(" + entity.X.ToString("0.00") + ", " + entity.Y.ToString("0.00") + ", "
                        + entity.Z.ToString("0.00") + "), cached distance=" + entity.Distance.ToString("0.00") + " yalms"
                    : ", XYZ=unavailable";
            string targetState = member != null
                ? "active=" + member.Active + ", HP=" + member.CurrentHPP + "%, server id=" + member.ServerId
                    + ", entity index=" + member.EntityIndex + ", target index=" + member.TargetIndex
                    + ", zone=" + member.Zone + ", distance=" + distance.ToString("0.0") + " yalms" + targetPosition
                : entity != null
                    ? "server id=" + entity.ServerId + ", entity index=" + entity.Index + ", entity status=" + entity.Status
                        + ", distance=" + distance.ToString("0.0") + " yalms" + targetPosition
                    : self
                        ? "self server id=" + pl.ServerId + targetPosition
                        : "target not present in party/entity data";

            EliteAPI.ISpell spell = action.IsJobAbility || action.Category == ActionCategory.Item
                ? null
                : _state.FindSpell(action.ActionName);
            int resourceId = action.IsJobAbility
                ? _state.FindAbilityId(action.ActionName)
                : action.Category == ActionCategory.Item
                    ? _state.FindItemId(action.ActionName)
                    : spell != null ? spell.Index : 0;
            int recast = action.IsJobAbility
                ? _state.GetAbilityRecast(action.ActionName)
                : spell != null ? _state.GetSpellRecast(spell.Index) : 0;
            bool moving = pl.IsMoving;
            if (_state.RefreshPlayerMovement())
            {
                moving = _state.IsPlayerMoving;
            }

            TimeSpan stationaryFor = _state.StationaryFor;
            string stationary = stationaryFor == TimeSpan.MaxValue
                ? "not sampled"
                : stationaryFor.TotalSeconds.ToString("0.0") + "s";
            string addonState = Addon == null ? "not configured" : Addon.ConnectedFor(pl.Name) ? "connected" : "stale";
            DateTime? lastPacketAt = Addon?.LastPacketFor(pl.Name);
            string lastPacket = lastPacketAt.HasValue
                ? Math.Max(0, (DateTime.UtcNow - lastPacketAt.Value).TotalSeconds).ToString("0.0") + "s ago"
                : "never";
            RaiseLog("Cast diagnostics (" + result.Outcome + "): " + action.ActionName
                + " [id=" + resourceId + "] -> " + targetName
                + " [" + targetState + "]; PL server id=" + pl.ServerId + ", status=" + pl.EntityStatus
                + ", XYZ=(" + pl.X.ToString("0.00") + ", " + pl.Y.ToString("0.00") + ", " + pl.Z.ToString("0.00") + ")"
                + ", HP=" + pl.HP + "/" + pl.HPMax + ", MP=" + pl.MP + ", recast=" + recast
                + (action.IsJobAbility ? "s" : " raw") + ", moving=" + moving + ", stationary=" + stationary
                + "; command acknowledged=" + result.CommandAcknowledged
                + ", action event=" + result.ActionEventObserved
                + "; addon=" + addonState + ", last packet=" + lastPacket);
        }

        /// <summary>Why no action of any kind is possible right now, or null.</summary>
        private string HeldReason(CurePleaseSettings settings, bool fullyLocked)
        {
            if (_pausedByZone)
            {
                return "Cure Please is paused after zoning; press Resume";
            }

            if (_pausedByDeath)
            {
                return "Cure Please is paused after your healer died; press Resume";
            }

            if (settings.General.PauseActions)
            {
                return "Cure Please is paused; press Resume";
            }

            return fullyLocked ? "your healer cannot act (sleep, stun, or similar)" : null;
        }

        private static string ActiveLocks(PlayerState pl)
        {
            StatusEffect[] locks =
            {
                StatusEffect.Sleep, StatusEffect.Sleep2, StatusEffect.Petrification,
                StatusEffect.Stun, StatusEffect.Charm1, StatusEffect.Charm2, StatusEffect.Terror,
                StatusEffect.Silence, StatusEffect.Mute, StatusEffect.Omerta,
                StatusEffect.Amnesia, StatusEffect.Impairment, StatusEffect.Paralysis,
            };
            string active = string.Join(",", locks.Where(pl.HasBuff).Select(effect => effect.ToString()));
            return active.Length == 0 ? "none" : active;
        }

        private string CureReadiness(PlayerState pl, CurePleaseSettings settings)
        {
            var readiness = new List<string>();
            int count = Math.Min(SpellBook.CureTierNames.Length, settings.Cures.Tiers.Count);
            for (int i = 0; i < count; i++)
            {
                string name = SpellBook.CureTierNames[i];
                if (!settings.Cures.Tiers[i].Enabled)
                {
                    readiness.Add(name + "=disabled");
                    continue;
                }

                EliteAPI.ISpell spell = _state.FindSpell(name);
                if (spell == null)
                {
                    readiness.Add(name + "=resource missing");
                    continue;
                }

                string state = !_state.KnowsSpell(spell.Index) || !_state.MeetsSpellLevelRequirement(spell)
                    ? "unavailable"
                    : pl.MP < spell.MPCost
                        ? "MP " + pl.MP + "/" + spell.MPCost
                        : _state.GetSpellRecast(spell.Index) > 0
                            ? "recast " + _state.GetSpellRecast(spell.Index) + " raw"
                            : "ready";
                readiness.Add(name + "=" + state);
            }

            return string.Join(", ", readiness);
        }

        private void LogMissingPlCure(
            GameSnapshot snapshot, CurePleaseSettings settings, List<ActionCandidate> candidates)
        {
            PlayerState pl = snapshot.Player;
            if (!settings.Cures.Enabled || pl.HP == 0
                || DateTime.UtcNow - _lastMissingCureLogUtc < TargetValidationLogInterval)
            {
                return;
            }

            PartyMemberState self = snapshot.PartyMembers.FirstOrDefault(m => m.Active
                && m.Name.Equals(pl.Name, StringComparison.OrdinalIgnoreCase));
            if (self == null && !settings.General.EnableOutOfPartyHealing
                || self != null && !snapshot.PartyMemberSelections.IsEnabled(self.Name))
            {
                return;
            }

            bool monitored = pl.Name.Equals(snapshot.MonitoredName, StringComparison.OrdinalIgnoreCase);
            bool highPriority = settings.Priorities.HighPriorityMembers.Any(
                name => name.Equals(pl.Name, StringComparison.OrdinalIgnoreCase));
            byte threshold = self == null || monitored
                ? settings.Cures.MonitoredCurePercentage
                : highPriority ? settings.Cures.PriorityCurePercentage : settings.Cures.CurePercentage;
            if (pl.HPP > threshold)
            {
                return;
            }

            bool cureAvailable = candidates.Any(c => !c.IsJobAbility
                && (c.Category == ActionCategory.Curaga
                    || c.Category == ActionCategory.Cure
                        && (c.TargetName == "<me>"
                            || c.TargetName.Equals(pl.Name, StringComparison.OrdinalIgnoreCase))));
            if (cureAvailable)
            {
                return;
            }

            CureModule cures = _modules.OfType<CureModule>().FirstOrDefault();
            if (cures != null && cures.IsSelfCureSettling && pl.HPP > settings.Cures.IntentEmergencyHpPercent)
            {
                return; // Resolves itself within moments; not worth a line.
            }

            _lastMissingCureLogUtc = DateTime.UtcNow;
            string skipReason = cures?.SelfCureSkipReason(pl, settings);
            if (skipReason != null)
            {
                RaiseLog("PL self-cure skipped: HP=" + pl.HP + "/" + pl.HPMax
                    + " (" + pl.HPP + "%), threshold=" + threshold + "%; " + skipReason + ".");
                return;
            }

            RaiseLog("PL needs a cure but none is eligible: HP=" + pl.HP + "/" + pl.HPMax
                + " (" + pl.HPP + "%), threshold=" + threshold + "%, MP=" + pl.MP
                + "; locks=" + ActiveLocks(pl) + "; cures=" + CureReadiness(pl, settings));
        }

        private void TrackUnresolvedEmergency(
            GameSnapshot snapshot, CurePleaseSettings settings, List<ActionCandidate> candidates)
        {
            ActionCandidate pending = _unresolvedEmergency;
            if (pending == null)
            {
                return;
            }

            _unresolvedEmergency = null;
            if (candidates.Any(c => c.IsEmergency
                && c.TargetName.Equals(pending.TargetName, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            RaiseLog("Emergency cure no longer eligible: " + pending.ActionName + " -> " + pending.TargetName
                + " (" + EmergencyUnavailableReason(snapshot, settings, pending) + ")");
        }

        private string EmergencyUnavailableReason(
            GameSnapshot snapshot, CurePleaseSettings settings, ActionCandidate pending)
        {
            PlayerState pl = snapshot.Player;
            if (HasAnyBuff(pl, StatusEffect.Silence, StatusEffect.Mute, StatusEffect.Omerta))
            {
                return "PL cannot currently cast spells";
            }

            PartyMemberState member = snapshot.PartyMembers.FirstOrDefault(m =>
                m.Name.Equals(pending.TargetName, StringComparison.OrdinalIgnoreCase));
            if (member == null)
            {
                return pending.TargetName.Equals(pl.Name, StringComparison.OrdinalIgnoreCase)
                    || pending.TargetName == "<me>"
                    ? "self target is outside the party snapshot"
                    : "target is missing from the party snapshot";
            }

            if (!snapshot.PartyMemberSelections.IsEnabled(member.Name))
            {
                return "target is unchecked in the party grid";
            }

            if (!member.Active || member.CurrentHP == 0)
            {
                return "target is inactive or dead";
            }

            if (member.Zone != pl.ZoneId)
            {
                return "target is in another zone";
            }

            float distance = _state.GetEntityDistance(member.TargetIndex);
            if (!member.Name.Equals(pl.Name, StringComparison.OrdinalIgnoreCase) && distance > 21f)
            {
                return "target is out of range (" + distance.ToString("0.0") + " yalms)";
            }

            int highestCureThreshold = Math.Max(settings.Cures.CurePercentage,
                Math.Max(settings.Cures.PriorityCurePercentage, settings.Cures.MonitoredCurePercentage));
            if (member.CurrentHPP > highestCureThreshold)
            {
                return "target recovered above the cure thresholds (HP=" + member.CurrentHPP + "%)";
            }

            EliteAPI.ISpell spell = _state.FindSpell(pending.ActionName);
            if (spell == null)
            {
                return "spell resource is unavailable";
            }

            if (!_state.KnowsSpell(spell.Index) || !_state.MeetsSpellLevelRequirement(spell))
            {
                return "spell is not available to the current job";
            }

            if (pl.MP < spell.MPCost)
            {
                return "insufficient MP (" + pl.MP + "/" + spell.MPCost + ")";
            }

            int recast = _state.GetSpellRecast(spell.Index);
            return recast > 0 ? "spell is on recast (client counter " + recast + ")"
                : "no eligible candidate after state/capability filters (target HP=" + member.CurrentHPP + "%)";
        }

        private void AuditCapabilities(PlayerState player, CurePleaseSettings settings)
        {
            string contextKey = (player.Name ?? string.Empty) + "|" + player.MainJob + "|" + player.SubJob
                + "|" + player.MainJobLevel + "|" + player.SubJobLevel + "|" + player.MainJobMasterLevel;
            if (contextKey == _auditContextKey && ReferenceEquals(settings, _auditedSettings))
            {
                return;
            }

            _auditContextKey = contextKey;
            _auditedSettings = settings;

            IReadOnlyList<string> issues = CapabilityAudit.FindIssues(_state, settings, player);
            if (issues.Count == 0)
            {
                return;
            }

            RaiseLog("Capability audit: " + issues.Count + " enabled action"
                + (issues.Count == 1 ? " is" : "s are") + " unavailable in this context");
            foreach (string issue in issues)
            {
                RaiseLog("  " + issue);
            }
        }

        private static bool HasAnyBuff(PlayerState player, params FFXI.Memory.StatusEffect[] effects)
        {
            foreach (FFXI.Memory.StatusEffect effect in effects)
            {
                if (player.HasBuff(effect))
                {
                    return true;
                }
            }

            return false;
        }

        private void RaiseLog(string message)
        {
            Log?.Invoke(message);
        }
    }
}
