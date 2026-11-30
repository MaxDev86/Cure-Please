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
        /// the real cast finishes. Allow a Finished packet this long to disprove the
        /// reject before declaring NotStarted; no cast-bar input is consulted.
        /// </summary>
        private static readonly TimeSpan BlockedGrace = TimeSpan.FromMilliseconds(1500);

        private const int MaxQueuedAddonEvents = 64;

        private readonly object _addonCastEventGate = new object();
        private readonly System.Collections.Generic.Queue<System.Collections.Generic.KeyValuePair<CastEventKind, int>>
            _addonCastEvents = new System.Collections.Generic.Queue<System.Collections.Generic.KeyValuePair<CastEventKind, int>>();

        private readonly object _actionCompletionGate = new object();
        private readonly System.Collections.Generic.Queue<System.Collections.Generic.KeyValuePair<int, int>>
            _actionCompletions = new System.Collections.Generic.Queue<System.Collections.Generic.KeyValuePair<int, int>>();

        public CastingService(GameStateService state)
        {
            _state = state;
        }

        /// <summary>Feeds an ordered addon event into the single cast watcher.</summary>
        public void NotifyCastEvent(CastEventKind kind, int spellId = 0)
        {
            lock (_addonCastEventGate)
            {
                _addonCastEvents.Enqueue(new System.Collections.Generic.KeyValuePair<CastEventKind, int>(kind, spellId));
                while (_addonCastEvents.Count > MaxQueuedAddonEvents)
                {
                    _addonCastEvents.Dequeue();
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

        private CastEventKind? TakeAddonEvent(out int spellId)
        {
            lock (_addonCastEventGate)
            {
                if (_addonCastEvents.Count == 0)
                {
                    spellId = 0;
                    return null;
                }

                System.Collections.Generic.KeyValuePair<CastEventKind, int> item = _addonCastEvents.Dequeue();
                spellId = item.Value;
                return item.Key;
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
                if (!await WaitForStationary(ct).ConfigureAwait(false))
                {
                    result.Outcome = CastOutcome.NotStarted;
                    result.Detail = "player moving";
                    result.Elapsed = sw.Elapsed;
                    return result;
                }

                // Drop stale addon events as late as possible: anything that arrived
                // during the stationary wait belongs to someone else's cast, and
                // clearing here keeps it from being misattributed to ours.
                ClearAddonEvents();
                ClearLandings();

                if (!_state.SendCommand("/ma \"" + spellName + "\" " + targetName))
                {
                    result.Outcome = CastOutcome.SendFailed;
                    result.Detail = "SendCommand returned false (detached?)";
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

                commandSent = _state.SendCommand("/item \"" + itemName + "\" " + target);
                if (!commandSent)
                {
                    result.Outcome = CastOutcome.SendFailed;
                    result.Detail = "SendCommand returned false (detached?)";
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

                if (!_state.SendCommand("/ja \"" + abilityName + "\" " + target))
                {
                    result.Outcome = CastOutcome.SendFailed;
                    result.Detail = "SendCommand returned false (detached?)";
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
            while (total.Elapsed < NoStartTimeout)
            {
                ct.ThrowIfCancellationRequested();
                if (expectedActionId != 0 && TakeActionCompletion(expectedCategory, expectedActionId))
                {
                    // Covers the item/JA animation and the post-use spell lockout.
                    await Task.Delay(TimeSpan.FromSeconds(2.5), ct).ConfigureAwait(false);
                    return CastOutcome.Success;
                }

                CastEventKind? addonEvent = TakeAddonEvent(out _);
                if (addonEvent == CastEventKind.Blocked || addonEvent == CastEventKind.Rejected)
                {
                    result.Detail = "game rejected the command before its action packet";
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
                + ")";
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
        /// <returns><c>true</c> when the player is settled and safe to cast.</returns>
        private async Task<bool> WaitForStationary(CancellationToken ct)
        {
            Stopwatch wait = Stopwatch.StartNew();
            while (_state.StationaryFor < StationarySettle)
            {
                if (wait.Elapsed > StationaryWindow)
                {
                    return false;
                }

                if (!_state.RefreshPlayerMovement())
                {
                    return false;
                }

                await Task.Delay(50, ct).ConfigureAwait(false);
            }
            return true;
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
        /// Started is only progress evidence, Finished is completion, and Rejected is
        /// a failed start. A rejected report gets a short grace window because
        /// GearSwap duplicate commands can produce a stray reject before the finish.
        /// No-start and failure recovery timeouts keep a failed command from stalling
        /// the engine. Once Started arrives, the resource's base cast time plus grace
        /// and a packet allowance bound the wait; Fast Cast only makes this safer.
        /// </summary>
        private async Task<CastOutcome> WatchCastEvents(
            CastResult result, CancellationToken ct, TimeSpan? successSettle)
        {
            Stopwatch total = Stopwatch.StartNew();
            DateTime blockedAt = DateTime.MinValue;
            bool started = false;
            TimeSpan startedAt = TimeSpan.Zero;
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

                CastEventKind? addonEvent = TakeAddonEvent(out int eventSpellId);
                if (addonEvent.HasValue
                    && (expectedSpellId == 0 || eventSpellId == 0 || eventSpellId == expectedSpellId))
                {
                    if (addonEvent == CastEventKind.Started)
                    {
                        if (!started)
                        {
                            startedAt = total.Elapsed;
                        }

                        started = true;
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
                        await Task.Delay(FailureRecovery, ct).ConfigureAwait(false);
                        return CastOutcome.Interrupted;
                    }
                    else if ((addonEvent == CastEventKind.Blocked || addonEvent == CastEventKind.Rejected)
                        && blockedAt == DateTime.MinValue)
                    {
                        blockedAt = DateTime.UtcNow;
                    }
                }

                if (blockedAt != DateTime.MinValue && DateTime.UtcNow - blockedAt > BlockedGrace)
                {
                    result.Detail = "game rejected the command (addon rejected event; no finish within "
                        + BlockedGrace.TotalSeconds.ToString("0.0") + "s grace)";
                    await Task.Delay(FailureRecovery - BlockedGrace, ct).ConfigureAwait(false);
                    return CastOutcome.NotStarted;
                }

                if (!started && blockedAt == DateTime.MinValue && total.Elapsed >= NoStartTimeout)
                {
                    result.Detail = "no matching action-packet start within "
                        + NoStartTimeout.TotalSeconds.ToString("0") + "s; retrying instead of waiting for completion";
                    return CastOutcome.Unknown;
                }

                if (started && total.Elapsed - startedAt >= completionTimeout)
                {
                    result.Detail = "no matching action-packet completion within "
                        + completionTimeout.TotalSeconds.ToString("0.0") + "s after start (spell id "
                        + expectedSpellId + "; base cast " + baseCastSeconds.ToString("0.0")
                        + "s + grace " + graceSeconds.ToString("0.0") + "s + packet allowance "
                        + CompletionPacketAllowance.TotalSeconds.ToString("0") + "s)";
                    return CastOutcome.Unknown;
                }

                await Task.Delay(50, ct).ConfigureAwait(false);
            }

            result.Detail = "no matching action-packet outcome within " + MaxCastDuration.TotalSeconds.ToString("0")
                + "s overall (started=" + started + "; expected spell id=" + expectedSpellId
                + "; addon missing, event lost, or cast unresolved)";
            return CastOutcome.Unknown;
        }
    }
}
