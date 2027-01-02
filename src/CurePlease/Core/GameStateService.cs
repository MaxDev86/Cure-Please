using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using FFXI.Memory;

namespace CurePlease.Core
{
    public enum ConnectionState
    {
        Detached,
        AttachedNotLoggedIn,
        Connected,
        Lost,
    }

    /// <summary>Snapshot of one entity-array slot, as returned by <see cref="GameStateService.FindEntityByName"/>.</summary>
    public sealed class EntityInfo
    {
        public int Index { get; set; }
        public string Name { get; set; } = string.Empty;
        public uint ServerId { get; set; }
        public byte HealthPercent { get; set; }
        public byte Type { get; set; }
        public byte Race { get; set; }
        public int SpawnFlags { get; set; }
        public ushort Face { get; set; }

        /// <summary>Raw entity status field (1 = engaged/fighting).</summary>
        public uint Status { get; set; }

        /// <summary>Entity-array index of this entity's current target (0 when none).</summary>
        public ushort TargetIndex { get; set; }

        /// <summary>Distance from the local player in yalms.</summary>
        public float Distance { get; set; }
        public float X { get; set; }
        public float Y { get; set; }
        public float Z { get; set; }
    }

    /// <summary>One row of the local player's per-job status, from <see cref="GameStateService.GetJobStatuses"/>.</summary>
    public sealed class JobStatusRow
    {
        /// <summary>Job id 1-22 (index into the joblevels array).</summary>
        public int JobId { get; set; }
        public int Level { get; set; }

        /// <summary>True at 2100 spent job points; only meaningful when <see cref="Level"/> is 99.</summary>
        public bool Mastered { get; set; }

        /// <summary>Master level 0-50; 0 when not mastered.</summary>
        public int MasterLevel { get; set; }
        public int SpentJobPoints { get; set; }
    }

    /// <summary>
    /// Live point-in-time status of the local player for the Character Info Status tab,
    /// from <see cref="GameStateService.GetStatusInfo"/>. Exemplar fields are only
    /// meaningful when <see cref="MainJobMastered"/> is true (the client struct tracks
    /// the current main job and goes stale on a non-mastered one).
    /// </summary>
    public sealed class PlayerStatusInfo
    {
        public string Name { get; set; } = string.Empty;
        public byte MainJob { get; set; }
        public byte MainJobLevel { get; set; }
        public byte SubJob { get; set; }
        public byte SubJobLevel { get; set; }

        /// <summary>True when the main job has 2100 spent job points.</summary>
        public bool MainJobMastered { get; set; }

        /// <summary>Main job spent job points (0-2100; mastery progress).</summary>
        public int MainJobSpentJobPoints { get; set; }

        /// <summary>Main job master level 0-50; 0 when not mastered.</summary>
        public int MainJobMasterLevel { get; set; }

        /// <summary>Exemplar points into the current master level.</summary>
        public uint ExemplarPoints { get; set; }

        /// <summary>Exemplar points needed for the next master level (cap gauge at ML 50).</summary>
        public uint ExemplarPointsNeeded { get; set; }

        public uint HP { get; set; }
        public uint HPMax { get; set; }
        public uint HPP { get; set; }
        public uint MP { get; set; }
        public uint MPMax { get; set; }
        public uint MPP { get; set; }
        public uint TP { get; set; }
        public int ZoneId { get; set; }

        /// <summary>Client entity status name ("Engaged", "Standing", ...).</summary>
        public string EntityStatus { get; set; } = string.Empty;

        /// <summary>True while the position keeps changing across ticks (see <see cref="PlayerState.IsMoving"/>).</summary>
        public bool IsMoving { get; set; }

        /// <summary>How long the player has been standing still (casting settle window).</summary>
        public TimeSpan StationaryFor { get; set; }
        public short[] Buffs { get; set; } = Array.Empty<short>();

        public bool HasPet { get; set; }
        public string PetName { get; set; } = string.Empty;
        public int PetHPP { get; set; }
        public int PetMPP { get; set; }
        public uint PetTP { get; set; }
    }

