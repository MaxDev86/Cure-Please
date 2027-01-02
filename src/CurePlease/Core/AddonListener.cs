using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CurePlease.Core
{
    public enum CastEventKind
    {
        Started,
        Finished,
        Interrupted,
        Blocked,
        Rejected,
    }

    public enum AddonCommand
    {
        Start,
        Stop,
        Pause,
    }

    /// <summary>
    /// Listens for the CurePlease3 Windower addon's UDP messages and exposes
    /// them as typed, timestamped state. Replaces the legacy AddonReader
    /// BackgroundWorker (swallowed errors, infinite restart, no staleness).
    ///
    /// Protocol (port 19771 by default; legacy addon used 19769). Every wire
    /// message is wrapped as CUREPLEASE_&lt;sessionToken&gt;_&lt;payload&gt;; the payload forms
    /// below retain their existing parsers. Missing or incorrect tokens are dropped.
    ///   CUREPLEASE_buffs_&lt;Name&gt;_&lt;id1,id2,...&gt;   full buff list for a party member
    ///   CUREPLEASE_bufftimes_&lt;Name&gt;_&lt;id:seconds,...&gt;
    ///                                                     local buff remaining times (0x063)
    ///   CUREPLEASE_confirmed_&lt;CharName&gt;               v2 handshake reply to //cp3 verify
    ///   CUREPLEASE_confirmed                            legacy handshake (no sender name)
    ///   CUREPLEASE_casting3_&lt;CharName&gt;_&lt;spellId&gt;_&lt;outcome&gt;
    ///                                                     spell-correlated cast events (0x028)
    ///   CUREPLEASE_casting2_&lt;CharName&gt;_finished|interrupted|blocked
    ///                                                     v2 cast outcome events, name-keyed so
    ///                                                     multiple game instances don't cross-talk
    ///   CUREPLEASE_casting_finished|interrupted|blocked   legacy cast events (sender null)
    ///   CUREPLEASE_action2_&lt;CharName&gt;_&lt;spellId&gt;_&lt;name1,...&gt;
    ///                                                     caster-keyed landing report (0x028)
    ///   CUREPLEASE_action3_&lt;CharName&gt;_&lt;casterId&gt;_&lt;spellId&gt;_&lt;targetId:result:message,...&gt;
    ///                                                     per-target ids and outcomes (0x028)
    ///   CUREPLEASE_action_&lt;spellId&gt;_&lt;name1,...&gt;       legacy anonymous landing report
    ///   CUREPLEASE_command_&lt;Name&gt;_start|stop|pause      PL outgoing-chat control
    /// </summary>
    public sealed class AddonListener : IDisposable
    {
        private sealed class BuffEntry
        {
            public short[] Buffs;
            public DateTime LastSeenUtc;
        }

        private sealed class BuffTimeEntry
        {
            public BuffTimeRemaining[] Buffs;
            public DateTime LastSeenUtc;
        }

        /// <summary>
        /// Cap on name-keyed dictionaries. Authenticated packets can still contain
        /// stale character names after logout or instance switches, so full tables
        /// evict stale entries and then the oldest entry rather than refusing newcomers.
        /// </summary>
        private const int MaxTrackedNames = 64;
        private static readonly TimeSpan NameRetention = TimeSpan.FromMinutes(2);

        private readonly ConcurrentDictionary<string, BuffEntry> _buffs =
            new ConcurrentDictionary<string, BuffEntry>(StringComparer.OrdinalIgnoreCase);

        private readonly ConcurrentDictionary<string, BuffTimeEntry> _buffTimes =
            new ConcurrentDictionary<string, BuffTimeEntry>(StringComparer.OrdinalIgnoreCase);

        private UdpClient _udp;
        private CancellationTokenSource _cts;
        private Task _loop;
        private long _rejectedPacketCount;

        /// <summary>Random token regenerated for each application run and shared only through cp3 settings.</summary>
        public string SessionToken { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

        /// <summary>Unauthenticated or incorrectly authenticated UDP packets dropped by this listener.</summary>
        public long RejectedPacketCount => Interlocked.Read(ref _rejectedPacketCount);

        /// <summary>Adds this listener's session token to an otherwise standard protocol message.</summary>
        public string AddAuthentication(string message)
        {
            const string protocolPrefix = "CUREPLEASE_";
            if (message == null || !message.StartsWith(protocolPrefix, StringComparison.Ordinal))
            {
                throw new ArgumentException("Addon messages must start with CUREPLEASE_.", nameof(message));
            }

            return protocolPrefix + SessionToken + "_" + message.Substring(protocolPrefix.Length);
        }

        private bool TryRemoveAuthentication(string message, out string protocolMessage)
        {
            string prefix = "CUREPLEASE_" + SessionToken + "_";
            if (message != null && message.StartsWith(prefix, StringComparison.Ordinal))
            {
                protocolMessage = "CUREPLEASE_" + message.Substring(prefix.Length);
                return true;
            }

            protocolMessage = null;
            return false;
        }

        /// <summary>
        /// Fires on cast outcome events from the addon: caster name (null for legacy
        /// anonymous messages), spell id (0 for legacy casting2), outcome kind, and
        /// the raw action category/param when supplied by casting4.
        /// </summary>
        public event Action<string, int, CastEventKind, int, int> CastEvent;

        /// <summary>
        /// Fires when the addon reports a finished action's landing (0x028): caster name
        /// (null for the legacy anonymous format), spell id, and recipient display names.
        /// </summary>
        public event Action<string, int, string[]> SpellLanded;

        /// <summary>Fires for action3 reports with caster/target ids and per-target outcomes.</summary>
        public event Action<ActionLanding> ActionObserved;

        /// <summary>Fires for item/JA execution evidence: caster, action category, and resource id.</summary>
        public event Action<string, int, int> ActionCompleted;

        /// <summary>Fires when Windower sees an outgoing /ma, /ja, or /item command.</summary>
        public event Action<string, string, string> CommandAcknowledged;

        /// <summary>Fires when the client reports a command rejection, with its plain-text reason.</summary>
        public event Action<string, string> CommandRejected;

        /// <summary>Fires when the addon reports its character and version.</summary>
        public event Action<string, string> VersionReceived;

        /// <summary>Fires on a name-keyed PL control command. Anonymous command packets are never emitted.</summary>
        public event Action<string, AddonCommand> Command;

        /// <summary>Fires when the addon answers a //cp3 verify handshake. Argument is the character name (v2) or null (legacy).</summary>
        public event Action<string> Handshake;

        /// <summary>Fires on listener errors (bind failures, malformed packets are counted, not reported).</summary>
        public event Action<string> Error;

        public bool IsRunning => _loop != null && !_loop.IsCompleted;

        /// <summary>Time the last CUREPLEASE_confirmed arrived; null if never.</summary>
        public DateTime? LastHandshakeUtc { get; private set; }

        /// <summary>Time the last packet of any kind arrived; null if never.</summary>
        public DateTime? LastPacketUtc { get; private set; }

        /// <summary>True when the addon has answered a handshake recently.</summary>
        public bool Connected => LastHandshakeUtc.HasValue
                                 && (DateTime.UtcNow - LastHandshakeUtc.Value) < TimeSpan.FromMinutes(2);

        private readonly ConcurrentDictionary<string, DateTime> _handshakesByName =
            new ConcurrentDictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, DateTime> _packetsByName =
            new ConcurrentDictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Last recognized name-keyed packet from one character; null when none has arrived.</summary>
        public DateTime? LastPacketFor(string characterName)
        {
            return characterName != null && _packetsByName.TryGetValue(characterName, out DateTime when)
                ? when
                : (DateTime?)null;
        }

        /// <summary>True when the named character has a recent handshake or any recent name-keyed packet.</summary>
        public bool ConnectedFor(string characterName)
        {
            return characterName != null
                && (_handshakesByName.TryGetValue(characterName, out DateTime handshake)
                    && DateTime.UtcNow - handshake < TimeSpan.FromMinutes(2)
                    || _packetsByName.TryGetValue(characterName, out DateTime packet)
                    && DateTime.UtcNow - packet < TimeSpan.FromMinutes(2));
        }

        private void MarkNamePacket(string characterName)
        {
            if (string.IsNullOrWhiteSpace(characterName))
            {
                return;
            }

            PrepareNameSlot(_packetsByName, characterName, value => value);
            _packetsByName[characterName] = DateTime.UtcNow;
        }

        private void MarkHandshake(string characterName)
        {
            if (string.IsNullOrWhiteSpace(characterName))
            {
                return;
            }

            PrepareNameSlot(_handshakesByName, characterName, value => value);
            _handshakesByName[characterName] = DateTime.UtcNow;
        }

        private static void PrepareNameSlot<T>(
            ConcurrentDictionary<string, T> entries, string characterName, Func<T, DateTime> lastSeen)
        {
            if (entries.Count < MaxTrackedNames || entries.ContainsKey(characterName))
            {
                return;
            }

            DateTime cutoff = DateTime.UtcNow - NameRetention;
            foreach (KeyValuePair<string, T> pair in entries)
            {
                if (lastSeen(pair.Value) < cutoff)
                {
                    entries.TryRemove(pair.Key, out _);
                }
            }

            if (entries.Count < MaxTrackedNames)
            {
                return;
            }

            string oldestName = null;
            DateTime oldest = DateTime.MaxValue;
            foreach (KeyValuePair<string, T> pair in entries)
            {
                DateTime seen = lastSeen(pair.Value);
                if (seen < oldest)
                {
                    oldest = seen;
                    oldestName = pair.Key;
                }
            }

            if (oldestName != null)
            {
                entries.TryRemove(oldestName, out _);
            }
        }

        /// <summary>The port being listened on; 0 when stopped or when the port could not be opened.</summary>
        public int BoundPort { get; private set; }

        /// <summary>Fixed port the addon sends its chat feed to; never available for events.</summary>
        public const int ChatPort = 19770;

        /// <summary>True when <see cref="Start"/> could open this port right now.</summary>
        public static bool IsPortFree(int port)
        {
            try
            {
                using (Bind(port))
                {
                    return true;
                }
            }
            catch (SocketException)
            {
                return false;
            }
        }

        private static UdpClient Bind(int port)
        {
            return new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
        }

        public void Start(int port)
        {
            Stop();

            var cts = new CancellationTokenSource();
            UdpClient udp;
            try
            {
                udp = Bind(port);
            }
            catch (Exception ex)
            {
                cts.Dispose();
                ReportError("UDP bind failed on port " + port + ": " + ex.Message);
                return;
            }

            _cts = cts;
            _udp = udp;
            BoundPort = port;
            _loop = Task.Run(() => ReceiveLoop(udp, cts.Token));
        }

        public void Stop()
        {
            CancellationTokenSource cts = _cts;
            UdpClient udp = _udp;
            _cts = null;
            _udp = null;
            _loop = null;
            BoundPort = 0;

            try
            {
                cts?.Cancel();
                udp?.Close();
            }
            catch (ObjectDisposedException)
            {
            }
            catch (SocketException ex)
            {
                Serilog.Log.Debug(ex, "Addon UDP socket close failed during shutdown");
            }
            finally
            {
                cts?.Dispose();
            }
        }

        public void Dispose()
        {
            Stop();
        }

        /// <summary>
        /// Returns a copy of the current buff table, excluding entries older than
        /// <paramref name="staleAfter"/> and, when supplied, names outside
        /// <paramref name="activeNames"/>. Keyed by character name (ordinal-ignore-case).
        /// Stale entries are removed from the shared table without pruning other
        /// instances' live rosters.
        /// </summary>
        public Dictionary<string, short[]> GetBuffSnapshot(
            TimeSpan staleAfter, IReadOnlyCollection<string> activeNames = null)
        {
            Dictionary<string, short[]> result = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> active = activeNames == null
                ? null
                : new HashSet<string>(activeNames, StringComparer.OrdinalIgnoreCase);
            DateTime cutoff = DateTime.UtcNow - staleAfter;

            foreach (KeyValuePair<string, BuffEntry> pair in _buffs)
            {
                if (pair.Value.LastSeenUtc < cutoff)
                {
                    _buffs.TryRemove(pair.Key, out _);
                }
                else if (active == null || active.Contains(pair.Key))
                {
                    result[pair.Key] = pair.Value.Buffs;
                }
            }

            return result;
        }

        /// <summary>
        /// Returns the named local player's buff remaining times, aged down from the
        /// packet's arrival time. Reports remain valid until their longest initial
        /// duration plus the stale grace has elapsed; 0x063 arrives on buff changes,
        /// not at a steady heartbeat.
        /// </summary>
        public BuffTimeRemaining[] GetBuffTimeSnapshot(string characterName, TimeSpan staleAfter)
        {
            if (characterName == null || !_buffTimes.TryGetValue(characterName, out BuffTimeEntry entry))
            {
                return Array.Empty<BuffTimeRemaining>();
            }

            DateTime now = DateTime.UtcNow;
            int longest = entry.Buffs.Length == 0 ? 0 : entry.Buffs.Max(b => b.Seconds);
            if (entry.LastSeenUtc.AddSeconds(longest) < now - staleAfter)
            {
                _buffTimes.TryRemove(characterName, out _);
                return Array.Empty<BuffTimeRemaining>();
            }

            int elapsed = Math.Max(0, (int)(now - entry.LastSeenUtc).TotalSeconds);
            var result = new BuffTimeRemaining[entry.Buffs.Length];
            for (int i = 0; i < entry.Buffs.Length; i++)
            {
                BuffTimeRemaining buff = entry.Buffs[i];
                result[i] = new BuffTimeRemaining
                {
                    BuffId = buff.BuffId,
                    Seconds = Math.Max(0, buff.Seconds - elapsed),
                };
            }

            return result;
        }

        private async Task ReceiveLoop(UdpClient udp, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                UdpReceiveResult packet;
                try
                {
                    packet = await udp.ReceiveAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    ReportError("UDP receive error: " + ex.Message);
                    try
                    {
                        await Task.Delay(1000, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    continue;
                }

                string message = Encoding.UTF8.GetString(packet.Buffer);
                try
                {
                    Dispatch(message);
                }
                catch (Exception ex)
                {
                    // A throwing subscriber (or a malformed packet) must not kill the
                    // receive loop — log and keep listening.
                    ReportError("dispatch error: " + ex.Message);
                    Serilog.Log.Warning(ex, "AddonListener dispatch failed for {Message}", message);
                }
            }
        }

        private void ReportError(string message)
        {
            try
            {
                Error?.Invoke(message);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "AddonListener error subscriber failed");
            }
        }

        private void Dispatch(string message)
        {
            if (!TryRemoveAuthentication(message, out message))
            {
                Interlocked.Increment(ref _rejectedPacketCount);
                return;
            }

            LastPacketUtc = DateTime.UtcNow;
            if (TryParseCommand(message, out string commander, out AddonCommand command))
            {
                MarkNamePacket(commander);
                Command?.Invoke(commander, command);
                return;
            }

            if (TryParseHandshake(message, out string confirmedBy))
            {
                LastHandshakeUtc = DateTime.UtcNow;
                MarkNamePacket(confirmedBy);
                MarkHandshake(confirmedBy);
                Handshake?.Invoke(confirmedBy);
                return;
            }

            if (TryParseVersion(message, out string versionedBy, out string version))
            {
                MarkNamePacket(versionedBy);
                VersionReceived?.Invoke(versionedBy, version);
                return;
            }

            if (TryParseCommandAcknowledgment(message, out string acknowledgedBy,
                    out string commandKind, out string actionName))
            {
                MarkNamePacket(acknowledgedBy);
                CommandAcknowledged?.Invoke(acknowledgedBy, commandKind, actionName);
                return;
            }

            if (TryParseCommandRejection(message, out string rejectedBy, out string reason))
            {
                MarkNamePacket(rejectedBy);
                CommandRejected?.Invoke(rejectedBy, reason);
                return;
            }

            if (TryParseCastEvent(message, out string caster, out int castEventSpellId, out CastEventKind kind,
                    out int castCategory, out int castActionParam))
            {
                MarkNamePacket(caster);
                CastEvent?.Invoke(caster, castEventSpellId, kind, castCategory, castActionParam);
                return;
            }

            if (TryParseActionCompletion(message, out string completedBy, out int category, out int actionId))
            {
                MarkNamePacket(completedBy);
                ActionCompleted?.Invoke(completedBy, category, actionId);
                return;
            }

            if (TryParseAction3Message(message, out ActionLanding action))
            {
                MarkNamePacket(action.CasterName);
                ActionObserved?.Invoke(action);
                return;
            }

            if (TryParseActionMessage(message, out string actor, out int spellId, out string[] recipients))
            {
                MarkNamePacket(actor);
                SpellLanded?.Invoke(actor, spellId, recipients);
                return;
            }

            if (TryParseBuffTimeMessage(message, out string timedName, out BuffTimeRemaining[] timedBuffs))
            {
                MarkNamePacket(timedName);
                PrepareNameSlot(_buffTimes, timedName, entry => entry.LastSeenUtc);
                _buffTimes[timedName] = new BuffTimeEntry { Buffs = timedBuffs, LastSeenUtc = DateTime.UtcNow };
                return;
            }

            if (TryParseBuffMessage(message, out string name, out short[] buffs))
            {
                MarkNamePacket(name);
                PrepareNameSlot(_buffs, name, entry => entry.LastSeenUtc);
                _buffs[name] = new BuffEntry { Buffs = buffs, LastSeenUtc = DateTime.UtcNow };
            }
        }

        /// <summary>Parses CUREPLEASE_command_&lt;Name&gt;_start|stop|pause; anonymous/unknown commands are rejected.</summary>
        public static bool TryParseCommand(string message, out string characterName, out AddonCommand command)
        {
            characterName = null;
            command = default;
            const string prefix = "CUREPLEASE_command_";
            if (message == null || !message.StartsWith(prefix, StringComparison.Ordinal))
            {
                return false;
            }

            int separator = message.IndexOf('_', prefix.Length);
            if (separator <= prefix.Length || separator == message.Length - 1)
            {
                return false;
            }

            switch (message.Substring(separator + 1))
            {
                case "start": command = AddonCommand.Start; break;
                case "stop": command = AddonCommand.Stop; break;
                case "pause": command = AddonCommand.Pause; break;
                default: return false;
            }

            characterName = message.Substring(prefix.Length, separator - prefix.Length);
            return true;
        }

        /// <summary>Parses CUREPLEASE_version_&lt;Name&gt;_&lt;version&gt;.</summary>
        public static bool TryParseVersion(string message, out string characterName, out string version)
        {
            characterName = null;
            version = null;
            const string prefix = "CUREPLEASE_version_";
            if (message == null || !message.StartsWith(prefix, StringComparison.Ordinal))
            {
                return false;
            }

            int nameEnd = message.IndexOf('_', prefix.Length);
            if (nameEnd <= prefix.Length || nameEnd == message.Length - 1)
            {
                return false;
            }

            characterName = message.Substring(prefix.Length, nameEnd - prefix.Length);
            version = message.Substring(nameEnd + 1);
            return version.Length <= 32;
        }

        /// <summary>Parses CUREPLEASE_ack_&lt;Name&gt;_&lt;ma|ja|item&gt;_&lt;action&gt;.</summary>
        public static bool TryParseCommandAcknowledgment(
            string message, out string characterName, out string commandKind, out string actionName)
        {
            characterName = null;
            commandKind = null;
            actionName = null;
            const string prefix = "CUREPLEASE_ack_";
            if (message == null || !message.StartsWith(prefix, StringComparison.Ordinal))
            {
                return false;
            }

            int nameEnd = message.IndexOf('_', prefix.Length);
            int kindEnd = nameEnd < 0 ? -1 : message.IndexOf('_', nameEnd + 1);
            if (nameEnd <= prefix.Length || kindEnd <= nameEnd + 1 || kindEnd == message.Length - 1)
            {
                return false;
            }

            string kind = message.Substring(nameEnd + 1, kindEnd - nameEnd - 1);
            if (kind != "ma" && kind != "ja" && kind != "item")
            {
                return false;
            }

            characterName = message.Substring(prefix.Length, nameEnd - prefix.Length);
            commandKind = kind;
            actionName = message.Substring(kindEnd + 1);
            return actionName.Length <= 80;
        }

        /// <summary>Parses CUREPLEASE_rejected_&lt;Name&gt;_&lt;reason&gt;.</summary>
        public static bool TryParseCommandRejection(
            string message, out string characterName, out string reason)
        {
            characterName = null;
            reason = null;
            const string prefix = "CUREPLEASE_rejected_";
            if (message == null || !message.StartsWith(prefix, StringComparison.Ordinal))
            {
                return false;
            }

            int separator = message.IndexOf('_', prefix.Length);
            if (separator <= prefix.Length || separator == message.Length - 1)
            {
                return false;
            }

            characterName = message.Substring(prefix.Length, separator - prefix.Length);
            reason = message.Substring(separator + 1);
            return reason.Length <= 160;
        }

        /// <summary>
        /// Parses CUREPLEASE_confirmed (legacy; name null) and CUREPLEASE_confirmed_&lt;Name&gt;
        /// (v2 name-keyed). Public and static so the format can be verified without a live socket.
        /// </summary>
        public static bool TryParseHandshake(string message, out string characterName)
        {
            characterName = null;
            const string prefix = "CUREPLEASE_confirmed";

            if (message == null || !message.StartsWith(prefix, StringComparison.Ordinal))
            {
                return false;
            }

            if (message.Length == prefix.Length)
            {
                return true; // legacy bare handshake
            }

            if (message[prefix.Length] != '_' || message.Length == prefix.Length + 1)
            {
                return false;
            }

            characterName = message.Substring(prefix.Length + 1);
            return true;
        }

        /// <summary>
        /// Parses casting4 with raw packet details, spell-correlated casting3, and
        /// legacy casting2/casting events. Casting4 is
        /// CUREPLEASE_casting4_&lt;Name&gt;_&lt;spellId&gt;_&lt;outcome&gt;_&lt;category&gt;_&lt;param&gt;.
        /// </summary>
        public static bool TryParseCastEvent(string message, out string caster, out CastEventKind kind)
        {
            return TryParseCastEvent(message, out caster, out _, out kind, out _, out _);
        }

        public static bool TryParseCastEvent(
            string message, out string caster, out int spellId, out CastEventKind kind)
        {
            return TryParseCastEvent(message, out caster, out spellId, out kind, out _, out _);
        }

        public static bool TryParseCastEvent(
            string message, out string caster, out int spellId, out CastEventKind kind,
            out int category, out int actionParam)
        {
            caster = null;
            spellId = 0;
            kind = default;
            category = 0;
            actionParam = 0;
            if (message == null)
            {
                return false;
            }

            const string v4Prefix = "CUREPLEASE_casting4_";
            if (message.StartsWith(v4Prefix, StringComparison.Ordinal))
            {
                string[] parts = message.Split('_');
                if (parts.Length != 7 || parts[2].Length == 0
                    || !int.TryParse(parts[3], out spellId)
                    || !TryParseOutcome(parts[4], out kind)
                    || !int.TryParse(parts[5], out category)
                    || !int.TryParse(parts[6], out actionParam))
                {
                    return false;
                }

                caster = parts[2];
                return true;
            }

            const string v3Prefix = "CUREPLEASE_casting3_";
            if (message.StartsWith(v3Prefix, StringComparison.Ordinal))
            {
                int casterEnd = message.IndexOf('_', v3Prefix.Length);
                if (casterEnd <= v3Prefix.Length)
                {
                    return false;
                }

                int separator = message.LastIndexOf('_');
                if (separator <= casterEnd + 1 || separator == message.Length - 1)
                {
                    return false;
                }

                if (!int.TryParse(message.Substring(casterEnd + 1, separator - casterEnd - 1), out spellId)
                    || !TryParseOutcome(message.Substring(separator + 1), out kind))
                {
                    return false;
                }

                caster = message.Substring(v3Prefix.Length, casterEnd - v3Prefix.Length);
                return true;
            }

            const string v2Prefix = "CUREPLEASE_casting2_";
            if (message.StartsWith(v2Prefix, StringComparison.Ordinal))
            {
                int separator = message.LastIndexOf('_');
                if (separator <= v2Prefix.Length || separator == message.Length - 1)
                {
                    return false;
                }

                if (!TryParseOutcome(message.Substring(separator + 1), out kind))
                {
                    return false;
                }

                caster = message.Substring(v2Prefix.Length, separator - v2Prefix.Length);
                return true;
            }

            const string v1Prefix = "CUREPLEASE_casting_";
            if (message.StartsWith(v1Prefix, StringComparison.Ordinal))
            {
                return TryParseOutcome(message.Substring(v1Prefix.Length), out kind);
            }

            return false;
        }

        private static bool TryParseOutcome(string outcome, out CastEventKind kind)
        {
            switch (outcome)
            {
                case "started": kind = CastEventKind.Started; return true;
                case "finished": kind = CastEventKind.Finished; return true;
                case "interrupted": kind = CastEventKind.Interrupted; return true;
                case "blocked": kind = CastEventKind.Blocked; return true;
                case "rejected": kind = CastEventKind.Rejected; return true;
                default: kind = default; return false;
            }
        }

        /// <summary>Parses action4's name-routed item/JA completion evidence.</summary>
        public static bool TryParseActionCompletion(
            string message, out string caster, out int category, out int actionId)
        {
            caster = null;
            category = 0;
            actionId = 0;
            if (message == null || !message.StartsWith("CUREPLEASE_action4_", StringComparison.Ordinal))
            {
                return false;
            }

            string[] parts = message.Split('_');
            if (parts.Length != 5 || parts[2].Length == 0
                || !int.TryParse(parts[3], out category) || !int.TryParse(parts[4], out actionId)
                || actionId == 0)
            {
                return false;
            }

            caster = parts[2];
            return true;
        }

        /// <summary>Parses action3's name-routed, id-correlated per-target spell outcomes.</summary>
        public static bool TryParseAction3Message(string message, out ActionLanding action)
        {
            action = null;
            if (message == null || !message.StartsWith("CUREPLEASE_action3_", StringComparison.Ordinal))
            {
                return false;
            }

            string[] parts = message.Split('_');
            if (parts.Length != 6 || parts[2].Length == 0
                || !uint.TryParse(parts[3], out uint casterId)
                || !int.TryParse(parts[4], out int spellId) || parts[5].Length == 0)
            {
                return false;
            }

            var targets = new List<ActionTargetResult>();
            foreach (string encoded in parts[5].Split(','))
            {
                string[] fields = encoded.Split(':');
                if (fields.Length != 3
                    || !uint.TryParse(fields[0], out uint targetId) || targetId == 0
                    || !int.TryParse(fields[1], out int resultCode)
                    || !int.TryParse(fields[2], out int messageId))
                {
                    return false;
                }

                targets.Add(new ActionTargetResult
                {
                    TargetId = targetId,
                    ResultCode = resultCode,
                    MessageId = messageId,
                    Outcome = ClassifyActionMessage(messageId),
                });
            }

            action = new ActionLanding
            {
                CasterName = parts[2],
                CasterId = casterId,
                SpellId = spellId,
                ReceivedUtc = DateTime.UtcNow,
                Targets = targets,
            };
            return true;
        }

        private static ActionTargetOutcome ClassifyActionMessage(int messageId)
        {
            switch (messageId)
            {
                case 85:
                case 284:
                    return ActionTargetOutcome.Resisted;
                case 655:
                case 656:
                    return ActionTargetOutcome.Immune;
                case 75:
                case 283:
                case 423:
                case 659:
                    return ActionTargetOutcome.NoEffect;
                case 230:
                case 266:
                case 267:
                case 268:
                case 270:
                case 271:
                case 272:
                    return ActionTargetOutcome.Landed;
                default:
                    return ActionTargetOutcome.Unknown;
            }
        }

        /// <summary>
        /// Parses caster-keyed CUREPLEASE_action2_&lt;CharName&gt;_&lt;spellId&gt;_&lt;names&gt; and
        /// legacy anonymous CUREPLEASE_action_&lt;spellId&gt;_&lt;names&gt; landing reports.
        /// </summary>
        public static bool TryParseActionMessage(string message, out string caster, out int spellId, out string[] recipients)
        {
            caster = null;
            spellId = 0;
            recipients = null;
            if (message == null)
            {
                return false;
            }

            const string keyedPrefix = "CUREPLEASE_action2_";
            int spellStart;
            if (message.StartsWith(keyedPrefix, StringComparison.Ordinal))
            {
                int casterEnd = message.IndexOf('_', keyedPrefix.Length);
                if (casterEnd <= keyedPrefix.Length)
                {
                    return false;
                }

                caster = message.Substring(keyedPrefix.Length, casterEnd - keyedPrefix.Length);
                spellStart = casterEnd + 1;
            }
            else
            {
                const string legacyPrefix = "CUREPLEASE_action_";
                if (!message.StartsWith(legacyPrefix, StringComparison.Ordinal))
                {
                    return false;
                }

                spellStart = legacyPrefix.Length;
            }

            int separator = message.IndexOf('_', spellStart);
            if (separator <= spellStart || separator == message.Length - 1
                || !int.TryParse(message.Substring(spellStart, separator - spellStart), out spellId))
            {
                return false;
            }

            recipients = message.Substring(separator + 1).Split(',');
            return recipients.Length > 0;
        }

        /// <summary>Legacy parser signature for callers that do not need the caster.</summary>
        public static bool TryParseActionMessage(string message, out int spellId, out string[] recipients)
        {
            return TryParseActionMessage(message, out _, out spellId, out recipients);
        }

        /// <summary>
        /// Parses CUREPLEASE_bufftimes_&lt;Name&gt;_&lt;id:remainingSeconds,...&gt;.
        /// Duplicate buff ids are retained because song families share status ids.
        /// </summary>
        public static bool TryParseBuffTimeMessage(
            string message, out string name, out BuffTimeRemaining[] buffs)
        {
            name = null;
            buffs = null;
            const string prefix = "CUREPLEASE_bufftimes_";
            if (message == null || !message.StartsWith(prefix, StringComparison.Ordinal))
            {
                return false;
            }

            int separator = message.IndexOf('_', prefix.Length);
            if (separator <= prefix.Length)
            {
                return false;
            }

            name = message.Substring(prefix.Length, separator - prefix.Length);
            string list = message.Substring(separator + 1);
            if (list.Length == 0)
            {
                buffs = Array.Empty<BuffTimeRemaining>();
                return true;
            }

            string[] parts = list.Split(',');
            var parsed = new List<BuffTimeRemaining>(parts.Length);
            foreach (string part in parts)
            {
                string[] fields = part.Split(':');
                if (fields.Length != 2
                    || !short.TryParse(fields[0], out short id)
                    || !int.TryParse(fields[1], out int seconds)
                    || seconds < 0)
                {
                    return false;
                }

                parsed.Add(new BuffTimeRemaining { BuffId = id, Seconds = seconds });
            }

            buffs = parsed.ToArray();
            return true;
        }

        /// <summary>
        /// Parses CUREPLEASE_buffs_&lt;Name&gt;_&lt;id1,id2,...&gt;. Public and static so the
        /// format can be verified without a live socket.
        /// </summary>
        public static bool TryParseBuffMessage(string message, out string name, out short[] buffs)
        {
            name = null;
            buffs = null;

            const string prefix = "CUREPLEASE_buffs_";
            if (message == null || !message.StartsWith(prefix, StringComparison.Ordinal))
            {
                return false;
            }

            int separator = message.IndexOf('_', prefix.Length);
            if (separator <= prefix.Length)
            {
                return false;
            }

            name = message.Substring(prefix.Length, separator - prefix.Length);
            string list = message.Substring(separator + 1);
            if (list.Length == 0)
            {
                buffs = Array.Empty<short>();
                return true;
            }

            string[] parts = list.Split(',');
            List<short> parsed = new List<short>(parts.Length);
            foreach (string part in parts)
            {
                if (!short.TryParse(part, out short id))
                {
                    return false;
                }

                parsed.Add(id);
            }

            buffs = parsed.ToArray();
            return true;
        }
    }
}
