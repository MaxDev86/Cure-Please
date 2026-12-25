using System;
using System.Collections.Generic;
using System.Linq;

namespace CurePlease.Core
{
    /// <summary>
    /// Limits retries when commands produce neither an outgoing-command acknowledgment
    /// nor an action event. Target quarantine does not block other party members, and
    /// a global spell suspension never blocks items or job abilities, except a prep
    /// ability whose planned follow-up spell is itself blocked.
    /// </summary>
    public sealed class SpellCircuitBreaker
    {
        private static readonly TimeSpan FailureWindow = TimeSpan.FromSeconds(45);
        private static readonly TimeSpan TargetQuarantine = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan SpellSuspension = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan SendFailureSuspension = TimeSpan.FromSeconds(5);
        private const int FailureThreshold = 3;

        private sealed class TargetFailureState
        {
            public int Count;
            public DateTime FirstFailureUtc;
            public DateTime QuarantinedUntilUtc;
        }

        private sealed class DeliveryFailure
        {
            public DateTime Utc;
            public string TargetKey;
        }

        private readonly Func<DateTime> _utcNow;
        private readonly Dictionary<string, TargetFailureState> _targets =
            new Dictionary<string, TargetFailureState>(StringComparer.OrdinalIgnoreCase);
        private readonly List<DeliveryFailure> _recentFailures = new List<DeliveryFailure>();
        private DateTime _spellSuspendedUntilUtc = DateTime.MinValue;
        private bool _awaitingDeliveryProbe;

        public SpellCircuitBreaker(Func<DateTime> utcNow = null)
        {
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
        }

        public event Action<string> Log;

        public void Reset()
        {
            _targets.Clear();
            _recentFailures.Clear();
            _spellSuspendedUntilUtc = DateTime.MinValue;
            _awaitingDeliveryProbe = false;
        }

        public void FilterCandidates(GameSnapshot snapshot, List<ActionCandidate> candidates)
        {
            DateTime now = _utcNow();
            if (_spellSuspendedUntilUtc != DateTime.MinValue)
            {
                if (now < _spellSuspendedUntilUtc)
                {
                    candidates.RemoveAll(NeedsSpell);
                    return;
                }

                _spellSuspendedUntilUtc = DateTime.MinValue;
                _awaitingDeliveryProbe = true;
                Log?.Invoke("Spell dispatch cooldown ended; allowing one command-delivery probe");
            }

            foreach (KeyValuePair<string, TargetFailureState> pair in _targets.ToArray())
            {
                if (pair.Value.QuarantinedUntilUtc != DateTime.MinValue
                    && now >= pair.Value.QuarantinedUntilUtc)
                {
                    _targets.Remove(pair.Key);
                    Log?.Invoke("Target quarantine expired for " + pair.Key + "; allowing one delivery probe");
                }
            }

            candidates.RemoveAll(candidate => NeedsSpell(candidate)
                && _targets.TryGetValue(TargetKey(snapshot, candidate.PrepForTarget ?? candidate.TargetName), out TargetFailureState failure)
                && failure.QuarantinedUntilUtc > now);
        }

        public void Observe(GameSnapshot snapshot, ActionCandidate action, CastResult result)
        {
            if (result.Outcome == CastOutcome.Cancelled)
            {
                return;
            }

            DateTime now = _utcNow();
            if (result.Outcome == CastOutcome.SendFailed)
            {
                SuspendSpells(now, SendFailureSuspension,
                    "Windower did not queue a command (" + result.Detail + ")");
                return;
            }

            bool delivered = result.CommandAcknowledged || result.ActionEventObserved || result.Succeeded
                || result.Outcome == CastOutcome.NotStarted || result.Outcome == CastOutcome.Interrupted;
            if (!IsSpell(action))
            {
                if (delivered)
                {
                    Recover("addon confirmed " + action.ActionName);
                }

                return;
            }

            string targetKey = TargetKey(snapshot, action.TargetName);
            if (delivered)
            {
                _targets.Remove(targetKey);
                Recover("addon confirmed " + action.ActionName + " -> " + action.TargetName);
                return;
            }

            if (result.Outcome != CastOutcome.Unknown && result.Outcome != CastOutcome.Timeout)
            {
                return;
            }

            PruneRecentFailures(now);
            _recentFailures.Add(new DeliveryFailure { Utc = now, TargetKey = targetKey });
            if (!_targets.TryGetValue(targetKey, out TargetFailureState target)
                || now - target.FirstFailureUtc > FailureWindow)
            {
                target = new TargetFailureState { FirstFailureUtc = now };
                _targets[targetKey] = target;
            }

            target.Count++;
            if (target.Count >= FailureThreshold && target.QuarantinedUntilUtc == DateTime.MinValue)
            {
                target.QuarantinedUntilUtc = now + TargetQuarantine;
                Log?.Invoke("Target quarantined for " + TargetQuarantine.TotalSeconds.ToString("0") + "s: "
                    + action.TargetName + " has " + target.Count
                    + " spell failures with no addon acknowledgment or action event; other targets remain eligible");
            }

            bool crossTargetFailure = _recentFailures.Count >= FailureThreshold
                && _recentFailures.Select(failure => failure.TargetKey).Distinct(StringComparer.OrdinalIgnoreCase).Count() >= 2;
            if (_awaitingDeliveryProbe || crossTargetFailure)
            {
                SuspendSpells(now, SpellSuspension,
                    "repeated spell commands produced no addon acknowledgment or action event");
            }
        }

        private void PruneRecentFailures(DateTime now)
        {
            _recentFailures.RemoveAll(failure => now - failure.Utc > FailureWindow);
        }

        private void SuspendSpells(DateTime now, TimeSpan duration, string reason)
        {
            bool alreadySuspended = _spellSuspendedUntilUtc != DateTime.MinValue
                && now < _spellSuspendedUntilUtc;
            if (!alreadySuspended)
            {
                Log?.Invoke("Spell dispatch suspended for " + duration.TotalSeconds.ToString("0") + "s: " + reason
                    + "; job abilities and items remain enabled");
            }

            DateTime suspendedUntil = now + duration;
            if (_spellSuspendedUntilUtc < suspendedUntil)
            {
                _spellSuspendedUntilUtc = suspendedUntil;
            }

            _awaitingDeliveryProbe = false;
        }

        private void Recover(string evidence)
        {
            bool recovery = _spellSuspendedUntilUtc != DateTime.MinValue || _awaitingDeliveryProbe;
            _spellSuspendedUntilUtc = DateTime.MinValue;
            _awaitingDeliveryProbe = false;
            _recentFailures.Clear();
            if (recovery)
            {
                Log?.Invoke("Command delivery recovered: " + evidence);
            }
        }

        private static bool IsSpell(ActionCandidate candidate)
        {
            return !candidate.IsJobAbility && candidate.Category != ActionCategory.Item;
        }

        private static bool NeedsSpell(ActionCandidate candidate)
        {
            return IsSpell(candidate) || candidate.PrepForTarget != null;
        }

        private static string TargetKey(GameSnapshot snapshot, string targetName)
        {
            if (string.IsNullOrEmpty(targetName))
            {
                return "<unknown>";
            }

            if (targetName.Equals("<me>", StringComparison.OrdinalIgnoreCase) || snapshot?.Player != null
                && targetName.Equals(snapshot.Player.Name, StringComparison.OrdinalIgnoreCase))
            {
                return "<self>";
            }

            return targetName;
        }
    }
}