    /// <summary>
    /// Owns the FFXI.Memory API instances (local player + optional monitored process)
    /// and produces one consistent <see cref="GameSnapshot"/> per engine tick.
    /// Replaces the legacy pattern of ~143 GetPartyMembers() calls per tick and
    /// unguarded API field access. Also watches for game-process death.
    /// </summary>
    public class GameStateService
    {
        public static bool EntityNamesEqual(string left, string right)
        {
            return string.Equals(NormalizeEntityName(left), NormalizeEntityName(right), StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeEntityName(string name)
        {
            return (name ?? string.Empty).Trim().Replace('・', ' ');
        }

        private readonly object _attachmentGate = new object();
        private EliteAPI _pl;
        private EliteAPI _monitored;
        private int _plProcessId;
        private int _monitoredProcessId;
        private const int PlayerDataDiagnosticIntervalMs = 30000;
        private bool _playerDataUnavailable;
        private DateTime _lastPlayerDataDiagnosticUtc = DateTime.MinValue;
        private DateTime _lastSecondaryJobReadDiagnosticUtc = DateTime.MinValue;
        private DateTime _lastSecondarySnapshotReadDiagnosticUtc = DateTime.MinValue;

        /// <summary>True while logged-in player data is unreadable and new decisions must be held.</summary>
        public virtual bool PlayerDataUnavailable => _playerDataUnavailable;

        /// <summary>Rate-limited player-read failure and recovery messages for the instance log.</summary>
        public event Action<string> PlayerDataDiagnostic;

        // ---- movement tracking (position deltas per sample) ----
        // The entity status has no "moving" value, so movement is derived from
        // X/Y/Z deltas. _lastMoveUtc feeds StationaryFor, which CastingService
        // waits on before casting (the server lags the client on movement stop).
        private float _prevPosX, _prevPosY, _prevPosZ;
        private int _prevPosZone = -1;
        private bool _hasPrevPos;
        private DateTime _lastMoveUtc = DateTime.MinValue;

        /// <summary>Position delta (squared, yalms) that counts as movement between two samples.</summary>
        private const float MoveEpsilonSq = 0.0001f; // 0.01 yalms

        /// <summary>
        /// How long the player has been standing still (TimeSpan.MaxValue before the
        /// first position sample this attach).
        /// </summary>
        public virtual TimeSpan StationaryFor
        {
            get
            {
                return _lastMoveUtc == DateTime.MinValue ? TimeSpan.MaxValue : DateTime.UtcNow - _lastMoveUtc;
            }
        }

        /// <summary>True when the latest two position samples differ.</summary>
        public bool IsPlayerMoving { get; private set; }

        public ConnectionState State { get; private set; } = ConnectionState.Detached;

        /// <summary>Raised whenever <see cref="State"/> changes.</summary>
        public event Action<ConnectionState> StateChanged;

        private Serilog.ILogger _logger;

        /// <summary>File logger of the tab that owns this attachment, so its lines name the character.</summary>
        public Serilog.ILogger Logger
        {
            get => _logger ?? Serilog.Log.Logger;
            set => _logger = value;
        }

        /// <summary>Last error that drove the state to <see cref="ConnectionState.Lost"/>, if any.</summary>
        public string LastError { get; private set; }

        public bool IsAttached
        {
            get { lock (_attachmentGate) { return _pl != null; } }
        }

        public bool IsMonitoredAttached
        {
            get { lock (_attachmentGate) { return _monitored != null; } }
        }

        public int MonitoredProcessId
        {
            get { lock (_attachmentGate) { return _monitoredProcessId; } }
        }

        /// <summary>
        /// Raw <see cref="FFXI.Memory.LoginStatus"/> value from the most recent
        /// <see cref="TakeSnapshot"/> call (-1 = never read). The engine uses this to
        /// distinguish zoning (Loading) from sitting at the login screen. Protected
        /// setter so snapshot-faking tests can drive zone transitions.
        /// </summary>
        public int LastLoginStatus { get; protected set; } = -1;

        public void Attach(int processId)
        {
            lock (_attachmentGate)
            {
                Detach();
                _pl = new EliteAPI(processId);
                _plProcessId = processId;
                SetState(ConnectionState.AttachedNotLoggedIn);
            }
        }

        public void AttachMonitored(int processId)
        {
            lock (_attachmentGate)
            {
                DetachMonitored();
                _monitored = new EliteAPI(processId);
                _monitoredProcessId = processId;
            }
        }

        public void DetachMonitored()
        {
            lock (_attachmentGate)
            {
                _monitored?.Dispose();
                _monitored = null;
                _monitoredProcessId = 0;
            }
        }

        public void Detach()
        {
            lock (_attachmentGate)
            {
                DetachMonitored();
                _pl?.Dispose();
                _pl = null;
                _plProcessId = 0;
                ResetPlayerDataAvailability();
                _lastSecondaryJobReadDiagnosticUtc = DateTime.MinValue;
                ResetMovementTracking();
                SetState(ConnectionState.Detached);
            }
        }

        /// <summary>Drops movement history (attach/login/zone boundaries).</summary>
        private void ResetMovementTracking()
        {
            _hasPrevPos = false;
            _prevPosZone = -1;
            _lastMoveUtc = DateTime.MinValue;
            IsPlayerMoving = false;
        }

        /// <summary>
        /// Samples the local player's current position outside the snapshot loop and
        /// updates movement history. Returns false when attached position data is unavailable.
        /// </summary>
        public virtual bool RefreshPlayerMovement()
        {
            lock (_attachmentGate)
            {
                if (_pl == null)
                {
                    return false;
                }

                try
                {
                    EliteAPI.EntityEntry entity = _pl.Entity.GetStaticEntity(_pl.Entity.LocalPlayerIndex);
                    if (entity == null || entity.ServerID == 0)
                    {
                        return false;
                    }

                    UpdateMovement(entity.X, entity.Y, entity.Z, _pl.Player.ZoneId);
                    return true;
                }
                catch
                {
                    return false;
                }
            }
        }

        /// <summary>Reads fresh local-player coordinates and zone for pre-dispatch target validation.</summary>
        public virtual bool TryGetLocalPlayerPosition(out int zoneId, out float x, out float y, out float z)
        {
            zoneId = 0;
            x = y = z = 0;
            if (_pl == null)
            {
                return false;
            }

            try
            {
                EliteAPI.EntityEntry entity = _pl.Entity.GetStaticEntity(_pl.Entity.LocalPlayerIndex);
                if (entity == null || entity.ServerID == 0)
                {
                    return false;
                }

                zoneId = _pl.Player.ZoneId;
                x = entity.X;
                y = entity.Y;
                z = entity.Z;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private bool UpdateMovement(float x, float y, float z, int zoneId)
        {
            // A zone change without a load screen (rare) counts as movement so casts settle.
            bool moved = false;
            if (_hasPrevPos)
            {
                if (_prevPosZone == zoneId)
                {
                    float dx = x - _prevPosX, dy = y - _prevPosY, dz = z - _prevPosZ;
                    moved = dx * dx + dy * dy + dz * dz > MoveEpsilonSq;
                }
                else
                {
                    moved = true;
                }
            }

            if (!_hasPrevPos || moved)
            {
                _lastMoveUtc = DateTime.UtcNow;
            }

            _prevPosX = x;
            _prevPosY = y;
            _prevPosZ = z;
            _prevPosZone = zoneId;
            _hasPrevPos = true;
            IsPlayerMoving = moved;
            return moved;
        }

        /// <summary>
        /// Reads the game once and returns a snapshot, or null when the player is not
        /// logged in, the process is gone, or logged-in player data is temporarily
        /// unreadable. Virtual so headless tests can feed the engine synthetic snapshots.
        /// </summary>
        public virtual GameSnapshot TakeSnapshot()
        {
            lock (_attachmentGate)
            {
                return TakeSnapshotCore();
            }
        }

        private GameSnapshot TakeSnapshotCore()
        {
            if (_pl == null)
            {
                return null;
            }

            if (ProcessGone(_plProcessId))
            {
                LastError = "Game process exited";
                ResetPlayerDataAvailability();
                SetState(ConnectionState.Lost);
                return null;
            }

            if (_monitoredProcessId != 0 && ProcessGone(_monitoredProcessId))
            {
                Logger.Information("Monitored game process {ProcessId} exited; continuing without it", _monitoredProcessId);
                DetachMonitored();
            }

            try
            {
                LastLoginStatus = _pl.Player.LoginStatus;
                if (LastLoginStatus != (int)LoginStatus.LoggedIn)
                {
                    ResetPlayerDataAvailability();
                    ResetMovementTracking();
                    SetState(ConnectionState.AttachedNotLoggedIn);
                    return null;
                }

                EliteAPI.PlayerInfo info;
                try
                {
                    info = _pl.Player.GetPlayerInfo();
                }
                catch (Exception ex)
                {
                    SetPlayerDataUnavailable("player read failed: " + ex.Message, null);
                    return null;
                }

                if (info == null)
                {
                    SetPlayerDataUnavailable("native player read failed", null);
                    return null;
                }

                if (!TryValidatePlayerInfo(info, out string invalidReason))
                {
                    SetPlayerDataUnavailable(invalidReason, info);
                    return null;
                }

                PlayerState player = new PlayerState
                {
                    Name = _pl.Player.Name ?? string.Empty,
                    ServerId = _pl.Player.ServerID,
                    HP = _pl.Player.HP,
                    MP = _pl.Player.MP,
                    HPP = _pl.Player.HPP,
                    MPP = _pl.Player.MPP,
                    TP = _pl.Player.TP,
                    HPMax = info.HPMax,
                    MPMax = info.MPMax,
                    MainJob = info.MainJob,
                    MainJobLevel = info.MainJobLevel,
                    MainJobMasterLevel = _pl.Player.GetMasterLevel(info.MainJob),
                    SubJob = info.SubJob,
                    SubJobLevel = info.SubJobLevel,
                    ZoneId = _pl.Player.ZoneId,
                    EntityStatus = _pl.Player.PlayerState,
                    Buffs = info.Buffs ?? Array.Empty<short>(),
                    X = _pl.Player.X,
                    Y = _pl.Player.Y,
                    Z = _pl.Player.Z,
                };

                player.IsMoving = UpdateMovement(player.X, player.Y, player.Z, player.ZoneId);
                player.StationaryFor = StationaryFor;

                List<PartyMemberState> plMembers = ReadPartyMembers(_pl);
                if (!TryValidatePlayerPartyIdentity(player, plMembers, out string partyReason))
                {
                    SetPlayerDataUnavailable(partyReason, info);
                    return null;
                }

                List<PartyMemberState> monitoredMembers = null;
                string monitoredName = null;
                if (_monitored != null)
                {
                    try
                    {
                        if (_monitored.Player.LoginStatus == (int)LoginStatus.LoggedIn)
                        {
                            monitoredName = _monitored.Player.Name ?? string.Empty;
                            monitoredMembers = ReadPartyMembers(_monitored);
                        }
                    }
                    catch (Exception ex)
                    {
                        LogSecondarySnapshotReadFailure("Monitored party", ex);
                    }
                }

                bool useMonitoredParty = ShouldUseMonitoredParty(
                    player.Name, monitoredName, plMembers, monitoredMembers);

                GameSnapshot snapshot = new GameSnapshot
                {
                    Timestamp = DateTime.UtcNow,
                    Player = player,
                    PartyMembers = useMonitoredParty ? monitoredMembers : plMembers,
                    PartyFromMonitored = useMonitoredParty,
                    MonitoredName = monitoredName,
                };

                try
                {
                    EliteAPI.BuffTimeRemaining[] buffTimes = _pl.Player.GetBuffTimes();
                    if (buffTimes != null)
                    {
                        snapshot.PlayerBuffTimesAvailable = true;
                        snapshot.PlayerBuffTimes = buffTimes.Select(buff => new BuffTimeRemaining
                        {
                            BuffId = buff.BuffId,
                            Seconds = buff.Seconds,
                        }).ToArray();
                    }
                }
                catch
                {
                    // The addon's 0x63 feed remains available when direct memory reads fail.
                }

                if (monitoredMembers != null)
                {
                    try
                    {
                        EliteAPI.PlayerInfo monitoredInfo = _monitored.Player.GetPlayerInfo();
                        if (monitoredInfo != null)
                        {
                            snapshot.MonitoredBuffs = monitoredInfo.Buffs ?? Array.Empty<short>();
                        }
                        snapshot.MonitoredStatus = _monitored.Player.PlayerState;
                    }
                    catch (Exception ex)
                    {
                        LogSecondarySnapshotReadFailure("Monitored player", ex);
                    }
                }

                if (_monitored != null)
                {
                    try
                    {
                        EliteAPI.TargetInfo monitoredTarget = _monitored.Target.GetTargetInfo();
                        if (monitoredTarget != null && monitoredTarget.TargetId != 0)
                        {
                            snapshot.MonitoredTarget = FindEntityByServerId(monitoredTarget.TargetId);
                        }
                    }
                    catch (Exception ex)
                    {
                        LogSecondarySnapshotReadFailure("Monitored target", ex);
                    }
                }

                try
                {
                    EliteAPI allianceSource = useMonitoredParty ? _monitored : _pl;
                    EliteAPI.AllianceInfo alliance = allianceSource.Party.GetAllianceInfo();
                    snapshot.Alliance = new AllianceState
                    {
                        PartyCounts = new[] { alliance.Party0Count, alliance.Party1Count, alliance.Party2Count },
                        PartyLeaderIds = new[] { (uint)alliance.Party0LeaderId, (uint)alliance.Party1LeaderId, (uint)alliance.Party2LeaderId },
                    };
                }
                catch
                {
                    // Alliance info is display/metadata only — never fail the snapshot over it.
                }

                try
                {
                    EliteAPI.TargetInfo target = _pl.Target.GetTargetInfo();
                    if (target != null)
                    {
                        snapshot.TargetId = target.TargetId;
                        snapshot.TargetIndex = target.TargetIndex;
                        snapshot.TargetName = target.TargetName ?? string.Empty;
                        snapshot.TargetHpp = target.TargetHealthPercent;
                    }
                }
                catch (Exception ex)
                {
                    LogSecondarySnapshotReadFailure("PL target", ex);
                }

                int petEntityIndex = 0;
                try
                {
                    // Pet data is best-effort (GEO luopan). PetIndex is 0 when no pet is
                    // out — entity slot 0 must NOT be read as a pet in that case.
                    petEntityIndex = _pl.Player.PetIndex;
                    snapshot.PetIndex = (ushort)petEntityIndex;
                    if (petEntityIndex == 0)
                    {
                        snapshot.Pet = PetSnapshot.ConfirmedNoPet();
                    }
                    else
                    {
                        EliteAPI.XiEntity pet = _pl.Entity.GetEntity(petEntityIndex);
                        EntityInfo petInfo = DescribeEntity(pet, petEntityIndex);
                        snapshot.Pet = petInfo != null
                            ? PetSnapshot.FromEntity(petInfo)
                            : PetSnapshot.Unreadable(petEntityIndex);
                        if (pet != null)
                        {
                            snapshot.PetHealthPercent = pet.HealthPercent;
                            snapshot.PetDistance = pet.Distance;
                        }
                    }
                }
                catch
                {
                    snapshot.Pet = PetSnapshot.Unreadable(petEntityIndex);
                    snapshot.PetIndex = 0;
                }

                SetState(ConnectionState.Connected);
                ClearPlayerDataUnavailable(player);
                return snapshot;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                ResetPlayerDataAvailability();
                SetState(ConnectionState.Lost);
                return null;
            }
        }

        /// <summary>Reads the PL's current HP without creating another engine snapshot.</summary>
        public virtual uint GetCurrentHp()
        {
            if (_pl == null) return 0;
            try { return _pl.Player.HP; } catch { return 0; }
        }

        /// <summary>Reads the PL's current max HP without creating another engine snapshot.</summary>
        public virtual uint GetCurrentHpMax()
        {
            if (_pl == null) return 0;
            try { return _pl.Player.HPMax; } catch { return 0; }
        }

        private static List<PartyMemberState> ReadPartyMembers(EliteAPI api)
        {
            var members = new List<PartyMemberState>(18);
            foreach (EliteAPI.PartyMember m in api.Party.GetPartyMembers())
            {
                members.Add(new PartyMemberState
                {
                    MemberNumber = m.MemberNumber,
                    PartyIndex = (byte)(m.MemberNumber / 6),
                    EntityIndex = m.Index,
                    Name = m.Name ?? string.Empty,
                    ServerId = m.ID,
                    TargetIndex = m.TargetIndex,
                    CurrentHP = m.CurrentHP,
                    CurrentMP = m.CurrentMP,
                    CurrentTP = m.CurrentTP,
                    CurrentHPP = m.CurrentHPP,
                    CurrentMPP = m.CurrentMPP,
                    Zone = m.Zone,
                    MainJob = m.MainJob,
                    MainJobLevel = m.MainJobLvl,
                    SubJob = m.SubJob,
                    SubJobLevel = m.SubJobLvl,
                    Active = m.Active != 0,
                });
            }

            return members;
        }

        /// <summary>
        /// Legacy cross-client rule: when the PL has no other own-party members, use
        /// the monitored client's roster for display and named cures. Entity indexes
        /// are zone-wide, so range checks still resolve them through the PL client.
        /// </summary>
        public static bool ShouldUseMonitoredParty(
            string plName,
            string monitoredName,
            IReadOnlyList<PartyMemberState> plMembers,
            IReadOnlyList<PartyMemberState> monitoredMembers)
        {
            if (string.IsNullOrEmpty(monitoredName) || monitoredMembers == null)
            {
                return false;
            }

            bool monitoredInParty = monitoredMembers.Any(m => m.Active
                && m.MemberNumber < 6
                && m.Name.Equals(monitoredName, StringComparison.OrdinalIgnoreCase));
            if (!monitoredInParty)
            {
                return false;
            }

            bool plHasParty = plMembers != null && plMembers.Any(m => m.Active
                && m.MemberNumber < 6
                && m.Name.Length > 0
                && !m.Name.Equals(plName, StringComparison.OrdinalIgnoreCase));
            return !plHasParty;
        }

        /// <summary>Sends a command line to the game (e.g. /ma, /ja, /item). Returns false unless it was queued.</summary>
        public virtual bool SendCommand(string command)
        {
            return TrySendCommand(command, out _);
        }

        /// <summary>
        /// Attempts to queue a command through Windower's shared-memory channel.
        /// A busy channel is transient and does not mark an otherwise live client as lost.
        /// </summary>
        public virtual bool TrySendCommand(string command, out string error)
        {
            if (_pl == null || State != ConnectionState.Connected)
            {
                error = "PL is detached or not connected";
                return false;
            }

            try
            {
                if (_pl.ThirdParty.TrySendString(command, out error))
                {
                    return true;
                }

                LastError = "Send failed: " + error;
                Logger.Warning("Command was not queued: {Command}; {Error}", command, error);
                return false;
            }
            catch (Exception ex)
            {
                // A dead/unresponsive client must not crash the caller — mark the
                // connection lost so the engine stops firing into a corpse.
                error = ex.Message;
                Logger.Warning(ex, "SendString failed: {Command}", command);
                LastError = "Send failed: " + ex.Message;
                SetState(ConnectionState.Lost);
                return false;
            }
        }

        /// <summary>Cast bar fill ratio for the local player: 1.0 idle, ramps 0 -&gt; 1 while casting; -1 when unavailable.</summary>
        public virtual float GetCastBarPercent()
        {
            if (_pl == null)
            {
                return -1f;
            }

            try
            {
                return _pl.CastBar.Percent;
            }
            catch
            {
                return -1f;
            }
        }

        /// <summary>Resolves a spell from the resource database; null when unknown. Never throws on bad names.</summary>
        public virtual EliteAPI.ISpell FindSpell(string name)
        {
            if (_pl == null || string.IsNullOrWhiteSpace(name))
            {
                return null;
            }

            try
            {
                EliteAPI.ISpell spell = _pl.Resources.GetSpell(name.Trim(), 0);
                if (spell == null || spell.Name == null || spell.Name.Length == 0 || string.IsNullOrEmpty(spell.Name[0]))
                {
                    return null;
                }

                return spell;
            }
            catch
            {
                return null;
            }
        }

        public virtual bool KnowsSpell(uint spellId)
        {
            if (_pl == null)
            {
                return false;
            }

            try
            {
                return _pl.Player.HasSpell(spellId);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>True when the character's known-ability mask has the ability (false when detached).</summary>
        /// <param name="abilityId">Ability id (Windower job_abilities.lua id / IAbility.ID).</param>
        /// <returns>True when the ability bit is set.</returns>
        public virtual bool KnowsAbility(int abilityId)
        {
            if (_pl == null || abilityId <= 0)
            {
                return false;
            }

            try
            {
                return _pl.Player.HasAbility((ushort)abilityId);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// True when the spell is castable on the current main or sub job at its level.
        /// <see cref="KnowsSpell"/> only reports "ever learned" — the client's
        /// known-spell mask is account-wide (Windower's get_spells() exposes the same
        /// mask and likewise lists Cure III on a BRD who once leveled WHM), so this
        /// gate is what stops off-job casts. Mirrors GearSwap's check_spell job/level
        /// test. LevelRequired is indexed by job id; &lt;= 0 = not available to that job.
        /// Resource levels above 99 are main-job-only and require main-job level 99.
        /// </summary>
        public virtual bool MeetsSpellLevelRequirement(EliteAPI.ISpell spell)
        {
            if (_pl == null || spell == null || spell.LevelRequired == null)
            {
                return false;
            }

            EliteAPI.PlayerInfo info;
            try
            {
                info = _pl.Player.GetPlayerInfo();
            }
            catch (Exception ex)
            {
                LogSecondaryJobReadFailure("read threw " + ex.GetType().Name + ": " + ex.Message, null);
                return false;
            }

            if (info == null)
            {
                LogSecondaryJobReadFailure("native player read failed", null);
                return false;
            }
            if (!TryValidatePlayerInfo(info, out string reason))
            {
                LogSecondaryJobReadFailure(reason, info);
                return false;
            }

            return LevelOk(spell.LevelRequired, info.MainJob, info.MainJobLevel, isMainJob: true)
                || SubJobLevelOk(spell, info.SubJob, info.SubJobLevel);
        }

        /// <summary>Checks spell levels against the job data already validated for the current snapshot.</summary>
        public virtual bool MeetsSpellLevelRequirement(EliteAPI.ISpell spell, PlayerState player)
        {
            if (spell == null || spell.LevelRequired == null || player == null || player.MainJob == 0)
            {
                return false;
            }

            return LevelOk(spell.LevelRequired, player.MainJob, player.MainJobLevel, isMainJob: true)
                || SubJobLevelOk(spell, player.SubJob, player.SubJobLevel);
        }

        private static bool SubJobLevelOk(EliteAPI.ISpell spell, int job, int level)
        {
            string name = spell.Name != null && spell.Name.Length > 0 ? spell.Name[0] : null;
            return !BuffCatalog.IsMainJobOnly(name)
                && LevelOk(spell.LevelRequired, job, level, isMainJob: false);
        }

        private static bool LevelOk(short[] levels, int job, int level, bool isMainJob)
        {
            if (job < 0 || job >= levels.Length || levels[job] <= 0)
            {
                return false;
            }

            int required = levels[job];
            return required > 99 ? isMainJob && level >= 99 : required <= level;
        }

        /// <summary>Coordinate-derived 3D distance to an entity; float.MaxValue when either position is unreadable.</summary>
        public virtual float GetEntityDistance(uint targetIndex)
        {
            if (_pl == null || targetIndex > int.MaxValue)
            {
                return float.MaxValue;
            }

            try
            {
                return GetDistanceBetweenEntities(_pl.Entity.LocalPlayerIndex, (int)targetIndex);
            }
            catch
            {
                return float.MaxValue;
            }
        }

        /// <summary>
        /// Finds a spawned entity by display name (case-insensitive) in the client entity
        /// array (2304 slots). Null when not found or unreadable. Costs one full array
        /// scan — callers should use it at tick rate at most, not per candidate.
        /// </summary>
        public virtual EntityInfo FindEntityByName(string name)
        {
            if (_pl == null || string.IsNullOrWhiteSpace(name))
            {
                return null;
            }

            string wanted = name.Trim();
            for (int i = 0; i < 2304; i++)
            {
                EliteAPI.XiEntity entity;
                try
                {
                    entity = _pl.Entity.GetEntity(i);
                }
                catch
                {
                    return null;
                }

                if (entity != null && !string.IsNullOrEmpty(entity.Name)
                    && EntityNamesEqual(entity.Name, wanted))
                {
                    return DescribeEntity(entity, i);
                }
            }

            return null;
        }

        /// <summary>Finds all spawned entities with a display name; null when the entity array cannot be read.</summary>
        public virtual IReadOnlyList<EntityInfo> FindEntitiesByName(string name)
        {
            if (_pl == null || string.IsNullOrWhiteSpace(name))
            {
                return null;
            }

            string wanted = name.Trim();
            var matches = new List<EntityInfo>();
            for (int i = 0; i < 2304; i++)
            {
                EliteAPI.XiEntity entity;
                try
                {
                    entity = _pl.Entity.GetEntity(i);
                }
                catch
                {
                    return null;
                }

                if (entity != null && !string.IsNullOrEmpty(entity.Name)
                    && EntityNamesEqual(entity.Name, wanted))
                {
                    matches.Add(DescribeEntity(entity, i));
                }
            }

            return matches;
        }

        /// <summary>Finds a spawned entity by its stable server ID. Costs one full entity-array scan.</summary>
        public virtual EntityInfo FindEntityByServerId(uint serverId)
        {
            if (_pl == null || serverId == 0)
            {
                return null;
            }

            for (int i = 0; i < 2304; i++)
            {
                EliteAPI.XiEntity entity;
                try
                {
                    entity = _pl.Entity.GetEntity(i);
                }
                catch
                {
                    return null;
                }

                if (entity != null && entity.ServerID == serverId)
                {
                    return DescribeEntity(entity, i);
                }
            }

            return null;
        }

        /// <summary>Reads the entity-array slot directly (resolve a TargetIndex to a name).</summary>
        public virtual EntityInfo FindEntityByIndex(int index)
        {
            if (_pl == null || index <= 0)
            {
                return null;
            }

            try
            {
                return DescribeEntity(_pl.Entity.GetEntity(index), index);
            }
            catch
            {
                return null;
            }
        }

        private static EntityInfo DescribeEntity(EliteAPI.XiEntity entity, int index)
        {
            if (entity == null || string.IsNullOrEmpty(entity.Name))
            {
                return null;
            }

            return new EntityInfo
            {
                Index = index,
                Name = entity.Name,
                ServerId = entity.ServerID,
                HealthPercent = entity.HealthPercent,
                Type = entity.Type,
                Race = entity.Race,
                SpawnFlags = entity.SpawnFlags,
                Face = entity.Face,
                Status = entity.Status,
                TargetIndex = entity.TargetingIndex,
                Distance = entity.Distance,
                X = entity.X,
                Y = entity.Y,
                Z = entity.Z,
            };
        }

        /// <summary>3D distance in yalms between two entity-array slots; float.MaxValue when either is unreadable.</summary>
        public virtual float GetDistanceBetweenEntities(int indexA, int indexB)
        {
            if (_pl == null)
            {
                return float.MaxValue;
            }

            try
            {
                EliteAPI.EntityEntry a = _pl.Entity.GetStaticEntity(indexA);
                EliteAPI.EntityEntry b = _pl.Entity.GetStaticEntity(indexB);
                if (a == null || b == null || a.ServerID == 0 || b.ServerID == 0)
                {
                    return float.MaxValue;
                }

                return Distance3D(a.X, a.Y, a.Z, b.X, b.Y, b.Z);
            }
            catch
            {
                return float.MaxValue;
            }
        }

        private static float Distance3D(float ax, float ay, float az, float bx, float by, float bz)
        {
            float dx = ax - bx;
            float dy = ay - by;
            float dz = az - bz;
            return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        /// <summary>True while the client-side auto-follow flag is set (live-verified memory state).</summary>
        public virtual bool IsAutoFollowActive()
        {
            if (_pl == null)
            {
                return false;
            }

            try
            {
                return _pl.AutoFollow.IsAutoFollowing;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Points the auto-follow state struct at an entity (index + server id written to both fields).</summary>
        public virtual bool SetAutoFollowInfo(int entityIndex, uint serverId)
        {
            if (_pl == null)
            {
                return false;
            }

            try
            {
                return _pl.AutoFollow.SetAutoFollowInfo((uint)entityIndex, serverId, (uint)entityIndex, serverId);
            }
            catch (Exception ex)
            {
                Logger.Warning(ex, "SetAutoFollowInfo failed");
                return false;
            }
        }

        /// <summary>
        /// Writes the auto-run destination (ABSOLUTE world coordinates — the struct
        /// tracks the followee live; verified in FFXI.Memory docs/maps.md).
        /// </summary>
        public virtual bool SetAutoFollowCoords(float x, float y, float z)
        {
            if (_pl == null)
            {
                return false;
            }

            try
            {
                return _pl.AutoFollow.SetAutoFollowCoords(x, y, z);
            }
            catch (Exception ex)
            {
                Logger.Warning(ex, "SetAutoFollowCoords failed");
                return false;
            }
        }

        /// <summary>Sets the client-side auto-follow flag on/off.</summary>
        public virtual bool SetAutoFollow(bool on)
        {
            if (_pl == null)
            {
                return false;
            }

            try
            {
                _pl.AutoFollow.IsAutoFollowing = on;
                return true;
            }
            catch (Exception ex)
            {
                Logger.Warning(ex, "SetAutoFollow({On}) failed", on);
                return false;
            }
        }

        /// <summary>Reads the PL's current target server ID; zero when untargeted or unavailable.</summary>
        public virtual uint GetCurrentTargetServerId()
        {
            if (_pl == null)
            {
                return 0;
            }

            try
            {
                return _pl.Target.GetTargetInfo()?.TargetId ?? 0;
            }
            catch (Exception ex)
            {
                Logger.Warning(ex, "Reading the current target failed");
                return 0;
            }
        }

        /// <summary>Sets the player's current target by entity-array index (0 clears). Used by native /follow mode and exact-target casts.</summary>
        public virtual bool SetTargetByIndex(int entityIndex)
        {
            if (_pl == null)
            {
                return false;
            }

            try
            {
                return _pl.Target.SetTarget(entityIndex);
            }
            catch (Exception ex)
            {
                Logger.Warning(ex, "SetTarget({Index}) failed", entityIndex);
                return false;
            }
        }

        /// <summary>
        /// Raw client spell-recast counter; 0 when ready, -1 when detached or unreadable.
        /// The counter's unit is not confirmed, so callers must only use it for readiness.
        /// </summary>
        public virtual int GetSpellRecast(int spellIndex)
        {
            if (_pl == null)
            {
                return -1;
            }

            try
            {
                return _pl.Recast.GetSpellRecast(spellIndex);
            }
            catch
            {
                return -1;
            }
        }

        private const int MaxContainerSlots = 80;
        private HashSet<int> _ownedItemIds;
        private DateTime _ownedItemsScannedUtc = DateTime.MinValue;

        /// <summary>
        /// Item ids owned across the portable containers (inventory, satchel, sack, case,
        /// wardrobes 1-8). Used for gear detection as a fallback when the equipment table
        /// (see <see cref="GetEquippedItemIds"/>) is unavailable. Cached for 30 s —
        /// scans cover at most 960 slots.
        /// </summary>
        public virtual IReadOnlyCollection<int> GetOwnedItemIds()
        {
            if (_pl == null)
            {
                return new HashSet<int>();
            }

            if (_ownedItemIds != null && DateTime.UtcNow - _ownedItemsScannedUtc < TimeSpan.FromSeconds(30))
            {
                return _ownedItemIds;
            }

            var ids = new HashSet<int>();
            int[] containers =
            {
                (int)StorageContainer.Inventory,
                (int)StorageContainer.Satchel,
                (int)StorageContainer.Sack,
                (int)StorageContainer.Case,
                (int)StorageContainer.Wardrobe,
                (int)StorageContainer.Wardrobe2,
                (int)StorageContainer.Wardrobe3,
                (int)StorageContainer.Wardrobe4,
                (int)StorageContainer.Wardrobe5,
                (int)StorageContainer.Wardrobe6,
                (int)StorageContainer.Wardrobe7,
                (int)StorageContainer.Wardrobe8,
            };

            foreach (int container in containers)
            {
                try
                {
                    int capacity = _pl.Inventory.GetContainerMaxCount(container);
                    if (capacity <= 0 && _pl.Inventory.GetContainerCount(container) <= 0)
                    {
                        continue;
                    }

                    // The native capacity anchor can be unavailable while LuaCore bag reads still work.
                    int lastSlot = capacity > 0 ? Math.Min(MaxContainerSlots, capacity) : MaxContainerSlots;
                    // Items can sit in any slot, so the item count says nothing about the last one used.
                    // Slot 0 is a placeholder (id 0xFFFF); real items use slots 1 to capacity, inclusive.
                    for (int slot = 1; slot <= lastSlot; slot++)
                    {
                        EliteAPI.InventoryItem item = _pl.Inventory.GetContainerItem(container, slot);
                        if (item != null && item.Id != 0)
                        {
                            ids.Add((int)item.Id);
                        }
                    }
                }
                catch
                {
                    // A disabled/absent container must not fail the whole scan.
                }
            }

            _ownedItemIds = ids;
            _ownedItemsScannedUtc = DateTime.UtcNow;
            return ids;
        }

        /// <summary>Forces the next ownership check to rescan after an item-use attempt.</summary>
        public virtual void InvalidateOwnedItemCache()
        {
            _ownedItemIds = null;
            _ownedItemsScannedUtc = DateTime.MinValue;
        }

        private Dictionary<int, int> _equippedItemIds;
        private DateTime _equippedItemsScannedUtc = DateTime.MinValue;

        /// <summary>
        /// Item ids currently equipped, keyed by <see cref="EquipmentSlot"/> value
        /// (Main=0, Sub=1, Range=2, ...). Read from the client's live equipment table;
        /// cached for 5 s. Empty when not attached or the table is unavailable.
        /// </summary>
        public virtual IReadOnlyDictionary<int, int> GetEquippedItemIds()
        {
            if (_pl == null)
            {
                return new Dictionary<int, int>();
            }

            if (_equippedItemIds != null && DateTime.UtcNow - _equippedItemsScannedUtc < TimeSpan.FromSeconds(5))
            {
                return _equippedItemIds;
            }

            var ids = new Dictionary<int, int>();
            for (int slot = 0; slot < 16; slot++)
            {
                try
                {
                    EliteAPI.InventoryItem item = _pl.Inventory.GetEquippedItem(slot);
                    if (item != null && item.Id != 0 && item.Id != 65535)
                    {
                        ids[slot] = item.Id;
                    }
                }
                catch
                {
                    // A missing equipment table must not fail the whole scan.
                }
            }

            _equippedItemIds = ids;
            _equippedItemsScannedUtc = DateTime.UtcNow;
            return ids;
        }

        /// <summary>Resource id used to correlate a local ability's action packet; 0 when unresolved.</summary>
        public virtual int FindAbilityId(string abilityName)
        {
            if (_pl == null || string.IsNullOrWhiteSpace(abilityName))
            {
                return 0;
            }

            try
            {
                EliteAPI.IAbility ability = _pl.Resources.GetAbility(abilityName.Trim(), 0);
                return ability == null ? 0 : ability.ID;
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>Resource id used to correlate a local item's action packet; 0 when unresolved.</summary>
        public virtual int FindItemId(string itemName)
        {
            if (_pl == null || string.IsNullOrWhiteSpace(itemName))
            {
                return 0;
            }

            try
            {
                EliteAPI.IItem item = _pl.Resources.GetItem(itemName.Trim(), 0);
                return item == null ? 0 : (int)item.ItemID;
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>True when the local player has the named job ability learned/available.</summary>
        public virtual bool HasAbility(string abilityName)
        {
            if (_pl == null || string.IsNullOrWhiteSpace(abilityName))
            {
                return false;
            }

            try
            {
                EliteAPI.IAbility ability = _pl.Resources.GetAbility(abilityName.Trim(), 0);
                return ability != null && ability.ID != 0 && _pl.Player.HasAbility(ability.ID);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// True when the named ability can be used by the current job combination, ignoring
        /// transient menu state. SCH stratagems only appear in the JA menu — and thus in
        /// the known-ability mask — while the matching Arts is active (live-verified:
        /// white bits flip on under Light Arts, off under Dark Arts), so the raw mask
        /// false-reports them as unavailable; they are granted automatically by job level.
        /// Merit-gated stratagems still rely on the mask; this method does not query the merit-rank API.
        /// </summary>
        /// <param name="abilityName">English ability name, e.g. "Accession".</param>
        /// <returns>True when the ability is usable now or once its Arts is active.</returns>
        public virtual bool HasAbilityForUse(string abilityName)
        {
            if (HasAbility(abilityName))
            {
                return true;
            }

            AbilityCatalogEntry entry = AbilityCatalog.FindByName(abilityName);
            if (entry == null || _pl == null)
            {
                return false;
            }

            try
            {
                return AbilityLearning.StratagemAccessible(entry,
                    _pl.Player.MainJob, _pl.Player.MainJobLevel,
                    _pl.Player.SubJob, _pl.Player.SubJobLevel,
                    AnyJobMastered());
            }
            catch
            {
                return false;
            }
        }

        /// <summary>True when any of the 22 jobs is master leveled (ML gates sub-job Rapture/Ebullience).</summary>
        private bool AnyJobMastered()
        {
            try
            {
                for (int job = 1; job <= 22; job++)
                {
                    if (_pl.Player.GetMasterLevel(job) > 0)
                    {
                        return true;
                    }
                }
            }
            catch
            {
                // ML reads are best-effort; a failed read just fails the 55-tier check closed.
            }

            return false;
        }

        /// <summary>
        /// Temporary diagnostic for the HasAbility false-negative seen live: reports the
        /// resource id and raw mask probes through the live attachment so we can tell a
        /// resource-lookup miss apart from a broken ability-mask read. Soul Voice (bit 25)
        /// and Valor Minuet V (spell 398) are known-set references on the test character.
        /// </summary>
        public virtual string AbilityDebugProbe(string abilityName)
        {
            if (_pl == null)
            {
                return " [probe: detached]";
            }

            try
            {
                EliteAPI.IAbility a = _pl.Resources.GetAbility(abilityName.Trim(), 0);
                return " [probe: resId=" + a.ID
                    + " has(resId)=" + _pl.Player.HasAbility(a.ID)
                    + " has(163)=" + _pl.Player.HasAbility(163)
                    + " has(25)=" + _pl.Player.HasAbility(25)
                    + " spell398=" + _pl.Player.HasSpell(398) + "]";
            }
            catch (Exception ex)
            {
                return " [probe ex: " + ex.Message + "]";
            }
        }

        /// <summary>Raw recast remaining; 0 when ready, -1 when detached or unreadable.</summary>
        public virtual int GetAbilityRecast(string abilityName)
        {
            if (_pl == null || string.IsNullOrWhiteSpace(abilityName))
            {
                return -1;
            }

            try
            {
                EliteAPI.IAbility ability = _pl.Resources.GetAbility(abilityName.Trim(), 0);
                if (ability == null || ability.ID == 0)
                {
                    return -1;
                }

                List<int> timerIds = _pl.Recast.GetAbilityIds();
                for (int i = 0; i < timerIds.Count; i++)
                {
                    if (timerIds[i] == ability.TimerID)
                    {
                        return _pl.Recast.GetAbilityRecast(i);
                    }
                }

                return 0;
            }
            catch
            {
                return -1;
            }
        }

        /// <summary>
        /// Raw recast remaining for a recast TIMER id (e.g. Stratagems.TimerId). Needed
        /// because several abilities share one timer — a name-based lookup resolves to
        /// the shared timer and cannot tell individual charges apart. Returns -1 when
        /// detached or unreadable so charge calculations fail closed.
        /// </summary>
        public virtual int GetAbilityRecastByTimerId(int timerId)
        {
            if (_pl == null)
            {
                return -1;
            }

            try
            {
                List<int> timerIds = _pl.Recast.GetAbilityIds();
                for (int i = 0; i < timerIds.Count; i++)
                {
                    if (timerIds[i] == timerId)
                    {
                        return _pl.Recast.GetAbilityRecast(i);
                    }
                }

                return 0;
            }
            catch
            {
                return -1;
            }
        }

        /// <summary>
        /// Job points spent on the given job (0 when detached or unreadable). Only the
        /// main job's spent points matter in-game — sub job gifts do not apply.
        /// </summary>
        public virtual int GetSpentJobPoints(int jobId)
        {
            if (_pl == null)
            {
                return 0;
            }

            try
            {
                return _pl.Player.GetJobPoints(jobId).SpentJobPoints;
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>
        /// Per-job status for the local player, 22 rows keyed by job id. Level comes
        /// from the player struct's joblevels array (player +0x7C); for level-99 jobs
        /// the master level and spent job points are read too (mastery = 2100 spent JP,
        /// live-verified against the in-game Master Levels list). Null when detached
        /// or the levels read fails. Read on demand — not part of the per-tick snapshot.
        /// </summary>
        public virtual List<JobStatusRow> GetJobStatuses()
        {
            if (_pl == null)
            {
                return null;
            }

            try
            {
                byte[] levels = _pl.Player.GetJobLevels();
                if (levels == null)
                {
                    return null;
                }

                var rows = new List<JobStatusRow>(22);
                for (int job = 1; job <= 22; job++)
                {
                    var row = new JobStatusRow { JobId = job, Level = job < levels.Length ? levels[job] : 0 };
                    if (row.Level == 99)
                    {
                        try
                        {
                            row.SpentJobPoints = _pl.Player.GetJobPoints(job).SpentJobPoints;
                            row.Mastered = row.SpentJobPoints >= 2100;
                            row.MasterLevel = row.Mastered ? _pl.Player.GetMasterLevel(job) : 0;
                        }
                        catch
                        {
                            // JP/ML reads are best-effort; the level alone is still useful.
                        }
                    }

                    rows.Add(row);
                }

                return rows;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// Live status of the local player for the Character Info Status tab: vitals,
        /// job combo, master-level/exemplar progress (main job only — the client struct
        /// tracks the current main job and is reported only when it is mastered, since
        /// it goes stale otherwise), zone, entity status, buffs, and pet vitals.
        /// Returns null when detached or the player struct is unreadable.
        /// </summary>
        /// <returns>A fresh status snapshot, or null.</returns>
        public virtual PlayerStatusInfo GetStatusInfo()
        {
            if (_pl == null)
            {
                return null;
            }

            try
            {
                EliteAPI.PlayerInfo info = _pl.Player.GetPlayerInfo();
                var status = new PlayerStatusInfo
                {
                    Name = _pl.Player.Name ?? string.Empty,
                    MainJob = _pl.Player.MainJob,
                    MainJobLevel = _pl.Player.MainJobLevel,
                    SubJob = _pl.Player.SubJob,
                    SubJobLevel = _pl.Player.SubJobLevel,
                    HP = _pl.Player.HP,
                    HPMax = _pl.Player.HPMax,
                    HPP = _pl.Player.HPP,
                    MP = _pl.Player.MP,
                    MPMax = _pl.Player.MPMax,
                    MPP = _pl.Player.MPP,
                    TP = _pl.Player.TP,
                    ZoneId = _pl.Player.ZoneId,
                    EntityStatus = _pl.Player.PlayerState.ToString().Replace('_', ' '),
                    IsMoving = IsPlayerMoving,
                    StationaryFor = StationaryFor,
                    Buffs = info.Buffs ?? Array.Empty<short>(),
                };

                try
                {
                    EliteAPI.PlayerJobPoints jp = _pl.Player.GetJobPoints(status.MainJob);
                    status.MainJobSpentJobPoints = jp.SpentJobPoints;
                    status.MainJobMastered = jp.SpentJobPoints >= 2100;
                    if (status.MainJobMastered)
                    {
                        status.MainJobMasterLevel = _pl.Player.MainJobMasterLevel;
                        status.ExemplarPoints = _pl.Player.ExemplarPoints;
                        status.ExemplarPointsNeeded = _pl.Player.ExemplarPointsNeeded;
                    }
                }
                catch
                {
                    // JP/ML/exemplar reads are best-effort; vitals alone are still useful.
                }

                try
                {
                    if (_pl.Player.PetIndex != 0)
                    {
                        EliteAPI.XiEntity pet = _pl.Player.Pet;
                        status.HasPet = pet != null;
                        if (pet != null)
                        {
                            status.PetName = pet.Name ?? string.Empty;
                            status.PetHPP = pet.HealthPercent;
                            status.PetMPP = pet.ManaPercent;
                            status.PetTP = _pl.Player.PetTP;
                        }
                    }
                }
                catch
                {
                    // Pet reads are best-effort.
                }

                return status;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Current main/sub job ids of the local player; both 0 when detached or unreadable.</summary>
        public virtual void GetCurrentJobs(out byte mainJob, out byte subJob)
        {
            mainJob = 0;
            subJob = 0;
            if (_pl == null)
            {
                return;
            }

            try
            {
                mainJob = _pl.Player.MainJob;
                subJob = _pl.Player.SubJob;
            }
            catch
            {
                mainJob = 0;
                subJob = 0;
            }
        }

        /// <summary>Reads the current main/sub jobs and levels from one attached-player record.</summary>
        public virtual bool TryGetCurrentJobDetails(out byte mainJob, out byte mainLevel, out byte subJob, out byte subLevel)
        {
            mainJob = 0;
            mainLevel = 0;
            subJob = 0;
            subLevel = 0;
            if (_pl == null)
            {
                return false;
            }

            try
            {
                EliteAPI.PlayerInfo info = _pl.Player.GetPlayerInfo();
                if (info == null || info.MainJob == 0)
                {
                    return false;
                }

                mainJob = info.MainJob;
                mainLevel = info.MainJobLevel;
                subJob = info.SubJob;
                subLevel = info.SubJobLevel;
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Enumerates every player-learnable spell in the client resource database by id
        /// scan. Entries with an empty name (gaps in the id space) are skipped; Trust
        /// spells (MagicType 8) and unlearnable enemy-only spells
        /// (<see cref="SpellLearning.IsUnlearnable"/>, e.g. Hastega, Slowga) are excluded.
        /// Null when detached. Read on demand — the result is cacheable per session.
        /// </summary>
        public virtual List<EliteAPI.ISpell> GetAllSpells()
        {
            if (_pl == null)
            {
                return null;
            }

            var spells = new List<EliteAPI.ISpell>();
            for (uint id = 1; id <= 1200; id++)
            {
                EliteAPI.ISpell spell;
                try
                {
                    spell = _pl.Resources.GetSpell(id);
                }
                catch
                {
                    continue;
                }

                if (spell == null || spell.Name == null || spell.Name.Length == 0
                    || string.IsNullOrEmpty(spell.Name[0])
                    || spell.MagicType == (ushort)FFXI.Memory.MagicType.Trust
                    || SpellLearning.IsUnlearnable(spell.Index))
                {
                    continue;
                }

                spells.Add(spell);
            }

            return spells;
        }

        /// <summary>True when the named item resolves in resources and its id is in the owned scan.</summary>
        public virtual bool OwnsItem(string itemName)
        {
            if (_pl == null || string.IsNullOrWhiteSpace(itemName))
            {
                return false;
            }

            try
            {
                EliteAPI.IItem item = _pl.Resources.GetItem(itemName.Trim(), 0);
                return item != null && item.ItemID != 0 && GetOwnedItemIds().Contains((int)item.ItemID);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Validates one player record before it can become a decision snapshot.</summary>
        public static bool TryValidatePlayerInfo(EliteAPI.PlayerInfo info, out string reason)
        {
            if (info == null)
            {
                reason = "player info is null";
                return false;
            }
            if (info.MainJob < 1 || info.MainJob > 22 || info.MainJobLevel < 1 || info.MainJobLevel > 99)
            {
                reason = "invalid main job/level " + info.MainJob + "/" + info.MainJobLevel;
                return false;
            }
            if (info.SubJob > 22 || info.SubJobLevel > 99
                || info.SubJob == 0 && info.SubJobLevel != 0
                || info.SubJob != 0 && info.SubJobLevel == 0)
            {
                reason = "invalid sub job/level " + info.SubJob + "/" + info.SubJobLevel;
                return false;
            }
            if (info.HPMax == 0 || info.HPMax > 100000 || info.MPMax > 100000)
            {
                reason = "invalid max HP/MP " + info.HPMax + "/" + info.MPMax;
                return false;
            }

            reason = null;
            return true;
        }

        /// <summary>Cross-checks the player record against the independent party-slot identity and levels.</summary>
        public static bool TryValidatePlayerPartyIdentity(
            PlayerState player, IReadOnlyList<PartyMemberState> partyMembers, out string reason)
        {
            PartyMemberState self = partyMembers?.FirstOrDefault(member => member.MemberNumber == 0 && member.Active);
            if (self == null)
            {
                reason = "party slot 0 has no active self record";
                return false;
            }
            if (!string.IsNullOrEmpty(player.Name) && !string.IsNullOrEmpty(self.Name)
                && !player.Name.Equals(self.Name, StringComparison.OrdinalIgnoreCase))
            {
                reason = "player/party name mismatch: " + player.Name + " vs " + self.Name;
                return false;
            }
            if (player.ServerId != 0 && self.ServerId != 0 && player.ServerId != self.ServerId)
            {
                reason = "player/party server-id mismatch: " + player.ServerId + " vs " + self.ServerId;
                return false;
            }
            if (player.MainJob != self.MainJob || player.MainJobLevel != self.MainJobLevel
                || player.SubJob != self.SubJob || player.SubJobLevel != self.SubJobLevel)
            {
                reason = "player/party job mismatch: player=" + player.MainJob + "/" + player.MainJobLevel
                    + "+" + player.SubJob + "/" + player.SubJobLevel + ", party=" + self.MainJob + "/"
                    + self.MainJobLevel + "+" + self.SubJob + "/" + self.SubJobLevel;
                return false;
            }

            reason = null;
            return true;
        }

        private void LogSecondaryJobReadFailure(string reason, EliteAPI.PlayerInfo info)
        {
            DateTime now = DateTime.UtcNow;
            if (now - _lastSecondaryJobReadDiagnosticUtc < TimeSpan.FromMilliseconds(PlayerDataDiagnosticIntervalMs))
            {
                return;
            }

            _lastSecondaryJobReadDiagnosticUtc = now;
            string raw = info != null
                ? "player=" + info.MainJob + "/" + info.MainJobLevel + "+" + info.SubJob + "/" + info.SubJobLevel
                    + ", maxHP/MP=" + info.HPMax + "/" + info.MPMax + "; "
                : string.Empty;
            string message = "Secondary job/level memory read failed; action check skipped ("
                + reason + "; " + raw + DescribePartySelf() + ")";
            Logger.Warning("{Message}", message);
            PlayerDataDiagnostic?.Invoke(message);
        }

        private void LogSecondarySnapshotReadFailure(string source, Exception ex)
        {
            DateTime now = DateTime.UtcNow;
            if (now - _lastSecondarySnapshotReadDiagnosticUtc < TimeSpan.FromMilliseconds(PlayerDataDiagnosticIntervalMs))
            {
                return;
            }

            _lastSecondarySnapshotReadDiagnosticUtc = now;
            string message = source + " read failed; PL connection remains active ("
                + ex.GetType().Name + ": " + ex.Message + ")";
            Logger.Warning(ex, "{Message}", message);
            try
            {
                PlayerDataDiagnostic?.Invoke(message);
            }
            catch (Exception diagnosticEx)
            {
                Logger.Warning(diagnosticEx, "Secondary snapshot diagnostic subscriber failed");
            }
        }

        private void SetPlayerDataUnavailable(string reason, EliteAPI.PlayerInfo info)
        {
            _playerDataUnavailable = true;
            DateTime now = DateTime.UtcNow;
            if (now - _lastPlayerDataDiagnosticUtc < TimeSpan.FromMilliseconds(PlayerDataDiagnosticIntervalMs))
            {
                return;
            }

            _lastPlayerDataDiagnosticUtc = now;
            string raw = info != null
                ? "player=" + info.MainJob + "/" + info.MainJobLevel + "+" + info.SubJob + "/" + info.SubJobLevel
                    + ", maxHP/MP=" + info.HPMax + "/" + info.MPMax + "; "
                : string.Empty;
            string message = "Player data temporarily unreadable; holding new actions ("
                + reason + "; " + raw + DescribePartySelf() + ")";
            Logger.Warning("{Message}", message);
            PlayerDataDiagnostic?.Invoke(message);
        }

        private string DescribePartySelf()
        {
            try
            {
                EliteAPI.PartyMember self = _pl?.Party.GetPartyMember(0);
                return self == null
                    ? "party slot 0 unavailable"
                    : "party=" + self.MainJob + "/" + self.MainJobLvl + "+" + self.SubJob + "/" + self.SubJobLvl
                        + ", HP/MP=" + self.CurrentHP + "/" + self.CurrentMP + ", id=" + self.ID;
            }
            catch (Exception ex)
            {
                return "party slot 0 read failed: " + ex.Message;
            }
        }

        private void ClearPlayerDataUnavailable(PlayerState player)
        {
            if (!_playerDataUnavailable)
            {
                return;
            }

            ResetPlayerDataAvailability();
            string message = "Player data readable again; decisions resumed (job="
                + player.MainJob + "/" + player.MainJobLevel + "+" + player.SubJob + "/" + player.SubJobLevel + ")";
            Logger.Information("{Message}", message);
            PlayerDataDiagnostic?.Invoke(message);
        }

        private void ResetPlayerDataAvailability()
        {
            _playerDataUnavailable = false;
            _lastPlayerDataDiagnosticUtc = DateTime.MinValue;
        }

        private static bool ProcessGone(int processId)
        {
            if (processId == 0)
            {
                return true;
            }

            try
            {
                using (Process p = Process.GetProcessById(processId))
                {
                    return p.HasExited;
                }
            }
            catch
            {
                return true;
            }
        }

        private void SetState(ConnectionState newState)
        {
            if (State == newState)
            {
                return;
            }

            State = newState;
            StateChanged?.Invoke(newState);
        }
    }
}
