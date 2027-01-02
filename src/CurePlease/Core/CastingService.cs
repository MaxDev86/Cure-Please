using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace CurePlease.Core
{
    public enum CastOutcome
    {
        /// <summary>The addon reported the completed action packet.</summary>
        Success,

        /// <summary>The addon reported an interrupt (movement, stun, etc.).</summary>
        Interrupted,

        /// <summary>The addon reported a reject with no subsequent finish (recast, no MP, invalid target, silence).</summary>
        NotStarted,

        /// <summary>No action-packet outcome arrived within the maximum wait.</summary>
        Timeout,

        /// <summary>No completion arrived; live buffs and recasts must reconcile the result.</summary>
        Unknown,

        /// <summary>Command could not be sent (detached / connection lost).</summary>
        SendFailed,

        /// <summary>Caller cancelled.</summary>
        Cancelled,
    }

    public sealed class CastResult
    {
        public CastOutcome Outcome { get; set; }
        public string SpellName { get; set; } = string.Empty;
        public string TargetName { get; set; } = string.Empty;
        public TimeSpan Elapsed { get; set; }
        public string[] Recipients { get; set; } = Array.Empty<string>();
        public Guid PlanId { get; set; }
        public int StepId { get; set; } = -1;
        public Guid AttemptId { get; set; }

        /// <summary>Lowest valid max-HP value observed while the spell command was in flight.</summary>
        public uint MinimumObservedHpMax { get; set; }

        /// <summary>Diagnostic context for a failed outcome (why the watcher decided), empty on success.</summary>
        public string Detail { get; set; } = string.Empty;

        /// <summary>Windower observed the outgoing command; this does not prove execution.</summary>
        public bool CommandAcknowledged { get; set; }

        /// <summary>A matching action or rejection event arrived for this command.</summary>
        public bool ActionEventObserved { get; set; }

        public bool Succeeded => Outcome == CastOutcome.Success;

        public override string ToString()
        {
            string s = Outcome + ": " + SpellName + " -> " + TargetName + " (" + Elapsed.TotalSeconds.ToString("0.0") + "s)";
            return Detail.Length > 0 ? s + " [" + Detail + "]" : s;
        }
    }

    /// <summary>
    /// Awaitable casting state machine. Replaces the legacy CastingBackground_Check
    /// bool + ProtectCasting BackgroundWorker pair, which could deadlock the bot
    /// forever if the worker faulted. Every path through here releases the cast
    /// slot — there is no state in which the engine stays locked.
    /// </summary>
    public sealed class CastingService
    {
        private readonly GameStateService _state;

        /// <summary>Guarantees one cast in flight; released in finally on every path.</summary>
        private readonly SemaphoreSlim _castSlot = new SemaphoreSlim(1, 1);

        private static readonly TimeSpan MaxCastDuration = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan NoStartTimeout = TimeSpan.FromSeconds(4);
        private static readonly TimeSpan CompletionPacketAllowance = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan FailureRecovery = TimeSpan.FromMilliseconds(2200);

        /// <summary>Used only when the caller gives no delay. The engine passes General.CastGracePeriodSeconds.</summary>
        private static readonly TimeSpan SettleDelay = TimeSpan.FromMilliseconds(400);

        /// <summary>
        /// How long the player must stand still before a cast is sent. The client
        /// stops rendering movement immediately, but the server (~Japan RTT) still
        /// considers the character mid-step for a few hundred ms, so casting the
        /// instant movement stops gets the cast eaten server-side.
        /// </summary>
        private static readonly TimeSpan StationarySettle = TimeSpan.FromMilliseconds(500);

        /// <summary>Max time to wait for the player to stop moving before giving up the cast.</summary>
        private static readonly TimeSpan StationaryWindow = TimeSpan.FromSeconds(3);

        /// <summary>
        /// GearSwap duplicate commands can produce a blocked report immediately before
        /// the real cast starts or finishes. Allow either packet this long to disprove
        /// the reject before declaring NotStarted; no cast-bar input is consulted.
        /// </summary>
        private static readonly TimeSpan BlockedGrace = TimeSpan.FromMilliseconds(1500);

        private const int MaxQueuedAddonEvents = 64;

        private struct AddonCastEvent
        {
            public CastEventKind Kind;
            public int SpellId;
            public int Category;
            public int ActionParam;
            public string Reason;
        }

        private struct AddonCommandAcknowledgment
        {
            public string Kind;
            public string ActionName;
        }

        private readonly object _addonCastEventGate = new object();
        private readonly System.Collections.Generic.Queue<AddonCastEvent>
            _addonCastEvents = new System.Collections.Generic.Queue<AddonCastEvent>();
        private CastEventKind _lastDetailedKind;
        private DateTime _lastDetailedEventUtc = DateTime.MinValue;

        private readonly object _actionCompletionGate = new object();
        private readonly System.Collections.Generic.Queue<System.Collections.Generic.KeyValuePair<int, int>>
            _actionCompletions = new System.Collections.Generic.Queue<System.Collections.Generic.KeyValuePair<int, int>>();

        private readonly object _commandAcknowledgmentGate = new object();
        private readonly System.Collections.Generic.Queue<AddonCommandAcknowledgment>
            _commandAcknowledgments = new System.Collections.Generic.Queue<AddonCommandAcknowledgment>();

        public CastingService(GameStateService state)
        {
            _state = state;
        }

        /// <summary>Feeds an ordered addon event into the single cast watcher.</summary>
        public void NotifyCastEvent(
            CastEventKind kind, int spellId = 0, int category = 0, int actionParam = 0, string reason = null)
        {
            lock (_addonCastEventGate)
            {
                DateTime now = DateTime.UtcNow;
                if (spellId != 0)
                {
                    _lastDetailedKind = kind;
                    _lastDetailedEventUtc = now;
                }
                else if ((kind == CastEventKind.Finished || kind == CastEventKind.Interrupted)
                    && _lastDetailedKind == kind && now - _lastDetailedEventUtc < TimeSpan.FromMilliseconds(500))
                {
                    return; // Old addons send casting2 immediately after the equivalent casting3 event.
                }

                _addonCastEvents.Enqueue(new AddonCastEvent
                {
                    Kind = kind, SpellId = spellId, Category = category, ActionParam = actionParam, Reason = reason,
                });
                while (_addonCastEvents.Count > MaxQueuedAddonEvents)
                {
                    _addonCastEvents.Dequeue();
                }
            }
        }

        public void NotifyCommandRejected(string reason)
        {
            CastEventKind kind = string.Equals(reason, "interrupted", StringComparison.OrdinalIgnoreCase)
                ? CastEventKind.Interrupted
                : CastEventKind.Rejected;
            NotifyCastEvent(kind, reason: reason);
        }

        /// <summary>Feeds Windower's outgoing-command acknowledgment into the active watcher.</summary>
        public void NotifyCommandAcknowledged(string kind, string actionName)
        {
            if (string.IsNullOrEmpty(kind) || string.IsNullOrEmpty(actionName))
            {
                return;
            }

            lock (_commandAcknowledgmentGate)
            {
                _commandAcknowledgments.Enqueue(new AddonCommandAcknowledgment { Kind = kind, ActionName = actionName });
                while (_commandAcknowledgments.Count > MaxQueuedAddonEvents)
                {
                    _commandAcknowledgments.Dequeue();
                }
            }
        }

        /// <summary>Feeds an item/ability action packet, keyed by action category and resource id.</summary>
        public void NotifyActionCompleted(int category, int actionId)
        {
            lock (_actionCompletionGate)
            {
                _actionCompletions.Enqueue(new System.Collections.Generic.KeyValuePair<int, int>(category, actionId));
                while (_actionCompletions.Count > MaxQueuedAddonEvents)
                {
                    _actionCompletions.Dequeue();
                }
            }
        }

        private CastEventKind? TakeAddonEvent(out AddonCastEvent castEvent)
        {
            lock (_addonCastEventGate)
            {
                if (_addonCastEvents.Count == 0)
                {
                    castEvent = default;
                    return null;
                }

                castEvent = _addonCastEvents.Dequeue();
                return castEvent.Kind;
            }
        }

        private bool TakeCommandAcknowledgment(string expectedKind, string expectedAction)
        {
            lock (_commandAcknowledgmentGate)
            {
                bool matched = false;
                int count = _commandAcknowledgments.Count;
                for (int i = 0; i < count; i++)
                {
                    AddonCommandAcknowledgment item = _commandAcknowledgments.Dequeue();
                    if (item.Kind.Equals(expectedKind, StringComparison.OrdinalIgnoreCase)
                        && item.ActionName.Equals(expectedAction, StringComparison.OrdinalIgnoreCase))
                    {
                        matched = true;
                    }
                }

                return matched;
            }
        }

        private bool TakeActionCompletion(int expectedCategory, int expectedActionId)
        {
            lock (_actionCompletionGate)
            {
                int count = _actionCompletions.Count;
                for (int i = 0; i < count; i++)
                {
                    System.Collections.Generic.KeyValuePair<int, int> item = _actionCompletions.Dequeue();
                    if (item.Value == expectedActionId
                        && (item.Key == expectedCategory
                            || expectedCategory == 6 && (item.Key == 14 || item.Key == 15)))
                    {
                        return true;
                    }

                    _actionCompletions.Enqueue(item);
                }

                return false;
            }
        }

        private void ClearAddonEvents()
        {
            lock (_addonCastEventGate)
            {
                _addonCastEvents.Clear();
            }

            lock (_actionCompletionGate)
            {
                _actionCompletions.Clear();
            }

            lock (_commandAcknowledgmentGate)
            {
                _commandAcknowledgments.Clear();
            }
        }

        private readonly object _landingGate = new object();
        private int _landingSpellId;
        private string[] _landingRecipients = Array.Empty<string>();

        public void NotifySpellLanded(int spellId, string[] recipients)
        {
            lock (_landingGate)
            {
                _landingSpellId = spellId;
                _landingRecipients = recipients ?? Array.Empty<string>();
            }
        }

        private void ClearLandings()
        {
            lock (_landingGate)
            {
                _landingSpellId = 0;
                _landingRecipients = Array.Empty<string>();
            }
        }

        private string[] TakeLandings(int expectedSpellId)
        {
            lock (_landingGate)
            {
                if (expectedSpellId != 0 && _landingSpellId != 0 && _landingSpellId != expectedSpellId)
                {
                    return Array.Empty<string>();
                }

                string[] recipients = _landingRecipients;
                _landingSpellId = 0;
                _landingRecipients = Array.Empty<string>();
                return recipients;
            }
        }

        /// <summary>True while a cast is being executed (for UI display only — never used as a gate).</summary>
        public bool IsCasting => _castSlot.CurrentCount == 0;

        /// <summary>
        /// Sends /ma "spell" target and awaits the outcome.
        /// Returns as soon as the cast resolves; never blocks the caller's thread.
        /// </summary>
        public async Task<CastResult> CastAsync(
            string spellName, string targetName, CancellationToken ct, TimeSpan? successSettle = null)
        {
            CastResult result = new CastResult { SpellName = spellName, TargetName = targetName };
            Stopwatch sw = Stopwatch.StartNew();

            await _castSlot.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                // Movement interrupts casting — wait for the settle window rather
                // than send a cast the server will eat.
                string movementFailure = await WaitForStationary(ct).ConfigureAwait(false);
                if (movementFailure != null)
                {
                    result.Outcome = CastOutcome.NotStarted;
                    result.Detail = movementFailure;
                    result.Elapsed = sw.Elapsed;
                    return result;
                }

                // Drop stale addon events as late as possible: anything that arrived
                // during the stationary wait belongs to someone else's cast, and
                // clearing here keeps it from being misattributed to ours.
                ClearAddonEvents();
                ClearLandings();

                if (!_state.TrySendCommand("/ma \"" + spellName + "\" " + targetName, out string sendError))
                {
                    result.Outcome = CastOutcome.SendFailed;
                    result.Detail = sendError;
                    return result;
                }

                result.Outcome = await WatchCastEvents(result, ct, successSettle).ConfigureAwait(false);
                return result;
            }
            catch (OperationCanceledException)
            {
                result.Outcome = CastOutcome.Cancelled;
                return result;
            }
            finally
            {
                sw.Stop();
                result.Elapsed = sw.Elapsed;
                _castSlot.Release();
            }
        }

        /// <summary>Sends /item and requires the matching category-5 action packet.</summary>
        public async Task<CastResult> UseItemAsync(string itemName, string target, CancellationToken ct)
        {
            CastResult result = new CastResult { SpellName = itemName, TargetName = target };
            Stopwatch sw = Stopwatch.StartNew();
            bool commandSent = false;

            await _castSlot.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ClearAddonEvents();
                ClearLandings();

                commandSent = _state.TrySendCommand("/item \"" + itemName + "\" " + target, out string sendError);
                if (!commandSent)
                {
                    result.Outcome = CastOutcome.SendFailed;
                    result.Detail = sendError;
                    return result;
                }

                result.Outcome = await WatchActionCompletion(
                    result, ct, 5, _state.FindItemId(itemName), 0, false).ConfigureAwait(false);
                return result;
            }
            catch (OperationCanceledException)
            {
                result.Outcome = CastOutcome.Cancelled;
                return result;
            }
            finally
            {
                if (commandSent)
                {
                    _state.InvalidateOwnedItemCache();
                }

                sw.Stop();
                result.Elapsed = sw.Elapsed;
                _castSlot.Release();
            }
        }

        /// <summary>Sends /ja and requires action-packet, recast, or expected-buff evidence.</summary>
        public async Task<CastResult> JobAbilityAsync(
            string abilityName, string target, CancellationToken ct, FFXI.Memory.StatusEffect expectedBuff = 0)
        {
            CastResult result = new CastResult { SpellName = abilityName, TargetName = target };
            Stopwatch sw = Stopwatch.StartNew();

            await _castSlot.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ClearAddonEvents();
                ClearLandings();
                int initialRecast = _state.GetAbilityRecast(abilityName);

                if (!_state.TrySendCommand("/ja \"" + abilityName + "\" " + target, out string abilitySendError))
                {
                    result.Outcome = CastOutcome.SendFailed;
                    result.Detail = abilitySendError;
                    return result;
                }

                result.Outcome = await WatchActionCompletion(
                    result, ct, 6, _state.FindAbilityId(abilityName), expectedBuff, true, initialRecast).ConfigureAwait(false);
                return result;
            }
            catch (OperationCanceledException)
            {
                result.Outcome = CastOutcome.Cancelled;
                return result;
            }
            finally
            {
                sw.Stop();
                result.Elapsed = sw.Elapsed;
                _castSlot.Release();
            }
        }

        private async Task<CastOutcome> WatchActionCompletion(
            CastResult result,
            CancellationToken ct,
            int expectedCategory,
            int expectedActionId,
            FFXI.Memory.StatusEffect expectedBuff,
            bool allowMemoryEvidence,
            int initialRecast = 0)
        {
            Stopwatch total = Stopwatch.StartNew();
            string commandKind = expectedCategory == 5 ? "item" : "ja";
            while (total.Elapsed < NoStartTimeout)
            {
                ct.ThrowIfCancellationRequested();
                if (TakeCommandAcknowledgment(commandKind, result.SpellName))
                {
                    result.CommandAcknowledged = true;
                }

                if (expectedActionId != 0 && TakeActionCompletion(expectedCategory, expectedActionId))
                {
                    result.ActionEventObserved = true;
                    // Covers the item/JA animation and the post-use spell lockout.
                    await Task.Delay(TimeSpan.FromSeconds(2.5), ct).ConfigureAwait(false);
                    return CastOutcome.Success;
                }

                CastEventKind? addonEvent = TakeAddonEvent(out AddonCastEvent castEvent);
                if (addonEvent.HasValue)
                {
                    result.ActionEventObserved = true;
                }

                if (addonEvent == CastEventKind.Blocked || addonEvent == CastEventKind.Rejected)
                {
                    result.Detail = "game rejected the command before its action packet"
                        + (string.IsNullOrEmpty(castEvent.Reason) ? string.Empty : ": " + castEvent.Reason);
                    await Task.Delay(FailureRecovery, ct).ConfigureAwait(false);
                    return CastOutcome.NotStarted;
                }

                if (addonEvent == CastEventKind.Interrupted)
                {
                    await Task.Delay(FailureRecovery, ct).ConfigureAwait(false);
                    return CastOutcome.Interrupted;
                }

                if (allowMemoryEvidence && total.Elapsed >= TimeSpan.FromSeconds(2.5)
                    && JobAbilityMemoryEvidence(result.SpellName, expectedBuff, initialRecast))
                {
                    return CastOutcome.Success;
                }

                await Task.Delay(50, ct).ConfigureAwait(false);
            }

            result.Detail = "no matching action-packet completion within "
                + NoStartTimeout.TotalSeconds.ToString("0") + "s (category=" + expectedCategory
                + ", action id=" + expectedActionId + (allowMemoryEvidence ? "; no recast/expected-buff evidence" : string.Empty)
                + "); command acknowledged=" + result.CommandAcknowledged;
            return CastOutcome.Unknown;
        }

        private bool JobAbilityMemoryEvidence(
            string abilityName, FFXI.Memory.StatusEffect expectedBuff, int initialRecast)
        {
            if (initialRecast == 0 && _state.GetAbilityRecast(abilityName) > 0)
            {
                return true;
            }

            if (expectedBuff == 0)
            {
                return false;
            }

            GameSnapshot snapshot = _state.TakeSnapshot();
            return snapshot?.Player != null && snapshot.Player.HasBuff(expectedBuff);
        }

        /// <summary>
        /// Waits until the player has been stationary for <see cref="StationarySettle"/>,
        /// giving up after <see cref="StationaryWindow"/>. The engine is awaiting this
        /// method rather than taking snapshots, so poll live positions here; otherwise
        /// continued movement would look stationary once the old snapshot timer aged out.
        /// </summary>
        /// <returns>Null when settled and safe to cast; otherwise the reason no command was sent.</returns>
        private async Task<string> WaitForStationary(CancellationToken ct)
        {
            Stopwatch wait = Stopwatch.StartNew();
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (!_state.RefreshPlayerMovement())
                {
                    return "live position read failed; cast not sent";
                }

                if (_state.StationaryFor >= StationarySettle)
                {
                    return null;
                }

                if (wait.Elapsed > StationaryWindow)
                {
                    return "player did not remain stationary for "
                        + StationarySettle.TotalSeconds.ToString("0.0") + "s within "
                        + StationaryWindow.TotalSeconds.ToString("0") + "s";
                }

                await Task.Delay(50, ct).ConfigureAwait(false);
            }
        }

        private void TrackObservedHpMax(CastResult result)
        {
            uint hpMax = _state.GetCurrentHpMax();
            if (hpMax > 0 && (result.MinimumObservedHpMax == 0 || hpMax < result.MinimumObservedHpMax))
            {
                result.MinimumObservedHpMax = hpMax;
            }
        }

        /// <summary>
        /// Waits for spell-correlated 0x028 action events. The cast bar is NEVER used.
        /// Started is progress and disproves an earlier stray rejection; Finished is
        /// completion. A rejection before any start gets a short grace window because
        /// GearSwap duplicate commands can produce a stray reject. No-start and failure
        /// recovery timeouts keep a failed command from stalling the engine. Once Started
        /// arrives, the resource's base cast time plus grace and a packet allowance bound
        /// the wait; Fast Cast only makes this safer.
        /// </summary>
        private async Task<CastOutcome> WatchCastEvents(
            CastResult result, CancellationToken ct, TimeSpan? successSettle)
        {
            Stopwatch total = Stopwatch.StartNew();
            DateTime blockedAt = DateTime.MinValue;
            bool started = false;
            TimeSpan startedAt = TimeSpan.Zero;
            var observedEvents = new System.Collections.Generic.List<string>();
            var spell = _state.FindSpell(result.SpellName);
            int expectedSpellId = spell != null
                ? spell.Index
                : result.SpellName.Equals("Honor March", StringComparison.OrdinalIgnoreCase) ? 417
                : result.SpellName.Equals("Aria of Passion", StringComparison.OrdinalIgnoreCase) ? 418
                : 0;
            // Resource cast times are quarter-second units. Do not model Fast Cast or
            // other reductions: the unmodified base is a conservative timeout bound.
            double baseCastSeconds = spell != null && spell.CastTime > 0 ? spell.CastTime / 4.0 : 8;
            double graceSeconds = Math.Max(0, (successSettle ?? SettleDelay).TotalSeconds);
            TimeSpan completionTimeout = TimeSpan.FromSeconds(Math.Min(MaxCastDuration.TotalSeconds,
                baseCastSeconds + graceSeconds + CompletionPacketAllowance.TotalSeconds));

            TrackObservedHpMax(result);
            while (total.Elapsed < MaxCastDuration)
            {
                ct.ThrowIfCancellationRequested();
                TrackObservedHpMax(result);
                if (TakeCommandAcknowledgment("ma", result.SpellName))
                {
                    result.CommandAcknowledged = true;
                }

                CastEventKind? addonEvent = TakeAddonEvent(out AddonCastEvent castEvent);
                if (addonEvent.HasValue)
                {
                    RecordCastEvent(observedEvents, castEvent, total.Elapsed);
                }

                bool matchingEvent = addonEvent.HasValue
                    && (expectedSpellId == 0 || castEvent.SpellId == 0 || castEvent.SpellId == expectedSpellId);
                if (matchingEvent)
                {
                    result.ActionEventObserved = true;
                    if (addonEvent == CastEventKind.Started)
                    {
                        if (!started)
                        {
                            startedAt = total.Elapsed;
                        }

                        started = true;
                        if (blockedAt != DateTime.MinValue)
                        {
                            blockedAt = DateTime.MinValue;
                            result.Detail = "addon reported rejected first, but the cast started; waiting for completion";
                        }
                    }
                    else if (addonEvent == CastEventKind.Finished)
                    {
                        if (blockedAt != DateTime.MinValue)
                        {
                            result.Detail = "addon reported rejected first, but the cast went through (stray reject — duplicate command?)";
                        }

                        await Task.Delay(successSettle ?? SettleDelay, ct).ConfigureAwait(false);
                        result.Recipients = TakeLandings(expectedSpellId);
                        return CastOutcome.Success;
                    }
                    else if (addonEvent == CastEventKind.Interrupted)
                    {
                        AppendCastEventDiagnostics(result, started, expectedSpellId, observedEvents);
                        await Task.Delay(FailureRecovery, ct).ConfigureAwait(false);
                        return CastOutcome.Interrupted;
                    }
                    else if (!started && (addonEvent == CastEventKind.Blocked || addonEvent == CastEventKind.Rejected)
                        && blockedAt == DateTime.MinValue)
                    {
                        blockedAt = DateTime.UtcNow;
                    }
                }

                if (blockedAt != DateTime.MinValue && DateTime.UtcNow - blockedAt > BlockedGrace)
                {
                    result.Detail = "game rejected the command (addon rejected event; no start or finish within "
                        + BlockedGrace.TotalSeconds.ToString("0.0") + "s grace)";
                    AppendCastEventDiagnostics(result, started, expectedSpellId, observedEvents);
                    await Task.Delay(FailureRecovery - BlockedGrace, ct).ConfigureAwait(false);
                    return CastOutcome.NotStarted;
                }

                if (!started && blockedAt == DateTime.MinValue && total.Elapsed >= NoStartTimeout)
                {
                    result.Detail = "no matching action-packet start within "
                        + NoStartTimeout.TotalSeconds.ToString("0") + "s; retrying instead of waiting for completion";
                    AppendCastEventDiagnostics(result, started, expectedSpellId, observedEvents);
                    return CastOutcome.Unknown;
                }

                if (started && total.Elapsed - startedAt >= completionTimeout)
                {
                    result.Detail = "no matching action-packet completion within "
                        + completionTimeout.TotalSeconds.ToString("0.0") + "s after start (spell id "
                        + expectedSpellId + "; base cast " + baseCastSeconds.ToString("0.0")
                        + "s + grace " + graceSeconds.ToString("0.0") + "s + packet allowance "
                        + CompletionPacketAllowance.TotalSeconds.ToString("0") + "s)";
                    AppendCastEventDiagnostics(result, started, expectedSpellId, observedEvents);
                    return CastOutcome.Unknown;
                }

                await Task.Delay(50, ct).ConfigureAwait(false);
            }

            result.Detail = "no matching action-packet outcome within " + MaxCastDuration.TotalSeconds.ToString("0")
                + "s overall; addon missing, event lost, or cast unresolved";
            AppendCastEventDiagnostics(result, started, expectedSpellId, observedEvents);
            return CastOutcome.Unknown;
        }

        private static void RecordCastEvent(System.Collections.Generic.List<string> events, AddonCastEvent castEvent,
            TimeSpan castElapsed)
        {
            string detail = "+" + castElapsed.TotalSeconds.ToString("0.000") + "s "
                + castEvent.Kind + "[spell=" + castEvent.SpellId;
            if (castEvent.Category != 0 || castEvent.ActionParam != 0)
            {
                detail += ", category=" + castEvent.Category + ", param=" + castEvent.ActionParam;
            }

            if (!string.IsNullOrEmpty(castEvent.Reason))
            {
                detail += "; reason=" + castEvent.Reason;
            }

            events.Add(detail + "]");
            if (events.Count > 6)
            {
                events.RemoveAt(0);
            }
        }

        private static void AppendCastEventDiagnostics(CastResult result, bool started, int expectedSpellId,
            System.Collections.Generic.List<string> events)
        {
            string diagnostics = "started=" + started + "; expected spell id=" + expectedSpellId
                + "; command acknowledged=" + result.CommandAcknowledged
                + "; events=" + (events.Count == 0 ? "none" : string.Join(" -> ", events));
            result.Detail = result.Detail.Length == 0 ? diagnostics : result.Detail + "; " + diagnostics;
        }
    }
}
