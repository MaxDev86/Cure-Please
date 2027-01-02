using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CurePlease;
using CurePlease.Core;
using CurePlease.Core.Modules;
using CurePlease.Settings;
using CurePlease.Settings.Pages;
using FFXI.Memory;

namespace BardTest
{
    internal class FakeState : GameStateService
    {
        public HashSet<string> Unlearned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> UnavailableAbilities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public HashSet<int> Owned = new HashSet<int>();
        public GameSnapshot NextSnapshot;
        public bool DataUnavailable;
        public override bool PlayerDataUnavailable => DataUnavailable;

        public override EliteAPI.ISpell FindSpell(string name)
        {
            if (name.Equals("Honor March", StringComparison.OrdinalIgnoreCase))
            {
                return null; // exercises the resource-DB special case
            }

            ushort validTargets = SpellValidTargets.TryGetValue(name, out ushort vt) ? vt : (ushort)5;
            ushort spellId = SpellIds.TryGetValue(name, out ushort configuredId) ? configuredId : (ushort)100;
            var spell = new EliteAPI.ISpell { ID = spellId, Index = spellId, Name = new[] { name }, ValidTargets = validTargets };
            if (SpellMpCosts.TryGetValue(name, out ushort mpCost))
            {
                spell.MPCost = mpCost;
            }

            if (SpellLevels.TryGetValue(name, out short[] levels))
            {
                spell.LevelRequired = levels;
            }

            if (SpellCastTimes.TryGetValue(name, out byte castTime))
            {
                spell.CastTime = castTime;
            }

            return spell;
        }

        public Dictionary<string, ushort> SpellIds = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);

        /// <summary>ValidTargets overrides per spell name (32 = enemy-targetable, e.g. offensive Geo-* spells).</summary>
        public Dictionary<string, ushort> SpellValidTargets = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Per-spell LevelRequired tables (job id -> level) for the addendum-gate tests.</summary>
        public Dictionary<string, short[]> SpellLevels = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, ushort> SpellMpCosts = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, byte> SpellCastTimes = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Named entities visible to FindEntityByName.</summary>
        public Dictionary<string, EntityInfo> Entities = new Dictionary<string, EntityInfo>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Entities by array index, for FindEntityByIndex (target resolution).</summary>
        public Dictionary<int, EntityInfo> EntitiesByIndex = new Dictionary<int, EntityInfo>();

        public override EntityInfo FindEntityByName(string name)
        {
            return name != null ? Entities.Values.FirstOrDefault(e => EntityNamesEqual(e.Name, name)) : null;
        }

        public override EntityInfo FindEntityByIndex(int index)
        {
            return EntitiesByIndex.TryGetValue(index, out EntityInfo e) ? e : null;
        }

        public override EntityInfo FindEntityByServerId(uint serverId)
        {
            return serverId != 0
                ? EntitiesByIndex.Values.FirstOrDefault(e => e.ServerId == serverId)
                : null;
        }

        public override IReadOnlyList<EntityInfo> FindEntitiesByName(string name)
        {
            return Entities.Values.Concat(EntitiesByIndex.Values)
                .Where(e => name != null && EntityNamesEqual(e.Name, name))
                .GroupBy(e => e.Index)
                .Select(g => g.First())
                .ToList();
        }

        /// <summary>Fallback distance returned by GetDistanceBetweenEntities.</summary>
        public float NextDistanceBetween;
        public Dictionary<(int IndexA, int IndexB), float> DistancesBetween =
            new Dictionary<(int IndexA, int IndexB), float>();

        public override float GetDistanceBetweenEntities(int indexA, int indexB)
        {
            if (indexA == indexB)
            {
                return 0f;
            }

            return DistancesBetween.TryGetValue((indexA, indexB), out float distance)
                || DistancesBetween.TryGetValue((indexB, indexA), out distance)
                ? distance
                : NextDistanceBetween;
        }

        public override bool KnowsSpell(uint spellId) => !Unlearned.Contains("any");
        public bool SpellLevelOk = true;
        public override bool MeetsSpellLevelRequirement(EliteAPI.ISpell spell) => SpellLevelOk;
        public override bool MeetsSpellLevelRequirement(EliteAPI.ISpell spell, PlayerState player) => SpellLevelOk;
        public Dictionary<int, int> SpellRecasts = new Dictionary<int, int>();
        public override int GetSpellRecast(int spellIndex) =>
            SpellRecasts.TryGetValue(spellIndex, out int recast) ? recast : 0;
        public override bool HasAbility(string abilityName) =>
            !UnavailableAbilities.Contains("any") && !UnavailableAbilities.Contains(abilityName);
        public Dictionary<string, int> AbilityRecasts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public override int GetAbilityRecast(string abilityName) =>
            AbilityRecasts.TryGetValue(abilityName, out int recast) ? recast : 0;
        public Dictionary<string, int> AbilityIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> ItemIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public override int FindAbilityId(string abilityName) =>
            AbilityIds.TryGetValue(abilityName, out int id) ? id : 100;
        public override int FindItemId(string itemName) =>
            ItemIds.TryGetValue(itemName, out int id) ? id : 200;

        /// <summary>Remaining seconds on the shared stratagem timer (id 231).</summary>
        public int NextStratagemRecast;
        public override int GetAbilityRecastByTimerId(int timerId) => timerId == 231 ? NextStratagemRecast : 0;

        /// <summary>Spent job points returned by GetSpentJobPoints (any job).</summary>
        public int NextSpentJobPoints;
        public override int GetSpentJobPoints(int jobId) => NextSpentJobPoints;
        public float NextEntityDistance = 5f;
        public Dictionary<uint, float> EntityDistances = new Dictionary<uint, float>();
        public override float GetEntityDistance(uint targetIndex) =>
            EntityDistances.TryGetValue(targetIndex, out float distance) ? distance : NextEntityDistance;
        public override IReadOnlyCollection<int> GetOwnedItemIds() => Owned;
        public int OwnedItemCacheInvalidations;
        public override void InvalidateOwnedItemCache() => OwnedItemCacheInvalidations++;
        public Dictionary<int, int> Equipped = new Dictionary<int, int>();
        public override IReadOnlyDictionary<int, int> GetEquippedItemIds() => Equipped;

        /// <summary>When true, SendCommand reports success (JA/cast commands "go through").</summary>
        public bool SendOk;

        /// <summary>Every command sent through SendCommand (follow tells, /follow, /ja, ...).</summary>
        public List<string> SentCommands = new List<string>();

        public bool SimulateAbilityRecastOnSend = true;
        public string SendError;

        public override bool SendCommand(string command) => TrySendCommand(command, out _);

        public override bool TrySendCommand(string command, out string error)
        {
            SentCommands.Add(command);
            if (SendOk && SimulateAbilityRecastOnSend && command.StartsWith("/ja \"", StringComparison.Ordinal))
            {
                int nameStart = 5;
                int nameEnd = command.IndexOf('"', nameStart);
                if (nameEnd > nameStart)
                {
                    string ability = command.Substring(nameStart, nameEnd - nameStart);
                    if (!AbilityRecasts.ContainsKey(ability))
                    {
                        AbilityRecasts[ability] = 30;
                    }
                }
            }

            error = SendOk ? null : SendError ?? "simulated send failure";
            return SendOk;
        }

        // Follow fakes: the client-side auto-follow struct + native targeting.
        public bool AutoFollowActive;
        public int AutoFollowInfoCalls;
        public float LastFollowX;
        public float LastFollowY;
        public float LastFollowZ;
        public List<int> SetTargetCalls = new List<int>();
        public uint CurrentTargetServerId;
        public bool SetTargetResult = true;
        public override uint GetCurrentTargetServerId() => CurrentTargetServerId;

        public override bool IsAutoFollowActive() => AutoFollowActive;
        public override bool SetAutoFollowInfo(int entityIndex, uint serverId)
        {
            AutoFollowInfoCalls++;
            return true;
        }

        public override bool SetAutoFollowCoords(float x, float y, float z)
        {
            LastFollowX = x;
            LastFollowY = y;
            LastFollowZ = z;
            return true;
        }

        public override bool SetAutoFollow(bool on)
        {
            AutoFollowActive = on;
            return true;
        }

        public override bool SetTargetByIndex(int entityIndex)
        {
            SetTargetCalls.Add(entityIndex);
            if (SetTargetResult)
            {
                CurrentTargetServerId = entityIndex == 0 ? 0
                    : EntitiesByIndex.TryGetValue(entityIndex, out EntityInfo target) ? target.ServerId : 0;
            }

            return SetTargetResult;
        }

        /// <summary>Cast bar read; -1 = detached (default), 1 = idle.</summary>
        public float NextCastBarPercent = -1f;
        public int CastBarReads;
        public override float GetCastBarPercent()
        {
            CastBarReads++;
            return NextCastBarPercent;
        }
        public override bool RefreshPlayerMovement() => true;
        public override GameSnapshot TakeSnapshot() => NextSnapshot;
        public bool LocalPositionAvailable = true;
        public override bool TryGetLocalPlayerPosition(out int zoneId, out float x, out float y, out float z)
        {
            PlayerState player = NextSnapshot?.Player;
            zoneId = player?.ZoneId ?? 0;
            x = player?.X ?? 0;
            y = player?.Y ?? 0;
            z = player?.Z ?? 0;
            return LocalPositionAvailable && player != null;
        }
        public override uint GetCurrentHp() => NextSnapshot?.Player?.HP ?? 0;
        public override uint GetCurrentHpMax() => NextSnapshot?.Player?.HPMax ?? 0;

        /// <summary>Drives the engine's zone-edge detection (0/1/2 = LoginScreen/Loading/LoggedIn).</summary>
        public void SetLoginStatus(int status) => LastLoginStatus = status;
    }

    internal sealed class MovementFakeState : FakeState
    {
        public bool Moving = true;
        public bool ReadOk = true;
        public int MovementRefreshes;
        public DateTime LastMoveUtc = DateTime.UtcNow;

        public override TimeSpan StationaryFor => Moving ? TimeSpan.Zero : DateTime.UtcNow - LastMoveUtc;

        public override bool RefreshPlayerMovement()
        {
            MovementRefreshes++;
            if (Moving)
            {
                LastMoveUtc = DateTime.UtcNow;
            }

            return ReadOk;
        }
    }

    internal sealed class StaleMovementFakeState : FakeState
    {
        public int MovementRefreshes;
        public override TimeSpan StationaryFor => MovementRefreshes == 0 ? TimeSpan.FromSeconds(2) : TimeSpan.Zero;
        public override bool RefreshPlayerMovement()
        {
            MovementRefreshes++;
            return true;
        }
    }

    internal sealed class StubModule : IDecisionModule
    {
        public string ModuleName = "Stub";
        public string Name => ModuleName;
        public List<ActionCandidate> ToOffer = new List<ActionCandidate>();
        public int ZoneResets;
        public int DispatchCount;
        public List<string> ResetReasons = new List<string>();
        public List<CastResult> ExecutionResults = new List<CastResult>();
        public bool BlockTicks;
        public System.Threading.ManualResetEventSlim TickEntered = new System.Threading.ManualResetEventSlim(false);
        public System.Threading.ManualResetEventSlim ReleaseTicks = new System.Threading.ManualResetEventSlim(false);
        public int AddThreadId;
        public int ResetThreadId;
        public int ResetCount;
        public bool ResetOverlappedTick;
        private int _inTick;

        public void AddCandidates(GameSnapshot snapshot, CurePleaseSettings settings, List<ActionCandidate> candidates)
        {
            AddThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId;
            if (BlockTicks)
            {
                _inTick = 1;
                try
                {
                    TickEntered.Set();
                    ReleaseTicks.Wait(5000);
                }
                finally
                {
                    _inTick = 0;
                }
            }

            candidates.AddRange(ToOffer);
        }

        public void OnActionDispatched(ActionCandidate candidate) => DispatchCount++;
        public void OnActionExecuted(ActionCandidate candidate, CastResult result) => ExecutionResults.Add(result);

        public void OnLifecycleReset(string reason)
        {
            ResetThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId;
            ResetCount++;
            ResetOverlappedTick |= _inTick != 0;
            ResetReasons.Add(reason);
        }
        public void OnZoneChanged() => ZoneResets++;
    }

    internal static class Program
    {
        private static int _failures;

        private static bool SpinUntil(Func<bool> condition, int timeoutMs)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (condition())
                {
                    return true;
                }

                System.Threading.Thread.Sleep(20);
            }

            return condition();
        }

        private static void Check(bool condition, string label)
        {
            if (!condition)
            {
                _failures++;
                Console.WriteLine("FAIL: " + label);
            }
            else
            {
                Console.WriteLine("ok:   " + label);
            }
        }

        private static GameSnapshot Snapshot(short[] plBuffs, Dictionary<string, short[]> partyBuffs = null, List<PartyMemberState> members = null)
        {
            return new GameSnapshot
            {
                Timestamp = DateTime.UtcNow,
                Player = new PlayerState
                {
                    Name = "Self",
                    HP = 1000, HPP = 100, MP = 800, MPMax = 800,
                    MainJob = 10, MainJobLevel = 99,
                    ZoneId = 0,
                    Buffs = plBuffs,
                },
                PartyMembers = members ?? new List<PartyMemberState>(),
                PartyBuffs = partyBuffs ?? new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase),
            };
        }

        private static CurePleaseSettings Settings(Action<BardSettings> tune = null)
        {
            var s = new CurePleaseSettings();
            s.Bard.Enabled = true;
            s.Bard.PartySongs = new List<string> { "Victory March", "Valor Minuet V" };
            tune?.Invoke(s.Bard);
            return s;
        }

        private static List<ActionCandidate> Tick(BardModule m, GameSnapshot snap, CurePleaseSettings settings)
        {
            var list = new List<ActionCandidate>();
            m.AddCandidates(snap, settings, list);
            return list;
        }

        private static GameSnapshot GeoSnapshot(
            short[] plBuffs,
            bool engaged = true,
            ushort petIndex = 0,
            byte petHp = 0,
            float petDistance = 0f,
            string monitored = null,
            EntityStatus monitoredStatus = EntityStatus.Idle)
        {
            PetSnapshot pet = petIndex == 0 ? PetSnapshot.ConfirmedNoPet() : PetSnapshot.FromEntity(new EntityInfo
            {
                Index = petIndex,
                ServerId = 9000u + petIndex,
                Name = "Luopan",
                HealthPercent = petHp,
                Type = 2,
                SpawnFlags = (int)EntitySpawnFlags.Monster,
                Status = 1,
                X = petDistance,
            });
            return new GameSnapshot
            {
                Timestamp = DateTime.UtcNow,
                Player = new PlayerState
                {
                    Name = "Altgeo", ServerId = 777,
                    HP = 1000, HPP = 100, MP = 800, MPMax = 800,
                    MainJob = 21, MainJobLevel = 99,
                    ZoneId = 0,
                    EntityStatus = engaged ? EntityStatus.Engaged : EntityStatus.Idle,
                    Buffs = plBuffs,
                },
                Pet = pet,
                PetIndex = petIndex,
                PetHealthPercent = petHp,
                PetDistance = petDistance,
                MonitoredName = monitored,
                MonitoredStatus = monitoredStatus,
                TargetId = engaged ? 555u : 0,
                TargetIndex = engaged ? 50u : 0,
                TargetName = engaged ? "Lust Lydia" : string.Empty,
                TargetHpp = (byte)(engaged ? 80 : 0),
            };
        }

        private static CurePleaseSettings GeoSettingsOf(Action<GeoSettings> tune = null)
        {
            var s = new CurePleaseSettings();
            s.Geo.Enabled = true;
            tune?.Invoke(s.Geo);
            return s;
        }

        private static void PrepareGeoEntities(FakeState state, GameSnapshot snapshot, CurePleaseSettings settings)
        {
            PlayerState pl = snapshot.Player;
            var playerNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { pl.Name, "Ally", "Self" };
            if (!string.IsNullOrEmpty(snapshot.MonitoredName))
            {
                playerNames.Add(snapshot.MonitoredName);
            }

            if (!string.IsNullOrWhiteSpace(settings.Geo.EnmityPlayerName))
            {
                playerNames.Add(settings.Geo.EnmityPlayerName);
            }

            foreach (PartyMemberState member in snapshot.PartyMembers)
            {
                playerNames.Add(member.Name);
            }

            foreach (EntityInfo entity in state.Entities.Values.Concat(state.EntitiesByIndex.Values).Distinct().ToList())
            {
                if (entity.ServerId == 0)
                {
                    entity.ServerId = (uint)(10000 + entity.Index);
                }

                if (entity.HealthPercent == 0 && entity.Status != (uint)EntityStatus.Dead
                    && entity.Status != (uint)EntityStatus.DeadEngaged)
                {
                    entity.HealthPercent = 100;
                }

                if (entity.SpawnFlags == 0)
                {
                    bool player = playerNames.Contains(entity.Name);
                    entity.SpawnFlags = (int)(player ? EntitySpawnFlags.Player : EntitySpawnFlags.Monster);
                    entity.Type = player ? (byte)EntityTypes.Player : (byte)2;
                }
            }

            var self = new EntityInfo
            {
                Index = 10, ServerId = pl.ServerId, Name = pl.Name, HealthPercent = (byte)pl.HPP,
                Type = (byte)EntityTypes.Player, SpawnFlags = (int)EntitySpawnFlags.Player,
                Status = (uint)pl.EntityStatus, X = pl.X, Y = pl.Y, Z = pl.Z,
            };
            state.Entities[pl.Name] = self;
            state.EntitiesByIndex[self.Index] = self;

            if (snapshot.TargetId != 0 && !state.EntitiesByIndex.Values.Any(e => e.ServerId == snapshot.TargetId))
            {
                var target = new EntityInfo
                {
                    Index = (int)snapshot.TargetIndex, ServerId = snapshot.TargetId, Name = snapshot.TargetName,
                    HealthPercent = snapshot.TargetHpp, Type = 2, SpawnFlags = (int)EntitySpawnFlags.Monster,
                    Status = (uint)EntityStatus.Engaged,
                };
                state.EntitiesByIndex[target.Index] = target;
            }

            if (!string.IsNullOrEmpty(snapshot.MonitoredName))
            {
                var monitored = new EntityInfo
                {
                    Index = 70, ServerId = 700, Name = snapshot.MonitoredName, HealthPercent = 100,
                    Type = (byte)EntityTypes.Player, SpawnFlags = (int)EntitySpawnFlags.Player,
                    Status = (uint)snapshot.MonitoredStatus,
                };
                state.Entities[monitored.Name] = monitored;
                state.EntitiesByIndex[monitored.Index] = monitored;
            }

            if (snapshot.MonitoredTarget != null)
            {
                state.EntitiesByIndex[snapshot.MonitoredTarget.Index] = snapshot.MonitoredTarget;
            }

            foreach (PartyMemberState member in snapshot.PartyMembers.Where(m => m.Active))
            {
                if (!state.Entities.TryGetValue(member.Name, out EntityInfo memberEntity))
                {
                    memberEntity = new EntityInfo
                    {
                        Index = member.TargetIndex != 0 ? (int)member.TargetIndex : 80 + member.MemberNumber,
                        ServerId = member.ServerId != 0 ? member.ServerId : 800u + member.MemberNumber,
                        Name = member.Name,
                        Type = (byte)EntityTypes.Player, SpawnFlags = (int)EntitySpawnFlags.Player,
                    };
                }

                memberEntity.HealthPercent = member.CurrentHPP;
                memberEntity.Status = member.CurrentHP > 0 ? (uint)EntityStatus.Idle : (uint)EntityStatus.Dead;
                state.Entities[member.Name] = memberEntity;
                state.EntitiesByIndex[memberEntity.Index] = memberEntity;
            }
        }

        private static List<ActionCandidate> GeoTick(GeoModule m, GameSnapshot snap, CurePleaseSettings settings)
        {
            var stateField = typeof(GeoModule).GetField("_state", System.Reflection.BindingFlags.NonPublic
                | System.Reflection.BindingFlags.Instance);
            if (stateField.GetValue(m) is FakeState state)
            {
                PrepareGeoEntities(state, snap, settings);
            }

            var list = new List<ActionCandidate>();
            m.AddCandidates(snap, settings, list);
            foreach (ActionCandidate candidate in list)
            {
                candidate.OwnerModule = m.Name;
                candidate.AttemptId = Guid.NewGuid();
            }

            return list;
        }

        private static void SetGeoNow(GeoModule module, DateTime now)
        {
            typeof(GeoModule).GetField("_now", System.Reflection.BindingFlags.NonPublic
                | System.Reflection.BindingFlags.Instance).SetValue(module, (Func<DateTime>)(() => now));
        }

        private static T GeoPrivate<T>(GeoModule module, string field)
        {
            return (T)typeof(GeoModule).GetField(field, System.Reflection.BindingFlags.NonPublic
                | System.Reflection.BindingFlags.Instance).GetValue(module);
        }

        private static void GeoComplete(GeoModule module, ActionCandidate candidate, CastResult result)
        {
            module.OnActionDispatched(candidate);
            module.OnActionExecuted(candidate, result);
        }

        private static bool ValidateEngineTarget(Engine engine, ActionCandidate candidate, out string reason)
        {
            var method = typeof(Engine).GetMethod("TryValidateCandidateTarget",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            object[] arguments = { candidate, null };
            bool valid = (bool)method.Invoke(engine, arguments);
            reason = (string)arguments[1];
            return valid;
        }

        private static void RunEngineTick(Engine engine)
        {
            var method = typeof(Engine).GetMethod("Tick",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            ((Task)method.Invoke(engine, new object[] { System.Threading.CancellationToken.None }))
                .GetAwaiter().GetResult();
        }

        private static GameSnapshot SchSnapshot(short[] plBuffs, uint mp = 800, uint mpMax = 800, byte mainJob = 20)
        {
            return new GameSnapshot
            {
                Timestamp = DateTime.UtcNow,
                Player = new PlayerState
                {
                    Name = "Altsch",
                    HP = 1000, HPP = 100, MP = mp, MPMax = mpMax,
                    MainJob = mainJob, MainJobLevel = 99,
                    ZoneId = 0,
                    Buffs = plBuffs,
                },
                PartyMembers = new List<PartyMemberState>(),
                PartyBuffs = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase),
            };
        }

        private static CurePleaseSettings SchSettingsOf(Action<SchSettings> tune = null)
        {
            var s = new CurePleaseSettings();
            s.Sch.Enabled = true;
            tune?.Invoke(s.Sch);
            return s;
        }

        /// <summary>Finds a seeded buff entry and tunes it (Buff Upkeep v2 is entry-driven).</summary>
        private static BuffEntry BuffEntryOf(CurePleaseSettings s, string spell, Action<BuffEntry> tune = null)
        {
            BuffEntry e = s.Buffs.Entries.Find(x => x.Spell == spell);
            tune?.Invoke(e);
            return e;
        }

        private static List<ActionCandidate> SchTick(SchModule m, GameSnapshot snap, CurePleaseSettings settings)
        {
            var list = new List<ActionCandidate>();
            m.AddCandidates(snap, settings, list);
            return list;
        }

        private static CastResult Failed(ActionCandidate c, CastOutcome outcome)
        {
            return new CastResult { Outcome = outcome, SpellName = c.ActionName, TargetName = c.TargetName, AttemptId = c.AttemptId };
        }

        private static CastResult Success(ActionCandidate c)
        {
            return new CastResult { Outcome = CastOutcome.Success, SpellName = c.ActionName, TargetName = c.TargetName, AttemptId = c.AttemptId };
        }

        private static void ExpireRemovalVerification(DebuffModule module)
        {
            const System.Reflection.BindingFlags Flags = System.Reflection.BindingFlags.NonPublic
                | System.Reflection.BindingFlags.Instance;
            var pending = (System.Collections.IDictionary)typeof(DebuffModule)
                .GetField("_pendingRemovals", Flags).GetValue(module);
            foreach (System.Collections.DictionaryEntry entry in pending)
            {
                entry.Value.GetType().GetField("VerifyUntil").SetValue(entry.Value, DateTime.UtcNow.AddSeconds(-1));
                entry.Value.GetType().GetField("RetryUntil").SetValue(entry.Value, DateTime.MinValue);
            }
        }

        private static void ExpireAuraSuppression(DebuffModule module)
        {
            const System.Reflection.BindingFlags Flags = System.Reflection.BindingFlags.NonPublic
                | System.Reflection.BindingFlags.Instance;
            foreach (string fieldName in new[] { "_auraStates", "_partyAuraStates" })
            {
                var states = (System.Collections.IDictionary)typeof(DebuffModule)
                    .GetField(fieldName, Flags).GetValue(module);
                foreach (System.Collections.DictionaryEntry entry in states)
                {
                    entry.Value.GetType().GetField("SuppressUntil").SetValue(entry.Value, DateTime.UtcNow.AddSeconds(-1));
                }
            }
        }

        /// <summary>Clears GEO retry windows so time-dependent paths can be tested without sleeping.</summary>
        private static void ClearGeoBackoff(GeoModule m)
        {
            var field = typeof(GeoModule).GetField("_retryUntil", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            ((System.Collections.IDictionary)field.GetValue(m)).Clear();
        }

        private static void RunGeoPhase3AcceptanceTests()
        {
            void SetField<T>(GeoModule module, string name, T value)
            {
                typeof(GeoModule).GetField(name, System.Reflection.BindingFlags.NonPublic
                    | System.Reflection.BindingFlags.Instance).SetValue(module, value);
            }

            T Field<T>(GeoModule module, string name) => GeoPrivate<T>(module, name);

            T Member<T>(object instance, string name)
            {
                return instance == null ? default : (T)instance.GetType().GetProperty(name).GetValue(instance);
            }

            GameSnapshot PartySnapshot(short[] buffs)
            {
                GameSnapshot snap = GeoSnapshot(buffs);
                snap.PartyMembers = new List<PartyMemberState>
                {
                    new PartyMemberState
                    {
                        Active = true, Name = "Ally", CurrentHP = 500, CurrentHPP = 100,
                        Zone = 0, PartyIndex = 0, TargetIndex = 42,
                    },
                };
                return snap;
            }

            PetSnapshot Luopan(uint serverId = 9100, byte hp = 100, float x = 0)
            {
                return PetSnapshot.FromEntity(new EntityInfo
                {
                    Index = 100, ServerId = serverId, Name = "Luopan", HealthPercent = hp,
                    Type = 2, SpawnFlags = (int)EntitySpawnFlags.Monster, Status = 1, X = x,
                });
            }

            FakeState HateState(uint enemyId = 999)
            {
                var state = new FakeState();
                state.SpellValidTargets["Geo-Frailty"] = 32;
                state.Entities["Ally"] = new EntityInfo { Index = 100, Name = "Ally", Status = 1, TargetIndex = 500 };
                state.EntitiesByIndex[500] = new EntityInfo
                {
                    Index = 500, ServerId = enemyId, Name = "Lust Lydia", HealthPercent = 100,
                    Type = 2, SpawnFlags = (int)EntitySpawnFlags.Monster, Status = 1,
                };
                return state;
            }

            CurePleaseSettings HateSettings(Action<GeoSettings> tune = null)
            {
                return GeoSettingsOf(g =>
                {
                    g.LuopanEnabled = true;
                    g.GeoSpell = "Geo-Frailty";
                    g.EnmityAssist = true;
                    g.EnmityPlayerName = "Ally";
                    tune?.Invoke(g);
                });
            }

            // 1. Main and sub GEO both work; off-GEO remains inert.
            {
                var settings = GeoSettingsOf(g => g.IndiSpell = "Indi-Fury");
                GameSnapshot main = GeoSnapshot(new short[0]);
                GameSnapshot sub = GeoSnapshot(new short[0]);
                sub.Player.MainJob = 3;
                sub.Player.SubJob = 21;
                GameSnapshot off = GeoSnapshot(new short[0]);
                off.Player.MainJob = 3;
                Check(GeoTick(new GeoModule(new FakeState()), main, settings).Count == 1
                    && GeoTick(new GeoModule(new FakeState()), sub, settings).Count == 1
                    && GeoTick(new GeoModule(new FakeState()), off, settings).Count == 0,
                    "GEOP3-01 main/sub GEO capability gate");
            }

            // 2. Another pet cannot be managed as a luopan.
            {
                var settings = GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; });
                GameSnapshot snap = GeoSnapshot(new short[0]);
                snap.Pet = PetSnapshot.FromEntity(new EntityInfo
                {
                    Index = 100, ServerId = 9100, Name = "Carbuncle", HealthPercent = 20, Type = 2,
                });
                Check(GeoTick(new GeoModule(new FakeState()), snap, settings).Count == 0,
                    "GEOP3-02 OtherPet blocks placement and management");
            }

            // 3. Unknown pet data blocks destructive work.
            {
                var settings = GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; });
                GameSnapshot snap = GeoSnapshot(new short[0]);
                snap.Pet = PetSnapshot.Unreadable(100);
                Check(GeoTick(new GeoModule(new FakeState()), snap, settings).Count == 0,
                    "GEOP3-03 Unknown pet state blocks placement and management");
            }

            // 4. BoG lowers the healthy-pet threshold from 90% to 45%.
            {
                var settings = GeoSettingsOf(g =>
                {
                    g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; g.UseLifeCycle = false;
                    g.UseDematerialize = true;
                });
                GameSnapshot snap = GeoSnapshot(new short[0]);
                snap.Pet = Luopan(hp: 50);
                Check(GeoTick(new GeoModule(new FakeState()), snap, settings).Count == 0,
                    "GEOP3-04a normal luopan at 50% is below the management threshold");
                var module = new GeoModule(new FakeState());
                SetField(module, "_lastLuopanServerId", 9100u);
                SetField(module, "_currentLuopanSpawnedWithBoG", true);
                var cands = GeoTick(module, snap, settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Dematerialize",
                    "GEOP3-04b dispatch-recorded BoG luopan at 50% is manageable");
            }

            // 5. An unavailable blocking hate probe fails closed, then recovers.
            {
                var state = HateState();
                state.SpellMpCosts["Cure"] = 9999;
                var module = new GeoModule(state);
                var settings = HateSettings();
                Check(GeoTick(module, GeoSnapshot(new short[0]), settings).Count == 0,
                    "GEOP3-05a failed hate probe blocks offensive placement");
                state.SpellMpCosts["Cure"] = 0;
                var cands = GeoTick(module, GeoSnapshot(new short[0]), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Cure",
                    "GEOP3-05b hate becomes available without a lifecycle reset");
            }

            // 6. Interrupted Ecliptic Attrition retries after 1.5 seconds.
            {
                var settings = GeoSettingsOf(g =>
                {
                    g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; g.UseLifeCycle = false;
                    g.UseEclipticAttrition = true;
                });
                GameSnapshot snap = GeoSnapshot(new short[0]);
                snap.Pet = Luopan();
                var module = new GeoModule(new FakeState());
                DateTime now = DateTime.UtcNow;
                SetGeoNow(module, now);
                var cands = GeoTick(module, snap, settings);
                GeoComplete(module, cands[0], Failed(cands[0], CastOutcome.Interrupted));
                Check(GeoTick(module, snap, settings).Count == 0, "GEOP3-06a interrupted Ecliptic is briefly held");
                SetGeoNow(module, now.AddSeconds(1.5));
                cands = GeoTick(module, snap, settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Ecliptic Attrition",
                    "GEOP3-06b Ecliptic retries after the transient window");
            }

            // 7. A rejected Geo cast neither creates spawn state nor session-disables.
            {
                var settings = GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; });
                var module = new GeoModule(new FakeState());
                DateTime now = DateTime.UtcNow;
                SetGeoNow(module, now);
                GameSnapshot snap = GeoSnapshot(new short[0]);
                var cands = GeoTick(module, snap, settings);
                GeoComplete(module, cands[0], Failed(cands[0], CastOutcome.NotStarted));
                Check(GeoTick(module, snap, settings).Count == 0
                    && Field<object>(module, "_pendingGeoSpawn") == null, "GEOP3-07a rejected Geo has no spawn intent");
                SetGeoNow(module, now.AddSeconds(1.5));
                Check(GeoTick(module, snap, settings).Count == 1, "GEOP3-07b rejected Geo retries cleanly");
            }

            // 8. Entrust pre-validates the recipient's real position.
            {
                var state = new FakeState();
                var settings = GeoSettingsOf(g =>
                {
                    g.UseEntrust = true; g.EntrustSpell = "Indi-Fury"; g.EntrustTarget = "Ally";
                });
                GameSnapshot snap = PartySnapshot(new short[0]);
                PrepareGeoEntities(state, snap, settings);
                state.Entities["Ally"].X = 30;
                Check(GeoTick(new GeoModule(state), snap, settings).Count == 0,
                    "GEOP3-08 out-of-range Entrust recipient is not offered");
            }

            // 9. Settings changes cannot redirect an existing intent without a lifecycle reset.
            {
                var state = new FakeState();
                var module = new GeoModule(state);
                var settings = GeoSettingsOf(g =>
                {
                    g.UseEntrust = true; g.EntrustSpell = "Indi-Fury"; g.EntrustTarget = "Ally";
                });
                GameSnapshot snap = PartySnapshot(new short[0]);
                var cands = GeoTick(module, snap, settings);
                GeoComplete(module, cands[0], Success(cands[0]));
                settings.Geo.EntrustTarget = "Other";
                snap.Player.Buffs = new short[] { 584 };
                cands = GeoTick(module, snap, settings);
                Check(cands.Count == 1 && cands[0].TargetName == "Ally",
                    "GEOP3-09 mid-intent settings change preserves the bound recipient");
            }

            // 10. Named engagement and hate targets must match by exact server ID.
            {
                var state = HateState(999);
                state.Entities["Named A"] = new EntityInfo
                {
                    Index = 600, ServerId = 6000, Name = "Named A", HealthPercent = 100,
                    SpawnFlags = (int)EntitySpawnFlags.Monster, Status = 1,
                };
                var settings = HateSettings(g => g.EngagedTargetName = "Named A");
                Check(GeoTick(new GeoModule(state), GeoSnapshot(new short[0]), settings).Count == 0,
                    "GEOP3-10 hate/placement ID mismatch fails closed");
            }

            // 11. Zone and luopan-ID transitions clear only their intended state.
            {
                var module = new GeoModule(new FakeState());
                SetField(module, "_lastLuopanServerId", 111u);
                SetField(module, "_eclipticConfirmedOnLuopanServerId", 111u);
                SetField(module, "_currentLuopanSpawnedWithBoG", true);
                module.OnZoneChanged();
                Check(Field<uint>(module, "_lastLuopanServerId") == 0
                    && Field<uint>(module, "_eclipticConfirmedOnLuopanServerId") == 0
                    && !Field<bool>(module, "_currentLuopanSpawnedWithBoG"), "GEOP3-11a zoning fully resets GEO");
                SetField(module, "_lastLuopanServerId", 111u);
                SetField(module, "_eclipticConfirmedOnLuopanServerId", 111u);
                SetField(module, "_currentLuopanSpawnedWithBoG", true);
                GameSnapshot snap = GeoSnapshot(new short[0]);
                snap.Pet = Luopan(222);
                GeoTick(module, snap, GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; }));
                Check(Field<uint>(module, "_lastLuopanServerId") == 222
                    && Field<uint>(module, "_eclipticConfirmedOnLuopanServerId") == 0
                    && !Field<bool>(module, "_currentLuopanSpawnedWithBoG"), "GEOP3-11b new luopan ID resets per-pet metadata");
            }

            // 12. Full Circle success starts both removal and anti-loop cooldown windows.
            {
                var state = new FakeState();
                var settings = GeoSettingsOf(g =>
                {
                    g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; g.UseLifeCycle = false;
                });
                GameSnapshot snap = GeoSnapshot(new short[0]);
                snap.Pet = Luopan(x: 15);
                var module = new GeoModule(state);
                DateTime now = DateTime.UtcNow;
                SetGeoNow(module, now);
                GeoTick(module, snap, settings);
                SetGeoNow(module, now.AddSeconds(2));
                var cands = GeoTick(module, snap, settings);
                GeoComplete(module, cands[0], Success(cands[0]));
                SetGeoNow(module, now.AddSeconds(5));
                Check(GeoTick(module, snap, settings).Count == 0, "GEOP3-12a pending removal suppresses repeat Full Circle");
                SetGeoNow(module, now.AddSeconds(7.1));
                Check(GeoTick(module, snap, settings).Count == 0, "GEOP3-12b removal timeout does not bypass cooldown");
                SetGeoNow(module, now.AddSeconds(12));
                cands = GeoTick(module, snap, settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Full Circle", "GEOP3-12c cooldown expires cleanly");
            }

            // 13. Losing arbitration leaves no active intent behind.
            {
                var module = new GeoModule(new FakeState());
                var settings = GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; });
                GameSnapshot snap = GeoSnapshot(new short[0]);
                var first = GeoTick(module, snap, settings);
                Check(first.Count == 1 && Field<object>(module, "_activeAttempt") == null
                    && Field<object>(module, "_pendingGeoSpawn") == null
                    && GeoTick(module, snap, settings).Count == 1,
                    "GEOP3-13 offered-but-not-dispatched candidates mutate no action intent");
            }

            // 14. Monitored targeting reconciles namesakes by server ID.
            {
                var state = new FakeState();
                state.SpellValidTargets["Geo-Frailty"] = 32;
                var first = new EntityInfo
                {
                    Index = 501, ServerId = 111, Name = "Same Name", HealthPercent = 100,
                    SpawnFlags = (int)EntitySpawnFlags.Monster, Status = 1,
                };
                var second = new EntityInfo
                {
                    Index = 502, ServerId = 222, Name = "Same Name", HealthPercent = 100,
                    SpawnFlags = (int)EntitySpawnFlags.Monster, Status = 1,
                };
                state.EntitiesByIndex[first.Index] = first;
                state.EntitiesByIndex[second.Index] = second;
                GameSnapshot snap = GeoSnapshot(new short[0], monitored: "Ally", monitoredStatus: EntityStatus.Engaged);
                snap.MonitoredTarget = second;
                var settings = GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Frailty"; });
                var cands = GeoTick(new GeoModule(state), snap, settings);
                Check(cands.Count == 1 && cands[0].TargetServerId == 222,
                    "GEOP3-14 same-name monitored target retains exact ID 222");
            }

            // 15. Blocking hate failure holds placement even with a valid enemy.
            {
                var state = HateState();
                state.SpellMpCosts["Cure"] = 9999;
                Check(GeoTick(new GeoModule(state), GeoSnapshot(new short[0]), HateSettings()).Count == 0,
                    "GEOP3-15 fail-closed hate suppresses the initial bubble");
            }

            // 16. Periodic hate failure does not suppress survival management.
            {
                var state = HateState();
                state.SpellMpCosts["Cure"] = 9999;
                var module = new GeoModule(state);
                SetField(module, "_lastHateEnemyServerId", 999u);
                SetField(module, "_hateEstablishedForBubble", true);
                GameSnapshot snap = GeoSnapshot(new short[0]);
                snap.Pet = Luopan(hp: 20);
                var cands = GeoTick(module, snap, HateSettings(g => g.EnmityRefreshSeconds = 1));
                Check(cands.Count == 1 && cands[0].ActionName == "Life Cycle",
                    "GEOP3-16 failed periodic hate still allows Life Cycle");
            }

            // 17. BoG is captured at dispatch, not sampled after the result.
            {
                var module = new GeoModule(new FakeState());
                var settings = GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; });
                var cands = GeoTick(module, GeoSnapshot(new short[] { 569 }), settings);
                module.OnActionDispatched(cands[0]);
                module.OnActionExecuted(cands[0], Success(cands[0]));
                object pending = Field<object>(module, "_pendingGeoSpawn");
                Check(Member<bool>(pending, "UsedBlazeOfGlory"), "GEOP3-17 dispatch-time BoG survives later buff loss");
            }

            // 18. Cure-owned callbacks cannot create GEO state.
            {
                var module = new GeoModule(new FakeState());
                var settings = GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; });
                var cands = GeoTick(module, GeoSnapshot(new short[0]), settings);
                cands[0].OwnerModule = "Cures";
                module.OnActionDispatched(cands[0]);
                module.OnActionExecuted(cands[0], Success(cands[0]));
                Check(Field<object>(module, "_activeAttempt") == null
                    && Field<object>(module, "_pendingGeoSpawn") == null, "GEOP3-18 Cure module callbacks do not interfere");
            }

            // 19. Ecliptic confirmation uses the luopan ID captured at dispatch.
            {
                var settings = GeoSettingsOf(g =>
                {
                    g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; g.UseLifeCycle = false;
                    g.UseEclipticAttrition = true;
                });
                GameSnapshot snap = GeoSnapshot(new short[0]);
                snap.Pet = Luopan(111);
                var module = new GeoModule(new FakeState());
                var cands = GeoTick(module, snap, settings);
                module.OnActionDispatched(cands[0]);
                snap.Pet = Luopan(222);
                module.OnActionExecuted(cands[0], Success(cands[0]));
                Check(Field<uint>(module, "_eclipticConfirmedOnLuopanServerId") == 111,
                    "GEOP3-19 Ecliptic result cannot move to a replacement luopan");
            }

            // 20. Unknown Geo outcome reconciles against a subsequent verified pet.
            {
                var module = new GeoModule(new FakeState());
                var settings = GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; });
                GameSnapshot snap = GeoSnapshot(new short[0]);
                var cands = GeoTick(module, snap, settings);
                GeoComplete(module, cands[0], Failed(cands[0], CastOutcome.Unknown));
                snap.Pet = Luopan(333);
                Check(GeoTick(module, snap, settings).Count == 0
                    && Field<object>(module, "_pendingGeoSpawn") == null,
                    "GEOP3-20 Unknown Geo reconciles without a duplicate cast");
            }
        }

        private static void RunGeoPhase3AcceptanceTestsPart2()
        {
            void SetField<T>(GeoModule module, string name, T value)
            {
                typeof(GeoModule).GetField(name, System.Reflection.BindingFlags.NonPublic
                    | System.Reflection.BindingFlags.Instance).SetValue(module, value);
            }

            T Field<T>(GeoModule module, string name) => GeoPrivate<T>(module, name);

            T Member<T>(object instance, string name)
            {
                return instance == null ? default : (T)instance.GetType().GetProperty(name).GetValue(instance);
            }

            GameSnapshot PartySnapshot(short[] buffs)
            {
                GameSnapshot snap = GeoSnapshot(buffs);
                snap.PartyMembers = new List<PartyMemberState>
                {
                    new PartyMemberState
                    {
                        Active = true, Name = "Ally", CurrentHP = 500, CurrentHPP = 100,
                        Zone = 0, PartyIndex = 0, TargetIndex = 42,
                    },
                };
                return snap;
            }

            PetSnapshot Luopan(uint serverId = 9100, byte hp = 100, float x = 0)
            {
                return PetSnapshot.FromEntity(new EntityInfo
                {
                    Index = 100, ServerId = serverId, Name = "Luopan", HealthPercent = hp,
                    Type = 2, SpawnFlags = (int)EntitySpawnFlags.Monster, Status = 1, X = x,
                });
            }

            FakeState HateState(uint enemyId = 999)
            {
                var state = new FakeState();
                state.SpellValidTargets["Geo-Frailty"] = 32;
                state.Entities["Ally"] = new EntityInfo { Index = 100, Name = "Ally", Status = 1, TargetIndex = 500 };
                state.EntitiesByIndex[500] = new EntityInfo
                {
                    Index = 500, ServerId = enemyId, Name = "Lust Lydia", HealthPercent = 100,
                    Type = 2, SpawnFlags = (int)EntitySpawnFlags.Monster, Status = 1,
                };
                return state;
            }

            CurePleaseSettings HateSettings()
            {
                return GeoSettingsOf(g =>
                {
                    g.LuopanEnabled = true; g.GeoSpell = "Geo-Frailty";
                    g.EnmityAssist = true; g.EnmityPlayerName = "Ally";
                });
            }

            // 21. An already-active Entrust has unknown intent after attach/reset.
            {
                var module = new GeoModule(new FakeState());
                var settings = GeoSettingsOf(g => { g.IndiSpell = "Indi-Fury"; g.UseEntrust = true; g.EntrustSpell = "Indi-Fury"; });
                Check(GeoTick(module, GeoSnapshot(new short[] { 584 }), settings).Count == 0
                    && Field<bool>(module, "_unknownEntrustIntent"),
                    "GEOP3-21 active-on-attach Entrust neither guesses nor casts self-Indi");
            }

            // 22. Successful but unobserved prep times out and recovers after backoff.
            {
                var state = new FakeState();
                var module = new GeoModule(state);
                var settings = GeoSettingsOf(g => { g.UseEntrust = true; g.EntrustSpell = "Indi-Fury"; g.EntrustTarget = "Ally"; });
                GameSnapshot snap = PartySnapshot(new short[0]);
                DateTime now = DateTime.UtcNow;
                SetGeoNow(module, now);
                var cands = GeoTick(module, snap, settings);
                GeoComplete(module, cands[0], Success(cands[0]));
                SetGeoNow(module, now.AddSeconds(4));
                Check(GeoTick(module, snap, settings).Count == 0
                    && Field<object>(module, "_entrustIntent") == null, "GEOP3-22a four-second prep timeout clears intent");
                SetGeoNow(module, now.AddSeconds(9));
                cands = GeoTick(module, snap, settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Entrust", "GEOP3-22b bounded backoff permits a fresh prep");
            }

            // 23. Full Circle removal suppresses work until NoPet is observed.
            {
                var settings = GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; g.UseLifeCycle = false; });
                GameSnapshot snap = GeoSnapshot(new short[0]);
                snap.Pet = Luopan(x: 15);
                var module = new GeoModule(new FakeState());
                DateTime now = DateTime.UtcNow;
                SetGeoNow(module, now);
                GeoTick(module, snap, settings);
                SetGeoNow(module, now.AddSeconds(2));
                var cands = GeoTick(module, snap, settings);
                GeoComplete(module, cands[0], Success(cands[0]));
                Check(Field<DateTime>(module, "_petPendingRemovalUntil") > now
                    && GeoTick(module, snap, settings).Count == 0, "GEOP3-23a Full Circle enters pending removal");
                snap.Pet = PetSnapshot.ConfirmedNoPet();
                cands = GeoTick(module, snap, settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Geo-Refresh"
                    && Field<DateTime>(module, "_petPendingRemovalUntil") == DateTime.MinValue,
                    "GEOP3-23b NoPet clears removal and permits replacement");
            }

            // 24. GEO candidates opt into fresh 3D range validation.
            {
                var state = new FakeState();
                state.SpellValidTargets["Geo-Frailty"] = 32;
                GameSnapshot snap = GeoSnapshot(new short[0]);
                var settings = GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Frailty"; });
                var cands = GeoTick(new GeoModule(state), snap, settings);
                state.NextSnapshot = snap;
                state.EntitiesByIndex[(int)snap.TargetIndex].X = 21;
                var engine = new Engine(state, new CastingService(state), new SettingsService());
                Check(!ValidateEngineTarget(engine, cands[0], out string reason) && reason.StartsWith("TargetOutOfRange")
                    && cands[0].MaxRangeYalms == 20.5f && cands[0].TargetServerId == 555,
                    "GEOP3-24 pre-dispatch range check uses GEO candidate metadata: " + reason);
            }

            // 25. Partial incapacitation blocks only the affected action kind.
            {
                var settings = GeoSettingsOf(g =>
                {
                    g.IndiSpell = "Indi-Fury"; g.UseRadialArcana = true; g.RadialArcanaMpBelow = 800;
                });
                GameSnapshot mute = GeoSnapshot(new short[] { (short)StatusEffect.Mute });
                mute.Pet = Luopan();
                var muteCands = GeoTick(new GeoModule(new FakeState()), mute, settings);
                GameSnapshot omerta = GeoSnapshot(new short[] { (short)StatusEffect.Omerta });
                omerta.Pet = Luopan();
                var omertaCands = GeoTick(new GeoModule(new FakeState()), omerta, settings);
                GameSnapshot impairment = GeoSnapshot(new short[] { (short)StatusEffect.Impairment });
                impairment.Pet = Luopan();
                var impairmentCands = GeoTick(new GeoModule(new FakeState()), impairment, settings);
                Check(muteCands.TrueForAll(c => c.ActionName != "Indi-Fury")
                    && omertaCands.TrueForAll(c => c.ActionName != "Indi-Fury")
                    && muteCands.Exists(c => c.ActionName == "Radial Arcana")
                    && impairmentCands.TrueForAll(c => !c.IsJobAbility)
                    && impairmentCands.Exists(c => c.ActionName == "Indi-Fury"),
                    "GEOP3-25 Mute/Omerta block spells; Impairment blocks JAs");
            }

            // 26. Hate player engagement is authoritative when monitored and local are idle.
            {
                var state = HateState();
                var module = new GeoModule(state);
                GameSnapshot snap = GeoSnapshot(new short[0], engaged: false);
                var cands = GeoTick(module, snap, HateSettings());
                Check(cands.Count == 1 && cands[0].ActionName == "Cure", "GEOP3-26a authoritative hate permits probe while idle");
                GeoComplete(module, cands[0], Success(cands[0]));
                cands = GeoTick(module, snap, HateSettings());
                Check(cands.Count == 1 && cands[0].ActionName == "Geo-Frailty",
                    "GEOP3-26b authoritative hate permits offensive placement while idle");
            }

            // 27. Spawn timeout expires BoG metadata before a late pet appears.
            {
                var module = new GeoModule(new FakeState());
                var settings = GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; });
                GameSnapshot snap = GeoSnapshot(new short[] { 569 });
                DateTime now = DateTime.UtcNow;
                SetGeoNow(module, now);
                var cands = GeoTick(module, snap, settings);
                GeoComplete(module, cands[0], Failed(cands[0], CastOutcome.Unknown));
                snap.Player.Buffs = new short[0];
                SetGeoNow(module, now.AddSeconds(6));
                GeoTick(module, snap, settings);
                Check(Field<object>(module, "_pendingGeoSpawn") == null, "GEOP3-27a six-second spawn timeout is unconditional");
                snap.Pet = Luopan(444);
                GeoTick(module, snap, settings);
                Check(!Field<bool>(module, "_currentLuopanSpawnedWithBoG"), "GEOP3-27b late pet does not inherit expired BoG");
            }

            // 28. Provisional Entrust intent is promoted by observation and consumed once.
            {
                var state = new FakeState();
                var module = new GeoModule(state);
                var settings = GeoSettingsOf(g =>
                {
                    g.IndiSpell = "Indi-Fury"; g.UseEntrust = true; g.EntrustSpell = "Indi-Fury"; g.EntrustTarget = "Ally";
                });
                GameSnapshot snap = PartySnapshot(new short[0]);
                DateTime now = DateTime.UtcNow;
                SetGeoNow(module, now);
                var cands = GeoTick(module, snap, settings);
                GeoComplete(module, cands[0], Failed(cands[0], CastOutcome.Unknown));
                snap.Player.Buffs = new short[] { 584 };
                cands = GeoTick(module, snap, settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Indi-Fury" && cands[0].TargetName == "Ally",
                    "GEOP3-28a buff arrival promotes provisional intent on the bound recipient");
                GeoComplete(module, cands[0], Success(cands[0]));
                state.AbilityRecasts["Entrust"] = 60;
                cands = GeoTick(module, snap, settings);
                Check(cands.Count == 0 && !Field<bool>(module, "_unknownEntrustIntent"),
                    "GEOP3-28b lingering Entrust after success is neither unknown nor recast");
                SetGeoNow(module, now.AddSeconds(4));
                cands = GeoTick(module, snap, settings);
                Check(cands.Count == 0 && Field<bool>(module, "_unknownEntrustIntent"),
                    "GEOP3-28c abnormally persistent Entrust eventually fails closed");
                snap.Player.Buffs = new short[0];
                cands = GeoTick(module, snap, settings);
                Check(cands.Count == 1 && cands[0].TargetName == "<me>", "GEOP3-28d entrusted spell is not cast twice");
            }

            // 29. Provisional Entrust timeout clears all intent and later recovers.
            {
                var module = new GeoModule(new FakeState());
                var settings = GeoSettingsOf(g => { g.UseEntrust = true; g.EntrustSpell = "Indi-Fury"; g.EntrustTarget = "Ally"; });
                GameSnapshot snap = PartySnapshot(new short[0]);
                DateTime now = DateTime.UtcNow;
                SetGeoNow(module, now);
                var cands = GeoTick(module, snap, settings);
                GeoComplete(module, cands[0], Failed(cands[0], CastOutcome.Unknown));
                SetGeoNow(module, now.AddSeconds(4));
                GeoTick(module, snap, settings);
                Check(Field<object>(module, "_entrustIntent") == null && !Field<bool>(module, "_entrustPendingVerification"),
                    "GEOP3-29a provisional intent expires without a buff");
                SetGeoNow(module, now.AddSeconds(9));
                cands = GeoTick(module, snap, settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Entrust", "GEOP3-29b provisional timeout recovers cleanly");
            }

            // 30. Unknown Geo plus verified spawn preserves dispatch-time BoG.
            {
                var module = new GeoModule(new FakeState());
                var settings = GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; });
                GameSnapshot snap = GeoSnapshot(new short[] { 569 });
                var cands = GeoTick(module, snap, settings);
                GeoComplete(module, cands[0], Failed(cands[0], CastOutcome.Unknown));
                snap.Player.Buffs = new short[0];
                snap.Pet = Luopan(555);
                Check(GeoTick(module, snap, settings).Count == 0
                    && Field<object>(module, "_pendingGeoSpawn") == null
                    && Field<bool>(module, "_currentLuopanSpawnedWithBoG"),
                    "GEOP3-30 Unknown Geo preserves BoG through observed spawn reconciliation");
            }

            // 31. The full six-second spawn window starts at result receipt.
            {
                var module = new GeoModule(new FakeState());
                var settings = GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; });
                GameSnapshot snap = GeoSnapshot(new short[0]);
                DateTime now = DateTime.UtcNow;
                SetGeoNow(module, now);
                var cands = GeoTick(module, snap, settings);
                module.OnActionDispatched(cands[0]);
                SetGeoNow(module, now.AddSeconds(20));
                module.OnActionExecuted(cands[0], Failed(cands[0], CastOutcome.Timeout));
                object pending = Field<object>(module, "_pendingGeoSpawn");
                Check(Member<DateTime>(pending, "ExpiresAt") == now.AddSeconds(26)
                    && Member<DateTime>(pending, "DispatchedAt") == now,
                    "GEOP3-31a spawn expiry is result +6 seconds");
                SetGeoNow(module, now.AddSeconds(22.5));
                Check(GeoTick(module, snap, settings).Count == 0 && Field<object>(module, "_pendingGeoSpawn") != null,
                    "GEOP3-31b grace expiry does not end the six-second window");
                SetGeoNow(module, now.AddSeconds(29));
                Check(GeoTick(module, snap, settings).Count == 1, "GEOP3-31c spawn retry backoff ends at result +9 seconds");
            }

            // 32. Expiry during Unknown neither resets per-pet state nor transfers BoG.
            {
                var module = new GeoModule(new FakeState());
                var settings = GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; });
                GameSnapshot snap = GeoSnapshot(new short[0]);
                DateTime now = DateTime.UtcNow;
                SetGeoNow(module, now);
                var cands = GeoTick(module, snap, settings);
                GeoComplete(module, cands[0], Failed(cands[0], CastOutcome.Unknown));
                SetField(module, "_lastLuopanServerId", 4242u);
                SetField(module, "_eclipticConfirmedOnLuopanServerId", 4242u);
                snap.Pet = PetSnapshot.Unreadable(100);
                SetGeoNow(module, now.AddSeconds(6));
                GeoTick(module, snap, settings);
                Check(Field<object>(module, "_pendingGeoSpawn") == null
                    && Field<uint>(module, "_eclipticConfirmedOnLuopanServerId") == 4242,
                    "GEOP3-32a Unknown pet expiry causes no per-luopan reset");
                snap.Pet = Luopan(555);
                GeoTick(module, snap, settings);
                Check(!Field<bool>(module, "_currentLuopanSpawnedWithBoG"), "GEOP3-32b late pet inherits no expired metadata");
            }

            // 33. Real engine validation failure sends nothing and creates no active GEO attempt.
            {
                var state = new FakeState { SendOk = true, NextSnapshot = GeoSnapshot(new short[0]) };
                state.SetLoginStatus((int)LoginStatus.LoggedIn);
                var service = new SettingsService();
                service.Current.Geo.Enabled = true;
                service.Current.Geo.LuopanEnabled = true;
                service.Current.Geo.GeoSpell = "Geo-Refresh";
                PrepareGeoEntities(state, state.NextSnapshot, service.Current);
                state.LocalPositionAvailable = false;
                var module = new GeoModule(state);
                var engine = new Engine(state, new CastingService(state), service);
                engine.RegisterModule(module);
                RunEngineTick(engine);
                Check(state.SentCommands.Count == 0 && Field<object>(module, "_activeAttempt") == null
                    && Field<object>(module, "_pendingGeoSpawn") == null,
                    "GEOP3-33 rejected pre-dispatch validation has no command or GEO attempt");
            }

            // 34. Cancelled clears the active attempt without spawn state.
            {
                var module = new GeoModule(new FakeState());
                var settings = GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; });
                var cands = GeoTick(module, GeoSnapshot(new short[0]), settings);
                GeoComplete(module, cands[0], Failed(cands[0], CastOutcome.Cancelled));
                Check(Field<object>(module, "_activeAttempt") == null && Field<object>(module, "_pendingGeoSpawn") == null,
                    "GEOP3-34 Cancelled clears only transient attempt state");
            }

            // 35. Exact same-name reconciliation still fails dispatch on ambiguity.
            {
                var state = new FakeState();
                state.SpellValidTargets["Geo-Frailty"] = 32;
                var first = new EntityInfo
                {
                    Index = 501, ServerId = 111, Name = "Same Name", HealthPercent = 100,
                    SpawnFlags = (int)EntitySpawnFlags.Monster, Status = 1,
                };
                var second = new EntityInfo
                {
                    Index = 502, ServerId = 222, Name = "Same・Name", HealthPercent = 100,
                    SpawnFlags = (int)EntitySpawnFlags.Monster, Status = 1,
                };
                state.EntitiesByIndex[first.Index] = first;
                state.EntitiesByIndex[second.Index] = second;
                GameSnapshot snap = GeoSnapshot(new short[0], monitored: "Ally", monitoredStatus: EntityStatus.Engaged);
                snap.MonitoredTarget = second;
                state.NextSnapshot = snap;
                var settings = GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Frailty"; });
                var cands = GeoTick(new GeoModule(state), snap, settings);
                var engine = new Engine(state, new CastingService(state), new SettingsService());
                Check(cands[0].TargetServerId == 222
                    && !ValidateEngineTarget(engine, cands[0], out string reason) && reason == "AmbiguousDuplicateEnemyName",
                    "GEOP3-35 same-name exact-ID reconciliation remains dispatch-safe");
            }

            // 36. Blocking hate failure suppresses Full Circle but allows Life Cycle.
            {
                var state = HateState();
                state.SpellMpCosts["Cure"] = 9999;
                var module = new GeoModule(state);
                GameSnapshot snap = GeoSnapshot(new short[0]);
                snap.Pet = Luopan(hp: 20, x: 15);
                DateTime now = DateTime.UtcNow;
                SetGeoNow(module, now);
                GeoTick(module, snap, HateSettings());
                SetGeoNow(module, now.AddSeconds(2));
                var cands = GeoTick(module, snap, HateSettings());
                Check(cands.Count == 1 && cands[0].ActionName == "Life Cycle",
                    "GEOP3-36 failed blocking hate allows survival but not Full Circle");
            }

            // 37. Radial Arcana shares the five-second pending-removal window.
            {
                var module = new GeoModule(new FakeState());
                var settings = GeoSettingsOf(g => { g.UseRadialArcana = true; g.RadialArcanaMpBelow = 800; });
                GameSnapshot snap = GeoSnapshot(new short[0]);
                snap.Pet = Luopan();
                DateTime now = DateTime.UtcNow;
                SetGeoNow(module, now);
                var cands = GeoTick(module, snap, settings);
                GeoComplete(module, cands[0], Success(cands[0]));
                Check(GeoTick(module, snap, settings).Count == 0
                    && Field<DateTime>(module, "_petPendingRemovalUntil") == now.AddSeconds(5),
                    "GEOP3-37a Radial success suppresses management and placement");
                SetGeoNow(module, now.AddSeconds(5));
                cands = GeoTick(module, snap, settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Radial Arcana",
                    "GEOP3-37b removal timeout permits a controlled retry");
            }

            // 38. Unreadable pet entity data never manufactures a per-pet reset.
            {
                var module = new GeoModule(new FakeState());
                SetField(module, "_lastLuopanServerId", 4242u);
                SetField(module, "_eclipticConfirmedOnLuopanServerId", 4242u);
                GameSnapshot snap = GeoSnapshot(new short[0]);
                snap.Pet = PetSnapshot.Unreadable(100);
                var settings = GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; });
                Check(GeoTick(module, snap, settings).Count == 0 && !snap.Pet.IsReadValid
                    && Field<uint>(module, "_lastLuopanServerId") == 4242
                    && Field<uint>(module, "_eclipticConfirmedOnLuopanServerId") == 4242,
                    "GEOP3-38 pet read failure stays Unknown and preserves per-pet state");
            }

            // 39. Monitored-first targeting wins over a different local target.
            {
                var state = new FakeState();
                state.SpellValidTargets["Geo-Frailty"] = 32;
                var monitoredTarget = new EntityInfo
                {
                    Index = 600, ServerId = 222, Name = "Monitored Enemy", HealthPercent = 100,
                    SpawnFlags = (int)EntitySpawnFlags.Monster, Status = 1,
                };
                state.EntitiesByIndex[600] = monitoredTarget;
                GameSnapshot snap = GeoSnapshot(new short[0], monitored: "Ally", monitoredStatus: EntityStatus.Engaged);
                snap.MonitoredTarget = monitoredTarget;
                var settings = GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Frailty"; });
                var cands = GeoTick(new GeoModule(state), snap, settings);
                Check(cands.Count == 1 && cands[0].TargetServerId == 222 && cands[0].TargetName == "Monitored Enemy",
                    "GEOP3-39 monitored-first offensive fallback uses exact server ID");
            }

            // 40. Full Circle honors exact stationary timing and 10.0/8.5 hysteresis.
            {
                var module = new GeoModule(new FakeState());
                var settings = GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; g.UseLifeCycle = false; });
                GameSnapshot snap = GeoSnapshot(new short[0]);
                snap.Pet = Luopan(x: 10);
                DateTime now = DateTime.UtcNow;
                SetGeoNow(module, now);
                Check(GeoTick(module, snap, settings).Count == 0, "GEOP3-40a first anchor sample is not stationary for two seconds");
                SetGeoNow(module, now.AddSeconds(1.999));
                Check(GeoTick(module, snap, settings).Count == 0, "GEOP3-40b 1.999 seconds remains below the threshold");
                SetGeoNow(module, now.AddSeconds(2));
                var cands = GeoTick(module, snap, settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Full Circle", "GEOP3-40c exactly two seconds permits Full Circle");
                SetGeoNow(module, now.AddSeconds(2.1));
                snap.Pet = Luopan(x: 9);
                cands = GeoTick(module, snap, settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Full Circle", "GEOP3-40d 9.0 retains off-position hysteresis");
                SetGeoNow(module, now.AddSeconds(2.2));
                snap.Pet = Luopan(x: 8.5f);
                Check(GeoTick(module, snap, settings).Count == 0, "GEOP3-40e 8.5 resets off-position hysteresis");
            }

            // Exact correlation rejects a stale result even when its action name matches.
            {
                var module = new GeoModule(new FakeState());
                var settings = GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; });
                var cands = GeoTick(module, GeoSnapshot(new short[0]), settings);
                module.OnActionDispatched(cands[0]);
                CastResult stale = Failed(cands[0], CastOutcome.Unknown);
                stale.AttemptId = Guid.NewGuid();
                module.OnActionExecuted(cands[0], stale);
                Check(Field<object>(module, "_activeAttempt") != null && Field<object>(module, "_pendingGeoSpawn") == null,
                    "GEOP3-41 stale attempt result cannot commit or clear the active attempt");
            }

            // A verified pet observed before the result still inherits dispatch-time BoG.
            {
                var module = new GeoModule(new FakeState());
                var settings = GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; });
                GameSnapshot snap = GeoSnapshot(new short[] { 569 });
                var cands = GeoTick(module, snap, settings);
                module.OnActionDispatched(cands[0]);
                snap.Player.Buffs = new short[0];
                snap.Pet = Luopan(777);
                GeoTick(module, snap, settings);
                module.OnActionExecuted(cands[0], Success(cands[0]));
                Check(Field<bool>(module, "_currentLuopanSpawnedWithBoG")
                    && Field<object>(module, "_pendingGeoSpawn") == null,
                    "GEOP3-42 pet observation before result preserves dispatch-time BoG without a duplicate window");
            }

            // FFXI action/entity names may use a middle dot where the UI shows a space.
            {
                var state = new FakeState();
                state.SpellValidTargets["Geo-Frailty"] = 32;
                state.EntitiesByIndex[610] = new EntityInfo
                {
                    Index = 610, ServerId = 333, Name = "Glowering・Ladybug", HealthPercent = 100,
                    SpawnFlags = (int)EntitySpawnFlags.Monster, Status = 1,
                };
                GameSnapshot snap = GeoSnapshot(new short[0]);
                state.NextSnapshot = snap;
                var settings = GeoSettingsOf(g =>
                {
                    g.LuopanEnabled = true; g.GeoSpell = "Geo-Frailty"; g.EngagedTargetName = "Glowering Ladybug";
                });
                var cands = GeoTick(new GeoModule(state), snap, settings);
                var engine = new Engine(state, new CastingService(state), new SettingsService());
                Check(cands.Count == 1 && cands[0].TargetServerId == 333
                    && GameStateService.EntityNamesEqual(cands[0].TargetName, "Glowering Ladybug")
                    && ValidateEngineTarget(engine, cands[0], out _),
                    "GEOP3-43 configured spaces match FFXI middle-dot enemy names");
            }

            // Sub-GEO can upkeep Indi, but Geocolure and all luopan work are main-only.
            {
                var state = new FakeState();
                var settings = GeoSettingsOf(g =>
                {
                    g.IndiSpell = "Indi-Fury"; g.LuopanEnabled = true; g.GeoSpell = "Geo-Regen";
                    g.EnmityAssist = true; g.EnmityPlayerName = "Ally"; g.EnmitySpell = "Cure";
                    g.UseEntrust = true; g.EntrustSpell = "Indi-Fury"; g.EntrustTarget = "Ally";
                    g.UseRadialArcana = true; g.RadialArcanaMpBelow = 99999;
                    g.UseBlazeOfGlory = true; g.UseEclipticAttrition = true; g.UseDematerialize = true;
                    g.UseLifeCycle = true; g.UseFullCircle = true;
                });
                GameSnapshot snap = GeoSnapshot(new short[0]);
                snap.Player.MainJob = 3;
                snap.Player.SubJob = 21;
                snap.Player.SubJobLevel = 59;
                snap.Player.MP = 0;
                snap.Pet = Luopan();
                var cands = GeoTick(new GeoModule(state), snap, settings);
                var geoCandidate = new ActionCandidate { Category = ActionCategory.Geo, ActionName = "Geo-Regen" };
                Check(cands.Count == 1 && cands[0].ActionName == "Indi-Fury" && cands[0].TargetName == "<me>"
                    && !CapabilityAudit.IsAvailable(state, geoCandidate, snap.Player)
                    && CapabilityAudit.FindIssues(state, settings, snap.Player)
                        .Any(issue => issue.Contains("Geo-Regen") && issue.Contains("requires GEO main")),
                    "GEOP3-44 sub-GEO offers Indi only and rejects all Geocolure work");
            }
        }

        private static int Main()
        {
            RunGeoPhase3AcceptanceTests();
            RunGeoPhase3AcceptanceTestsPart2();
            // --- GEOP1: offline pet/target snapshot contracts ---
            {
                GameSnapshot snapshot = Snapshot(new short[0]);
                Check(snapshot.Pet != null && !snapshot.Pet.IsReadValid
                    && snapshot.Pet.Classification == LuopanState.Unknown,
                    "GEOP1a an unread pet snapshot defaults to Unknown, never NoPet");

                PetSnapshot noPet = PetSnapshot.ConfirmedNoPet();
                Check(noPet.IsReadValid && noPet.Classification == LuopanState.NoPet && noPet.EntityIndex == 0,
                    "GEOP1b a valid zero pet index produces confirmed NoPet");

                PetSnapshot unreadable = PetSnapshot.Unreadable(73);
                Check(!unreadable.IsReadValid && unreadable.EntityIndex == 73
                    && unreadable.Classification == LuopanState.Unknown,
                    "GEOP1c a failed pet entity read preserves its index and produces Unknown");

                var rawPet = new EntityInfo
                {
                    Index = 73, ServerId = 0x10203040, Name = "Luopan", HealthPercent = 50,
                    Type = 2, Race = 0, SpawnFlags = 0x102, Face = 2856,
                    X = 4.5f, Y = 42f, Z = -3.25f,
                };
                PetSnapshot luopan = PetSnapshot.FromEntity(rawPet);
                Check(luopan.IsReadValid && luopan.Classification == LuopanState.VerifiedLuopan
                    && luopan.ServerId == rawPet.ServerId && luopan.HealthPercent == 50
                    && luopan.EntityType == 2 && luopan.Race == 0 && luopan.SpawnFlags == 0x102
                    && luopan.DiscriminatorValue == 2856,
                    "GEOP1d an owned Luopan name with NPC entity type is verified and preserves diagnostics");
                Check(luopan.Position.X == 4.5f && luopan.Position.Y == 42f
                    && luopan.Position.Z == -3.25f && PetSnapshot.FromEntity(null).Classification == LuopanState.Unknown,
                    "GEOP1e pet XYZ survives the snapshot contract and null resolution fails safe");

                rawPet.Face = 2850;
                Check(PetSnapshot.FromEntity(rawPet).Classification == LuopanState.VerifiedLuopan,
                    "GEOP1g a different Geocolure Face value does not affect luopan verification");
                rawPet.Face = 0;
                rawPet.ServerId = 0;
                PetSnapshot invalidPet = PetSnapshot.FromEntity(rawPet);
                Check(!invalidPet.IsReadValid && invalidPet.Classification == LuopanState.Unknown,
                    "GEOP1h an invalid pet server ID remains Unknown even when its name is Luopan");

                PetSnapshot jugPet = PetSnapshot.FromEntity(new EntityInfo
                {
                    Index = 74, ServerId = 0x10203041, Name = "VivaciousVickie", Type = 2,
                });
                PetSnapshot automaton = PetSnapshot.FromEntity(new EntityInfo
                {
                    Index = 75, ServerId = 0x10203042, Name = "Drille", Type = 7,
                });
                Check(jugPet.IsReadValid && jugPet.Classification == LuopanState.OtherPet
                    && automaton.IsReadValid && automaton.Classification == LuopanState.OtherPet,
                    "GEOP1i live-observed jug-pet and automaton identities classify as OtherPet");

                var targetState = new FakeState();
                targetState.EntitiesByIndex[101] = new EntityInfo { Index = 101, Name = "SameName", ServerId = 111 };
                targetState.EntitiesByIndex[102] = new EntityInfo { Index = 102, Name = "SameName", ServerId = 222 };
                snapshot.MonitoredTarget = targetState.FindEntityByServerId(222);
                Check(snapshot.MonitoredTarget != null && snapshot.MonitoredTarget.Index == 102
                    && snapshot.MonitoredTarget.ServerId == 222
                    && targetState.FindEntityByServerId(111).Index == 101
                    && targetState.FindEntityByServerId(0) == null
                    && targetState.FindEntityByServerId(333) == null,
                    "GEOP1f monitored target resolution uses exact server ID despite duplicate names");
            }

            // --- GEOP2: shared pre-dispatch validation and GEO attempt lifecycle ---
            {
                var state = new FakeState { SendOk = true, NextSnapshot = GeoSnapshot(new short[0]) };
                state.NextSnapshot.Player.ZoneId = 100;
                var enemy = new EntityInfo
                {
                    Index = 10, ServerId = 111, Name = "Young Quadav", HealthPercent = 100,
                    Type = 2, SpawnFlags = (int)EntitySpawnFlags.Monster, Status = (uint)EntityStatus.Engaged,
                    X = 10,
                };
                state.EntitiesByIndex[enemy.Index] = enemy;
                var engine = new Engine(state, new CastingService(state), new SettingsService());
                var candidate = new ActionCandidate
                {
                    Category = ActionCategory.Geo, ActionName = "Geo-Frailty", TargetName = enemy.Name,
                    TargetServerId = enemy.ServerId, ExpectedZoneId = 100,
                    MaxRangeYalms = 20.5f, ValidTargetsMask = 32,
                };

                Check(ValidateEngineTarget(engine, candidate, out string reason),
                    "GEOP2a a living hostile with the exact server ID and fresh in-range XYZ validates: " + reason);
                Check(ValidateEngineTarget(engine, new ActionCandidate { TargetServerId = 0 }, out _),
                    "GEOP2b candidates without target metadata retain existing dispatch behavior");

                enemy.Y = 21;
                Check(!ValidateEngineTarget(engine, candidate, out reason) && reason.StartsWith("TargetOutOfRange"),
                    "GEOP2c fresh vertical separation is included in pre-dispatch range: " + reason);
                enemy.Y = 0;
                enemy.X = float.NaN;
                Check(!ValidateEngineTarget(engine, candidate, out reason) && reason == "TargetPositionUnavailable",
                    "GEOP2c2 unreadable target coordinates fail closed");
                enemy.X = 10;
                candidate.ExpectedZoneId = 101;
                Check(!ValidateEngineTarget(engine, candidate, out reason) && reason == "TargetZoneChanged",
                    "GEOP2d a zone mismatch rejects the stale candidate");
                candidate.ExpectedZoneId = 100;
                enemy.HealthPercent = 0;
                Check(!ValidateEngineTarget(engine, candidate, out reason) && reason == "TargetNotAlive",
                    "GEOP2e a dead target is rejected before dispatch");
                enemy.HealthPercent = 100;
                enemy.SpawnFlags = (int)EntitySpawnFlags.Npc;
                Check(!ValidateEngineTarget(engine, candidate, out reason) && reason == "TargetTypeMismatch",
                    "GEOP2f the resolved entity must satisfy the resource target mask");
                enemy.SpawnFlags = (int)EntitySpawnFlags.Monster;

                var duplicate = new EntityInfo
                {
                    Index = 11, ServerId = 112, Name = enemy.Name, HealthPercent = 100,
                    Type = 2, SpawnFlags = (int)EntitySpawnFlags.Monster, Status = (uint)EntityStatus.Engaged,
                    X = -10,
                };
                state.EntitiesByIndex[duplicate.Index] = duplicate;
                Check(!ValidateEngineTarget(engine, candidate, out reason) && reason == "AmbiguousDuplicateEnemyName",
                    "GEOP2g a second living hostile namesake holds name-based enemy dispatch");
                duplicate.X = -30;
                Check(ValidateEngineTarget(engine, candidate, out reason),
                    "GEOP2h an out-of-range namesake does not create false ambiguity: " + reason);
                duplicate.X = -10;
                state.LocalPositionAvailable = false;
                Check(!ValidateEngineTarget(engine, candidate, out reason) && reason == "PlayerPositionUnavailable",
                    "GEOP2i unavailable fresh PL coordinates fail closed");

                var rejectedState = new FakeState { SendOk = true, NextSnapshot = GeoSnapshot(new short[0]) };
                rejectedState.SetLoginStatus((int)LoginStatus.LoggedIn);
                rejectedState.EntitiesByIndex[10] = new EntityInfo
                {
                    Index = 10, ServerId = 111, Name = "Young Quadav", HealthPercent = 100,
                    Type = 2, SpawnFlags = (int)EntitySpawnFlags.Monster, X = 10,
                };
                rejectedState.EntitiesByIndex[11] = new EntityInfo
                {
                    Index = 11, ServerId = 112, Name = "Young Quadav", HealthPercent = 100,
                    Type = 2, SpawnFlags = (int)EntitySpawnFlags.Monster, X = -10,
                };
                var rejectedService = new SettingsService();
                var rejectedEngine = new Engine(rejectedState, new CastingService(rejectedState), rejectedService);
                var rejectedModule = new StubModule { ModuleName = "Geomancer" };
                var rejectedCandidate = new ActionCandidate
                {
                    Category = ActionCategory.Geo, Score = 24, ActionName = "Geo-Frailty",
                    TargetName = "Young Quadav", Description = "Geo-Frailty -> Young Quadav",
                    TargetServerId = 111, ExpectedZoneId = 0, MaxRangeYalms = 20.5f, ValidTargetsMask = 32,
                };
                rejectedModule.ToOffer.Add(rejectedCandidate);
                rejectedEngine.RegisterModule(rejectedModule);
                var rejectedLogs = new List<string>();
                rejectedEngine.Log += rejectedLogs.Add;
                RunEngineTick(rejectedEngine);
                Guid firstAttempt = rejectedCandidate.AttemptId;
                RunEngineTick(rejectedEngine);
                Check(firstAttempt != Guid.Empty && rejectedCandidate.AttemptId != Guid.Empty
                    && rejectedCandidate.AttemptId != firstAttempt,
                    "GEOP2j each GEO offering receives a fresh nonempty attempt ID without a dispatch hook");
                Check(rejectedState.SentCommands.Count == 0 && rejectedModule.DispatchCount == 0
                    && rejectedModule.ExecutionResults.Count == 0
                    && rejectedLogs.Any(l => l.Contains("AmbiguousDuplicateEnemyName")),
                    "GEOP2k rejected validation sends no command and invokes neither dispatch nor execution feedback");

                var exactState = new FakeState { SendOk = true, NextSnapshot = GeoSnapshot(new short[0]) };
                exactState.SetLoginStatus((int)LoginStatus.LoggedIn);
                exactState.EntitiesByIndex[10] = new EntityInfo
                {
                    Index = 10, ServerId = 111, Name = "Young Quadav", HealthPercent = 100,
                    Type = 2, SpawnFlags = (int)EntitySpawnFlags.Monster, X = 10,
                };
                var exactEngine = new Engine(exactState, new CastingService(exactState), new SettingsService());
                var exactModule = new StubModule { ModuleName = "Geomancer" };
                exactModule.ToOffer.Add(new ActionCandidate
                {
                    Category = ActionCategory.Geo, Score = 24, ActionName = "Geo-Frailty",
                    TargetName = "Young Quadav", Description = "Geo-Frailty -> Young Quadav",
                    TargetServerId = 111, ExpectedZoneId = 0, MaxRangeYalms = 20.5f, ValidTargetsMask = 32,
                });
                exactEngine.RegisterModule(exactModule);
                RunEngineTick(exactEngine);
                Check(exactState.SetTargetCalls.SequenceEqual(new[] { 10 })
                    && exactState.CurrentTargetServerId == 111
                    && exactState.SentCommands.Contains("/ma \"Geo-Frailty\" <t>")
                    && !exactState.SentCommands.Any(c => c.Contains("\"Young Quadav\"")),
                    "GEOP2m GEO enemy casts select the exact entity and emit <t>");

                var selectionState = new FakeState
                {
                    SendOk = true, SetTargetResult = false, NextSnapshot = GeoSnapshot(new short[0]),
                };
                selectionState.SetLoginStatus((int)LoginStatus.LoggedIn);
                selectionState.EntitiesByIndex[10] = new EntityInfo
                {
                    Index = 10, ServerId = 111, Name = "Young Quadav", HealthPercent = 100,
                    Type = 2, SpawnFlags = (int)EntitySpawnFlags.Monster, X = 10,
                };
                var selectionEngine = new Engine(selectionState, new CastingService(selectionState), new SettingsService());
                var selectionModule = new StubModule { ModuleName = "Geomancer" };
                selectionModule.ToOffer.Add(new ActionCandidate
                {
                    Category = ActionCategory.Geo, Score = 24, ActionName = "Geo-Frailty",
                    TargetName = "Young Quadav", Description = "Geo-Frailty -> Young Quadav",
                    TargetServerId = 111, ExpectedZoneId = 0, MaxRangeYalms = 20.5f, ValidTargetsMask = 32,
                });
                selectionEngine.RegisterModule(selectionModule);
                var selectionLogs = new List<string>();
                selectionEngine.Log += selectionLogs.Add;
                RunEngineTick(selectionEngine);
                Check(selectionState.SentCommands.Count == 0 && selectionModule.DispatchCount == 0
                    && selectionLogs.Any(l => l.Contains("TargetSelectionFailed")),
                    "GEOP2n failed exact-target selection sends no command and creates no attempt");

                var cancelState = new FakeState { SendOk = true, NextSnapshot = GeoSnapshot(new short[0]) };
                cancelState.SetLoginStatus((int)LoginStatus.LoggedIn);
                var cancelService = new SettingsService();
                cancelService.Current.General.TickIntervalMs = 50;
                var cancelEngine = new Engine(cancelState, new CastingService(cancelState), cancelService);
                var cancelModule = new StubModule { ModuleName = "Geomancer" };
                var cancelCandidate = new ActionCandidate
                {
                    Category = ActionCategory.Geo, Score = 24, ActionName = "Geo-Frailty",
                    TargetName = "<t>", Description = "Geo-Frailty -> <t>",
                };
                cancelModule.ToOffer.Add(cancelCandidate);
                cancelEngine.RegisterModule(cancelModule);
                cancelEngine.Start();
                bool commandSent = SpinUntil(() => cancelState.SentCommands.Any(c => c.Contains("Geo-Frailty")), 1500);
                cancelEngine.StopAsync().GetAwaiter().GetResult();
                Check(commandSent && cancelModule.DispatchCount == 1 && cancelModule.ExecutionResults.Count == 1
                    && cancelModule.ExecutionResults[0].Outcome == CastOutcome.Cancelled
                    && cancelModule.ExecutionResults[0].AttemptId == cancelCandidate.AttemptId
                    && cancelModule.ExecutionResults[0].AttemptId != Guid.Empty,
                    "GEOP2l cancellation reaches the owning GEO module with the correlated attempt ID");
            }

            // --- RANGE1: direct target distance must include vertical floor separation ---
            {
                var distance3D = typeof(GameStateService).GetMethod("Distance3D",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                Check(distance3D != null && Math.Abs((float)distance3D.Invoke(null,
                    new object[] { 0f, 0f, 0f, 0f, 40f, 0f }) - 40f) < 0.001f,
                    "RANGE1a same-ground-position target on another floor is 40 yalms away");
                Check(distance3D != null && Math.Abs((float)distance3D.Invoke(null,
                    new object[] { 0f, 0f, 0f, 12f, 0f, 5f }) - 13f) < 0.001f,
                    "RANGE1b ground-plane separation remains part of 3D distance");

                var state = new FakeState();
                state.EntitiesByIndex[1510] = new EntityInfo
                {
                    Index = 1510, Name = "Demoniclynx", ServerId = 116110,
                    X = 4, Y = 42, Z = 3, Distance = 16.6f,
                };
                state.EntityDistances[1510] = 40.112f;
                GameSnapshot snap = Snapshot(new short[0]);
                snap.Player.X = 1;
                snap.Player.Y = 2;
                snap.Player.Z = 3;
                snap.PartyMembers = new List<PartyMemberState>
                {
                    new PartyMemberState
                    {
                        Active = true, Name = "Demoniclynx", ServerId = 116110,
                        TargetIndex = 1510, Zone = 37, CurrentHP = 100, CurrentHPP = 12,
                    },
                };
                var engine = new Engine(state, new CastingService(state), new SettingsService());
                string diagnostic = null;
                engine.Log += line => diagnostic = line;
                var logDiagnostics = typeof(Engine).GetMethod("LogCastDiagnostics",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                logDiagnostics.Invoke(engine, new object[]
                {
                    snap,
                    new ActionCandidate { ActionName = "Cure VI", TargetName = "Demoniclynx" },
                    new CastResult { Outcome = CastOutcome.NotStarted, ActionEventObserved = true },
                });
                Check(diagnostic != null && diagnostic.Contains("distance=40.1 yalms")
                    && diagnostic.Contains("XYZ=(4.00, 42.00, 3.00), cached distance=16.60 yalms")
                    && diagnostic.Contains("XYZ=(1.00, 2.00, 3.00)"),
                    "RANGE1c failure diagnostics expose calculated distance, target XYZ, cached distance, and PL XYZ");

                var selfState = new FakeState();
                var selfEngine = new Engine(selfState, new CastingService(selfState), new SettingsService());
                string selfDiagnostic = null;
                selfEngine.Log += line => selfDiagnostic = line;
                selfState.NextSnapshot = Snapshot(new short[0]);
                selfState.NextSnapshot.Player.X = 7;
                selfState.NextSnapshot.Player.Y = 8;
                selfState.NextSnapshot.Player.Z = 9;
                logDiagnostics.Invoke(selfEngine, new object[]
                {
                    snap,
                    new ActionCandidate { ActionName = "Cure V", TargetName = "<me>" },
                    new CastResult { Outcome = CastOutcome.Unknown },
                });
                Check(selfDiagnostic != null && selfDiagnostic.Contains("XYZ=(7.00, 8.00, 9.00)")
                    && !selfDiagnostic.Contains("XYZ=unavailable"),
                    "RANGE1d self diagnostics use fresh PL coordinates instead of unavailable placeholders");
            }

            // --- S1: first rotation song offered when nothing is up ---
            {
                var module = new BardModule(new FakeState());
                var cands = Tick(module, Snapshot(new short[0]), Settings());
                Check(cands.Count == 1 && cands[0].ActionName == "Victory March" && cands[0].TargetName == "<me>"
                      && cands[0].Category == ActionCategory.Song && !cands[0].IsJobAbility,
                    "S1 first song offered: " + string.Join(",", cands.Select(c => c.ActionName)));

                // --- S2: after landing March, Minuet is next ---
                module.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(module, Snapshot(new short[] { 214 }), Settings());
                Check(cands.Count == 1 && cands[0].ActionName == "Valor Minuet V", "S2 second song after first landed");

                // --- S3: both up and fresh -> idle ---
                module.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(module, Snapshot(new short[] { 214, 198 }), Settings());
                Check(cands.Count == 0, "S3 idle when rotation complete");
            }

            // --- S4: dispel of a song the module never sang (manually applied) is re-sung ---
            {
                var module = new BardModule(new FakeState());
                var cands = Tick(module, Snapshot(new short[] { 214, 198 }), Settings());
                Check(cands.Count == 0, "S4a manually sung songs count as present");
                cands = Tick(module, Snapshot(new short[] { 214 }), Settings());
                Check(cands.Count == 1 && cands[0].ActionName == "Valor Minuet V", "S4b dispelled song re-sung");

                var quick = new BardModule(new FakeState());
                cands = Tick(quick, Snapshot(new short[0]), Settings(b => b.PartySongs = new List<string> { "Victory March" }));
                quick.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(quick, Snapshot(new short[0]), Settings(b => b.PartySongs = new List<string> { "Victory March" }));
                var attempts = (System.Collections.IDictionary)typeof(BardModule).GetField("_lastAttempt",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(quick);
                Check(cands.Count == 0 && attempts.Count == 0,
                    "S4c successful song verifies without a 15-second failure backoff");
            }

            // --- S5-S8: NiTro sequencing ---
            {
                var module = new BardModule(new FakeState());
                var settings = Settings(b => b.UseNitro = true);

                var cands = Tick(module, Snapshot(new short[0]), settings);
                Check(cands.Count == 1 && cands[0].IsJobAbility && cands[0].ActionName == "Nightingale",
                    "S5 Nightingale first");

                module.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(module, Snapshot(new short[0]), settings);
                Check(cands.Count == 0, "S6 songs held while Nightingale verifies");

                cands = Tick(module, Snapshot(new short[] { 347 }), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Troubadour", "S7 Troubadour after Nightingale lands");

                module.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(module, Snapshot(new short[] { 347, 348 }), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Victory March" && !cands[0].IsJobAbility,
                    "S8 song sung once NiTro buffs visible");

                var partialState = new FakeState();
                partialState.UnavailableAbilities.Add("Nightingale");
                var partial = new BardModule(partialState);
                cands = Tick(partial, Snapshot(new short[0]), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Victory March" && !cands[0].IsJobAbility,
                    "S8b partial NiTro availability sings without spending Troubadour alone");
                partial.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(partial, Snapshot(new short[] { 214 }), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Valor Minuet V",
                    "S8c rotation continues after the unboosted first song is observed");
            }

            // --- S9-S11: Pianissimo pair ---
            {
                var module = new BardModule(new FakeState());
                var settings = Settings(b =>
                {
                    b.PartySongs = new List<string>();
                    b.PianissimoTargets = new List<PianissimoTarget> { new PianissimoTarget { Song = "Mage's Ballad", Target = "Ally" } };
                });
                var members = new List<PartyMemberState>
                {
                    new PartyMemberState { Name = "Ally", Active = true, CurrentHP = 500, Zone = 0, TargetIndex = 100 },
                };
                var partyBuffs = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase) { ["Ally"] = new short[0] };

                var cands = Tick(module, Snapshot(new short[0], partyBuffs, members), settings);
                Check(cands.Count == 1 && cands[0].IsJobAbility && cands[0].ActionName == "Pianissimo", "S9 Pianissimo JA first");

                module.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(module, Snapshot(new short[] { 409 }, partyBuffs, members), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Mage's Ballad" && cands[0].TargetName == "Ally",
                    "S10 song on the pianissimo target");

                module.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(module, Snapshot(new short[0], new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase) { ["Ally"] = new short[] { 196 } }, members), settings);
                Check(cands.Count == 0, "S11 idle once target has the song");
            }

            // --- S12: Honor March requires Marsyas (declared or owned) ---
            {
                var state = new FakeState();
                var module = new BardModule(state);
                var logs = new List<string>();
                module.Log += logs.Add;
                var settings = Settings(b => b.PartySongs = new List<string> { "Honor March" });

                var cands = Tick(module, Snapshot(new short[0]), settings);
                Check(cands.Count == 0 && logs.Any(l => l.Contains("requires Marsyas")),
                    "S12a Honor March blocked without Marsyas: " + string.Join("|", logs));

                state.Owned.Add(21398); // Inventory ownership alone no longer declares GearSwap capability.
                cands = Tick(module, Snapshot(new short[0]), settings);
                Check(cands.Count == 0, "S12b1 owned but unequipped Marsyas is not auto-detected");
                state.Equipped[(int)EquipmentSlot.Range] = 21398;
                module.OnLifecycleReset("SettingsChanged");
                cands = Tick(module, Snapshot(new short[0]), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Honor March", "S12b2 Honor March with equipped Marsyas");

                var declared = Settings(b =>
                {
                    b.PartySongs = new List<string> { "Honor March" };
                    b.OwnedInstruments = new List<string> { "Marsyas" };
                });
                cands = Tick(new BardModule(new FakeState()), Snapshot(new short[0]), declared);
                Check(cands.Count == 1 && cands[0].ActionName == "Honor March", "S12c Honor March with declared Marsyas");
            }

            // --- S13: not a bard -> nothing ---
            {
                var module = new BardModule(new FakeState());
                var snap = Snapshot(new short[0]);
                snap.Player.MainJob = 3; // WHM
                snap.Player.SubJob = 1;
                Check(Tick(module, snap, Settings()).Count == 0, "S13 inactive off BRD");
            }

            // --- S14: family mapping ---
            Check(BardModule.FamilyOf("Honor March") == StatusEffect.March, "S14a Honor March -> March");
            Check(BardModule.FamilyOf("valor minuet v") == StatusEffect.Minuet, "S14b case-insensitive");
            Check(BardModule.FamilyOf("Cure V") == 0, "S14c non-song -> 0");

            // --- S15: legacy song index table via the importer ---
            {
                string xml = "<MySettings><enableSinging>true</enableSinging>"
                    + "<song1>11</song1><song2>50</song2><song3>0</song3><song4>69</song4>"
                    + "<dummy1>44</dummy1><dummy2>0</dummy2>"
                    + "<Troubadour>true</Troubadour><Nightingale>true</Nightingale><Marcato>false</Marcato>"
                    + "<recastSongTime>2</recastSongTime>"
                    + "</MySettings>";
                string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "legacy_bard_test.xml");
                System.IO.File.WriteAllText(path, xml);
                var result = LegacySettingsImporter.Import(path);
                Check(result.Settings.Bard.PartySongs.SequenceEqual(new[] { "Valor Minuet V", "Honor March", "Goddess's Hymnus" }),
                    "S15a rotation: " + string.Join("|", result.Settings.Bard.PartySongs));
                Check(result.Settings.Bard.DummySongs.SequenceEqual(new[] { "Mage's Ballad" }), "S15b dummies");
                Check(result.Settings.Bard.UseNitro && !result.Settings.Bard.UseMarcato && result.Settings.Bard.Enabled, "S15c flags");
                Check(Math.Abs(result.Settings.Bard.BaseDurationSeconds - 120) < 0.01, "S15d recastSongTime minutes -> seconds");

                System.IO.File.WriteAllText(path, "<MySettings><enableSinging>false</enableSinging>"
                    + "<song1>11</song1><plDebuffEnabled>false</plDebuffEnabled>"
                    + "<monitoredDebuffEnabled>false</monitoredDebuffEnabled>"
                    + "<enablePartyDebuffRemoval>false</enablePartyDebuffRemoval></MySettings>");
                result = LegacySettingsImporter.Import(path);
                Check(!result.Settings.Bard.Enabled && result.Settings.Bard.PartySongs.Count == 1,
                    "S15e disabled singing stays disabled while retaining its song selection");
                Check(!result.Settings.Debuffs.Enabled && result.Settings.Debuffs.EnabledRemovals.Count == 0,
                    "S15f disabled debuff scopes import disabled with no default removals");
                System.IO.File.Delete(path);
            }

            // --- S16: unlearned song is skipped and the reason is logged ---
            {
                var state = new FakeState();
                state.Unlearned.Add("any");
                var module = new BardModule(state);
                var logs = new List<string>();
                module.Log += logs.Add;
                var cands = Tick(module, Snapshot(new short[0]), Settings());
                Check(cands.Count == 0, "S16a unlearned song produces no candidate");
                Check(logs.Any(l => l.Contains("not learned")), "S16b skip reason logged: " + string.Join("|", logs));
            }

            // --- S16b: known-but-not-on-this-job (level gate) is also skipped ---
            {
                var state = new FakeState { SpellLevelOk = false };
                var module = new BardModule(state);
                var logs = new List<string>();
                module.Log += logs.Add;
                var cands = Tick(module, Snapshot(new short[0]), Settings());
                Check(cands.Count == 0, "S16c off-job spell produces no candidate");
                Check(logs.Any(l => l.Contains("not learned at this job level")),
                    "S16d level-gate reason logged: " + string.Join("|", logs));
            }

            // --- S17: oversized rotation is capped instead of overwriting ---
            {
                var module = new BardModule(new FakeState());
                var logs = new List<string>();
                module.Log += logs.Add;
                var settings = Settings(b => b.PartySongs = new List<string> { "Victory March", "Valor Minuet V", "Valor Minuet IV" });
                Tick(module, Snapshot(new short[0]), settings);
                Check(logs.Any(l => l.Contains("will not be cast")), "S17 slot cap diagnostic: " + string.Join("|", logs));
            }

            // --- S18: Soul Voice prep + upgrade re-sing ---
            {
                var module = new BardModule(new FakeState());
                var settings = Settings(b => b.UseSoulVoice = true);

                var cands = Tick(module, Snapshot(new short[0]), settings);
                Check(cands.Count == 1 && cands[0].IsJobAbility && cands[0].ActionName == "Soul Voice", "S18a Soul Voice offered first");

                module.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(module, Snapshot(new short[] { 52 }), settings); // Soul_Voice
                Check(cands.Count == 1 && cands[0].ActionName == "Victory March", "S18b song once SV visible");

                module.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(module, Snapshot(new short[] { 52, 214 }), settings);
                module.OnActionExecuted(cands[0], Success(cands[0])); // Minuet V with SV
                cands = Tick(module, Snapshot(new short[] { 52, 214, 198 }), settings);
                Check(cands.Count == 0, "S18c no upgrade re-sing when all sung under SV");
            }

            // --- DUR: song-specific duration modifiers and enemy base durations ---
            {
                const System.Reflection.BindingFlags PrivateStatic = System.Reflection.BindingFlags.NonPublic
                    | System.Reflection.BindingFlags.Static;
                var estimate = typeof(BardModule).GetMethod("EstimateSongDurationSeconds", PrivateStatic);
                double Estimate(string song, bool troubadour = false, bool soulVoice = false, bool marcato = false)
                {
                    return (double)estimate.Invoke(null, new object[] { song, 180.0, troubadour, soulVoice, marcato });
                }

                Check(Estimate("Valor Minuet V", soulVoice: true) == 180,
                    "DUR1 Soul Voice does not double ordinary song duration");
                Check(Estimate("Victory March", marcato: true) == 180,
                    "DUR2 Marcato does not multiply ordinary song duration");
                Check(Estimate("Sentinel's Scherzo", soulVoice: true) == 360,
                    "DUR3 Soul Voice doubles Scherzo duration");
                Check(Estimate("Sentinel's Scherzo", marcato: true) == 270,
                    "DUR4 Marcato multiplies Scherzo duration by 1.5");
                Check(Estimate("Goddess's Hymnus", troubadour: true, soulVoice: true) == 720,
                    "DUR5 Troubadour applies after Soul Voice duration doubling");
                Check(Estimate("Valor Minuet V", troubadour: true) == 360,
                    "DUR6 Troubadour doubles ordinary song duration");

                var enemyDuration = typeof(BardModule).GetMethod("EnemySongDurationSeconds", PrivateStatic);
                double Enemy(string song)
                {
                    return (double)enemyDuration.Invoke(null, new object[] { song, BardModule.FamilyOf(song) });
                }

                Check(Enemy("Foe Lullaby") == 30 && Enemy("Horde Lullaby") == 30,
                    "DUR7 base Lullaby estimates are 30 seconds");
                Check(Enemy("Foe Lullaby II") == 60 && Enemy("Horde Lullaby II") == 60,
                    "DUR8 base Lullaby II estimates are 60 seconds");
            }

            // --- S19: songs sung without SV are re-sung while SV is up ---
            {
                var module = new BardModule(new FakeState());
                var settings = Settings();

                var cands = Tick(module, Snapshot(new short[0]), settings);
                module.OnActionExecuted(cands[0], Success(cands[0])); // March, no SV
                cands = Tick(module, Snapshot(new short[] { 214 }), settings);
                module.OnActionExecuted(cands[0], Success(cands[0])); // Minuet V, no SV

                cands = Tick(module, Snapshot(new short[] { 52, 214, 198 }), settings); // SV comes up later
                cands = Tick(module, Snapshot(new short[] { 52, 214, 198 }), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Victory March",
                    "S19a re-sing March under SV: " + string.Join(",", cands.Select(c => c.ActionName)));

                module.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(module, Snapshot(new short[] { 52, 214, 198 }), settings);
                cands = Tick(module, Snapshot(new short[] { 52, 214, 198 }), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Valor Minuet V", "S19b then re-sing Minuet under SV");
            }

            // --- S20: slot instrument expands the rotation and pulls in dummies ---
            {
                var module = new BardModule(new FakeState());
                var logs = new List<string>();
                module.Log += logs.Add;
                var settings = Settings(b =>
                {
                    b.OwnedInstruments = new List<string> { "Daurdabla (99)" }; // +2 -> 4 slots, 2 real songs -> dummies fill
                    b.DummySongs = new List<string> { "Army's Paeon", "Army's Paeon II" };
                });

                var cands = Tick(module, Snapshot(new short[0]), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Victory March",
                    "S20a fewer real songs than slots do not trigger sacrificial padding: " + string.Join(",", cands.Select(c => c.ActionName)));

                // 3 real songs on a 4-slot instrument -> no overflow warning
                var quiet = new List<string>();
                var module2 = new BardModule(new FakeState());
                module2.Log += quiet.Add;
                var three = Settings(b =>
                {
                    b.OwnedInstruments = new List<string> { "Daurdabla (99)" };
                    b.PartySongs = new List<string> { "Victory March", "Valor Minuet V", "Valor Minuet IV" };
                });
                Tick(module2, Snapshot(new short[] { 214, 198, 198 }, partyBuffs: null), three);
                Check(!quiet.Any(l => l.Contains("overwriting")), "S20b no overflow warning with 4 slots: " + string.Join("|", quiet));
            }

            // --- S21: enemy debuff songs on the battle target ---
            {
                var module = new BardModule(new FakeState());
                var settings = Settings(b =>
                {
                    b.PartySongs = new List<string>();
                    b.EnemyDebuffSongs = new List<string> { "Carnage Elegy" };
                });

                GameSnapshot Engaged(uint targetId)
                {
                    GameSnapshot s = Snapshot(new short[0]);
                    s.Player.EntityStatus = EntityStatus.Engaged;
                    s.TargetId = targetId;
                    s.TargetName = "Lust Lydia";
                    s.TargetHpp = 80;
                    return s;
                }

                Check(Tick(module, Snapshot(new short[0]), settings).Count == 0, "S21a no enemy song while idle");

                var cands = Tick(module, Engaged(555), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Carnage Elegy" && cands[0].TargetName == "<t>", "S21b Elegy on battle target");

                module.OnActionExecuted(cands[0], Success(cands[0]));
                Check(Tick(module, Engaged(555), settings).Count == 0, "S21c not re-sung while believed up");
                Check(Tick(module, Engaged(556), settings).Count == 1, "S21d re-sung on target switch");
            }

            // --- S22: addon landing grants a grace window for lagging buff packets ---
            {
                var module = new BardModule(new FakeState());
                var settings = Settings(b => b.PartySongs = new List<string> { "Victory March" });
                var members = new List<PartyMemberState>
                {
                    new PartyMemberState { Name = "Ally", ServerId = 201, Active = true, CurrentHP = 500, Zone = 0, TargetIndex = 100 },
                };
                var partyBuffs = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase) { ["Ally"] = new short[0] };

                var cands = Tick(module, Snapshot(new short[] { 214 }, partyBuffs, members), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Pianissimo",
                    "S22a member missing song triggers targeted recovery");
                module.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(module, Snapshot(new short[] { 214, 409 }, partyBuffs, members), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Victory March" && cands[0].TargetName == "Ally",
                    "S22a2 Pianissimo song follows its verified prep");
                module.OnActionExecuted(cands[0], Success(cands[0]));
                module.OnSpellLanded(100, new[] { "Self", "Ally" });
                var landingTable = (System.Collections.IDictionary)typeof(BardModule).GetField("_landings",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(module);
                Check(landingTable.Count == 0, "S22b0 UDP landing remains queued until the engine thread drains it");
                cands = Tick(module, Snapshot(new short[] { 214 }, partyBuffs, members), settings);
                Check(cands.Count == 0, "S22b confirmed landing suppresses re-sing while buff packet lags");

                var early = new BardModule(new FakeState());
                cands = Tick(early, Snapshot(new short[] { 214 }, partyBuffs, members), settings);
                early.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(early, Snapshot(new short[] { 214, 409 }, partyBuffs, members), settings);
                early.OnActionObserved(new ActionLanding
                {
                    CasterName = "Self", SpellId = 100,
                    Targets = new[] { new ActionTargetResult { TargetId = 201, ResultCode = 214, Outcome = ActionTargetOutcome.Landed } },
                });
                early.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(early, Snapshot(new short[] { 214 }, partyBuffs, members), settings);
                Check(cands.Count == 0, "S22c early action3 landing resolves before cast feedback");
            }

            // --- S23: addon message parsing and party-buff snapshots ---
            {
                Check(AddonListener.TryParseActionMessage("CUREPLEASE_action_398_Self,Ally", out int id, out string[] names)
                      && id == 398 && names.SequenceEqual(new[] { "Self", "Ally" }), "S23a action message parse");
                Check(AddonListener.TryParseActionMessage("CUREPLEASE_action2_Self_398_Self,Ally",
                      out string actor, out int keyedId, out string[] keyedNames)
                      && actor == "Self" && keyedId == 398 && keyedNames.SequenceEqual(new[] { "Self", "Ally" }),
                    "S23a2 caster-keyed action message parse");
                Check(AddonListener.TryParseAction3Message(
                        "CUREPLEASE_action3_Self_123_398_1000:198:230,1001:0:284,1002:0:283,1003:0:999", out ActionLanding action)
                      && action.CasterName == "Self" && action.CasterId == 123 && action.SpellId == 398
                      && action.Targets.Count == 4 && action.Targets[0].TargetId == 1000
                      && action.Targets[0].Outcome == ActionTargetOutcome.Landed
                      && action.Targets[1].Outcome == ActionTargetOutcome.Resisted
                      && action.Targets[2].Outcome == ActionTargetOutcome.NoEffect
                      && action.Targets[3].Outcome == ActionTargetOutcome.Unknown,
                    "S23a3 action3 preserves routing ids and per-target outcomes");
                Check(!AddonListener.TryParseAction3Message("CUREPLEASE_action3_Self_bad_398_1000:198:230", out _)
                      && !AddonListener.TryParseActionMessage("CUREPLEASE_action3_Self_123_398_1000:198:230", out _, out _),
                    "S23a4 malformed action3 is rejected without falling through to action2");
                Check(!AddonListener.TryParseActionMessage("CUREPLEASE_buffs_Ally_214,198", out _, out _), "S23b buff message rejected");
                Check(AddonListener.TryParseBuffMessage("CUREPLEASE_buffs_Ally_6,19", out string buffName, out short[] buffIds)
                    && buffName == "Ally" && buffIds.SequenceEqual(new short[] { 6, 19 }), "S23c buff message parse");
                Check(AddonListener.TryParseBuffMessage("CUREPLEASE_buffs_Ally_", out _, out short[] emptyBuffs)
                    && emptyBuffs.Length == 0, "S23d empty buff report clears prior state");

                int port;
                using (var portProbe = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0)))
                {
                    port = ((System.Net.IPEndPoint)portProbe.Client.LocalEndPoint).Port;
                }

                using (var listener = new AddonListener())
                using (var sender = new System.Net.Sockets.UdpClient())
                {
                    listener.Start(port);
                    Action<string> send = message =>
                    {
                        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(listener.AddAuthentication(message));
                        sender.Send(bytes, bytes.Length, new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, port));
                    };
                    string commander = null;
                    AddonCommand? receivedCommand = null;
                    listener.Command += (name, command) =>
                    {
                        commander = name;
                        receivedCommand = command;
                    };
                    send("CUREPLEASE_command_Alt_start");
                    Check(SpinUntil(() => receivedCommand.HasValue, 2000)
                        && commander == "Alt" && receivedCommand == AddonCommand.Start,
                        "S23i UDP PL control command dispatched with character name");

                    send("CUREPLEASE_buffs_Ally_6");
                    send("CUREPLEASE_buffs_Other_3");
                    Dictionary<string, short[]> received = null;
                    SpinUntil(() =>
                    {
                        received = listener.GetBuffSnapshot(TimeSpan.FromSeconds(5));
                        return received.Count == 2;
                    }, 2000);
                    Check(received != null && received.Count == 2, "S23e UDP party buff reports received");

                    Dictionary<string, short[]> filtered = listener.GetBuffSnapshot(
                        TimeSpan.FromSeconds(5), new[] { "Ally" });
                    Check(filtered.Count == 1 && filtered.ContainsKey("Ally"),
                        "S23f roster filter preserves other instances in the shared table");
                    Check(listener.GetBuffSnapshot(TimeSpan.FromSeconds(5)).Count == 2,
                        "S23g filtered read does not prune other rosters");

                    send("CUREPLEASE_buffs_Ally_");
                    SpinUntil(() =>
                    {
                        filtered = listener.GetBuffSnapshot(TimeSpan.FromSeconds(5), new[] { "Ally" });
                        return filtered.Count == 1 && filtered["Ally"].Length == 0;
                    }, 2000);
                    Check(filtered.Count == 1 && filtered["Ally"].Length == 0,
                        "S23h empty UDP report replaces the previous debuff list");

                    ActionLanding udpAction = null;
                    listener.ActionObserved += observed => udpAction = observed;
                    send("CUREPLEASE_action3_Self_123_398_1000:198:230");
                    Check(SpinUntil(() => udpAction != null, 2000)
                          && udpAction.CasterName == "Self" && udpAction.Targets[0].TargetId == 1000,
                        "S23j UDP action3 event dispatched with ids");
                }
            }

            // --- PORT: the addon port is checked before it is accepted ---
            {
                using (var blocker = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0)))
                using (var listener = new AddonListener())
                {
                    int taken = ((System.Net.IPEndPoint)blocker.Client.LocalEndPoint).Port;
                    string error = null;
                    listener.Error += message => error = message;
                    listener.Start(taken);
                    Check(listener.BoundPort == 0 && error != null && !AddonListener.IsPortFree(taken),
                        "PORT1 a taken port is reported and leaves the listener stopped");

                    var settings = new CurePleaseSettings();
                    settings.Addon.Port = taken;
                    var model = new GeneralEditModel(settings);
                    Check(model.PortError != null && model.PortHint == null && model.ValidatePort(),
                        "PORT2 a conflict on the saved port is shown but does not stop other settings from being saved");

                    int free;
                    using (var probe = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0)))
                    {
                        free = ((System.Net.IPEndPoint)probe.Client.LocalEndPoint).Port;
                    }

                    model.AddonPort = free;
                    Check(model.PortError == null && model.PortHint != null && model.ValidatePort()
                        && settings.Addon.Port == free, "PORT3 a free port is accepted");

                    settings.Addon.Port = free;
                    var changed = new GeneralEditModel(settings) { AddonPort = taken };
                    Check(changed.PortError.Contains(taken.ToString()) && !changed.ValidatePort(),
                        "PORT4 changing to a taken port is refused");
                    changed.AddonPort = AddonListener.ChatPort;
                    Check(changed.PortError.Contains("chat") && !changed.ValidatePort(),
                        "PORT5 the addon's chat port is refused");

                    settings.Addon.Port = free;
                    listener.Start(free);
                    var own = new GeneralEditModel(settings, () => listener.BoundPort);
                    Check(listener.BoundPort == free && own.PortError == null && own.PortHint == null,
                        "PORT6 the port this app already listens on is not a conflict");
                    listener.Stop();
                    Check(listener.BoundPort == 0 && AddonListener.IsPortFree(free), "PORT7 stopping releases the port");

                    string globalsPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), System.IO.Path.GetRandomFileName());
                    try
                    {
                        System.IO.File.WriteAllText(globalsPath, "{\"AddonPort\": 99999, \"AutoSwitchProfiles\": false}");
                        var badGlobals = new GlobalSettingsService(globalsPath);
                        badGlobals.Load();
                        Check(badGlobals.Current.AddonPort == null && !badGlobals.Current.AutoSwitchProfiles,
                            "PORT8 an invalid saved port is ignored and other settings are kept");

                        badGlobals.Current.ActivityFilter = ActivityFilter.Everything;
                        badGlobals.Save();
                        var viewGlobals = new GlobalSettingsService(globalsPath);
                        ActivityFilter firstView = viewGlobals.Current.ActivityFilter;
                        viewGlobals.Load();
                        ActivityFilter storedView = viewGlobals.Current.ActivityFilter;
                        System.IO.File.WriteAllText(globalsPath, "{\"ActivityFilter\": 99, \"AutoSwitchProfiles\": false}");
                        viewGlobals.Load();
                        Check(firstView == ActivityFilter.Actions && storedView == ActivityFilter.Everything
                            && viewGlobals.Current.ActivityFilter == ActivityFilter.Actions && !viewGlobals.Current.AutoSwitchProfiles,
                            "ACT10 the activity view is remembered, and an invalid one falls back to Actions without losing other settings");

                        System.IO.File.WriteAllText(globalsPath, "{\"AddonPort\": 19770}");
                        badGlobals.Load();
                        int replaced = badGlobals.EnsureAddonPort(AddonListener.ChatPort);
                        var reloaded = new GlobalSettingsService(globalsPath);
                        reloaded.Load();
                        Check(replaced == 19771 && reloaded.Current.AddonPort == 19771,
                            "PORT9 the chat port saved by an older version is replaced by the default, and the change is stored");
                        Check(reloaded.EnsureAddonPort(20000) == 19771
                            && new GlobalSettingsService(globalsPath).EnsureAddonPort(20000) == 20000,
                            "PORT10 a stored port wins over the profile's; a valid profile port is carried over");

                        // A file where the folder should be makes every write fail.
                        var blocked = new GlobalSettingsService(System.IO.Path.Combine(globalsPath, "global.json"));
                        blocked.Current.AddonPort = 20000;
                        int applied = 0;
                        blocked.AddonPortSaved += () => applied++;
                        bool first = blocked.SaveAddonPort(20001);
                        bool second = blocked.SaveAddonPort(20001);
                        Check(!first && !second && applied == 0 && blocked.Current.AddonPort == 20000,
                            "PORT11 a port that cannot be stored is reported, not applied, and tried again on the next save");

                        string laterFolder = globalsPath + "_later";
                        string laterPath = System.IO.Path.Combine(laterFolder, "global.json");
                        try
                        {
                            System.IO.File.WriteAllText(laterFolder, string.Empty);
                            var migrated = new GlobalSettingsService(laterPath);
                            int retried = 0;
                            migrated.AddonPortSaved += () => retried++;
                            int startPort = migrated.EnsureAddonPort(20000);
                            bool stillBlocked = migrated.SaveAddonPort(20000);
                            System.IO.File.Delete(laterFolder);
                            bool storedLater = migrated.SaveAddonPort(20000);
                            var afterRestart = new GlobalSettingsService(laterPath);
                            afterRestart.Load();
                            Check(startPort == 20000 && !stillBlocked && storedLater && retried == 2
                                && afterRestart.Current.AddonPort == 20000,
                                "PORT13 a first-start port that could not be stored is reported and stored by a later save");
                        }
                        finally
                        {
                            if (System.IO.Directory.Exists(laterFolder))
                            {
                                System.IO.Directory.Delete(laterFolder, true);
                            }
                            else
                            {
                                System.IO.File.Delete(laterFolder);
                            }
                        }
                    }
                    finally
                    {
                        System.IO.File.Delete(globalsPath);
                    }
                }
            }

            // --- LOGTAG: with two healers, every file-log line names its tab ---
            {
                string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cp3-log-" + Guid.NewGuid().ToString("N"));
                using (Serilog.Core.Logger logger = App.CreateLogger(System.IO.Path.Combine(directory, "test-.log")))
                {
                    var first = new GameStateService { Logger = logger.ForContext("Instance", "First") };
                    var second = new GameStateService { Logger = logger.ForContext("Instance", "Second") };
                    first.Logger.Information("from one");
                    second.Logger.Information("from two");
                    logger.Information("from the app");
                }

                string[] lines = System.IO.File.ReadAllLines(System.IO.Directory.GetFiles(directory).Single());
                System.IO.Directory.Delete(directory, recursive: true);
                Check(lines.Length == 3 && lines[0].EndsWith("[INF] [First] from one")
                    && lines[1].EndsWith("[INF] [Second] from two") && lines[2].EndsWith("[INF] [App] from the app"),
                    "LOGTAG log lines name the healer tab they came from: " + string.Join(" | ", lines));
            }

            // --- STATUS: the status bar and tab wording ---
            {
                HealerStatus Status(ConnectionState connection = ConnectionState.Connected, bool healer = true,
                    bool watched = true, bool running = true, bool user = false, bool zone = false, bool death = false) =>
                    HealerStatus.Describe(connection, healer, watched, running, user, zone, death);

                Check(Status().Level == StatusLevel.Good && Status().Label == "Running",
                    "STATUS1 a running healer is green");
                Check(Status(running: false).Label == "Stopped" && Status(user: true).Label == "Paused"
                    && Status(zone: true).Message.Contains("zones") && Status(death: true).Message.Contains("knocked out")
                    && Status(user: true).Level == StatusLevel.Waiting,
                    "STATUS2 stopped and each kind of pause are amber and say why");
                Check(Status(ConnectionState.Lost).Level == StatusLevel.Problem
                    && Status(ConnectionState.Lost, running: false, user: true).Level == StatusLevel.Problem,
                    "STATUS3 a lost connection is red whatever else is going on");
                Check(Status(ConnectionState.Detached, healer: false, watched: false, running: false).Level == StatusLevel.Idle
                    && Status(watched: false, running: false).Message.Contains("watch"),
                    "STATUS4 an unfinished setup says what to do next");
                Check(Status(ConnectionState.AttachedNotLoggedIn).Label == "Waiting"
                    && Status(ConnectionState.AttachedNotLoggedIn, user: true).Label == "Paused",
                    "STATUS5 zoning shows as waiting, but a paused healer still reads as paused");

                var cure = new ActionCandidate
                {
                    Category = ActionCategory.Cure, ActionName = "Cure V", TargetName = "Ally", IsEmergency = true,
                    Description = "Cure V -> Ally (23% HP, ~900 missing)",
                };
                Check(ActionText.Started(cure) == "Casting Cure V \u2192 Ally"
                    && ActionText.Reason(cure) == "23% HP, emergency",
                    "STATUS6 a cure names its target and the reason");
                var ability = new ActionCandidate
                {
                    Category = ActionCategory.JobAbility, IsJobAbility = true, ActionName = "Light Arts",
                    TargetName = "<me>", Description = "Light Arts (sch JA)",
                };
                Check(ActionText.Started(ability) == "Using Light Arts" && ActionText.Reason(ability).Length == 0,
                    "STATUS7 abilities read naturally, without placeholders or internal notes");
            }

            // --- S24: engine incapacitation gates ---
            {
                var state = new FakeState();
                var casting = new CastingService(state);
                var service = new SettingsService();
                var engine = new Engine(state, casting, service);
                var stub = new StubModule();
                engine.RegisterModule(stub);

                var executed = new System.Threading.ManualResetEventSlim(false);
                engine.ActionExecuted += _ => executed.Set();
                string started = null;
                int commandsWhenStarted = -1;
                engine.ActionStarted += action =>
                {
                    if (started == null)
                    {
                        started = action.ActionName;
                        commandsWhenStarted = state.SentCommands.Count;
                    }
                };
                service.Current.General.TickIntervalMs = 50;

                // Silenced: even emergency spells are blocked; recovery items and JAs remain eligible.
                state.NextSnapshot = Snapshot(new short[] { 6 }); // Silence
                stub.ToOffer = new List<ActionCandidate>
                {
                    new ActionCandidate
                    {
                        Category = ActionCategory.Cure, Score = 96, ActionName = "Cure VI", TargetName = "<me>",
                        IsEmergency = true,
                    },
                };
                engine.Start();
                Check(!executed.Wait(TimeSpan.FromMilliseconds(500)), "S24a silence blocks emergency spell casting");

                stub.ToOffer = new List<ActionCandidate>
                {
                    new ActionCandidate { Category = ActionCategory.Item, Score = 132, ActionName = "Remedy", TargetName = "<me>" },
                };
                Check(SpinUntil(() => state.SentCommands.Any(c => c.StartsWith("/item \"Remedy\"", StringComparison.Ordinal)), 2000),
                    "S24b1 silence recovery item remains eligible while emergency spells are blocked");
                Check(started == "Remedy" && commandsWhenStarted == 0,
                    "S24b2 an action is announced just before its command is sent, and a blocked one never is");

                executed.Reset();
                stub.ToOffer = new List<ActionCandidate>
                {
                    new ActionCandidate { Category = ActionCategory.JobAbility, Score = 10, ActionName = "Divine Seal", TargetName = "<me>", IsJobAbility = true },
                };
                Check(executed.Wait(TimeSpan.FromSeconds(2)), "S24b silence still allows job abilities");

                // Amnesia: job abilities blocked.
                executed.Reset();
                state.NextSnapshot = Snapshot(new short[] { 16 }); // Amnesia
                Check(!executed.Wait(TimeSpan.FromMilliseconds(500)), "S24c amnesia blocks job abilities");

                // Sleep: full lock.
                state.NextSnapshot = Snapshot(new short[] { 2 }); // Sleep
                stub.ToOffer = new List<ActionCandidate>
                {
                    new ActionCandidate { Category = ActionCategory.Cure, Score = 10, ActionName = "Cure", TargetName = "<me>" },
                };
                Check(!executed.Wait(TimeSpan.FromMilliseconds(500)), "S24d sleep blocks everything");

                engine.StopAsync().GetAwaiter().GetResult();
            }

            // --- S24 diagnostics: silent incapacitation and missing-cure gates are visible ---
            {
                var state = new FakeState();
                var casting = new CastingService(state);
                var service = new SettingsService();
                service.Current.General.TickIntervalMs = 50;
                var engine = new Engine(state, casting, service);
                engine.RegisterModule(new StubModule());
                var logs = new List<string>();
                engine.Log += logs.Add;
                GameSnapshot sleeping = Snapshot(new short[] { (short)StatusEffect.Sleep });
                sleeping.Player.HP = 400;
                sleeping.Player.HPMax = 1000;
                sleeping.Player.HPP = 40;
                state.NextSnapshot = sleeping;
                engine.Start();
                Check(SpinUntil(() => logs.Any(l => l.Contains("Actions held by PL incapacitation: Sleep")
                        && l.Contains("400/1000") && l.Contains("40%")), 1500),
                    "S24e full incapacitation logs its cause and current PL HP");

                var members = new List<PartyMemberState>
                {
                    new PartyMemberState
                    {
                        Name = "Self", Active = true, CurrentHP = 400, CurrentHPP = 40,
                        TargetIndex = 42, Zone = 0,
                    },
                };
                GameSnapshot injured = Snapshot(new short[0], members: members);
                injured.Player.HP = 400;
                injured.Player.HPMax = 1000;
                injured.Player.HPP = 40;
                state.NextSnapshot = injured;
                state.SpellRecasts[100] = 12;
                Check(SpinUntil(() => logs.Any(l => l.Contains("PL needs a cure but none is eligible")
                        && l.Contains("threshold=") && l.Contains("Cure VI=recast 12 raw")), 1500),
                    "S24f missing-cure diagnostics expose thresholds and per-tier recasts");
                engine.StopAsync().GetAwaiter().GetResult();
            }

            // --- S24g: emergency arbitration explains a deferred Curaga ---
            {
                var state = new FakeState();
                var service = new SettingsService();
                service.Current.General.TickIntervalMs = 50;
                var engine = new Engine(state, new CastingService(state), service);
                var module = new StubModule
                {
                    ToOffer = new List<ActionCandidate>
                    {
                        new ActionCandidate
                        {
                            Category = ActionCategory.Cure, ActionName = "Cure VI", TargetName = "Self",
                            Score = 90, IsEmergency = true, Description = "Cure VI -> Self",
                        },
                        new ActionCandidate
                        {
                            Category = ActionCategory.Curaga, ActionName = "Curaga V", TargetName = "Ally",
                            Score = 80, Description = "Curaga V -> Ally (+1 injured)",
                        },
                    },
                };
                engine.RegisterModule(module);
                var logs = new List<string>();
                engine.Log += logs.Add;
                state.NextSnapshot = SchSnapshot(new short[0], mainJob: 3);
                engine.Start();
                Check(SpinUntil(() => logs.Any(l => l.Contains("Curaga candidate suppressed by an emergency action")
                        && l.Contains("score=80.0") && l.Contains("Cure VI") && l.Contains("score=90.0")), 1500),
                    "S24g emergency Curaga deferral logs both candidates and scores: " + string.Join("|", logs));
                engine.StopAsync().GetAwaiter().GetResult();
            }

            // --- S25: several pianissimo songs on the same target ---
            {
                var module = new BardModule(new FakeState());
                var settings = Settings(b =>
                {
                    b.PartySongs = new List<string>();
                    b.PianissimoTargets = new List<PianissimoTarget>
                    {
                        new PianissimoTarget { Song = "Mage's Ballad", Target = "Ally" },
                        new PianissimoTarget { Song = "Valor Minuet V", Target = "Ally" },
                    };
                });
                var members = new List<PartyMemberState>
                {
                    new PartyMemberState { Name = "Ally", Active = true, CurrentHP = 500, Zone = 0, TargetIndex = 100 },
                };

                var allyBuffs = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase) { ["Ally"] = new short[0] };
                var cands = Tick(module, Snapshot(new short[] { 409 }, allyBuffs, members), settings); // Pianissimo up
                Check(cands.Count == 2 && cands.All(c => c.TargetName == "Ally"),
                    "S25a both configured songs offered for the target: " + string.Join(",", cands.Select(c => c.ActionName)));

                var pendingField = typeof(BardModule).GetField("_pending",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                cands = Tick(module, Snapshot(new short[] { 409 }, allyBuffs, members), settings);
                Check(((System.Collections.IDictionary)pendingField.GetValue(module)).Count == cands.Count,
                    "S25a2 unselected song contexts do not accumulate across ticks");

                module.OnActionExecuted(cands[0], Success(cands[0])); // Ballad landed
                allyBuffs["Ally"] = new short[] { 196 };
                cands = Tick(module, Snapshot(new short[] { 409 }, allyBuffs, members), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Valor Minuet V", "S25b second song still needed");

                module.OnActionExecuted(cands[0], Success(cands[0]));
                allyBuffs["Ally"] = new short[] { 196, 198 };
                cands = Tick(module, Snapshot(new short[] { 409 }, allyBuffs, members), settings);
                Check(cands.Count == 0, "S25c idle once the target has both");
            }

            // --- S26: equipped/declared instruments define GearSwap capability ---
            {
                string InstrumentName(BardModule module, CurePleaseSettings settings)
                {
                    const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
                    object availability = typeof(BardModule).GetMethod("ComputeAvailability", flags)
                        .Invoke(module, new object[] { settings.Bard, Snapshot(new short[0]).Player });
                    return (string)availability.GetType().GetField("InstrumentName").GetValue(availability);
                }

                var state = new FakeState();
                state.Owned.Add(21398);        // Marsyas owned (+0 — potency instrument, grants no slots)
                state.Equipped[2] = 21407;     // Terpander equipped in Range (+1 -> 3 slots)
                var module = new BardModule(state);
                var logs = new List<string>();
                module.Log += logs.Add;
                var settings = Settings(b => b.PartySongs = new List<string>
                    { "Honor March", "Valor Minuet V", "Victory March", "Mage's Ballad" });
                Tick(module, Snapshot(new short[0]), settings);
                Check(InstrumentName(module, settings) == "Terpander (equipped, +1)",
                    "S26a equipped Terpander wins over owned Marsyas: " + InstrumentName(module, settings));

                var state2 = new FakeState();
                state2.Owned.Add(21398);
                state2.Owned.Add(21407);       // both owned, equipment table unreadable
                var module2 = new BardModule(state2);
                var logs2 = new List<string>();
                module2.Log += logs2.Add;
                var settings2 = Settings(b => b.PartySongs = new List<string>
                    { "Honor March", "Valor Minuet V", "Victory March", "Mage's Ballad", "Knight's Minne V" });
                Tick(module2, Snapshot(new short[0]), settings2);
                Check(!logs2.Any(l => l.Contains("Terpander (")) && logs2.Any(l => l.Contains("requires Marsyas")),
                    "S26b unreadable equipment does not infer GearSwap capability from inventory: " + string.Join("|", logs2));

                // Declared list beats BOTH equipped and owned state (GearSwap owns gear;
                // the declaration says what it has to work with).
                var state3 = new FakeState();
                state3.Owned.Add(21398);         // Marsyas owned...
                state3.Equipped[2] = 21398;      // ...and currently equipped...
                var module3 = new BardModule(state3);
                var logs3 = new List<string>();
                module3.Log += logs3.Add;
                var settings3 = Settings(b =>
                {
                    b.OwnedInstruments = new List<string> { "Terpander" }; // ...but the declaration says Terpander only
                    b.PartySongs = new List<string> { "Honor March", "Valor Minuet V", "Victory March", "Mage's Ballad" };
                });
                var cands3 = Tick(module3, Snapshot(new short[0]), settings3);
                Check(InstrumentName(module3, settings3) == "Terpander (declared, +1)",
                    "S26c declared list beats equipped Marsyas: " + InstrumentName(module3, settings3));
                Check(cands3.All(c => c.ActionName != "Honor March") && logs3.Any(l => l.Contains("requires Marsyas")),
                    "S26d Honor March gated by declared list, not ownership: " + string.Join("|", logs3)
                        + " / " + string.Join(",", cands3.Select(c => c.ActionName)));

                // Multi-instrument declaration: best bonus sets the slots.
                var module4 = new BardModule(new FakeState());
                var logs4 = new List<string>();
                module4.Log += logs4.Add;
                var settings4 = Settings(b =>
                {
                    b.OwnedInstruments = new List<string> { "Terpander", "Daurdabla (99)" };
                    b.PartySongs = new List<string> { "Honor March", "Valor Minuet V", "Victory March", "Mage's Ballad", "Knight's Minne V" };
                });
                Tick(module4, Snapshot(new short[0]), settings4);
                Check(InstrumentName(module4, settings4) == "Terpander+Daurdabla (99) (declared, +2)",
                    "S26e best declared bonus sets slots: " + InstrumentName(module4, settings4));
            }

            // --- S27: cold-start pass — sacrificial dummies mid-rotation (default "Middle") ---
            {
                var module = new BardModule(new FakeState());
                var settings = Settings(b =>
                {
                    b.OwnedInstruments = new List<string> { "Marsyas", "Daurdabla (99)" }; // 4 slots + Honor March
                    b.PartySongs = new List<string> { "Victory March", "Valor Minuet IV", "Valor Minuet V", "Honor March" };
                    b.DummySongs = new List<string> { "Army's Paeon", "Army's Paeon II" };
                });

                var cands = Tick(module, Snapshot(new short[0]), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Victory March",
                    "S27a cold start leads with first real song: " + string.Join(",", cands.Select(c => c.ActionName)));

                module.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(module, Snapshot(new short[] { 214 }), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Valor Minuet IV", "S27b second real song next");

                module.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(module, Snapshot(new short[] { 214, 198 }), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Army's Paeon", "S27c dummies after two real songs");

                module.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(module, Snapshot(new short[] { 214, 198, 195 }), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Army's Paeon II", "S27d second dummy");

                // Both dummies up -> latched; remaining real songs take over (in-game
                // they overwrite the dummies, so observed Paeon then drops).
                module.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(module, Snapshot(new short[] { 214, 198, 195, 195 }), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Valor Minuet V", "S27e third real song after dummies latch");

                module.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(module, Snapshot(new short[] { 214, 198, 198, 195 }), settings); // Min V overwrote a Paeon
                Check(cands.Count == 1 && cands[0].ActionName == "Honor March",
                    "S27f last real song; overwritten dummy NOT re-sung: " + string.Join(",", cands.Select(c => c.ActionName)));

                module.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(module, Snapshot(new short[] { 214, 214, 198, 198 }), settings); // HM overwrote the other Paeon
                Check(cands.Count == 0, "S27g pass complete -> idle");
            }

            // --- S27h-j: "First" placement leads with enough distinct dummies ---
            {
                var module = new BardModule(new FakeState());
                var settings = Settings(b =>
                {
                    b.OwnedInstruments = new List<string> { "Marsyas", "Daurdabla (99)" };
                    b.PartySongs = new List<string> { "Victory March", "Valor Minuet IV", "Valor Minuet V", "Honor March" };
                    b.DummySongs = new List<string> { "Army's Paeon", "Army's Paeon II", "Army's Paeon III", "Army's Paeon IV" };
                    b.DummyPlacement = "First";
                });

                string[] expected =
                {
                    "Army's Paeon", "Army's Paeon II", "Army's Paeon III", "Army's Paeon IV", "Victory March",
                };
                for (int i = 0; i < expected.Length; i++)
                {
                    var cands = Tick(module, Snapshot(Enumerable.Repeat((short)195, i).ToArray()), settings);
                    Check(cands.Count == 1 && cands[0].ActionName == expected[i],
                        "S27h-j First step " + (i + 1) + ": " + string.Join(",", cands.Select(c => c.ActionName)));
                    if (cands.Count == 1)
                    {
                        module.OnActionExecuted(cands[0], Success(cands[0]));
                    }
                }
            }

            // --- S27k: Marcato JA is fired immediately before its paired song ---
            {
                var module = new BardModule(new FakeState());
                var settings = Settings(b =>
                {
                    b.UseMarcato = true; // MarcatoSong defaults to "Honor March"
                    b.PartySongs = new List<string> { "Victory March", "Honor March" };
                    b.OwnedInstruments = new List<string> { "Marsyas" };
                });

                var cands = Tick(module, Snapshot(new short[0]), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Victory March", "S27k1 non-paired song first");

                module.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(module, Snapshot(new short[] { 214 }), settings);
                Check(cands.Count == 1 && cands[0].IsJobAbility && cands[0].ActionName == "Marcato"
                    && cands[0].PrepBuff == StatusEffect.Marcato && cands[0].PrepForSpell == "Honor March",
                    "S27k2 Marcato JA offered and reserved for its song: " + string.Join(",", cands.Select(c => c.ActionName)));

                module.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(module, Snapshot(new short[] { 214 }), settings);
                Check(cands.Count == 0, "S27k3 song held while Marcato verifies");

                cands = Tick(module, Snapshot(new short[] { 214, 231 }), settings); // Marcato buff up
                Check(cands.Count == 1 && cands[0].ActionName == "Honor March", "S27k4 paired song once Marcato visible");
            }

            // --- S27l: zero-dummy Clarion plans prep first and never overwrite after it expires ---
            {
                var module = new BardModule(new FakeState());
                var settings = Settings(b =>
                {
                    b.PartySongs = new List<string> { "Victory March", "Valor Minuet V" };
                    b.UseClarionCall = true;
                    b.ClarionSong = "Blade Madrigal";
                });

                var cands = Tick(module, Snapshot(new short[0]), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Clarion Call", "S27l1 zero-dummy plan preps Clarion first");
                module.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(module, Snapshot(new short[0]), settings);
                Check(cands.Count == 0, "S27l2 songs wait for the Clarion buff");
                cands = Tick(module, Snapshot(new short[] { 499 }), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Victory March", "S27l3 first base song after Clarion");
                module.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(module, Snapshot(new short[] { 214, 499 }), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Valor Minuet V", "S27l4 second base song next");
                module.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(module, Snapshot(new short[] { 214, 198 }), settings);
                Check(cands.Count == 0, "S27l5 expired Clarion defers the overflow song instead of overwriting");
                module.OnLifecycleReset("SettingsChanged");
                cands = Tick(module, Snapshot(new short[] { 214, 198, 499 }), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Blade Madrigal", "S27l6 Clarion song once the slot is active");
            }

            // --- BRD rebuild plans: caps, Clarion dummy, delayed NiTro, SV/Marcato ---
            void ExpectStep(BardModule module, CurePleaseSettings settings, short[] buffs, string expected, string label)
            {
                List<ActionCandidate> offered = Tick(module, Snapshot(buffs), settings);
                Check(offered.Count == 1 && offered[0].ActionName == expected,
                    label + ": expected " + expected + "; got " + string.Join(",", offered.Select(c => c.ActionName)));
                if (offered.Count == 1)
                {
                    module.OnActionExecuted(offered[0], Success(offered[0]));
                }
            }

            CurePleaseSettings FiveSongSettings(string placement) => Settings(b =>
            {
                b.OwnedInstruments = new List<string> { "Marsyas", "Daurdabla (99)" };
                b.PartySongs = new List<string>
                {
                    "Honor March", "Valor Minuet IV", "Valor Minuet V", "Victory March",
                };
                b.DummyPlacement = placement;
                b.UseClarionCall = true;
                b.ClarionSong = "Blade Madrigal";
                b.UseNitro = false;
            });

            {
                var module = new BardModule(new FakeState());
                CurePleaseSettings settings = FiveSongSettings("Middle");
                settings.Bard.DummySongs = new List<string> { "Army's Paeon", "Army's Paeon II" };

                ExpectStep(module, settings, new short[0], "Honor March", "BR5M1");
                ExpectStep(module, settings, new short[] { 214 }, "Valor Minuet IV", "BR5M2");
                ExpectStep(module, settings, new short[] { 214, 198 }, "Army's Paeon", "BR5M3");
                ExpectStep(module, settings, new short[] { 214, 198, 195 }, "Army's Paeon II", "BR5M4");
                ExpectStep(module, settings, new short[] { 214, 198, 195, 195 }, "Valor Minuet V", "BR5M5");
                ExpectStep(module, settings, new short[] { 214, 198, 198, 195 }, "Victory March", "BR5M6");
                ExpectStep(module, settings, new short[] { 214, 214, 198, 198 }, "Clarion Call", "BR5M7 Clarion before post-overflow dummy");
                ExpectStep(module, settings, new short[] { 214, 214, 198, 198, 499 }, "Army's Paeon", "BR5M8 post-Clarion dummy");
                ExpectStep(module, settings, new short[] { 214, 214, 198, 198, 195, 499 }, "Blade Madrigal", "BR5M9 fifth real song");
                List<ActionCandidate> done = Tick(module, Snapshot(new short[] { 214, 214, 198, 198, 199 }), settings);
                Check(done.Count == 0 && !module.IsPartyRotationActive,
                    "BR5M10 five real songs complete without dummy recovery: active=" + module.IsPartyRotationActive
                    + " candidates=" + string.Join(",", done.Select(c => c.ActionName)));
            }

            {
                var module = new BardModule(new FakeState());
                CurePleaseSettings settings = FiveSongSettings("First");
                settings.Bard.UseNitro = true;
                settings.Bard.DummySongs = new List<string>
                {
                    "Army's Paeon", "Army's Paeon II", "Army's Paeon III", "Army's Paeon IV", "Army's Paeon V",
                };

                ExpectStep(module, settings, new short[0], "Army's Paeon", "BR5F1 dummy before NiTro");
                ExpectStep(module, settings, new short[] { 195 }, "Army's Paeon II", "BR5F2");
                ExpectStep(module, settings, new short[] { 195, 195 }, "Army's Paeon III", "BR5F3");
                ExpectStep(module, settings, new short[] { 195, 195, 195 }, "Army's Paeon IV", "BR5F4");
                ExpectStep(module, settings, new short[] { 195, 195, 195, 195 }, "Clarion Call", "BR5F5 Clarion after four dummies");
                ExpectStep(module, settings, new short[] { 195, 195, 195, 195, 499 }, "Army's Paeon V", "BR5F6 fifth dummy");
                ExpectStep(module, settings, new short[] { 195, 195, 195, 195, 195, 499 }, "Nightingale", "BR5F7 delayed NiTro starts");
                ExpectStep(module, settings, new short[] { 195, 195, 195, 195, 195, 499, 347 }, "Troubadour", "BR5F8");
                ExpectStep(module, settings, new short[] { 195, 195, 195, 195, 195, 499, 347, 348 }, "Honor March", "BR5F9 real pass after NiTro");
                ExpectStep(module, settings, new short[] { 214, 195, 195, 195, 195, 499, 347, 348 }, "Valor Minuet IV", "BR5F10");
                ExpectStep(module, settings, new short[] { 214, 198, 195, 195, 195, 499, 347, 348 }, "Valor Minuet V", "BR5F11");
                ExpectStep(module, settings, new short[] { 214, 198, 198, 195, 195, 499, 347, 348 }, "Victory March", "BR5F12");
                ExpectStep(module, settings, new short[] { 214, 214, 198, 198, 195, 499, 347, 348 }, "Blade Madrigal", "BR5F13");
                List<ActionCandidate> done = Tick(module, Snapshot(new short[] { 214, 214, 198, 198, 199 }), settings);
                Check(done.Count == 0 && !module.IsPartyRotationActive,
                    "BR5F14 delayed NiTro plan ends with five real songs: active=" + module.IsPartyRotationActive
                    + " candidates=" + string.Join(",", done.Select(c => c.ActionName)));
            }

            {
                var state = new FakeState();
                state.UnavailableAbilities.Add("Clarion Call");
                var module = new BardModule(state);
                CurePleaseSettings settings = FiveSongSettings("First");
                settings.Bard.DummySongs = new List<string>
                {
                    "Army's Paeon", "Army's Paeon II", "Army's Paeon III", "Army's Paeon IV", "Army's Paeon V",
                };
                ExpectStep(module, settings, new short[0], "Army's Paeon", "BRF1");
                ExpectStep(module, settings, new short[] { 195 }, "Army's Paeon II", "BRF2");
                ExpectStep(module, settings, new short[] { 195, 195 }, "Army's Paeon III", "BRF3");
                ExpectStep(module, settings, new short[] { 195, 195, 195 }, "Army's Paeon IV", "BRF4");
                ExpectStep(module, settings, new short[] { 195, 195, 195, 195 }, "Honor March",
                    "BRF5 unavailable Clarion falls back to real songs instead of dummy 5");
            }

            {
                var module = new BardModule(new FakeState());
                CurePleaseSettings settings = Settings(b =>
                {
                    b.OwnedInstruments = new List<string> { "Marsyas", "Daurdabla (99)" };
                    b.PartySongs = new List<string>
                    {
                        "Honor March", "Valor Minuet IV", "Valor Minuet V", "Victory March", "Blade Madrigal", "Mage's Ballad",
                    };
                    b.DummySongs = new List<string> { "Army's Paeon", "Army's Paeon II" };
                });
                ExpectStep(module, settings, new short[0], "Honor March", "BRCAP1 first configured song");
                ExpectStep(module, settings, new short[] { 214 }, "Valor Minuet IV", "BRCAP2 second base song");
                ExpectStep(module, settings, new short[] { 214, 198 }, "Army's Paeon", "BRCAP3 first required dummy");
                ExpectStep(module, settings, new short[] { 214, 198, 195 }, "Army's Paeon II", "BRCAP4 second required dummy");
                ExpectStep(module, settings, new short[] { 214, 198, 195, 195 }, "Valor Minuet V", "BRCAP5 third real song");
                ExpectStep(module, settings, new short[] { 214, 198, 198, 195 }, "Victory March", "BRCAP6 fourth real song");
                List<ActionCandidate> done = Tick(module, Snapshot(new short[] { 214, 214, 198, 198 }), settings);
                Check(done.Count == 0 && !module.IsPartyRotationActive,
                    "BRCAP5 fifth/sixth configured songs stay uncast without Clarion");
            }

            {
                var module = new BardModule(new FakeState());
                CurePleaseSettings settings = Settings(b =>
                {
                    b.PartySongs = new List<string> { "Honor March" };
                    b.OwnedInstruments = new List<string> { "Marsyas" };
                    b.UseSoulVoice = true;
                    b.UseMarcato = true;
                });
                ExpectStep(module, settings, new short[0], "Soul Voice", "BRSV1 Soul Voice first");
                ExpectStep(module, settings, new short[] { 52 }, "Honor March",
                    "BRSV2 active Soul Voice skips Marcato but casts its song");
                Check(StratagemIntents.SpellConsumes("Carnage Elegy", StatusEffect.Marcato)
                    && StratagemIntents.SpellConsumes("Mage's Ballad", StatusEffect.Marcato)
                    && !StratagemIntents.SpellConsumes("Cure", StatusEffect.Marcato),
                    "BRSV3 every song, and only songs, consume a Marcato claim");
            }

            {
                var state = new FakeState { SendOk = true, NextSnapshot = Snapshot(new short[0]) };
                state.SetLoginStatus(2);
                var service = new SettingsService();
                service.Adopt(Settings());
                var casting = new CastingService(state);
                var engine = new Engine(state, casting, service);
                engine.RegisterModule(new BardModule(state));
                engine.RegisterModule(new StubModule
                {
                    ToOffer = new List<ActionCandidate>
                    {
                        new ActionCandidate
                        {
                            Category = ActionCategory.Cure, Score = 100,
                            ActionName = "Cure", TargetName = "Ally", Description = "must wait for songs",
                        },
                    },
                });
                CastResult songResult = null;
                engine.ActionExecuted += r => songResult = r;
                engine.Start();
                Check(SpinUntil(() => state.SentCommands.Any(c => c.Contains("Victory March")), 1500)
                    && !state.SentCommands.Any(c => c.Contains("\"Cure\"")),
                    "BRCURE1 high-priority cure is suppressed during the song rotation");
                casting.NotifyCastEvent(CastEventKind.Finished);
                SpinUntil(() => songResult != null, 2000);
                state.NextSnapshot = Snapshot(new short[] { 214 });
                Check(SpinUntil(() => state.SentCommands.Any(c => c.Contains("Valor Minuet V")), 2500),
                    "BRCURE2a second planned song executes before cures resume");
                songResult = null;
                casting.NotifyCastEvent(CastEventKind.Finished);
                SpinUntil(() => songResult != null, 2000);
                state.NextSnapshot = Snapshot(new short[] { 214, 198 });
                Check(SpinUntil(() => state.SentCommands.Any(c => c.Contains("\"Cure\"")), 2500),
                    "BRCURE2b cures resume after the rotation completes");
                engine.StopAsync().GetAwaiter().GetResult();
            }

            // --- BEXEC: dispatch correlation, late action3 reconciliation, and cancellation ---
            {
                var module = new BardModule(new FakeState());
                CurePleaseSettings settings = Settings();
                GameSnapshot initial = Snapshot(new short[0]);
                initial.Player.ServerId = 123;
                List<ActionCandidate> first = Tick(module, initial, settings);
                Guid planId = first[0].PlanId;
                Guid attemptId = first[0].AttemptId;
                List<ActionCandidate> reoffered = Tick(module, initial, settings);
                Check(reoffered[0].AttemptId == attemptId && reoffered[0].PlanId == planId
                      && reoffered[0].StepId == 0,
                    "BEXEC1 losing arbitration reoffers the same step without a new attempt");

                module.OnActionDispatched(first[0]);
                module.OnActionExecuted(first[0], Success(first[0]));
                Check(Tick(module, initial, settings).Count == 0,
                    "BEXEC2 completion alone waits for observation instead of advancing");

                module.OnActionObserved(new ActionLanding
                {
                    CasterName = "Self", CasterId = 123, SpellId = 100,
                    Targets = new[]
                    {
                        new ActionTargetResult { TargetId = 123, ResultCode = 214, MessageId = 230, Outcome = ActionTargetOutcome.Landed },
                    },
                });
                List<ActionCandidate> afterLateLanding = Tick(module, initial, settings);
                Check(afterLateLanding.Count == 1 && afterLateLanding[0].ActionName == "Valor Minuet V"
                      && afterLateLanding[0].StepId == 1,
                    "BEXEC3 late action3 landing reconciles the completed step");

                module.OnLifecycleReset("Pause");
                bool released = !module.IsPartyRotationActive;
                List<ActionCandidate> afterPause = Tick(module, initial, settings);
                Check(released && afterPause.Count == 1 && afterPause[0].PlanId != planId,
                    "BEXEC4 Pause cancels the plan, releases suppression, and reconciles on resume");
                Check(StratagemIntents.SpellConsumes("Mage's Ballad", StatusEffect.Pianissimo)
                      && !StratagemIntents.SpellConsumes("Carnage Elegy", StatusEffect.Pianissimo)
                      && !StratagemIntents.SpellConsumes("Cure", StatusEffect.Pianissimo),
                    "BEXEC5 shared Pianissimo claims protect beneficial songs only");

                var state = new FakeState { NextSnapshot = Snapshot(new short[0]) };
                state.SetLoginStatus(2);
                var service = new SettingsService();
                var engine = new Engine(state, new CastingService(state), service);
                var stub = new StubModule();
                engine.RegisterModule(stub);
                int ticks = 0;
                engine.SnapshotReady += _ => ticks++;
                engine.Start();
                SpinUntil(() => ticks > 0, 1500);
                service.Current.General.PauseActions = true;
                Check(SpinUntil(() => stub.ResetReasons.Contains("Pause"), 1500),
                    "BEXEC6 engine Pause invokes lifecycle reset without another Bard tick");
                service.Current.General.PauseActions = false;
                state.NextSnapshot.Player.HP = 0;
                Check(SpinUntil(() => stub.ResetReasons.Contains("BRDDeath"), 1500),
                    "BEXEC7 BRD death has its own cancellation edge");
                engine.StopAsync().GetAwaiter().GetResult();
                Check(stub.ResetReasons.Contains("Stop"), "BEXEC8 Stop resets persistent module state");
            }

            // --- BREC: per-recipient recovery, convergence, and Pianissimo safety ---
            {
                var members = new List<PartyMemberState>
                {
                    new PartyMemberState { Name = "Ally", ServerId = 201, Active = true, CurrentHP = 500, Zone = 0, TargetIndex = 100 },
                };
                var emptyAlly = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase) { ["Ally"] = new short[0] };
                var settings = Settings(b => b.PartySongs = new List<string> { "Victory March" });
                var module = new BardModule(new FakeState());
                var recoveryLogs = new List<string>();
                module.Log += recoveryLogs.Add;
                List<ActionCandidate> cands = Tick(module, Snapshot(new short[] { 214 }, emptyAlly, members), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Pianissimo",
                    "BREC1 zero-song member starts a targeted recovery plan");
                module.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(module, Snapshot(new short[] { 214, 409 }, emptyAlly, members), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Victory March" && cands[0].TargetName == "Ally",
                    "BREC2 verified Pianissimo releases the target song");
                module.OnActionExecuted(cands[0], Success(cands[0]));
                Check(Tick(module, Snapshot(new short[] { 214 }, emptyAlly, members), settings).Count == 0,
                    "BREC3 target completion alone does not prove the landing");
                module.OnActionObserved(new ActionLanding
                {
                    CasterName = "Self", SpellId = 100,
                    Targets = new[] { new ActionTargetResult { TargetId = 201, ResultCode = 214, Outcome = ActionTargetOutcome.Landed } },
                });
                Check(Tick(module, Snapshot(new short[] { 214 }, emptyAlly, members), settings).Count == 0,
                    "BREC4 targeted action3 completes the recipient step");

                var allyMarch = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase) { ["Ally"] = new short[] { 214 } };
                Tick(module, Snapshot(new short[] { 214 }, allyMarch, members), settings);
                settings.Bard.PartySongs = new List<string> { "Victory March", "Valor Minuet V" };
                cands = Tick(module, Snapshot(new short[] { 214, 198 }, allyMarch, members), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Pianissimo",
                    "BREC5 known partial state permits a simulated missing-song recovery: "
                    + string.Join(",", cands.Select(c => c.ActionName + "->" + c.TargetName))
                    + " logs=" + string.Join("|", recoveryLogs));

                var uncertain = new BardModule(new FakeState());
                var uncertainLogs = new List<string>();
                uncertain.Log += uncertainLogs.Add;
                cands = Tick(uncertain, Snapshot(new short[] { 214, 198 }, allyMarch, members), settings);
                Check(cands.Count == 0 && uncertainLogs.Any(log => log.Contains("uncertain")),
                    "BREC6 equal-count/unknown identity cannot trigger a destructive overwrite");

                var rangedState = new FakeState { NextEntityDistance = 20 };
                var ranged = new BardModule(rangedState);
                settings.Bard.PartySongs = new List<string> { "Victory March" };
                Check(Tick(ranged, Snapshot(new short[] { 214 }, emptyAlly, members), settings).Count == 0,
                    "BREC7 out-of-range recipients do not spend Pianissimo or trigger AoE recovery");

                var monitored = Snapshot(new short[0]);
                monitored.MonitoredName = "Outside";
                monitored.MonitoredBuffs = new short[0];
                var monitoredSettings = Settings(b =>
                {
                    b.PartySongs = new List<string>();
                    b.PianissimoTargets = new List<PianissimoTarget>
                    {
                        new PianissimoTarget { Song = "Mage's Ballad", Target = "Outside" },
                    };
                });
                Check(Tick(new BardModule(new FakeState()), monitored, monitoredSettings).Count == 0,
                    "BREC8 out-of-party monitored target is not assumed to be in range");

                var twoMembers = new List<PartyMemberState>
                {
                    new PartyMemberState { Name = "Ally", ServerId = 201, Active = true, CurrentHP = 500, Zone = 0, TargetIndex = 100 },
                    new PartyMemberState { Name = "Other", ServerId = 202, Active = true, CurrentHP = 500, Zone = 0, TargetIndex = 101 },
                };
                var twoBuffs = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Ally"] = new short[0], ["Other"] = new short[0],
                };
                var linked = new BardModule(new FakeState());
                cands = Tick(linked, Snapshot(new short[] { 214 }, twoBuffs, twoMembers), settings);
                var execution = (BardSongPlanExecution)typeof(BardModule).GetField("_plan",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(linked);
                Check(cands.Count == 1 && cands[0].ActionName == "Pianissimo"
                      && execution.Definition.ContinuationPlan != null,
                    "BREC9 two-member recovery is linked into the active plan");

                var threeMembers = new List<PartyMemberState>(twoMembers)
                {
                    new PartyMemberState { Name = "Third", ServerId = 203, Active = true, CurrentHP = 500, Zone = 0, TargetIndex = 102 },
                };
                var threeBuffs = new Dictionary<string, short[]>(twoBuffs, StringComparer.OrdinalIgnoreCase) { ["Third"] = new short[0] };
                var settling = new BardModule(new FakeState());
                Check(Tick(settling, Snapshot(new short[] { 214 }, threeBuffs, threeMembers), settings).Count == 0,
                    "BREC10 three-member deficit starts with a settling window");
                typeof(BardModule).GetField("_partyDeficitSince", System.Reflection.BindingFlags.NonPublic
                    | System.Reflection.BindingFlags.Instance).SetValue(settling, DateTime.UtcNow.AddSeconds(-3));
                cands = Tick(settling, Snapshot(new short[] { 214 }, threeBuffs, threeMembers), settings);
                execution = (BardSongPlanExecution)typeof(BardModule).GetField("_plan",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(settling);
                Check(cands.Count == 1 && cands[0].ActionName == "Pianissimo"
                    && execution.Definition.ContinuationPlan?.ContinuationPlan != null,
                    "BREC11 three known recipients receive linked simulator-approved recovery after settling");

                var exactLandings = new BardModule(new FakeState());
                const System.Reflection.BindingFlags PrivateInstance = System.Reflection.BindingFlags.NonPublic
                    | System.Reflection.BindingFlags.Instance;
                typeof(BardModule).GetField("_lastSongFamily", PrivateInstance)
                    .SetValue(exactLandings, BardModule.FamilyOf("Victory March"));
                typeof(BardModule).GetField("_lastSongCastUtc", PrivateInstance)
                    .SetValue(exactLandings, DateTime.UtcNow);
                exactLandings.OnSpellLanded(100, new[] { "Self" });
                var drainLandings = typeof(BardModule).GetMethod("DrainSpellLandings", PrivateInstance);
                drainLandings.Invoke(exactLandings, null);
                var recentlyLanded = typeof(BardModule).GetMethod("RecentlyLandedOn", PrivateInstance);
                Check(!(bool)recentlyLanded.Invoke(exactLandings,
                        new object[] { BardModule.FamilyOf("Victory March"), "Self", 101 })
                    && (bool)recentlyLanded.Invoke(exactLandings,
                        new object[] { BardModule.FamilyOf("Victory March"), "Self", 100 }),
                    "BREC11b a previous same-family song cannot prove a different song step");
                exactLandings.OnSpellLanded(101, new[] { "Self" });
                drainLandings.Invoke(exactLandings, null);
                Check((bool)recentlyLanded.Invoke(exactLandings,
                        new object[] { BardModule.FamilyOf("Victory March"), "Self", 100 }),
                    "BREC11c a newer same-family landing does not erase the previous song's evidence");

                var recastState = new FakeState();
                recastState.AbilityRecasts["Pianissimo"] = 60;
                var recast = new BardModule(recastState);
                Check(Tick(recast, Snapshot(new short[] { 214 }, emptyAlly, members), settings).Count == 0,
                    "BREC12 Pianissimo recast defers rather than singing unprotected");
                recastState.AbilityRecasts["Pianissimo"] = 0;
                Check(Tick(recast, Snapshot(new short[] { 214, 409 }, emptyAlly, members), settings).Count == 0,
                    "BREC13 active Pianissimo advances without reusing the JA");
                cands = Tick(recast, Snapshot(new short[] { 214, 409 }, emptyAlly, members), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Victory March" && cands[0].TargetName == "Ally",
                    "BREC14 the already-active prep releases its song");

                var death = new BardModule(new FakeState());
                cands = Tick(death, Snapshot(new short[0]), Settings(b => b.PartySongs = new List<string> { "Victory March" }));
                death.OnActionExecuted(cands[0], Success(cands[0]));
                Tick(death, Snapshot(new short[] { 214 }, allyMarch, members), settings);
                death.OnLifecycleReset("BRDDeath");
                var sung = (System.Collections.IDictionary)typeof(BardModule).GetField("_sung",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(death);
                Check(((System.Collections.ICollection)sung["<me>"]).Count == 0 && sung.Contains("Ally"),
                    "BREC15 BRD death clears self without wiping the recipient roster");

                var continuationSettings = Settings(b =>
                {
                    b.PartySongs = new List<string> { "Victory March", "Valor Minuet V" };
                    b.PianissimoTargets = new List<PianissimoTarget>
                    {
                        new PianissimoTarget { Song = "Mage's Ballad", Target = "Ally" },
                    };
                });
                var continuationState = new FakeState();
                continuationState.SpellIds["Victory March"] = 398;
                continuationState.SpellIds["Valor Minuet V"] = 399;
                continuationState.SpellIds["Mage's Ballad"] = 400;
                var continuation = new BardModule(continuationState);
                cands = Tick(continuation, Snapshot(new short[0], emptyAlly, members), continuationSettings);
                Check(cands.Count == 1 && cands[0].ActionName == "Victory March" && cands[0].TargetName == "<me>",
                    "BREC16 fresh AoE plan runs before its owned override continuation");
                continuation.OnActionExecuted(cands[0], Success(cands[0]));
                continuation.OnActionObserved(new ActionLanding
                {
                    CasterName = "Self", SpellId = 398,
                    Targets = new[] { new ActionTargetResult { TargetId = 201, ResultCode = 214, Outcome = ActionTargetOutcome.Landed } },
                });
                cands = Tick(continuation, Snapshot(new short[] { 214 }, allyMarch, members), continuationSettings);
                continuation.OnActionExecuted(cands[0], Success(cands[0]));
                continuation.OnActionObserved(new ActionLanding
                {
                    CasterName = "Self", SpellId = 399,
                    Targets = new[] { new ActionTargetResult { TargetId = 201, ResultCode = 198, Outcome = ActionTargetOutcome.Landed } },
                });
                Check(Tick(continuation, Snapshot(new short[] { 214, 198 }, emptyAlly, members), continuationSettings).Count == 0,
                    "BREC17 override restoration waits for a fresh post-AoE observation");
                var allyBase = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Ally"] = new short[] { 214, 198 },
                };
                cands = Tick(continuation, Snapshot(new short[] { 214, 198 }, allyBase, members), continuationSettings);
                Check(cands.Count == 1 && cands[0].ActionName == "Pianissimo",
                    "BREC18 observed post-AoE state releases the linked Pianissimo continuation");
                continuation.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(continuation, Snapshot(new short[] { 214, 198, 409 }, allyBase, members), continuationSettings);
                Check(cands.Count == 1 && cands[0].ActionName == "Mage's Ballad" && cands[0].TargetName == "Ally",
                    "BREC19 continuation sings the configured override on its recipient");
                continuation.OnActionExecuted(cands[0], Success(cands[0]));
                continuation.OnActionObserved(new ActionLanding
                {
                    CasterName = "Self", SpellId = 400,
                    Targets = new[] { new ActionTargetResult { TargetId = 201, ResultCode = 196, Outcome = ActionTargetOutcome.Landed } },
                });
                var allyOverride = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Ally"] = new short[] { 198, 196 },
                };
                Check(Tick(continuation, Snapshot(new short[] { 214, 198 }, allyOverride, members), continuationSettings).Count == 0,
                    "BREC20 intentional displacement does not trigger an AoE repair loop");
                var recipients = (System.Collections.IDictionary)typeof(BardModule).GetField("_recipients",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(continuation);
                object allyState = null;
                foreach (System.Collections.DictionaryEntry entry in recipients)
                {
                    if (((RecipientKey)entry.Key).DisplayName == "Ally")
                    {
                        allyState = entry.Value;
                    }
                }
                var displaced = (System.Collections.ICollection)allyState.GetType().GetField("IntentionalDisplaced").GetValue(allyState);
                bool uncertainDisplacement = (bool)allyState.GetType().GetField("DisplacementUncertain").GetValue(allyState);
                Check(displaced.Count == 1 && !uncertainDisplacement,
                    "BREC21 AoE recipient landings make Pianissimo displacement identity known");
                members[0].CurrentHP = 0;
                Tick(continuation, Snapshot(new short[] { 214, 198 }, emptyAlly, members), continuationSettings);
                var allySongs = (System.Collections.ICollection)allyState.GetType().GetField("Songs").GetValue(allyState);
                var continuationSung = (System.Collections.IDictionary)typeof(BardModule).GetField("_sung",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(continuation);
                var selfSongs = (System.Collections.ICollection)continuationSung["<me>"];
                Check(allySongs.Count == 0 && selfSongs.Count == 2,
                    "BREC22 ordinary member death clears only that member's songs");
                members[0].CurrentHP = 500;

                var unknownSelf = new BardModule(new FakeState());
                var unknownSelfLogs = new List<string>();
                unknownSelf.Log += unknownSelfLogs.Add;
                cands = Tick(unknownSelf, Snapshot(new short[] { 198, 196 }), Settings());
                Check(cands.Count == 0 && unknownSelfLogs.Any(log => log.Contains("no overwrite")),
                    "BREC23 unknown full-capacity self state refuses a different-song overwrite");

                var repairSettings = Settings(b =>
                {
                    b.PartySongs = new List<string> { "Victory March" };
                    b.DummySongs = new List<string> { "Army's Paeon" };
                });
                var repair = new BardModule(new FakeState());
                cands = Tick(repair, Snapshot(new short[0]), repairSettings);
                repair.OnActionExecuted(cands[0], Success(cands[0]));
                Tick(repair, Snapshot(new short[] { 214 }), repairSettings);
                repairSettings.Bard.PartySongs.Add("Valor Minuet V");
                repairSettings.Bard.UseNitro = true;
                cands = Tick(repair, Snapshot(new short[] { 214 }), repairSettings);
                var repairPlan = (BardSongPlanExecution)typeof(BardModule).GetField("_plan",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(repair);
                Check(cands.Count == 1 && cands[0].ActionName == "Valor Minuet V" && !cands[0].IsJobAbility,
                    "BREC24 isolated maintenance does not spend NiTro");
                Check(repairPlan != null && repairPlan.Definition.Steps.All(step => !step.IsDummy),
                    "BREC25 maintenance never schedules dummy songs");

                var fullState = new FakeState();
                var fullSettings = Settings();
                var full = new BardModule(fullState);
                cands = Tick(full, Snapshot(new short[0]), fullSettings);
                full.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(full, Snapshot(new short[] { 214 }), fullSettings);
                full.OnActionExecuted(cands[0], Success(cands[0]));
                Tick(full, Snapshot(new short[] { 214, 198 }), fullSettings);
                fullSettings.Bard.UseNitro = true;
                GameSnapshot timed = Snapshot(new short[] { 214, 198 });
                timed.PlayerBuffTimes = new[]
                {
                    new BuffTimeRemaining { BuffId = 214, Seconds = 20 },
                    new BuffTimeRemaining { BuffId = 198, Seconds = 20 },
                };
                cands = Tick(full, timed, fullSettings);
                Check(cands.Count == 1 && cands[0].ActionName == "Nightingale",
                    "BREC26 full expiring maintenance starts NiTro with Nightingale");
                full.OnActionExecuted(cands[0], Success(cands[0]));
                timed = Snapshot(new short[] { 214, 198, 347 });
                timed.PlayerBuffTimes = new[]
                {
                    new BuffTimeRemaining { BuffId = 214, Seconds = 20 },
                    new BuffTimeRemaining { BuffId = 198, Seconds = 20 },
                };
                cands = Tick(full, timed, fullSettings);
                Check(cands.Count == 1 && cands[0].ActionName == "Troubadour",
                    "BREC27 Troubadour follows verified Nightingale");
                full.OnActionExecuted(cands[0], Success(cands[0]));
                timed = Snapshot(new short[] { 214, 198, 347, 348 });
                timed.PlayerBuffTimes = new[]
                {
                    new BuffTimeRemaining { BuffId = 214, Seconds = 20 },
                    new BuffTimeRemaining { BuffId = 198, Seconds = 20 },
                };
                cands = Tick(full, timed, fullSettings);
                Check(cands.Count == 1 && cands[0].ActionName == "Victory March" && !cands[0].IsJobAbility,
                    "BREC28 full maintenance sings after both NiTro buffs verify");
                full.OnActionExecuted(cands[0], Success(cands[0]));
                Tick(full, timed, fullSettings);
                fullState.AbilityRecasts["Troubadour"] = 120;
                timed = Snapshot(new short[] { 214, 198 });
                timed.PlayerBuffTimes = new[]
                {
                    new BuffTimeRemaining { BuffId = 214, Seconds = 20 },
                    new BuffTimeRemaining { BuffId = 198, Seconds = 20 },
                };
                cands = Tick(full, timed, fullSettings);
                Check(cands.Count == 1 && !cands[0].IsJobAbility,
                    "BREC29 one unavailable NiTro component prevents a partial JA spend");

                var duplicateSettings = Settings(b => b.PartySongs =
                    new List<string> { "Valor Minuet IV", "Valor Minuet V" });
                var duplicate = new BardModule(new FakeState());
                cands = Tick(duplicate, Snapshot(new short[0]), duplicateSettings);
                duplicate.OnActionExecuted(cands[0], Success(cands[0]));
                cands = Tick(duplicate, Snapshot(new short[] { 198 }), duplicateSettings);
                duplicate.OnActionExecuted(cands[0], Success(cands[0]));
                Tick(duplicate, Snapshot(new short[] { 198, 198 }), duplicateSettings);
                var duplicateSung = (System.Collections.IDictionary)typeof(BardModule).GetField("_sung",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(duplicate);
                var duplicateList = (System.Collections.IList)duplicateSung["<me>"];
                duplicateList[0].GetType().GetField("LandedUtc").SetValue(duplicateList[0], DateTime.UtcNow);
                duplicateList[0].GetType().GetField("DurationSeconds").SetValue(duplicateList[0], 300d);
                duplicateList[1].GetType().GetField("LandedUtc").SetValue(duplicateList[1], DateTime.UtcNow);
                duplicateList[1].GetType().GetField("DurationSeconds").SetValue(duplicateList[1], 60d);
                timed = Snapshot(new short[] { 198, 198 });
                timed.PlayerBuffTimes = new[]
                {
                    new BuffTimeRemaining { BuffId = 198, Seconds = 120 },
                    new BuffTimeRemaining { BuffId = 198, Seconds = 10 },
                };
                cands = Tick(duplicate, timed, duplicateSettings);
                Check(cands.Count == 1 && cands[0].ActionName == "Valor Minuet V",
                    "BREC30 duplicate-family exact timers select the genuinely expiring tier");
                duplicate.OnActionExecuted(cands[0], Success(cands[0]));
                timed.PlayerBuffTimes = new[]
                {
                    new BuffTimeRemaining { BuffId = 198, Seconds = 120 },
                    new BuffTimeRemaining { BuffId = 198, Seconds = 180 },
                };
                Check(Tick(duplicate, timed, duplicateSettings).Count == 0,
                    "BREC31 refreshing one family tier does not prematurely refresh the other");

                var overrideState = new FakeState();
                overrideState.SpellIds["Victory March"] = 610;
                overrideState.SpellIds["Mage's Ballad"] = 611;
                var overrideSettings = Settings(b => b.PartySongs = new List<string> { "Victory March" });
                var overrideModule = new BardModule(overrideState);
                var overrideMembers = new List<PartyMemberState>
                {
                    new PartyMemberState { Name = "Ally", ServerId = 201, Active = true, CurrentHP = 500, Zone = 0, TargetIndex = 100 },
                };
                var overrideAlly = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Ally"] = new short[] { 214 },
                };
                cands = Tick(overrideModule, Snapshot(new short[0], overrideAlly, overrideMembers), overrideSettings);
                overrideModule.OnActionExecuted(cands[0], Success(cands[0]));
                Tick(overrideModule, Snapshot(new short[] { 214 }, overrideAlly, overrideMembers), overrideSettings);
                overrideSettings.Bard.PianissimoTargets = new List<PianissimoTarget>
                {
                    new PianissimoTarget { Song = "Mage's Ballad", Target = "Ally" },
                };
                overrideModule.OnActionObserved(new ActionLanding
                {
                    CasterName = "Self", SpellId = 610,
                    Targets = new[] { new ActionTargetResult { TargetId = 201, ResultCode = 214, Outcome = ActionTargetOutcome.Landed } },
                });
                overrideModule.OnActionObserved(new ActionLanding
                {
                    CasterName = "Self", SpellId = 611,
                    Targets = new[] { new ActionTargetResult { TargetId = 201, ResultCode = 196, Outcome = ActionTargetOutcome.Landed } },
                });
                overrideAlly["Ally"] = new short[] { 214, 196 };
                Tick(overrideModule, Snapshot(new short[] { 214 }, overrideAlly, overrideMembers), overrideSettings);
                timed = Snapshot(new short[] { 214 }, overrideAlly, overrideMembers);
                timed.PlayerBuffTimes = new[] { new BuffTimeRemaining { BuffId = 214, Seconds = 20 } };
                cands = Tick(overrideModule, timed, overrideSettings);
                var maintenance = (BardSongPlanExecution)typeof(BardModule).GetField("_plan",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(overrideModule);
                Check(cands.Count == 1 && cands[0].ActionName == "Victory March"
                      && maintenance != null && maintenance.Definition.ContinuationPlan == null,
                    "BREC32 same-song maintenance does not re-sing an unaffected Pianissimo override");
            }

            // --- BENEMY: per-mob family state and per-target action3 outcomes ---
            {
                var state = new FakeState();
                state.SpellIds["Carnage Elegy"] = 510;
                state.SpellIds["Battlefield Elegy"] = 511;
                state.SpellIds["Magic Finale"] = 512;
                var settings = Settings(b =>
                {
                    b.PartySongs = new List<string>();
                    b.EnemyDebuffSongs = new List<string> { "Carnage Elegy", "Battlefield Elegy" };
                });
                var module = new BardModule(state);
                GameSnapshot Engaged(uint id, string name, byte hpp = 80)
                {
                    GameSnapshot snap = Snapshot(new short[0]);
                    snap.Player.EntityStatus = EntityStatus.Engaged;
                    snap.TargetId = id;
                    snap.TargetName = name;
                    snap.TargetHpp = hpp;
                    return snap;
                }
                ActionLanding Outcome(int spell, uint mob, ActionTargetOutcome outcome)
                {
                    return new ActionLanding
                    {
                        CasterName = "Self", SpellId = spell,
                        Targets = new[] { new ActionTargetResult { TargetId = mob, ResultCode = 192, Outcome = outcome } },
                    };
                }
                var active = (System.Collections.IDictionary)typeof(BardModule).GetField("_enemySongs",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(module);
                var history = (System.Collections.IDictionary)typeof(BardModule).GetField("_enemyCastHistory",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(module);
                bool HasFamily(uint mob)
                {
                    foreach (System.Collections.DictionaryEntry entry in active)
                    {
                        if (((ValueTuple<uint, StatusEffect>)entry.Key).Item1 == mob)
                        {
                            return true;
                        }
                    }
                    return false;
                }
                int ActiveTier(uint mob)
                {
                    foreach (System.Collections.DictionaryEntry entry in active)
                    {
                        if (((ValueTuple<uint, StatusEffect>)entry.Key).Item1 == mob)
                        {
                            return (int)entry.Value.GetType().GetField("ActiveTierSongId").GetValue(entry.Value);
                        }
                    }
                    return 0;
                }
                void SetExpiry(uint mob, DateTime value)
                {
                    foreach (System.Collections.DictionaryEntry entry in active)
                    {
                        if (((ValueTuple<uint, StatusEffect>)entry.Key).Item1 == mob)
                        {
                            entry.Value.GetType().GetField("ExpiresUtc").SetValue(entry.Value, value);
                        }
                    }
                }
                void ClearRetry(uint mob)
                {
                    foreach (System.Collections.DictionaryEntry entry in history)
                    {
                        if (((ValueTuple<uint, int>)entry.Key).Item1 == mob)
                        {
                            entry.Value.GetType().GetField("NextRetryUtc").SetValue(entry.Value, DateTime.MinValue);
                        }
                    }
                }

                List<ActionCandidate> cands = Tick(module, Engaged(555, "Mob A"), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Carnage Elegy",
                    "BENEMY1 only one tier per family is offered at a time");
                module.OnActionExecuted(cands[0], Success(cands[0]));
                Check(active.Count == 0, "BENEMY2 completion without action3 does not create active debuff state");
                module.OnActionObserved(Outcome(510, 555, ActionTargetOutcome.Landed));
                Check(Tick(module, Engaged(555, "Mob A"), settings).Count == 0 && HasFamily(555),
                    "BENEMY3 landed action3 confirms the family on mob A");
                cands = Tick(module, Engaged(556, "Mob B"), settings);
                module.OnActionExecuted(cands[0], Success(cands[0]));
                module.OnActionObserved(Outcome(510, 556, ActionTargetOutcome.Landed));
                Tick(module, Engaged(556, "Mob B"), settings);
                Check(Tick(module, Engaged(555, "Mob A"), settings).Count == 0 && HasFamily(555) && HasFamily(556),
                    "BENEMY4 A to B to A retains both independent timers");

                module.OnActionObserved(Outcome(511, 555, ActionTargetOutcome.NoEffect));
                Check(Tick(module, Engaged(555, "Mob A"), settings).Count == 0 && ActiveTier(555) == 510,
                    "BENEMY5 no-effect preserves the stronger active tier");
                settings.Bard.EnemyDebuffSongs.Reverse();
                SetExpiry(555, DateTime.UtcNow.AddSeconds(5));
                ClearRetry(555);
                cands = Tick(module, Engaged(555, "Mob A"), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Battlefield Elegy",
                    "BENEMY6 an eligible tier replacement can be offered");
                module.OnActionExecuted(cands[0], Success(cands[0]));
                module.OnActionObserved(Outcome(511, 555, ActionTargetOutcome.Landed));
                Tick(module, Engaged(555, "Mob A"), settings);
                Check(ActiveTier(555) == 511, "BENEMY7 landed tier replacement updates the single family state");

                cands = Tick(module, Engaged(557, "Mob C"), settings);
                module.OnActionExecuted(cands[0], Success(cands[0]));
                module.OnActionObserved(Outcome(511, 557, ActionTargetOutcome.Unknown));
                cands = Tick(module, Engaged(557, "Mob C"), settings);
                Check(cands.All(c => c.ActionName != "Battlefield Elegy") && !HasFamily(557),
                    "BENEMY8 unknown outcome remains unconfirmed and bounded");

                cands = Tick(module, Engaged(558, "Mob D"), settings);
                module.OnActionExecuted(cands[0], Success(cands[0]));
                module.OnActionObserved(Outcome(511, 558, ActionTargetOutcome.Resisted));
                cands = Tick(module, Engaged(558, "Mob D"), settings);
                Check(cands.All(c => c.ActionName != "Battlefield Elegy") && !HasFamily(558),
                    "BENEMY9 resisted outcome applies per-spell backoff without active state");
                bool immuneInferred = false;
                foreach (System.Collections.DictionaryEntry entry in history)
                {
                    if (((ValueTuple<uint, int>)entry.Key).Item1 == 558)
                    {
                        immuneInferred |= (bool)entry.Value.GetType().GetField("ImmuneConfirmed").GetValue(entry.Value);
                    }
                }
                Check(!immuneInferred, "BENEMY10 resistance is never inferred as immunity");
                ClearRetry(558);
                Check(Tick(module, Engaged(558, "Mob D"), settings).Any(c => c.ActionName == "Battlefield Elegy"),
                    "BENEMY11 resisted spell can retry after its bounded backoff");

                cands = Tick(module, Engaged(559, "Mob E"), settings).Where(c => c.ActionName == "Battlefield Elegy").ToList();
                module.OnActionExecuted(cands[0], Success(cands[0]));
                module.OnActionObserved(Outcome(511, 559, ActionTargetOutcome.Immune));
                Tick(module, Engaged(559, "Mob E"), settings);
                ClearRetry(559);
                Check(Tick(module, Engaged(559, "Mob E"), settings).All(c => c.ActionName != "Battlefield Elegy"),
                    "BENEMY12 explicit immunity suppresses that spell's recasts");

                SetExpiry(555, DateTime.UtcNow.AddSeconds(-1));
                ClearRetry(555);
                Check(Tick(module, Engaged(555, "Mob A"), settings).Count == 1 && !HasFamily(555),
                    "BENEMY13 expired state is pruned before offering a refresh");
                Tick(module, Engaged(555, "Mob A", 0), settings);
                bool historyRemaining = false;
                foreach (System.Collections.DictionaryEntry entry in history)
                {
                    historyRemaining |= ((ValueTuple<uint, int>)entry.Key).Item1 == 555;
                }
                Check(!HasFamily(555) && !historyRemaining, "BENEMY14 mob death clears active state and cast history");
                cands = Tick(module, Engaged(556, "Different Mob"), settings);
                Check(cands.Count == 1 && !HasFamily(556),
                    "BENEMY15 changed identity at a reused mob id invalidates old state");
                module.OnZoneChanged();
                Check(active.Count == 0 && history.Count == 0, "BENEMY16 zone change clears every mob history");
            }

            // ================= GEOMANCER =================

            // --- G1: not a geomancer -> nothing ---
            {
                var module = new GeoModule(new FakeState());
                var snap = GeoSnapshot(new short[0]);
                snap.Player.MainJob = 3; // WHM
                var settings = GeoSettingsOf(g => g.IndiSpell = "Indi-Fury");
                Check(GeoTick(module, snap, settings).Count == 0, "G1 inactive off GEO");
            }

            // --- G2-G4: Indi upkeep is presence-based on buff 612 (Colure Active) ---
            {
                var module = new GeoModule(new FakeState());
                var settings = GeoSettingsOf(g => g.IndiSpell = "Indi-Fury");

                var cands = GeoTick(module, GeoSnapshot(new short[0]), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Indi-Fury" && cands[0].TargetName == "<me>"
                      && cands[0].Category == ActionCategory.Geo && !cands[0].IsJobAbility,
                    "G2 Indi offered when Colure Active missing: " + string.Join(",", cands.Select(c => c.ActionName)));

                cands = GeoTick(module, GeoSnapshot(new short[] { 612 }), settings);
                Check(cands.Count == 0, "G3 no Indi while Colure Active is up");

                cands = GeoTick(module, GeoSnapshot(new short[0], engaged: false), settings);
                Check(cands.Count == 0, "G4a engagement gate blocks Indi");

                var ungated = GeoSettingsOf(g => { g.IndiSpell = "Indi-Fury"; g.IndiOnlyWhenEngaged = false; });
                cands = GeoTick(new GeoModule(new FakeState()), GeoSnapshot(new short[0], engaged: false), ungated);
                Check(cands.Count == 1, "G4b gate off -> Indi while idle");
            }

            // --- G5: luopan placement target resolution ---
            {
                // Beneficial colure on the monitored character.
                var module = new GeoModule(new FakeState());
                var settings = GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; });
                var cands = GeoTick(module, GeoSnapshot(new short[0], engaged: false, monitored: "Ally", monitoredStatus: EntityStatus.Engaged), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Geo-Refresh" && cands[0].TargetName == "Ally",
                    "G5a beneficial luopan centered on monitored: " + string.Join(",", cands.Select(c => c.ActionName + "->" + c.TargetName)));

                // Legacy GeoWhenEngaged=false: place while idle; true: gate placement.
                cands = GeoTick(new GeoModule(new FakeState()), GeoSnapshot(new short[0], engaged: false), settings);
                Check(cands.Count == 1 && cands[0].TargetName == "<me>", "G5b ungated luopan placement while idle");
                var engageGated = GeoSettingsOf(g =>
                {
                    g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; g.LuopanOnlyWhenEngaged = true;
                });
                cands = GeoTick(new GeoModule(new FakeState()), GeoSnapshot(new short[0], engaged: false), engageGated);
                Check(cands.Count == 0, "G5c engagement-gated luopan waits while idle");

                // No monitored, PL engaged -> centered on self.
                cands = GeoTick(new GeoModule(new FakeState()), GeoSnapshot(new short[0]), settings);
                Check(cands.Count == 1 && cands[0].TargetName == "<me>", "G5c beneficial luopan on self without monitored");

                // Offensive colure uses the exact resolved enemy ID and its command-safe name.
                var state = new FakeState();
                state.SpellValidTargets["Geo-Frailty"] = 32;
                var offensive = GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Frailty"; });
                cands = GeoTick(new GeoModule(state), GeoSnapshot(new short[0]), offensive);
                Check(cands.Count == 1 && cands[0].TargetName == "Lust Lydia" && cands[0].TargetServerId == 555,
                    "G5d offensive luopan binds the local target's exact ID: " + string.Join(",", cands.Select(c => c.ActionName + "->" + c.TargetName)));

                // Offensive colure on a named engaged target.
                var state2 = new FakeState();
                state2.SpellValidTargets["Geo-Frailty"] = 32;
                state2.Entities["Hrekken"] = new EntityInfo { Index = 200, Name = "Hrekken", Status = 1 };
                var named = GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Frailty"; g.EngagedTargetName = "Hrekken"; g.LuopanOnlyWhenEngaged = true; });
                cands = GeoTick(new GeoModule(state2), GeoSnapshot(new short[0], engaged: false), named);
                Check(cands.Count == 1 && cands[0].TargetName == "Hrekken",
                    "G5e offensive luopan on named engaged target");

                // Named target present but not engaged -> nothing.
                state2.Entities["Hrekken"].Status = 0;
                cands = GeoTick(new GeoModule(state2), GeoSnapshot(new short[0], engaged: false), named);
                Check(cands.Count == 0, "G5f named target not engaged -> idle");
            }

            // --- G6: Blaze of Glory is verified before the drop ---
            {
                var module = new GeoModule(new FakeState());
                var settings = GeoSettingsOf(g =>
                {
                    g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; g.UseBlazeOfGlory = true;
                });

                var cands = GeoTick(module, GeoSnapshot(new short[0]), settings);
                Check(cands.Count == 1 && cands[0].IsJobAbility && cands[0].ActionName == "Blaze of Glory",
                    "G6a BoG offered before the drop");

                GeoComplete(module, cands[0], Success(cands[0]));
                cands = GeoTick(module, GeoSnapshot(new short[0]), settings);
                Check(cands.Count == 0, "G6b Geo spell held while BoG verifies");

                cands = GeoTick(module, GeoSnapshot(new short[] { 569 }), settings); // Blaze_of_Glory
                Check(cands.Count == 1 && cands[0].ActionName == "Geo-Refresh" && cands[0].Score == settings.Priorities.GeoWeight + 10,
                    "G6c active-BoG drop receives its priority boost");
            }

            // --- G7: Entrust requires a correlated intent and keeps its original binding ---
            {
                var state = new FakeState();
                var module = new GeoModule(state);
                var settings = GeoSettingsOf(g =>
                {
                    g.IndiSpell = "Indi-Fury";
                    g.UseEntrust = true; g.EntrustSpell = "Indi-Fury"; g.EntrustTarget = "Ally";
                    g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh";
                });
                GameSnapshot EntrustSnap(short[] buffs)
                {
                    GameSnapshot snap = GeoSnapshot(buffs);
                    snap.PartyMembers = new List<PartyMemberState>
                    {
                        new PartyMemberState
                        {
                            Active = true, Name = "Ally", CurrentHP = 500, CurrentHPP = 100,
                            Zone = 0, PartyIndex = 0, TargetIndex = 42,
                        },
                    };
                    return snap;
                }

                var cands = GeoTick(module, EntrustSnap(new short[] { 584 }), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Geo-Refresh",
                    "G7a active Entrust without an intent never guesses the recipient and permits non-Indi work");

                module.OnLifecycleReset("ProfileLoad");
                cands = GeoTick(module, EntrustSnap(new short[0]), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Entrust" && cands[0].RelatedTargetName == "Ally",
                    "G7b Entrust carries its intended recipient into dispatch");
                GeoComplete(module, cands[0], Success(cands[0]));
                state.AbilityRecasts["Entrust"] = 60;
                settings.Geo.EntrustTarget = "SomeoneElse";
                cands = GeoTick(module, EntrustSnap(new short[0]), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Geo-Refresh",
                    "G7c pending Entrust suppresses self-Indi but not non-Indi GEO work");
                cands = GeoTick(module, EntrustSnap(new short[] { 584 }), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Indi-Fury" && cands[0].TargetName == "Ally",
                    "G7d mid-intent settings change cannot redirect the bound entrusted cast");
                GeoComplete(module, cands[0], Success(cands[0]));
                cands = GeoTick(module, EntrustSnap(new short[0]), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Indi-Fury" && cands[0].TargetName == "<me>",
                    "G7e normal Indi upkeep resumes after the entrusted cast");

                settings.Geo.EntrustTarget = "Ally";
                state.AbilityRecasts["Entrust"] = 0;
                module.OnLifecycleReset("ProfileLoad");
                cands = GeoTick(module, EntrustSnap(new short[0]), settings);
                GeoComplete(module, cands[0], Success(cands[0]));
                GameSnapshot dead = EntrustSnap(new short[] { 584 });
                dead.PartyMembers[0].CurrentHP = 0;
                cands = GeoTick(module, dead, settings);
                Check(!cands.Any(c => c.TargetName == "Ally") && cands.Any(c => c.ActionName == "Geo-Refresh"),
                    "G7f a dead bound recipient holds only the entrusted cast");

                state.AbilityRecasts["Entrust"] = 0;
                module.OnLifecycleReset("ProfileLoad");
                GameSnapshot alliance = EntrustSnap(new short[0]);
                alliance.PartyMembers[0].PartyIndex = 1;
                cands = GeoTick(module, alliance, settings);
                Check(!cands.Any(c => c.ActionName == "Entrust" || c.TargetName == "Ally"),
                    "G7g Entrust is not spent on an alliance-only recipient");

                GameSnapshot distant = EntrustSnap(new short[0]);
                state.Entities["Ally"].X = 30f;
                cands = GeoTick(module, distant, settings);
                Check(!cands.Any(c => c.ActionName == "Entrust" || c.TargetName == "Ally"),
                    "G7h Entrust is not spent while the recipient is out of range");
                state.Entities["Ally"].X = 0f;
            }

            // --- G8: Entrust is independent of luopan state, but never falls back to an implicit self target ---
            {
                var module = new GeoModule(new FakeState());
                var settings = GeoSettingsOf(g =>
                {
                    g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh";
                    g.UseEntrust = true; g.EntrustSpell = "Indi-Fury"; g.EntrustTarget = "Altgeo";
                });

                var cands = GeoTick(module, GeoSnapshot(new short[0], petIndex: 100, petHp: 100), settings);
                Check(cands.Any(c => c.IsJobAbility && c.ActionName == "Entrust"),
                    "G8a Entrust offered with luopan up: " + string.Join(",", cands.Select(c => c.ActionName)));

                cands = GeoTick(new GeoModule(new FakeState()), GeoSnapshot(new short[0]), settings);
                Check(cands.Any(c => c.ActionName == "Entrust"), "G8b Entrust also offered before the luopan exists");

                var indiOnly = GeoSettingsOf(g => { g.UseEntrust = true; g.EntrustSpell = "Indi-Fury"; g.EntrustTarget = "Altgeo"; });
                cands = GeoTick(new GeoModule(new FakeState()), GeoSnapshot(new short[0]), indiOnly);
                Check(cands.Count == 1 && cands[0].ActionName == "Entrust",
                    "G8c Indi-only setup uses Entrust without luopan support enabled");

                var noRecipient = GeoSettingsOf(g => { g.UseEntrust = true; g.EntrustSpell = "Indi-Fury"; });
                cands = GeoTick(new GeoModule(new FakeState()), GeoSnapshot(new short[0]), noRecipient);
                Check(cands.Count == 0, "G8d no monitored/party recipient means no implicit <me> Entrust");
            }

            // --- G9-G12: luopan management JAs ---
            {
                // Life Cycle: pet critical, self healthy.
                var module = new GeoModule(new FakeState());
                var settings = GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; });
                var cands = GeoTick(module, GeoSnapshot(new short[0], petIndex: 100, petHp: 20), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Life Cycle", "G9 Life Cycle at pet 20%");

                // Ecliptic Attrition: healthy luopan, not already active.
                var ecliptic = GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; g.UseEclipticAttrition = true; g.UseLifeCycle = false; });
                cands = GeoTick(new GeoModule(new FakeState()), GeoSnapshot(new short[0], petIndex: 100, petHp: 100), ecliptic);
                Check(cands.Count == 1 && cands[0].ActionName == "Ecliptic Attrition", "G10a Ecliptic on healthy luopan");
                cands = GeoTick(new GeoModule(new FakeState()), GeoSnapshot(new short[] { 516 }, petIndex: 100, petHp: 100), ecliptic);
                Check(cands.Count == 0, "G10b no Ecliptic while buff 516 is up");

                // Full Circle requires a stationary anchor and observed 3D displacement.
                var state = new FakeState();
                state.Entities["Hrekken"] = new EntityInfo { Index = 200, Name = "Hrekken", Status = 1 };
                var fc = GeoSettingsOf(g => { g.LuopanEnabled = true; g.GeoSpell = "Geo-Frailty"; g.EngagedTargetName = "Hrekken"; g.UseLifeCycle = false; });
                var fcModule = new GeoModule(state);
                DateTime fcNow = DateTime.UtcNow;
                SetGeoNow(fcModule, fcNow);
                cands = GeoTick(fcModule, GeoSnapshot(new short[0], petIndex: 100, petHp: 100, petDistance: 15f), fc);
                Check(cands.Count == 0, "G11a Full Circle waits for two stationary seconds");
                SetGeoNow(fcModule, fcNow.AddSeconds(2));
                cands = GeoTick(fcModule, GeoSnapshot(new short[0], petIndex: 100, petHp: 100, petDistance: 15f), fc);
                Check(cands.Count == 1 && cands[0].ActionName == "Full Circle", "G11b Full Circle on a stationary off-position luopan");
                SetGeoNow(fcModule, fcNow.AddSeconds(3));
                cands = GeoTick(fcModule, GeoSnapshot(new short[0], petIndex: 100, petHp: 100, petDistance: 5f), fc);
                Check(cands.Count == 0, "G11c no Full Circle when the luopan is in position");

                // Radial Arcana: MP valve with the luopan near the player.
                var radial = GeoSettingsOf(g =>
                {
                    g.LuopanEnabled = true; g.GeoSpell = "Geo-Refresh"; g.UseLifeCycle = false;
                    g.UseRadialArcana = true; g.RadialArcanaMpBelow = 300;
                });
                var lowMp = GeoSnapshot(new short[0], petIndex: 100, petHp: 100, petDistance: 5f);
                lowMp.Player.MP = 200;
                cands = GeoTick(new GeoModule(new FakeState()), lowMp, radial);
                Check(cands.Count == 1 && cands[0].ActionName == "Radial Arcana", "G12a Radial Arcana at low MP");
                cands = GeoTick(new GeoModule(new FakeState()), GeoSnapshot(new short[0], petIndex: 100, petHp: 100, petDistance: 5f), radial);
                Check(cands.Count == 0, "G12b no Radial Arcana at healthy MP");
            }

            // --- G13: healing blocks GEO casting entirely ---
            {
                var module = new GeoModule(new FakeState());
                var settings = GeoSettingsOf(g => { g.IndiSpell = "Indi-Fury"; });
                var snap = GeoSnapshot(new short[0]);
                snap.Player.EntityStatus = EntityStatus.Healing;
                Check(GeoTick(module, snap, settings).Count == 0, "G13 no casts while healing");
            }

            // --- G14: legacy GEO import maps indices to names ---
            {
                string xml = "<MySettings>"
                    + "<EnableGeoSpells>true</EnableGeoSpells><IndiSpell_Spell>10</IndiSpell_Spell>"
                    + "<IndiWhenEngaged>true</IndiWhenEngaged>"
                    + "<EnableLuopanSpells>true</EnableLuopanSpells><GeoSpell_Spell>25</GeoSpell_Spell>"
                    + "<GeoWhenEngaged>true</GeoWhenEngaged>"
                    + "<EntrustedSpell_Spell>7</EntrustedSpell_Spell><EntrustedSpell_Target>Ally</EntrustedSpell_Target>"
                    + "<specifiedEngageTarget>true</specifiedEngageTarget><LuopanSpell_Target>Hrekken</LuopanSpell_Target>"
                    + "<Entrust>true</Entrust><BlazeOfGlory>true</BlazeOfGlory><LifeCycle>false</LifeCycle>"
                    + "<RadialArcana>true</RadialArcana><RadialArcanaMP>250</RadialArcanaMP>"
                    + "</MySettings>";
                string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "legacy_geo_test.xml");
                System.IO.File.WriteAllText(path, xml);
                var result = LegacySettingsImporter.Import(path);
                var geo = result.Settings.Geo;
                Check(geo.Enabled && geo.IndiSpell == "Indi-Fury" && geo.GeoSpell == "Geo-Frailty",
                    "G14a spell indices -> names: " + geo.IndiSpell + "/" + geo.GeoSpell);
                Check(geo.EntrustSpell == "Indi-Refresh" && geo.EntrustTarget == "Ally", "G14b entrust pair");
                Check(geo.EngagedTargetName == "Hrekken" && geo.LuopanTarget.Length == 0 && geo.LuopanOnlyWhenEngaged,
                    "G14c target split and GeoWhenEngaged import");
                Check(geo.UseEntrust && geo.UseBlazeOfGlory && !geo.UseLifeCycle && geo.UseRadialArcana
                      && geo.RadialArcanaMpBelow == 250, "G14d JA flags");
                System.IO.File.Delete(path);
            }

            // --- G15: failure backoff and session disable ---
            // --- G15: bounded retry behavior ---
            {
                var module = new GeoModule(new FakeState());
                var settings = GeoSettingsOf(g => g.IndiSpell = "Indi-Fury");
                DateTime now = DateTime.UtcNow;
                SetGeoNow(module, now);

                var cands = GeoTick(module, GeoSnapshot(new short[0]), settings);
                GeoComplete(module, cands[0], Failed(cands[0], CastOutcome.NotStarted));
                cands = GeoTick(module, GeoSnapshot(new short[0]), settings);
                Check(cands.Count == 0, "G15a transient failure -> short retry window");
                SetGeoNow(module, now.AddSeconds(1.5));
                Check(GeoTick(module, GeoSnapshot(new short[0]), settings).Count == 1,
                    "G15b transient retry is bounded at 1.5 seconds");

                var module2 = new GeoModule(new FakeState());
                for (int i = 0; i < 3; i++)
                {
                    cands = GeoTick(module2, GeoSnapshot(new short[0]), settings);
                    Check(cands.Count == 1, "G15c timeout " + (i + 1) + " remains retryable");
                    GeoComplete(module2, cands[0], Failed(cands[0], CastOutcome.Timeout));
                    Check(GeoTick(module2, GeoSnapshot(new short[0]), settings).Count == 0,
                        "G15d timeout " + (i + 1) + " applies its retry window");
                    ClearGeoBackoff(module2);
                }

                var successful = new GeoModule(new FakeState());
                cands = GeoTick(successful, GeoSnapshot(new short[0]), settings);
                GeoComplete(successful, cands[0], Success(cands[0]));
                Check(GeoTick(successful, GeoSnapshot(new short[0]), settings).Count == 1,
                    "G15e successful GEO cast has no failure backoff");

                var lowMpState = new FakeState();
                lowMpState.SpellMpCosts["Indi-Fury"] = 100;
                var lowMpModule = new GeoModule(lowMpState);
                var lowMpLogs = new List<string>();
                lowMpModule.Log += lowMpLogs.Add;
                GameSnapshot lowMp = GeoSnapshot(new short[0]);
                lowMp.Player.MP = 50;
                Check(GeoTick(lowMpModule, lowMp, settings).Count == 0
                      && lowMpLogs.Any(l => l.Contains("not enough MP")),
                    "G15f GEO spell is held when MP is below its resource cost");
            }

            // ================= PROFILES =================

            // --- P1: profile naming (legacy scheme: Character_MAIN_SUB / MAIN_SUB) ---
            {
                Check(ProfileService.ProfileNameFor("Self", 10, 13) == "Self_BRD_NIN", "P1a character combo name");
                Check(ProfileService.ComboNameFor(3, 0) == "WHM", "P1b no sub job");
                Check(ProfileService.ProfileNameFor(null, 5, 20) == "RDM_SCH", "P1c no character name");
                Check(ProfileService.JobAbbreviation(21) == "GEO", "P1d GEO abbreviation");
            }

            // --- P2-P4: switch behavior against a temp profile directory ---
            {
                string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cp_profiles_test");
                if (System.IO.Directory.Exists(dir))
                {
                    System.IO.Directory.Delete(dir, true);
                }

                System.IO.Directory.CreateDirectory(dir);

                void WriteProfile(string name, byte curePct)
                {
                    var s = new CurePleaseSettings();
                    s.Cures.CurePercentage = curePct;
                    System.IO.File.WriteAllText(System.IO.Path.Combine(dir, name + ".json"),
                        System.Text.Json.JsonSerializer.Serialize(s));
                }

                WriteProfile("BRD_NIN", 55);
                WriteProfile("Self_BRD_NIN", 66);

                GameSnapshot JobSnap(string character, byte mainJob, byte subJob)
                {
                    return new GameSnapshot
                    {
                        Timestamp = DateTime.UtcNow,
                        Player = new PlayerState { Name = character, MainJob = mainJob, SubJob = subJob },
                    };
                }

                var settings = new SettingsService();
                var profiles = new ProfileService(settings, dir);
                int switches = 0;
                profiles.ProfileSwitched += _ => switches++;

                // Character-specific file wins over the combo file.
                Check(profiles.ConsiderSnapshot(JobSnap("Self", 10, 13)), "P2a switch happened");
                Check(settings.Current.Cures.CurePercentage == 66 && profiles.ActiveName == "Self_BRD_NIN",
                    "P2b character-specific profile wins: " + settings.Current.Cures.CurePercentage);

                // Same context again -> no re-switch.
                Check(!profiles.ConsiderSnapshot(JobSnap("Self", 10, 13)) && switches == 1, "P3 once per context");

                // Another character on the same job combo -> combo file.
                Check(profiles.ConsiderSnapshot(JobSnap("Ally", 10, 13))
                      && settings.Current.Cures.CurePercentage == 55 && profiles.ActiveName == "BRD_NIN",
                    "P2c combo fallback for another character");

                // No matching file -> current settings stay.
                Check(!profiles.ConsiderSnapshot(JobSnap("Ally", 21, 1)) && settings.Current.Cures.CurePercentage == 55,
                    "P4 no matching profile keeps current settings");

                // SaveAs + ListProfiles round-trip.
                profiles.SaveAs("GEO_WAR");
                Check(profiles.ListProfiles().Contains("GEO_WAR"), "P5 SaveAs writes a listed profile");

                // Duplicate copies the file without switching away from the active one.
                profiles.Duplicate("GEO_WAR", "GEO_WAR_alt");
                Check(profiles.ListProfiles().Contains("GEO_WAR_alt") && profiles.ActiveName == "GEO_WAR",
                    "P12a Duplicate copies file, keeps active profile");

                // Manual SwitchTo loads the target and makes it active.
                Check(profiles.SwitchTo("BRD_NIN") && profiles.ActiveName == "BRD_NIN"
                      && settings.Current.Cures.CurePercentage == 55,
                    "P12b manual SwitchTo loads profile");

                // Delete removes the file and clears ActiveName when it was active.
                Check(profiles.Delete("BRD_NIN") && profiles.ActiveName == null
                      && !profiles.ListProfiles().Contains("BRD_NIN"),
                    "P12c Delete removes active profile file");
                Check(!profiles.Delete("no_such_profile"), "P12d Delete missing profile is a no-op");

                // SerializeForComparison: stable for equal settings, differs on any change.
                var cmpA = new CurePleaseSettings();
                var cmpB = new CurePleaseSettings();
                Check(SettingsService.SerializeForComparison(cmpA) == SettingsService.SerializeForComparison(cmpB),
                    "P13a comparison JSON stable for equal settings");
                cmpB.Cures.CurePercentage = 42;
                Check(SettingsService.SerializeForComparison(cmpA) != SettingsService.SerializeForComparison(cmpB),
                    "P13b comparison JSON differs after an edit");

                System.IO.Directory.Delete(dir, true);
            }

            // --- EH: settings/profile I/O failure paths never throw, never publish half-state ---
            {
                string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cp_eh_test");
                if (System.IO.Directory.Exists(dir))
                {
                    System.IO.Directory.Delete(dir, true);
                }

                System.IO.Directory.CreateDirectory(dir);
                var settings = new SettingsService();

                // Corrupt JSON: Load keeps the current settings instead of throwing.
                System.IO.File.WriteAllText(System.IO.Path.Combine(dir, "corrupt.json"), "{ not json !!!");
                CurePleaseSettings before = settings.Current;
                Check(ReferenceEquals(settings.Load(System.IO.Path.Combine(dir, "corrupt.json")), before),
                    "EH1 corrupt settings file keeps current settings");

                // Save into a path blocked by a file: false, no throw, no publish.
                string blocker = System.IO.Path.Combine(dir, "blocker");
                System.IO.File.WriteAllText(blocker, "x");
                var unsaved = new CurePleaseSettings();
                unsaved.Cures.CurePercentage = 42;
                Check(!settings.Save(unsaved, System.IO.Path.Combine(blocker, "x.json")),
                    "EH2 save to unwritable path returns false");
                Check(!ReferenceEquals(settings.Current, unsaved), "EH3 failed save does not publish");

                var clamped = new CurePleaseSettings();
                clamped.General.TickIntervalMs = 1;
                clamped.General.FollowDistance = -4;
                clamped.General.CastGracePeriodSeconds = double.PositiveInfinity;
                clamped.Cures.CurePercentage = 200;
                clamped.Cures.PriorityCurePercentage = 201;
                clamped.Cures.MonitoredCurePercentage = 202;
                clamped.Cures.DivineSealHpBelowPercent = 203;
                clamped.Cures.IntentEmergencyHpPercent = 204;
                clamped.Cures.PlSafetyHpPercent = 208;
                clamped.Cures.SeriousHpPercent = 209;
                clamped.Buffs.MpReservePercent = 210;
                clamped.Rdm.ConvertMinimumHp = uint.MaxValue;
                clamped.Curaga.CurePercentage = 205;
                clamped.Curaga.RequiredMembers = 0;
                clamped.Rdm.ConvertMpBelowPercent = 206;
                clamped.Sch.RaptureCureHpBelowPercent = 207;
                clamped.Sch.RaptureReserveCharges = 250;
                clamped.Cures.Tiers[0].MinimumHpLoss = uint.MaxValue;
                clamped.Geo.RadialArcanaMpBelow = uint.MaxValue;
                clamped.Geo.EnmitySubJobId = -2;
                clamped.Geo.EnmityRefreshSeconds = -10;
                clamped.Sch.SublimationMpDeficit = uint.MaxValue;
                clamped.Sch.RaptureMinimumHpLoss = uint.MaxValue;
                clamped.Sch.PerpetuanceMultiplier = double.NaN;
                clamped.Whm.DevotionMpBelow = uint.MaxValue;
                clamped.Priorities.MonitoredWeight = double.PositiveInfinity;
                clamped.Priorities.HighPriorityWeight = double.NaN;
                clamped.Priorities.CureWeight = -10;
                clamped.Priorities.DebuffWeight = 20000;
                clamped.Buffs.Entries[0].DurationMinutes = double.NaN;
                clamped.Bard.BaseDurationSeconds = double.NaN;
                clamped.Bard.RefreshMarginSeconds = double.PositiveInfinity;
                clamped.Bard.SongRangeYalms = -5;
                clamped.Addon.Port = 70000;
                clamped.Addon.StaleSeconds = 0;
                clamped.Debuffs.GroupRemovalMinCount = 99;
                bool numericSaved = settings.Save(clamped, System.IO.Path.Combine(dir, "valid.json"));
                CurePleaseSettings normalized = settings.Current;
                Check(numericSaved && normalized.Cures.SeriousHpPercent == 100 && normalized.Buffs.MpReservePercent == 100
                      && normalized.Rdm.ConvertMinimumHp == 9999,
                    "EH3c2 serious-HP, MP reserve, and Convert limits are clamped on save");
                Check(numericSaved && normalized.Curaga.RequiredMembers == 1,
                    "EH3c Curaga member count is clamped on save");
                Check(numericSaved && normalized.General.TickIntervalMs == 50 && normalized.General.FollowDistance == 1
                      && normalized.General.CastGracePeriodSeconds == 2.6 && normalized.Addon.Port == 65535
                      && normalized.Addon.StaleSeconds == 1,
                    "EH3d engine, grace, and addon limits normalize safely");
                Check(numericSaved && normalized.Cures.CurePercentage == 100 && normalized.Cures.PriorityCurePercentage == 100
                      && normalized.Cures.MonitoredCurePercentage == 100 && normalized.Cures.DivineSealHpBelowPercent == 100
                      && normalized.Cures.IntentEmergencyHpPercent == 100 && normalized.Cures.PlSafetyHpPercent == 100
                      && normalized.Curaga.CurePercentage == 100
                      && normalized.Rdm.ConvertMpBelowPercent == 100 && normalized.Sch.RaptureCureHpBelowPercent == 100
                      && normalized.Sch.RaptureReserveCharges == 5 && normalized.Debuffs.GroupRemovalMinCount == 6,
                    "EH3e percentages, charge reserves, and group sizes have hard bounds");
                Check(numericSaved && normalized.Priorities.MonitoredWeight == 2.0
                      && normalized.Priorities.HighPriorityWeight == 1.5 && normalized.Priorities.CureWeight == 0
                      && normalized.Priorities.DebuffWeight == 10000,
                    "EH3f non-finite and out-of-range scoring weights cannot reach arbitration");
                double expectedBuffMinutes = BuffCatalog.Find(normalized.Buffs.Entries[0].Spell).DefaultMinutes;
                Check(numericSaved && normalized.Buffs.Entries[0].DurationMinutes == expectedBuffMinutes
                      && normalized.Bard.BaseDurationSeconds == 180 && normalized.Bard.RefreshMarginSeconds == 30
                      && normalized.Bard.SongRangeYalms == 0 && normalized.Sch.PerpetuanceMultiplier == 2.0,
                    "EH3g invalid durations, song ranges, and Perpetuance use safe defaults or bounds");
                Check(numericSaved && normalized.Cures.Tiers[0].MinimumHpLoss == 999999
                      && normalized.Sch.RaptureMinimumHpLoss == 999999 && normalized.Geo.RadialArcanaMpBelow == 99999
                      && normalized.Sch.SublimationMpDeficit == 99999 && normalized.Whm.DevotionMpBelow == 99999
                      && normalized.Geo.EnmitySubJobId == 0 && normalized.Geo.EnmityRefreshSeconds == 0,
                    "EH3h HP/MP thresholds and enmity timing are bounded");

                // Delete of a locked file: false, no throw, file survives.
                string victim = System.IO.Path.Combine(dir, "locked.json");
                System.IO.File.WriteAllText(victim, "{}");
                var profiles = new ProfileService(settings, dir);
                before = settings.Current;
                Check(!profiles.SwitchTo("corrupt") && profiles.ActiveName == null
                      && ReferenceEquals(settings.Current, before),
                    "EH3b corrupt profile is not activated or reported as switched");
                using (new System.IO.FileStream(victim, System.IO.FileMode.Open,
                           System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
                {
                    Check(!profiles.Delete("locked"), "EH4 deleting a locked profile returns false");
                }

                Check(System.IO.File.Exists(victim), "EH5 locked profile file survives");

                // ListProfiles on a missing directory: empty, no throw.
                var noDir = new ProfileService(settings, System.IO.Path.Combine(dir, "missing_dir"));
                Check(noDir.ListProfiles().Count == 0, "EH6 missing profile dir lists empty");

                System.IO.Directory.Delete(dir, true);
            }

            // --- F: follow service ---
            {
                var fstate = new FakeState();
                var follow = new FollowService(fstate);
                var leader = new EntityInfo { Index = 7, Name = "Leader", ServerId = 111, Distance = 10f, X = 100, Y = 200, Z = 5 };
                fstate.Entities["Leader"] = leader;
                fstate.EntitiesByIndex[7] = leader;

                GameSnapshot FollowSnap(float px, float py, uint targetIndex) => new GameSnapshot
                {
                    Timestamp = DateTime.UtcNow,
                    Player = new PlayerState { Name = "Pl", HP = 100, X = px, Y = py, Z = 0 },
                    TargetIndex = targetIndex,
                };

                CurePleaseSettings FollowSettings(string name, int dist = 3, bool warn = false, bool native = false)
                {
                    var s = new CurePleaseSettings();
                    s.General.FollowTargetName = name;
                    s.General.FollowDistance = dist;
                    s.General.FollowWarning = warn;
                    s.General.FollowUseNative = native;
                    return s;
                }

                // F1: beyond the band -> memory mode drives at the target's ABSOLUTE coords.
                follow.Tick(FollowSnap(0, 0, 0), FollowSettings("Leader"), mayMove: true, castingBusy: false);
                Check(fstate.AutoFollowActive && fstate.AutoFollowInfoCalls == 1,
                    "F1a memory follow engages beyond the band");
                Check(fstate.LastFollowX == 100 && fstate.LastFollowY == 200 && fstate.LastFollowZ == 5,
                    "F1b follow destination is the target's absolute coords");

                // F2: inside the band -> stops.
                leader.Distance = 2f;
                follow.Tick(FollowSnap(99, 200, 0), FollowSettings("Leader"), true, false);
                Check(!fstate.AutoFollowActive && !follow.IsFollowing, "F2 follow stops inside the band");

                // F3: a cast in flight stands follow down even beyond the band.
                leader.Distance = 10f;
                follow.Tick(FollowSnap(0, 0, 0), FollowSettings("Leader"), true, false);
                Check(fstate.AutoFollowActive, "F3a re-engaged beyond the band");
                follow.Tick(FollowSnap(0, 0, 0), FollowSettings("Leader"), true, castingBusy: true);
                Check(!fstate.AutoFollowActive, "F3b casting stands follow down");

                // F4: beyond 40 yalms -> one /tell warning per episode, no drive.
                fstate.SentCommands.Clear();
                leader.Distance = 50f;
                follow.Tick(FollowSnap(0, 0, 0), FollowSettings("Leader", warn: true), true, false);
                follow.Tick(FollowSnap(0, 0, 0), FollowSettings("Leader", warn: true), true, false);
                Check(!fstate.AutoFollowActive, "F4a too far: follow does not drive");
                Check(fstate.SentCommands.FindAll(c => c.Contains("too far")).Count == 1,
                    "F4b too far warns the target exactly once");

                // F5: the follow flag drops while we believe we are driving -> the user
                // grabbed the keyboard; yield until the target moves well away.
                leader.Distance = 10f;
                follow.Tick(FollowSnap(0, 0, 0), FollowSettings("Leader"), true, false);
                Check(fstate.AutoFollowActive, "F5a engaged for the override test");
                fstate.AutoFollowActive = false; // user moved — the game dropped the flag
                follow.Tick(FollowSnap(0, 0, 0), FollowSettings("Leader"), true, false);
                Check(!follow.IsFollowing && !fstate.AutoFollowActive, "F5b user movement yields follow");
                leader.Distance = 4f; // within band + hysteresis: stay yielded
                follow.Tick(FollowSnap(0, 0, 0), FollowSettings("Leader"), true, false);
                Check(!fstate.AutoFollowActive, "F5c stays yielded while the target is near");
                leader.Distance = 10f; // target moved off: resume
                follow.Tick(FollowSnap(0, 0, 0), FollowSettings("Leader"), true, false);
                Check(fstate.AutoFollowActive, "F5d resumes once the target moves away");

                // F6: native mode = clear target, set target, /follow across ticks.
                var follow2 = new FollowService(fstate);
                fstate.SetTargetCalls.Clear();
                fstate.SentCommands.Clear();
                CurePleaseSettings nativeSettings = FollowSettings("Leader", native: true);
                follow2.Tick(FollowSnap(0, 0, 0), nativeSettings, true, false);
                follow2.Tick(FollowSnap(0, 0, 0), nativeSettings, true, false);
                follow2.Tick(FollowSnap(0, 0, 0), nativeSettings, true, false);
                Check(fstate.SetTargetCalls.Count == 2 && fstate.SetTargetCalls[0] == 0 && fstate.SetTargetCalls[1] == 7,
                    "F6a native mode clears then sets the target");
                Check(fstate.SentCommands.Contains("/follow"), "F6b native mode sends /follow");
                fstate.SentCommands.Clear();
                follow2.Tick(FollowSnap(0, 0, 7), nativeSettings, true, false);
                Check(fstate.SentCommands.Count == 0 && follow2.IsFollowing,
                    "F6c native follow holds without re-sending");

                fstate.AutoFollowActive = true;
                follow2.Tick(FollowSnap(0, 0, 7), nativeSettings, false, false);
                Check(!fstate.AutoFollowActive && !follow2.IsFollowing, "F6d paused native follow stops");
                follow2.Tick(FollowSnap(0, 0, 7), nativeSettings, true, false);
                follow2.Tick(FollowSnap(0, 0, 7), nativeSettings, true, false);
                Check(fstate.SentCommands.Count == 1 && fstate.SentCommands[0] == "/follow",
                    "F6e native follow re-engages through a fresh command sequence");

                // F7: empty target name -> fully disengaged.
                follow2.Tick(FollowSnap(0, 0, 7), FollowSettings(""), true, false);
                Check(!follow2.IsFollowing, "F7 empty target disengages follow");

                // F8: engine integration — an action suspends follow before the command goes out.
                var estate = new FakeState();
                estate.Entities["Leader"] = leader;
                estate.EntitiesByIndex[7] = leader;
                leader.Distance = 10f;
                var ecasting = new CastingService(estate);
                var esettings = new SettingsService();
                var eengine = new Engine(estate, ecasting, esettings);
                var estub = new StubModule();
                eengine.RegisterModule(estub);
                esettings.Current.General.TickIntervalMs = 50;
                esettings.Current.General.FollowTargetName = "Leader";
                estate.SendOk = true;
                estate.NextCastBarPercent = 1f;
                estate.SetLoginStatus((int)LoginStatus.LoggedIn);
                estate.NextSnapshot = new GameSnapshot
                {
                    Timestamp = DateTime.UtcNow,
                    Player = new PlayerState { Name = "Pl", HP = 100, Buffs = new short[0] },
                };
                eengine.Start();
                Check(SpinUntil(() => estate.AutoFollowActive, 2000), "F8a engine follow engages while idle");
                estub.ToOffer = new List<ActionCandidate>
                {
                    new ActionCandidate { Category = ActionCategory.JobAbility, Score = 10, ActionName = "Divine Seal", TargetName = "<me>", IsJobAbility = true },
                };
                Check(SpinUntil(() => !estate.AutoFollowActive
                        && estate.SentCommands.Any(c => c.StartsWith("/ja")), 3000),
                    "F8b executing an action suspends follow first");
                eengine.StopAsync().GetAwaiter().GetResult();
            }

            // --- BF: Buff Upkeep filters (job dropdowns / search / enabled-only) ---
            {
                var s = new CurePleaseSettings();
                var model = new CurePlease.Settings.Pages.BuffsEditModel(s);
                CurePlease.Settings.Pages.BuffGroupEditModel RowOf(string group) =>
                    model.Rows.First(r => r.Group == group);

                Check(model.Rows.All(r => model.RowVisible(r)), "BF1 no filters -> all rows visible");
                Check(RowOf("Reraise").Spells.SequenceEqual(new[] { "Reraise IV", "Reraise III", "Reraise II", "Reraise" })
                    && BuffCatalog.Find("Reraise IV").BuffId == 113
                    && BuffCatalog.Find("Reraise").DefaultMinutes == 60
                    && !BuffCatalog.Find("Reraise").AccessionCompatible
                    && !BuffCatalog.Find("Reraise").PerpetuanceCompatible,
                    "BF1b Reraise row contains all four tiers with self-only metadata");
                Check(BuffCatalog.CastableBy("Reraise", 20, 35, false)
                    && BuffCatalog.CastableBy("Reraise IV", 3, 99, true)
                    && !BuffCatalog.CastableBy("Reraise IV", 3, 99, false),
                    "BF1c Reraise job levels and main-only IV filter");
                var levelOk = typeof(GameStateService).GetMethod("LevelOk",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                var reraiseIvLevels = new short[23];
                reraiseIvLevels[3] = 100;
                Check((bool)levelOk.Invoke(null, new object[] { reraiseIvLevels, 3, 99, true })
                    && !(bool)levelOk.Invoke(null, new object[] { reraiseIvLevels, 3, 99, false })
                    && !(bool)levelOk.Invoke(null, new object[] { reraiseIvLevels, 3, 98, true }),
                    "BF1d runtime spell gate treats level 100 as main-job 99+");

                // CastableBy level semantics, incl. JP-gated levels (>99 in spells.lua).
                Check(BuffCatalog.CastableBy("Haste", 3, 40, false), "BF2a Haste via /WHM 40");
                Check(!BuffCatalog.CastableBy("Haste", 3, 39, true), "BF2b Haste needs WHM 40");
                Check(BuffCatalog.CastableBy("Firestorm II", 20, 99, true), "BF2c Storm II via SCH main 99");
                Check(!BuffCatalog.CastableBy("Firestorm II", 20, 99, false), "BF2d Storm II never via sub");
                Check(BuffCatalog.CastableBy("Refresh III", 5, 99, true), "BF2e Refresh III main RDM 99");
                Check(!BuffCatalog.CastableBy("Refresh III", 5, 99, false), "BF2f Refresh III never via sub");
                Check(BuffCatalog.LevelsOf("Protect V")[3] == 76, "BF2g level table wired (Protect V WHM 76)");
                Check(BuffCatalog.CastableBy("Embrava", 20, 5, true)
                    && !BuffCatalog.CastableBy("Embrava", 20, 99, false),
                    "BF2h Embrava requires SCH main regardless of sub-job level");
                var embravaSpell = new EliteAPI.ISpell
                {
                    Name = new[] { "Embrava" },
                    LevelRequired = new short[23],
                };
                embravaSpell.LevelRequired[20] = 5;
                var pureState = new GameStateService();
                Check(!pureState.MeetsSpellLevelRequirement(embravaSpell,
                        new PlayerState { MainJob = 3, MainJobLevel = 99, SubJob = 20, SubJobLevel = 49 })
                    && pureState.MeetsSpellLevelRequirement(embravaSpell,
                        new PlayerState { MainJob = 20, MainJobLevel = 5 }),
                    "BF2i runtime spell gate rejects Embrava through SCH sub");

                // Job filter: WHM 99 / SCH 59.
                model.FilterMainJob = 3; model.FilterMainLevel = 99;
                model.FilterSubJob = 20; model.FilterSubLevel = 59;
                Check(!model.RowVisible(RowOf("Enlight")), "BF3a PLD-only row hidden for WHM/SCH");
                Check(!model.RowVisible(RowOf("Gain (STR)")), "BF3b RDM-main Gain row hidden");
                Check(model.RowVisible(RowOf("Boost (STR)")), "BF3c WHM-main Boost row visible");
                Check(model.RowVisible(RowOf("Storm (Fire)")), "BF3d tier-1 storm visible via SCH sub");
                Check(!model.RowVisible(RowOf("Refresh")), "BF3e RDM-only Refresh row hidden");
                Check(model.RowVisible(RowOf("Protect")), "BF3f Protect visible via WHM");

                // Search: group, member spell, and notes text.
                model.FilterMainJob = 0; model.FilterSubJob = 0;
                model.SearchText = "barf";
                Check(model.RowVisible(RowOf("Bar (element)")) && model.RowVisible(RowOf("Bar-ra (element)"))
                      && !model.RowVisible(RowOf("Protect")),
                    "BF4a search 'barf' hits only bar-element rows");
                model.SearchText = "storm";
                Check(model.RowVisible(RowOf("Storm (Fire)")) && !model.RowVisible(RowOf("Haste")),
                    "BF4b search 'storm'");
                model.SearchText = "";

                // Enabled-only toggle.
                var protect = RowOf("Protect");
                model.EnabledOnly = true;
                Check(!model.RowVisible(protect), "BF5a enabled-only hides disabled row");
                protect.Enabled = true;
                Check(model.RowVisible(protect), "BF5b enabled row visible");
                protect.Enabled = false;
                model.EnabledOnly = false;

                // Job filter also trims each row's spell dropdown, but never
                // rewrites the stored selection (view filter != settings edit).
                var regen = RowOf("Regen");
                Check(regen.Spells.Count == 5, "BF6a unfiltered Regen row lists all tiers");
                model.FilterMainJob = 3; model.FilterMainLevel = 99;
                model.FilterSubJob = 20; model.FilterSubLevel = 59;
                Check(!regen.Spells.Contains("Regen V") && regen.Spells.Contains("Regen IV"),
                    "BF6b Regen V (SCH 99) filtered out for WHM99/SCH59");
                model.ApplyJobFilter(new BuffFilterPreset { MainJob = 5, MainLevel = 99, SubJob = 3, SubLevel = 49 });
                Check(model.FilterMainJob == 5 && model.FilterMainLevel == 99
                    && model.FilterSubJob == 3 && model.FilterSubLevel == 49
                    && model.RowVisible(RowOf("Refresh")) && model.RowVisible(RowOf("Gain (STR)"))
                    && !model.RowVisible(RowOf("Boost (STR)")),
                    "BF6c current-job read applies both jobs and levels and refreshes row visibility");
                model.ApplyJobFilter(null);
                Check(model.FilterMainJob == 5 && model.FilterSubJob == 3,
                    "BF6d detached read leaves the current filter unchanged");
                // SpellLearning classification (Character Info spell browser).
                Check(SpellLearning.Classify(true, 1, 99) == SpellLearnState.Learned,
                    "BF7a known spell is Learned regardless of level");
                Check(SpellLearning.Classify(false, 59, 44) == SpellLearnState.Learnable,
                    "BF7b level met, not learned -> Learnable");
                Check(SpellLearning.Classify(false, 59, 99) == SpellLearnState.Locked,
                    "BF7c level not met -> Locked");
                Check(SpellLearning.Classify(false, 99, 1200) == SpellLearnState.Learnable,
                    "BF7d JP-gated (1200) counts as 99");
                Check(SpellLearning.Classify(false, 98, 1200) == SpellLearnState.Locked,
                    "BF7e JP-gated locked below 99");
                Check(SpellLearning.LevelDisplay(1200) == "99 (JP)" && SpellLearning.LevelDisplay(44) == "44",
                    "BF7f level display");
                Check(SpellLearning.LevelBucket(1) == "Levels 1–5" && SpellLearning.LevelBucket(5) == "Levels 1–5"
                      && SpellLearning.LevelBucket(6) == "Levels 6–10" && SpellLearning.LevelBucket(99) == "Levels 96–99",
                    "BF7g level buckets");
                Check(SpellLearning.EffectiveLevel(0) == 1 && SpellLearning.EffectiveLevel(-10) == 1
                      && SpellLearning.EffectiveLevel(1200) == 99
                      && SpellLearning.LevelBucket(0) == "Levels 1–5"
                      && SpellLearning.LevelBucket(-10) == "Levels 1–5"
                      && SpellLearning.Classify(false, 1, 0) == SpellLearnState.Learnable
                      && SpellLearning.Classify(false, 0, 0) == SpellLearnState.Locked,
                    "BF7h out-of-range requirements clamp to 1–99 without invalid buckets");
                // Unlearnable (enemy-only / gear-gated) spell filter, from Windower spells.lua unlearnable=true.
                Check(SpellLearning.IsUnlearnable(358) && SpellLearning.IsUnlearnable(357)
                      && SpellLearning.IsUnlearnable(359) && SpellLearning.IsUnlearnable(356),
                    "BF8a Hastega/Slowga/Silencega/Paralyga are unlearnable");
                Check(SpellLearning.IsUnlearnable(40) && SpellLearning.IsUnlearnable(423)
                      && SpellLearning.IsUnlearnable(360),
                    "BF8b Banishga III/Massacre Elegy/Dispelga are unlearnable");
                Check(!SpellLearning.IsUnlearnable(1) && !SpellLearning.IsUnlearnable(57)
                      && !SpellLearning.IsUnlearnable(28) && !SpellLearning.IsUnlearnable(38),
                    "BF8c Cure/Haste/Banish/Banishga are player-learnable");
                Check(SpellLearning.UnlearnableIds.Count == 60, "BF8d unlearnable set matches spells.lua (61 minus Impact)");
                Check(!SpellLearning.IsUnlearnable(503) && SpellLearning.IsGearGated(503),
                    "BF8e Impact is gear-gated, not hidden");
                Check(SpellLearning.GearRequirement(503).Contains("Twilight Cloak")
                      && SpellLearning.GearRequirement(503).Contains("Crepuscular Cloak"),
                    "BF8f Impact gear requirement names both cloaks");
                Check(!SpellLearning.IsGearGated(1) && SpellLearning.GearRequirement(1) == null,
                    "BF8g Cure is not gear-gated");
                Check(!SpellLearning.IsUnlearnable(417) && !SpellLearning.IsUnlearnable(418)
                      && SpellLearning.IsGearGated(417) && SpellLearning.IsGearGated(418),
                    "BF8h Honor March/Aria of Passion are gear-gated, not hidden");
                Check(SpellLearning.GearRequirement(417).Contains("Marsyas")
                      && SpellLearning.GearRequirement(418).Contains("Loughnashade"),
                    "BF8i instrument songs name their required instruments");
                Check(!SpellLearning.GearGatedSpells.Keys.Any(id => SpellLearning.UnlearnableIds.Contains(id)),
                    "BF8j enemy-only and gear-gated collections never overlap");
                // AbilityCatalog + AbilityLearning (Character Info abilities tab).
                var altruism = AbilityCatalog.FindByName("Altruism");
                var divineSeal = AbilityCatalog.FindByName("Divine Seal");
                var accession = AbilityCatalog.FindByName("Accession");
                var rapture = AbilityCatalog.FindByName("Rapture");
                var perpetuance = AbilityCatalog.FindByName("Perpetuance");
                Check(altruism != null && divineSeal != null && accession != null
                      && rapture != null && perpetuance != null,
                    "AB1 FindByName resolves catalog entries");
                Check(AbilityLearning.Classify(true, 99, altruism) == SpellLearnState.Learned,
                    "AB1a merited ability is Learned");
                Check(AbilityLearning.Classify(false, 99, altruism) == SpellLearnState.MeritGated,
                    "AB1b level met + merit-gated -> MeritGated");
                Check(AbilityLearning.Classify(false, 50, altruism) == SpellLearnState.Locked,
                    "AB1c merit-gated below level is Locked");
                Check(AbilityLearning.Classify(false, 99, divineSeal) == SpellLearnState.Learnable,
                    "AB1d normal ability level met -> Learnable");
                // Stratagems are granted by level; the mask only mirrors the JA menu
                // under Arts (live-verified), so classify them by level alone.
                Check(AbilityLearning.Classify(false, 59, accession) == SpellLearnState.Learned,
                    "AB1e stratagem level met, mask clear -> Learned");
                Check(AbilityLearning.Classify(false, 30, accession) == SpellLearnState.Locked,
                    "AB1f stratagem below level -> Locked");
                Check(AbilityCatalog.FindByName("Penury").WhiteGrimoire
                      && AbilityCatalog.FindByName("Parsimony").BlackGrimoire
                      && !divineSeal.WhiteGrimoire && !divineSeal.BlackGrimoire,
                    "AB1g grimoire flags from ADDTYPE 16/32");
                Check(AbilityLearning.Notes(accession).Contains("Light Arts"),
                    "AB1h white grimoire tooltip note");
                // Sub-job grimoire chart: <=40 free, 55 needs any mastered job, 75+ main-only.
                Check(AbilityLearning.StratagemAccessible(accession, 5, 99, 20, 40, false),
                    "SG1 Accession via /SCH40 without ML");
                Check(!AbilityLearning.StratagemAccessible(rapture, 5, 99, 20, 59, false)
                      && AbilityLearning.StratagemAccessible(rapture, 5, 99, 20, 59, true),
                    "SG2 Rapture via /SCH needs a mastered job");
                Check(AbilityLearning.StratagemAccessible(rapture, 20, 55, 0, 0, false),
                    "SG3 Rapture on SCH main needs no ML");
                Check(!AbilityLearning.StratagemAccessible(perpetuance, 5, 99, 20, 59, true)
                      && AbilityLearning.StratagemAccessible(perpetuance, 20, 99, 0, 0, false),
                    "SG4 Perpetuance is main-job only");
                Check(!AbilityLearning.StratagemAccessible(altruism, 20, 99, 0, 0, false)
                      && !AbilityLearning.StratagemAccessible(divineSeal, 3, 99, 0, 0, false),
                    "SG5 merit stratagems and non-stratagems are mask-only");
                Check(AbilityLearning.LevelBucket(1) == "Levels 1–10" && AbilityLearning.LevelBucket(10) == "Levels 1–10"
                      && AbilityLearning.LevelBucket(11) == "Levels 11–20" && AbilityLearning.LevelBucket(87) == "Levels 81–90"
                      && AbilityLearning.LevelBucket(99) == "Levels 91–99",
                    "AB2 ten-level buckets");
                var whmAb = AbilityCatalog.ForJob(3).ToList();
                Check(whmAb.Any(e => e.Name == "Divine Seal" && e.Level == 15 && !e.MeritGated)
                      && whmAb.Any(e => e.Name == "Afflatus Solace" && e.Level == 40 && e.MainOnly),
                    "AB3 WHM: Divine Seal 15 normal, Afflatus Solace 40 main-only");
                var corAb = AbilityCatalog.ForJob(17).ToList();
                Check(corAb.Any(e => e.Name == "Corsair's Roll" && e.Level == 5 && e.ItemLearned),
                    "AB4 COR: Corsair's Roll 5 die-learned");
                var schAb = AbilityCatalog.ForJob(20).ToList();
                Check(schAb.Any(e => e.Name == "Accession" && e.Level == 40 && e.Type == "Stratagem")
                      && schAb.Any(e => e.Name == "Altruism" && e.MeritGated),
                    "AB5 SCH: Accession 40 stratagem, Altruism merit-gated");
                var smnAb = AbilityCatalog.ForJob(15).ToList();
                Check(smnAb.Any(e => e.Name == "Astral Flow")
                      && !smnAb.Any(e => e.Type == "BloodPactRage") && !smnAb.Any(e => e.Name.Contains("Breath")),
                    "AB6 SMN: blood pacts and pet commands excluded");
                Check(AbilityLearning.Notes(whmAb.First(e => e.Name == "Afflatus Solace")).Contains("Main job only")
                      && AbilityLearning.Notes(corAb.First(e => e.Name == "Corsair's Roll")).Contains("die")
                      && AbilityLearning.Notes(schAb.First(e => e.Name == "Altruism")).Contains("merit"),
                    "AB7 notes: main-only / die-learned / merit tooltips");
            }

            // --- P6: BardEditModel commit round-trip ---
            {
                var s = new CurePleaseSettings();
                s.Bard.PartySongs = new List<string> { "Victory March" };
                var model = new CurePlease.Settings.Pages.BardEditModel(s.Bard);
                model.PartySongs.Add("Honor March");
                model.PartySongs.Move(1, 0);
                model.DummySongs.Add("   ");
                model.PianissimoTargets.Add(new PianissimoTarget { Song = "Mage's Ballad", Target = "Ally" });
                model.PianissimoTargets.Add(new PianissimoTarget { Song = "", Target = "" });
                model.Commit();
                Check(s.Bard.PartySongs.SequenceEqual(new[] { "Honor March", "Victory March" }), "P6a reorder committed");
                Check(s.Bard.DummySongs.Count == 0, "P6b blank entries dropped");
                Check(s.Bard.PianissimoTargets.Count == 1 && s.Bard.PianissimoTargets[0].Target == "Ally",
                    "P6c incomplete pairs dropped");
            }

            // --- P7: healing/debuffs/buffs edit models ---
            {
                var s = new CurePleaseSettings();
                var healing = new CurePlease.Settings.Pages.HealingEditModel(s);

                Check(healing.CureTiers.Count == 6 && healing.CureTiers[0].TierName == "Cure VI"
                      && healing.CuragaTiers.Count == 5 && healing.CuragaTiers[0].TierName == "Curaga V",
                    "P7a tier names positional");

                healing.CureTiers[0].Enabled = false;
                healing.CureTiers[0].MinimumHpLoss = 1500;
                Check(!s.Cures.Tiers[0].Enabled && s.Cures.Tiers[0].MinimumHpLoss == 1500,
                    "P7b tier row writes through");

                var debuffs = new CurePlease.Settings.Pages.DebuffsEditModel(s);
                var doom = debuffs.DebuffRemovals.First(r => r.Name == "Doom");
                var slow = debuffs.DebuffRemovals.First(r => r.Name == "Slow");
                doom.IsChecked = false;
                slow.IsChecked = true;
                Check(!s.Debuffs.EnabledRemovals.Contains("Doom") && s.Debuffs.EnabledRemovals.Contains("Slow"),
                    "P7c debuff toggles edit the settings list");

                var buffs = new CurePlease.Settings.Pages.BuffsEditModel(s);
                var protect = buffs.Rows.First(r => r.Group == "Protect");
                Check(protect.SelectedSpell == "Protect V" && !protect.Enabled,
                    "P7d group row defaults to the top tier, disabled");
                protect.Enabled = true;
                protect.SelectedSpell = "Protect III";
                Check(!s.Buffs.Entries.First(e => e.Spell == "Protect V").Enabled
                    && s.Buffs.Entries.First(e => e.Spell == "Protect III").Enabled,
                    "P7e switching the dropdown moves the enabled entry");
                var enfire = buffs.Rows.First(r => r.Group == "Enspell (Fire)");
                bool enfire1 = enfire.PerpetuanceCompatible;
                enfire.SelectedSpell = "Enfire II";
                Check(enfire1 && !enfire.PerpetuanceCompatible && enfire.FamilyLabel == "one enspell",
                    "P7f enspell row: element group, tier dropdown, Perpetuance per tier");
            }

            // --- P9: colure spell lists (settings UI + importer share one table) ---
            {
                Check(GeoModule.KnownIndiSpells.Count == 30 && GeoModule.KnownGeoSpells.Count == 30
                      && GeoModule.KnownIndiSpells[10] == "Indi-Fury" && GeoModule.KnownGeoSpells[25] == "Geo-Frailty",
                    "P9a colure lists cover all 30 in legacy order");
            }

            // --- P10: SchEditModel art/addendum cascade ---
            {
                var s = new CurePleaseSettings();
                var model = new CurePlease.Settings.Pages.SchEditModel(s.Sch);

                model.AddendumWhite = true;
                Check(s.Sch.AddendumWhite && s.Sch.LightArts && !s.Sch.DarkArts && !s.Sch.AddendumBlack,
                    "P10a Addendum: White forces Light Arts on");

                model.DarkArts = true;
                Check(s.Sch.DarkArts && !s.Sch.LightArts && !s.Sch.AddendumWhite,
                    "P10b Dark Arts clears Light Arts + Addendum: White");

                model.AddendumBlack = true;
                Check(s.Sch.AddendumBlack && s.Sch.DarkArts && !s.Sch.LightArts && !s.Sch.AddendumWhite,
                    "P10c Addendum: Black forces Dark Arts on, clears white side");

                model.LightArts = true;
                Check(s.Sch.LightArts && !s.Sch.DarkArts && !s.Sch.AddendumBlack,
                    "P10d Light Arts clears Dark Arts + Addendum: Black");

                model.AddendumWhite = true;
                model.LightArts = false;
                Check(!s.Sch.LightArts && !s.Sch.AddendumWhite,
                    "P10e clearing an art clears its addendum");
            }

            // --- P11: WhmEditModel stance exclusivity ---
            {
                var s = new CurePleaseSettings();
                var model = new CurePlease.Settings.Pages.WhmEditModel(s.Whm);

                model.UseAfflatusSolace = true;
                model.UseAfflatusMisery = true;
                Check(!s.Whm.UseAfflatusSolace && s.Whm.UseAfflatusMisery,
                    "P11a Misery clears Solace");

                model.UseAfflatusSolace = true;
                Check(s.Whm.UseAfflatusSolace && !s.Whm.UseAfflatusMisery,
                    "P11b Solace clears Misery");

                model.UseAfflatusSolace = false;
                Check(!s.Whm.UseAfflatusSolace && !s.Whm.UseAfflatusMisery,
                    "P11c clearing a stance leaves the other untouched");
            }

            // ================= SCHOLAR =================
            // Buff ids: Sublimation_Activated 187, Sublimation_Complete 188, Refresh 43,
            // Light_Arts 358, Dark_Arts 359, Addendum_White 401, Addendum_Black 402.

            // --- SC1: gating ---
            {
                var module = new SchModule(new FakeState());
                var settings = SchSettingsOf(s => { s.LightArts = true; s.Sublimation = true; });
                Check(SchTick(module, SchSnapshot(new short[0], mainJob: 3), settings).Count == 0,
                    "SC1a inactive off SCH");
                Check(SchTick(module, SchSnapshot(new short[0]), new CurePleaseSettings()).Count == 0,
                    "SC1b master switch off");
            }

            // --- SC2-SC4: arts and addenda are presence-based ---
            {
                var module = new SchModule(new FakeState());
                var settings = SchSettingsOf(s => { s.LightArts = true; s.AddendumWhite = true; });

                var cands = SchTick(module, SchSnapshot(new short[0]), settings);
                Check(cands.Count == 1 && cands[0].IsJobAbility && cands[0].ActionName == "Light Arts",
                    "SC2 Light Arts offered when no art is up: " + string.Join(",", cands.Select(c => c.ActionName)));

                cands = SchTick(module, SchSnapshot(new short[] { 358 }), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Addendum: White",
                    "SC3 Addendum: White while Light Arts is up");

                cands = SchTick(module, SchSnapshot(new short[] { 401 }), settings);
                Check(cands.Count == 0, "SC4 nothing while Addendum: White is up");
            }

            // --- SC5: arts do not flip-flop when both are enabled ---
            {
                var module = new SchModule(new FakeState());
                var settings = SchSettingsOf(s => { s.LightArts = true; s.DarkArts = true; s.AddendumBlack = true; });

                var cands = SchTick(module, SchSnapshot(new short[] { 359 }), settings); // Dark Arts up
                Check(cands.Count == 1 && cands[0].ActionName == "Addendum: Black",
                    "SC5 Dark Arts kept while it is up (Light Arts not offered): " + string.Join(",", cands.Select(c => c.ActionName)));
            }

            // --- SC6: sublimation charging ---
            {
                var module = new SchModule(new FakeState());
                var settings = SchSettingsOf(s => s.Sublimation = true);

                var cands = SchTick(module, SchSnapshot(new short[0]), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Sublimation", "SC6a charge offered with no buffs");

                Check(SchTick(module, SchSnapshot(new short[] { 43 }), settings).Count == 0,
                    "SC6b Refresh blocks charging");
                Check(SchTick(module, SchSnapshot(new short[] { 187 }), settings).Count == 0,
                    "SC6c already charging");
            }

            // --- SC7: sublimation recovery on MP deficit ---
            {
                var module = new SchModule(new FakeState());
                var settings = SchSettingsOf(s => s.Sublimation = true); // threshold 100

                Check(SchTick(module, SchSnapshot(new short[] { 188 }, mp: 750, mpMax: 800), settings).Count == 0,
                    "SC7a deficit below threshold holds the charge");
                var cands = SchTick(module, SchSnapshot(new short[] { 188 }, mp: 600, mpMax: 800), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Sublimation",
                    "SC7b deficit at/above threshold consumes the charge");
                Check(SchTick(module, SchSnapshot(new short[] { 188 }, mp: 900, mpMax: 800), settings).Count == 0,
                    "SC7c current MP above max during a gear swap cannot underflow into recovery");
            }

            // --- SC8: JA verify window ---
            {
                var module = new SchModule(new FakeState());
                var settings = SchSettingsOf(s => s.LightArts = true);

                var cands = SchTick(module, SchSnapshot(new short[0]), settings);
                module.OnActionExecuted(cands[0], Success(cands[0]));
                Check(SchTick(module, SchSnapshot(new short[0]), settings).Count == 0,
                    "SC8 not re-offered while the buff lands");
            }

            // ================= WHITE MAGE / RED MAGE JAs =================
            // Buff ids: Afflatus_Solace 417, Afflatus_Misery 418, Composure 419,
            // Divine_Caress 453, Majesty 621.

            // --- WH1: Afflatus stance upkeep ---
            {
                var module = new WhmModule(new FakeState());
                var settings = new CurePleaseSettings();
                settings.Whm.Enabled = true;
                settings.Whm.UseAfflatusSolace = true;
                settings.Whm.UseAfflatusMisery = true;

                var snap = SchSnapshot(new short[0], mainJob: 3); // reuse: any buffless SCH-shaped snapshot, WHM job
                var cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                Check(cands.Count == 2 && cands.TrueForAll(c => c.IsJobAbility),
                    "WH1a both stances offered when neither is up: " + string.Join(",", cands.Select(c => c.ActionName)));

                cands = new List<ActionCandidate>();
                module.AddCandidates(SchSnapshot(new short[] { 417 }, mainJob: 3), settings, cands);
                Check(cands.Count == 0, "WH1b no flip-flop while Solace is up");

                cands = new List<ActionCandidate>();
                module.AddCandidates(SchSnapshot(new short[0], mainJob: 20), settings, cands);
                Check(cands.Count == 0, "WH1c gated off WHM");

                // Sub job WHM: everything on this page is main-job only (merits/stances).
                var subbed = SchSnapshot(new short[0], mainJob: 10);
                subbed.Player.SubJob = 3;
                settings.Whm.UseDevotion = true;
                subbed.PartyMembers = new List<PartyMemberState>
                {
                    new PartyMemberState { Active = true, Name = "Ally", Zone = 0, CurrentHP = 1000, CurrentHPP = 100, CurrentMP = 100, CurrentMPP = 10, TargetIndex = 42 },
                };
                cands = new List<ActionCandidate>();
                module.AddCandidates(subbed, settings, cands);
                Check(cands.Count == 0, "WH1d nothing from a WHM sub job (stances + Devotion)");
            }

            // --- WH2: Devotion ---
            {
                var state = new FakeState();
                var module = new WhmModule(state);
                var settings = new CurePleaseSettings();
                settings.Whm.Enabled = true;
                settings.Whm.UseDevotion = true; // threshold 300

                PartyMemberState LowMp(string name) => new PartyMemberState
                {
                    Active = true, Name = name, Zone = 0, CurrentHP = 1000, CurrentHPP = 100,
                    CurrentMP = 200, CurrentMPP = 25, TargetIndex = 42,
                };

                var snap = SchSnapshot(new short[0], mainJob: 3);
                snap.PartyMembers = new List<PartyMemberState> { LowMp("Ally") };
                var cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                Check(cands.Count == 1 && cands[0].ActionName == "Devotion" && cands[0].TargetName == "Ally",
                    "WH2a Devotion offered for low-MP member: " + string.Join(",", cands.Select(c => c.ActionName + "->" + c.TargetName)));

                // Self too weak.
                var weak = SchSnapshot(new short[0], mainJob: 3);
                weak.Player.HPP = 80;
                weak.PartyMembers = new List<PartyMemberState> { LowMp("Ally") };
                cands = new List<ActionCandidate>();
                module.AddCandidates(weak, settings, cands);
                Check(cands.Count == 0, "WH2b no Devotion at 80% self HP");

                // Target not low enough.
                var rich = LowMp("Ally");
                rich.CurrentMP = 500;
                snap.PartyMembers = new List<PartyMemberState> { rich };
                cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                Check(cands.Count == 0, "WH2c no Devotion above the MP threshold");

                // Too far.
                state.NextEntityDistance = 15f;
                snap.PartyMembers = new List<PartyMemberState> { LowMp("Ally") };
                cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                Check(cands.Count == 0, "WH2d no Devotion out of range");
                state.NextEntityDistance = 5f;
            }

            // --- RD1: Composure ---
            {
                var module = new RdmModule(new FakeState());
                var settings = new CurePleaseSettings();
                settings.Rdm.Enabled = true;
                settings.Rdm.UseComposure = true;

                var cands = new List<ActionCandidate>();
                module.AddCandidates(SchSnapshot(new short[0], mainJob: 5), settings, cands);
                Check(cands.Count == 1 && cands[0].ActionName == "Composure", "RD1a Composure offered");

                cands = new List<ActionCandidate>();
                module.AddCandidates(SchSnapshot(new short[] { 419 }, mainJob: 5), settings, cands);
                Check(cands.Count == 0, "RD1b not while Composure is up");

                cands = new List<ActionCandidate>();
                module.AddCandidates(SchSnapshot(new short[0], mainJob: 3), settings, cands);
                Check(cands.Count == 0, "RD1c gated off RDM");

                var subbed = SchSnapshot(new short[0], mainJob: 4);
                subbed.Player.SubJob = 5;
                cands = new List<ActionCandidate>();
                module.AddCandidates(subbed, settings, cands);
                Check(cands.Count == 0, "RD1d Composure is main-job only (not from sub RDM)");
            }

            // --- CV: Convert swaps HP/MP at the MP threshold ---
            {
                var module = new RdmModule(new FakeState());
                var settings = new CurePleaseSettings();
                settings.Rdm.Enabled = true;
                settings.Rdm.UseConvert = true; // threshold 10%

                var snap = SchSnapshot(new short[0], mainJob: 5);
                snap.Player.MPP = 10;
                snap.Player.HPMax = 1000;
                var cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                Check(cands.Count == 1 && cands[0].ActionName == "Convert", "CVa Convert at the threshold");

                snap.Player.MPP = 11;
                cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                Check(cands.Count == 0, "CVb no Convert above the threshold");

                var weakened = SchSnapshot(new short[] { (short)StatusEffect.Weakness }, mainJob: 5);
                weakened.Player.MPP = 5;
                weakened.Player.HPMax = 1000;
                cands = new List<ActionCandidate>();
                module.AddCandidates(weakened, settings, cands);
                Check(cands.Count == 0, "CVc no Convert while weakened");

                var subbed = SchSnapshot(new short[0], mainJob: 4);
                subbed.Player.SubJob = 5;
                subbed.Player.MPP = 5;
                subbed.Player.HPMax = 1000;
                cands = new List<ActionCandidate>();
                module.AddCandidates(subbed, settings, cands);
                Check(cands.Count == 1 && cands[0].ActionName == "Convert", "CVd Convert works from a sub job");

                var boundary = SchSnapshot(new short[0], mp: 250, mpMax: 2500, mainJob: 5);
                boundary.Player.MPP = 10;
                boundary.Player.HPMax = 1000;
                cands = new List<ActionCandidate>();
                module.AddCandidates(boundary, settings, cands);
                Check(cands.Count == 1 && cands[0].PrepForTarget == "Altsch",
                    "CVe Convert into emergency HP is tied to the self-cure that must follow");
                boundary.Player.MP = 251;
                cands = new List<ActionCandidate>();
                module.AddCandidates(boundary, settings, cands);
                Check(cands.Count == 1 && cands[0].ActionName == "Convert" && cands[0].PrepForTarget == null,
                    "CVf Convert above the emergency-HP threshold needs no self-cure");

                boundary.Player.HP = 0;
                cands = new List<ActionCandidate>();
                module.AddCandidates(boundary, settings, cands);
                Check(cands.Count == 0, "CVg Convert is blocked while dead");
                boundary.Player.HP = 1000;
                boundary.Player.HPMax = 0;
                cands = new List<ActionCandidate>();
                module.AddCandidates(boundary, settings, cands);
                Check(cands.Count == 0, "CVh Convert is blocked when max HP is unreadable");

                // The log says why Convert is held, once per reason.
                List<string> Held(Action<GameSnapshot, CurePleaseSettings, FakeState> tune, int ticks = 3)
                {
                    var state = new FakeState();
                    var held = new CurePleaseSettings();
                    held.Rdm.Enabled = true;
                    held.Rdm.UseConvert = true;
                    held.Rdm.ConvertMpBelowPercent = 80;
                    held.Rdm.ConvertMinimumHp = 1000;
                    GameSnapshot low = SchSnapshot(new short[0], mp: 780, mpMax: 1500, mainJob: 5);
                    low.Player.HP = 1800;
                    low.Player.HPMax = 1800;
                    low.Player.MPP = 52;
                    tune(low, held, state);
                    var logs = new List<string>();
                    var rdm = new RdmModule(state);
                    rdm.Log += logs.Add;
                    for (int i = 0; i < ticks; i++)
                    {
                        rdm.AddCandidates(low, held, new List<ActionCandidate>());
                        low.Player.MP--;
                    }

                    return logs;
                }

                List<string> heldLogs = Held((s, c, f) => { });
                Check(heldLogs.Count == 1 && heldLogs[0].Contains("would leave 780 HP") && heldLogs[0].Contains("minimum of 1000"),
                    "CVi the log says once that the minimum HP holds Convert: " + string.Join("|", heldLogs));
                Check(Held((s, c, f) => s.Player.MPP = 81).Count == 0
                      && Held((s, c, f) => c.Rdm.UseConvert = false).Count == 0
                      && Held((s, c, f) => c.Rdm.ConvertMinimumHp = 400).Count == 0,
                    "CVj nothing is logged above the threshold, when disabled, or when Convert is offered");
                heldLogs = Held((s, c, f) => { c.Rdm.ConvertMinimumHp = 50; s.Player.MP = 150; s.Player.IsMoving = true; });
                Check(heldLogs.Count == 1 && heldLogs[0].Contains("moving"),
                    "CVk the log names movement as the reason: " + string.Join("|", heldLogs));
            }

            // --- CV2: default Convert works on a realistic RDM, with a safe recovery ---
            {
                List<ActionCandidate> Offer(Action<GameSnapshot, CurePleaseSettings, FakeState> tune = null)
                {
                    var state = new FakeState();
                    var settings = new CurePleaseSettings();
                    settings.Rdm.Enabled = true;
                    settings.Rdm.UseConvert = true;
                    GameSnapshot snap = SchSnapshot(new short[0], mp: 150, mpMax: 1500, mainJob: 5);
                    snap.Player.HP = 1800;
                    snap.Player.HPMax = 1800;
                    snap.Player.MPP = 10;
                    tune?.Invoke(snap, settings, state);
                    var cands = new List<ActionCandidate>();
                    new RdmModule(state).AddCandidates(snap, settings, cands);
                    return cands;
                }

                Check(Offer().Count == 1, "CV2a default Convert fires at 150/1500 MP and 1800 max HP");
                Check(Offer((s, c, f) => s.Player.MP = 49).Count == 0, "CV2b Convert respects the minimum HP");
                Check(Offer((s, c, f) => s.Player.MP = 50).Count == 1, "CV2c the minimum HP is inclusive");
                Check(Offer((s, c, f) => s.Player.HPP = 25).Count == 0, "CV2d no risky Convert from emergency HP");
                Check(Offer((s, c, f) => s.Player.IsMoving = true).Count == 0, "CV2e no risky Convert while moving");
                Check(Offer((s, c, f) => c.Cures.Enabled = false).Count == 0, "CV2f no Convert with healing disabled");
                Check(Offer((s, c, f) => f.SpellRecasts[100] = 30).Count == 0, "CV2g no risky Convert without a ready cure");
                Check(Offer((s, c, f) => c.General.EnableOutOfPartyHealing = false).Count == 0,
                    "CV2h no Convert when the PL would not be cured");

                // 150 MP becomes 150/1800 HP = 8.33%.
                Check(Offer((s, c, f) => c.Cures.MonitoredCurePercentage = 0).Count == 0
                      && Offer((s, c, f) => c.Cures.MonitoredCurePercentage = 8).Count == 0
                      && Offer((s, c, f) => c.Cures.MonitoredCurePercentage = 9).Count == 1,
                    "CV2i no risky Convert when the swap lands above the self-cure threshold");
                Check(Offer((s, c, f) => { c.Cures.MonitoredCurePercentage = 0; s.Player.MP = 460; }).Count == 1,
                    "CV2j a swap above emergency HP does not need the self-cure threshold");
                Check(Offer((s, c, f) => { c.Rdm.ConvertMinimumHp = 500; s.Player.MP = 499; }).Count == 0
                      && Offer((s, c, f) => { c.Rdm.ConvertMinimumHp = 500; s.Player.MP = 500; }).Count == 1,
                    "CV2n the minimum HP also applies to a swap above emergency HP");

                void InParty(GameSnapshot s) => s.PartyMembers = new List<PartyMemberState>
                {
                    new PartyMemberState { Name = s.Player.Name, Active = true, CurrentHP = 1800, CurrentHPP = 100 },
                };
                Check(Offer((s, c, f) => { InParty(s); c.Cures.CurePercentage = 0; }).Count == 0
                      && Offer((s, c, f) => { InParty(s); c.Cures.MonitoredCurePercentage = 0; }).Count == 1,
                    "CV2k in a party the PL's own cure threshold applies");
                Check(Offer((s, c, f) =>
                      {
                          InParty(s);
                          c.Cures.CurePercentage = 0;
                          c.Priorities.HighPriorityMembers = new List<string> { s.Player.Name };
                      }).Count == 1,
                    "CV2l a high-priority PL uses the priority threshold");
                Check(Offer((s, c, f) =>
                      {
                          InParty(s);
                          c.Cures.Undercure = false;
                          c.Cures.Overcure = true;
                          c.Cures.OvercureOnHighPriority = true;
                          c.Cures.Tiers[0].MinimumHpLoss = 9000; // only overcure could reach Cure VI
                          for (int i = 1; i < c.Cures.Tiers.Count; i++) { c.Cures.Tiers[i].Enabled = i == 1; }
                          f.SpellRecasts[f.FindSpell("Cure V").Index] = 30;
                      }).Count == 0,
                    "CV2m Convert does not count on an overcure the PL would not get");
            }

            // --- CV3: Convert and serious cures in arbitration ---
            {
                var settings = new CurePleaseSettings();
                settings.Rdm.UseConvert = true;
                settings.Buffs.PriorityOrder = new List<string> { "Haste", "Convert" };
                var convert = new ActionCandidate
                {
                    Category = ActionCategory.JobAbility, ActionName = "Convert", IsJobAbility = true, Score = 24, IsMpRecovery = true,
                };
                var haste = new ActionCandidate { Category = ActionCategory.BuffUpkeep, ActionName = "Haste", Score = 20 };
                var cure = new ActionCandidate
                {
                    Category = ActionCategory.Cure, ActionName = "Cure IV", Score = 74, IsSeriousCure = true,
                };
                var poison = new ActionCandidate
                {
                    Category = ActionCategory.DebuffRemoval, ActionName = "Poisona", Score = 120,
                    RemovalBuff = StatusEffect.Poison, YieldsToSeriousCure = true,
                };
                string Best(params ActionCandidate[] c) => PlActionPriority.SelectBest(settings, c.ToList()).ActionName;

                Check(Best(haste, convert) == "Convert", "CV3a Convert ignores the buff priority order");
                Check(Best(cure, poison, convert) == "Convert", "CV3b Convert goes before routine cures and removals");
                Check(Best(convert, new ActionCandidate { ActionName = "Cure VI", Score = 76, IsEmergency = true }) == "Cure VI",
                    "CV3c an emergency cure goes before Convert");
                Check(Best(convert, new ActionCandidate { ActionName = "Cursna", Score = 120, RemovalBuff = StatusEffect.Doom }) == "Cursna",
                    "CV3d Doom removal goes before Convert");
                var weakCursna = new ActionCandidate
                {
                    Category = ActionCategory.DebuffRemoval, ActionName = "Cursna", Score = 5, RemovalBuff = StatusEffect.Doom,
                };
                Check(Best(convert, weakCursna) == "Cursna", "CV3g Doom removal goes before Convert at a low debuff weight");
                Check(Best(convert, weakCursna, new ActionCandidate
                      {
                          Category = ActionCategory.JobAbility, ActionName = "Divine Caress", IsJobAbility = true, Score = 10,
                      }) == "Divine Caress",
                    "CV3h Divine Caress still precedes Doom removal");

                // SCH/RDM: while a prep JA stands in for Cursna, Convert still waits for Doom only.
                foreach (bool grouped in new[] { false, true })
                {
                    foreach (StatusEffect ailment in new[] { StatusEffect.Doom, StatusEffect.Poison })
                    {
                        var schSettings = new CurePleaseSettings();
                        schSettings.Rdm.UseConvert = true;
                        schSettings.Priorities.DebuffWeight = 5;
                        GameSnapshot sch = SchSnapshot(grouped
                            ? new short[] { (short)StatusEffect.Light_Arts, (short)StatusEffect.Addendum_White }
                            : new short[] { (short)StatusEffect.Light_Arts });
                        string[] names = { "P1", "P2" };
                        sch.PartyBuffs = names.ToDictionary(n => n, n => new[] { (short)ailment });
                        sch.PartyMembers = names.Select((n, i) => new PartyMemberState
                        {
                            Name = n, Active = true, CurrentHP = 500, TargetIndex = (uint)(100 + i),
                        }).ToList();
                        var offered = new List<ActionCandidate> { convert };
                        new DebuffModule(new FakeState()).AddCandidates(sch, schSettings, offered);
                        string prep = grouped ? "Accession" : "Addendum: White";
                        string expected = ailment == StatusEffect.Doom ? prep : "Convert";
                        string actual = PlActionPriority.SelectBest(schSettings, offered).ActionName;
                        Check(offered.Any(c => c.ActionName == prep) && actual == expected,
                            "CV3i " + ailment + " behind " + prep + " -> " + expected + ": " + actual);
                    }
                }
                Check(Best(poison, cure) == "Cure IV", "CV3e a minor removal waits for a serious cure");
                cure.IsSeriousCure = false;
                Check(Best(poison, cure) == "Poisona", "CV3f scores decide again without a serious cure");
            }

            // --- SER: real modules flag serious cures and minor removals ---
            {
                List<ActionCandidate> Offer(byte hpp, byte threshold, params StatusEffect[] ailments)
                {
                    var state = new FakeState();
                    var settings = new CurePleaseSettings();
                    settings.Cures.SeriousHpPercent = threshold;
                    settings.Debuffs.UseDivineCaress = true;
                    GameSnapshot snap = SchSnapshot(new short[0], mainJob: 3);
                    snap.MonitoredName = "Tank";
                    snap.MonitoredBuffs = ailments.Select(a => (short)a).ToArray();
                    snap.PartyMembers = new List<PartyMemberState>
                    {
                        new PartyMemberState { Name = "Tank", Active = true, CurrentHP = 2000, CurrentHPP = 100, TargetIndex = 1 },
                        new PartyMemberState { Name = "Ally", Active = true, CurrentHP = 20u * hpp, CurrentHPP = hpp, TargetIndex = 2 },
                    };
                    var cands = new List<ActionCandidate>();
                    new CureModule(state).AddCandidates(snap, settings, cands);
                    new DebuffModule(state).AddCandidates(snap, settings, cands);
                    return new List<ActionCandidate> { PlActionPriority.SelectBest(settings, cands) };
                }

                Check(Offer(50, 50, StatusEffect.Poison)[0].TargetName == "Ally",
                    "SER1 monitored Poison and its Divine Caress wait for an ally at 50%");
                Check(Offer(51, 50, StatusEffect.Poison)[0].ActionName == "Divine Caress",
                    "SER2 above the threshold the removal goes first");
                Check(Offer(40, 0, StatusEffect.Poison)[0].ActionName == "Divine Caress", "SER3 zero disables the rule");
                Check(Offer(40, 50, StatusEffect.Silence)[0].ActionName == "Divine Caress",
                    "SER4 critical removals never wait");
            }

            // --- MPR: buffs leave an MP reserve ---
            {
                List<string> Upkeep(uint mp, string spell, Action<CurePleaseSettings, FakeState> tune = null,
                    Action<GameSnapshot> tuneSnapshot = null)
                {
                    var state = new FakeState();
                    state.SpellMpCosts[spell] = 40;
                    var settings = new CurePleaseSettings();
                    BuffEntryOf(settings, spell, e => { e.Enabled = true; e.UseAccession = true; });
                    tune?.Invoke(settings, state);
                    GameSnapshot snap = SchSnapshot(new short[] { (short)StatusEffect.Light_Arts }, mp, 1000, mainJob: 5);
                    snap.Player.SubJob = 20;
                    snap.Player.SubJobLevel = 49;
                    snap.Player.HPMax = 1000;
                    tuneSnapshot?.Invoke(snap);
                    var cands = new List<ActionCandidate>();
                    new BuffUpkeepModule(state).AddCandidates(snap, settings, cands);
                    return cands.Select(c => c.ActionName).ToList();
                }

                Check(Upkeep(240, "Haste").Count == 1, "MPR1 a buff may spend down to exactly the 20% reserve");
                Check(Upkeep(239, "Haste").Count == 0, "MPR2 a buff that would dip into the reserve waits");
                Check(Upkeep(239, "Protect V").Count == 0, "MPR3 no Accession charge is spent on a held buff");
                Check(Upkeep(50, "Refresh").Count == 1, "MPR4 self Refresh ignores the reserve");
                Check(Upkeep(50, "Haste", (s, f) => s.Buffs.MpReservePercent = 0).Count == 1, "MPR5 zero disables the reserve");
                void UseConvert(CurePleaseSettings s, FakeState f) { s.Rdm.Enabled = true; s.Rdm.UseConvert = true; }
                Check(Upkeep(90, "Haste", UseConvert).Count == 1 && Upkeep(89, "Haste", UseConvert).Count == 0,
                    "MPR6 with Convert ready only its minimum is held back");
                Check(Upkeep(90, "Haste", (s, f) => { UseConvert(s, f); f.AbilityRecasts["Convert"] = 60; }).Count == 0,
                    "MPR7 the full reserve returns while Convert is on recast");
                Check(Upkeep(90, "Haste", (s, f) => { UseConvert(s, f); s.Cures.MonitoredCurePercentage = 0; }).Count == 0,
                    "MPR9 the full reserve stays when the self-cure threshold would block Convert");
                foreach (KeyValuePair<string, Action<GameSnapshot>> blocked in new Dictionary<string, Action<GameSnapshot>>
                {
                    ["resting"] = s => s.Player.EntityStatus = EntityStatus.Healing,
                    ["Amnesia"] = s => s.Player.Buffs = s.Player.Buffs.Append((short)StatusEffect.Amnesia).ToArray(),
                    ["Impairment"] = s => s.Player.Buffs = s.Player.Buffs.Append((short)StatusEffect.Impairment).ToArray(),
                    ["emergency HP"] = s => s.Player.HPP = 25,
                })
                {
                    Check(Upkeep(239, "Haste", UseConvert, blocked.Value).Count == 0
                          && Upkeep(240, "Haste", UseConvert, blocked.Value).Count == 1,
                        "MPR10 the full reserve stays while Convert is blocked by " + blocked.Key);
                }
                Check(Upkeep(239, "Haste", (s, f) => { UseConvert(s, f); s.Cures.Tiers.ForEach(t => t.Enabled = false); }).Count == 0,
                    "MPR11 the full reserve stays with no self-cure to follow Convert");

                var assignments = new PlayerBuffAssignments();
                assignments.SetSpell("Ally", "Haste", true);
                var allyState = new FakeState();
                allyState.SpellMpCosts["Haste"] = 40;
                GameSnapshot allySnap = SchSnapshot(new short[0], 239, 1000, mainJob: 5);
                allySnap.PartyMembers = new List<PartyMemberState>
                {
                    new PartyMemberState { Name = "Ally", Active = true, CurrentHP = 1000, CurrentHPP = 100 },
                };
                var allyCands = new List<ActionCandidate>();
                var allyModule = new PlayerBuffModule(allyState, assignments);
                allyModule.AddCandidates(allySnap, new CurePleaseSettings(), allyCands);
                int held = allyCands.Count;
                allySnap.Player.MP = 240;
                allyModule.AddCandidates(allySnap, new CurePleaseSettings(), allyCands);
                Check(held == 0 && allyCands.Count == 1, "MPR8 per-player buffs keep the reserve too");
            }

            // --- SB: tier fallback never selects a disabled cure ---
            {
                var state = new FakeState();
                for (int i = 0; i < SpellBook.CureTierNames.Length; i++)
                {
                    state.SpellIds[SpellBook.CureTierNames[i]] = (ushort)(i + 1);
                }

                List<CureTierSettings> tiers = new CurePleaseSettings().Cures.Tiers;
                state.SpellRecasts[2] = 30; // Cure V is the matched tier for 1000 HP loss.
                tiers[2].Enabled = false; // Cure IV
                tiers[3].Enabled = false; // Cure III
                EliteAPI.ISpell spell = SpellBook.ResolveTier(
                    state, SpellBook.CureTierNames, tiers, 1000, 800, undercure: true, overcure: false);
                Check(spell != null && spell.Name[0] == "Cure II",
                    "SB1 undercure skips disabled tiers: " + (spell == null ? "null" : spell.Name[0]));

                for (int i = 0; i < tiers.Count; i++)
                {
                    tiers[i].Enabled = i == 1; // only the recast-blocked Cure V remains enabled
                }

                spell = SpellBook.ResolveTier(
                    state, SpellBook.CureTierNames, tiers, 1000, 800, undercure: true, overcure: true);
                Check(spell == null, "SB2 fallback returns null when every other tier is disabled");

                tiers[0].Enabled = true;
                spell = SpellBook.ResolveTier(
                    state, SpellBook.CureTierNames, tiers, 1000, 800, undercure: false, overcure: true);
                Check(spell != null && spell.Name[0] == "Cure VI",
                    "SB3 overcure selects an enabled higher tier");
            }

            // --- AOE1: Curaga requires enough injured members around the actual center ---
            {
                var state = new FakeState { NextDistanceBetween = 20f };
                state.DistancesBetween[(201, 202)] = 5f;
                PartyMemberState Hurt(string name, uint targetIndex) => new PartyMemberState
                {
                    Active = true, Name = name, Zone = 0, CurrentHP = 500, CurrentHPP = 50,
                    PartyIndex = 0, TargetIndex = targetIndex,
                };
                GameSnapshot snap = SchSnapshot(new short[0], mainJob: 3);
                snap.PartyMembers = new List<PartyMemberState>
                {
                    Hurt("P1", 201), Hurt("P2", 202), Hurt("P3", 203),
                };
                var settings = new CurePleaseSettings();
                settings.Curaga.RequiredMembers = 3;
                var module = new CuragaModule(state);
                var cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                Check(cands.Count == 0, "AOE1a three injured in casting range but not one AoE do not trigger Curaga");

                settings.Curaga.RequiredMembers = 2;
                cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                Check(cands.Count == 1 && cands[0].Category == ActionCategory.Curaga
                    && cands[0].TargetName != "P3" && cands[0].Description.Contains("+1 injured"),
                    "AOE1b Curaga retains a verified two-recipient center: "
                    + string.Join(",", cands.Select(c => c.Description)));
            }

            // --- AOE3: combined urgency and emergency clusters compete with single cures ---
            {
                var state = new FakeState { NextDistanceBetween = 5f };
                PartyMemberState Injured(string name, byte hpp, uint targetIndex) => new PartyMemberState
                {
                    Active = true, Name = name, Zone = 0, CurrentHP = 500, CurrentHPP = hpp,
                    PartyIndex = 0, TargetIndex = targetIndex,
                };
                GameSnapshot snap = SchSnapshot(new short[0], mainJob: 3);
                snap.PartyMembers = new List<PartyMemberState>
                {
                    Injured("P1", 50, 201), Injured("P2", 50, 202),
                };
                var settings = new CurePleaseSettings();
                settings.Curaga.RequiredMembers = 2;
                var cures = new CureModule(state);
                var curaga = new CuragaModule(state);
                var logs = new List<string>();
                curaga.Log += logs.Add;
                var cands = new List<ActionCandidate>();
                cures.AddCandidates(snap, settings, cands);
                curaga.AddCandidates(snap, settings, cands);
                ActionCandidate single = cands.Where(c => c.Category == ActionCategory.Cure).OrderByDescending(c => c.Score).First();
                ActionCandidate party = cands.Single(c => c.Category == ActionCategory.Curaga);
                Check(party.Score > single.Score
                        && PlActionPriority.SelectBest(settings, cands).Category == ActionCategory.Curaga
                        && !party.IsEmergency,
                    "AOE3a two equally injured members no longer starve Curaga behind a single cure");
                Check(logs.Any(l => l.Contains("2 injured in zone") && l.Contains("2 covered")
                        && l.Contains("score=80.0") && l.Contains("emergency=False")),
                    "AOE3b Curaga diagnostics expose cluster counts, score, and emergency state: "
                    + string.Join("|", logs));

                foreach (PartyMemberState member in snap.PartyMembers)
                {
                    member.CurrentHPP = 20;
                    member.CurrentHP = 200;
                }
                cands = new List<ActionCandidate>();
                cures.AddCandidates(snap, settings, cands);
                curaga.AddCandidates(snap, settings, cands);
                single = cands.Where(c => c.Category == ActionCategory.Cure).OrderByDescending(c => c.Score).First();
                party = cands.Single(c => c.Category == ActionCategory.Curaga);
                Check(single.IsEmergency && party.IsEmergency
                        && PlActionPriority.SelectBest(settings, cands).Category == ActionCategory.Curaga,
                    "AOE3c an emergency Curaga cluster competes with emergency single cures");

                snap.MonitoredName = "P1";
                snap.PartyMembers[0].CurrentHPP = 50;
                snap.PartyMembers[1].CurrentHPP = 50;
                cands = new List<ActionCandidate>();
                cures.AddCandidates(snap, settings, cands);
                curaga.AddCandidates(snap, settings, cands);
                single = cands.Single(c => c.Category == ActionCategory.Cure && c.TargetName == "P1");
                party = cands.Single(c => c.Category == ActionCategory.Curaga);
                Check(party.Score > single.Score
                        && PlActionPriority.SelectBest(settings, cands).Category == ActionCategory.Curaga,
                    "AOE3d a covered monitored member's priority keeps Curaga ahead of their single cure");
            }

            // --- AOE4: Curaga never starves a critical member or an urgent removal ---
            {
                PartyMemberState Member(string name, byte hpp, uint targetIndex, uint maxHp = 1500) => new PartyMemberState
                {
                    Active = true, Name = name, Zone = 0, CurrentHP = maxHp * hpp / 100, CurrentHPP = hpp,
                    PartyIndex = 0, TargetIndex = targetIndex,
                };
                List<ActionCandidate> Offer(FakeState state, CurePleaseSettings settings, GameSnapshot snap, bool withCures = true)
                {
                    var offered = new List<ActionCandidate>();
                    if (withCures)
                    {
                        new CureModule(state).AddCandidates(snap, settings, offered);
                    }
                    new CuragaModule(state).AddCandidates(snap, settings, offered);
                    return offered;
                }
                GameSnapshot Party(params PartyMemberState[] members)
                {
                    GameSnapshot s = SchSnapshot(new short[0], mainJob: 3);
                    s.PartyMembers = members.ToList();
                    return s;
                }
                var settings = new CurePleaseSettings();
                settings.Curaga.RequiredMembers = 2;
                string Show(List<ActionCandidate> c) => string.Join(" | ", c.Select(x => x.Description
                    + " " + x.Score.ToString("0.0") + (x.IsEmergency ? "!" : "")));

                // B stands between A (10%) and C; only B covers all three.
                var state4 = new FakeState { NextDistanceBetween = 5f };
                state4.DistancesBetween[(401, 403)] = 15f;
                state4.DistancesBetween[(403, 401)] = 15f;
                GameSnapshot line = Party(Member("A", 10, 401), Member("B", 70, 402), Member("C", 70, 403));
                var cands = Offer(state4, settings, line);
                ActionCandidate best = PlActionPriority.SelectBest(settings, cands);
                Check(best.Category == ActionCategory.Cure && best.TargetName == "A",
                    "AOE4a one critical member gets the single cure: " + Show(cands));
                cands = Offer(state4, settings, line, withCures: false);
                Check(cands.Count == 1 && cands[0].IsEmergency && cands[0].ActionName == "Curaga V",
                    "AOE4b the emergency tier is sized from the critical member: " + Show(cands));

                state4.SpellMpCosts["Curaga V"] = state4.SpellMpCosts["Curaga IV"] = 900; // PL has 800 MP
                GameSnapshot twoCritical = Party(Member("A", 10, 401), Member("B", 20, 402));
                cands = Offer(state4, settings, twoCritical);
                Check(cands.Any(c => c.Category == ActionCategory.Curaga && !c.IsEmergency)
                        && PlActionPriority.SelectBest(settings, cands).Category == ActionCategory.Cure,
                    "AOE4c an undersized Curaga does not compete as an emergency: " + Show(cands));

                // D is dying away from the cluster.
                var apart = new FakeState { NextDistanceBetween = 5f };
                foreach (int other in new[] { 401, 402, 403 })
                {
                    apart.DistancesBetween[(404, other)] = 15f;
                    apart.DistancesBetween[(other, 404)] = 15f;
                }
                cands = Offer(apart, settings, Party(Member("A", 24, 401), Member("B", 70, 402),
                    Member("C", 70, 403), Member("D", 5, 404)));
                Check(PlActionPriority.SelectBest(settings, cands).TargetName == "D",
                    "AOE4d lightly hurt members do not lift a cluster over a more critical outsider: " + Show(cands));

                var near = new FakeState { NextDistanceBetween = 5f };
                double cursna = settings.Priorities.DebuffWeight;
                GameSnapshot tank = Party(Enumerable.Range(0, 6).Select(i => Member("M" + i, 60, (uint)(401 + i))).ToArray());
                tank.MonitoredName = "M0";
                cands = Offer(near, settings, tank);
                Check(cands.Single(c => c.Category == ActionCategory.Curaga).Score < cursna,
                    "AOE4e a moderately hurt monitored cluster stays below Doom removal: " + Show(cands));

                cands = Offer(near, settings, Party(Enumerable.Range(0, 6)
                    .Select(i => Member("M" + i, (byte)(i == 0 ? 26 : 74), (uint)(401 + i))).ToArray()), withCures: false);
                Check(cands.Single().Score < cursna, "AOE4f a routine cluster stays below Doom removal: " + Show(cands));
                cands = Offer(near, settings, Party(Enumerable.Range(0, 6)
                    .Select(i => Member("M" + i, 74, (uint)(401 + i))).ToArray()), withCures: false);
                Check(cands.Single().Score < settings.Priorities.CureWeight * 0.74,
                    "AOE4g six scratches stay below a cure at 26% HP: " + Show(cands));
            }

            // --- AOE2: grouped removal leaves uncovered recipients as single-target casts ---
            {
                var state = new FakeState { NextDistanceBetween = 20f };
                state.DistancesBetween[(301, 302)] = 5f;
                state.Equipped[0] = 18993;
                GameSnapshot snap = Snapshot(new short[0]);
                snap.Player.MainJob = 3;
                snap.PartyMembers = new List<PartyMemberState>
                {
                    new PartyMemberState { Active = true, Name = "P1", Zone = 0, CurrentHP = 500, TargetIndex = 301 },
                    new PartyMemberState { Active = true, Name = "P2", Zone = 0, CurrentHP = 500, TargetIndex = 302 },
                    new PartyMemberState { Active = true, Name = "P3", Zone = 0, CurrentHP = 500, TargetIndex = 303 },
                };
                snap.PartyBuffs = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["P1"] = new short[] { 3 },
                    ["P2"] = new short[] { 3 },
                    ["P3"] = new short[] { 3 },
                };
                var module = new DebuffModule(state);
                var cands = new List<ActionCandidate>();
                module.AddCandidates(snap, new CurePleaseSettings(), cands);
                Check(cands.Count == 2
                    && cands.Count(c => c.Description.Contains("Yagrush")) == 1
                    && cands.Any(c => c.TargetName == "P3" && !c.Description.Contains("Yagrush")),
                    "AOE2 Yagrush groups only covered recipients and preserves the uncovered cast: "
                    + string.Join(",", cands.Select(c => c.Description)));
            }

            // --- SC9: addenda are ordinary stratagems — sub job SCH can use them ---
            {
                var module = new SchModule(new FakeState());
                var settings = SchSettingsOf(s => { s.LightArts = true; s.AddendumWhite = true; });

                var subbed = SchSnapshot(new short[] { 358 }, mainJob: 3); // Light Arts up, WHM/SCH
                subbed.Player.SubJob = 20;
                subbed.Player.SubJobLevel = 49;
                var cands = SchTick(module, subbed, settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Addendum: White",
                    "SC9 Addendum works from a sub job SCH: " + string.Join(",", cands.Select(c => c.ActionName)));
            }

            // (Party-wide Accession buff tests were removed with the party path —
            // Buff Upkeep is PL-only now; Accession returns with the Player Buffs page.)

            // --- DC1: Divine Caress precedes a removal ---
            {
                var module = new DebuffModule(new FakeState());
                var settings = new CurePleaseSettings(); // Doom removal enabled by default
                settings.Debuffs.UseDivineCaress = true;
                var snap = SchSnapshot(new short[] { (short)StatusEffect.Doom }, mainJob: 3);

                var cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                var dc = cands.Find(c => c.ActionName == "Divine Caress");
                var cursna = cands.Find(c => c.Category == ActionCategory.DebuffRemoval);
                Check(dc != null && cursna != null && dc.IsJobAbility && dc.Score > cursna.Score,
                    "DC1a Divine Caress offered above the removal: " + string.Join(",", cands.Select(c => c.ActionName)));

                cands = new List<ActionCandidate>();
                module.AddCandidates(SchSnapshot(new short[] { (short)StatusEffect.Doom, 453 }, mainJob: 3), settings, cands);
                Check(cands.Count == 1 && cands[0].Category == ActionCategory.DebuffRemoval,
                    "DC1b no Divine Caress while its buff is up");
            }

            // ================= DEBUFF REMOVAL V2 (legacy parity) =================

            // --- DB1: full Erase table, Mute never removable ---
            {
                Check(DebuffModule.KnownRemovals.Count == 46
                    && !DebuffModule.KnownRemovals.Any(r => r.Name == "Mute")
                    && !DebuffModule.KnownRemovals.Any(r => r.Name == "Amnesia") // unremovable since the SE change
                    && DebuffModule.KnownRemovals.Any(r => r.Name == "Helix" && r.Spell == "Erase")
                    && DebuffModule.KnownRemovals.Any(r => r.Name == "STR_Down" && r.Spell == "Erase")
                    && DebuffModule.KnownRemovals.Any(r => r.Name == "Evasion_Down" && r.Spell == "Erase")
                    && DebuffModule.KnownRemovals.Any(r => r.Name == "Magic_Def_Down" && r.Spell == "Erase")
                    && DebuffModule.KnownRemovals.Any(r => r.Name == "Sleep")
                    && DebuffModule.KnownRemovals.Any(r => r.Name == "Zombie" && r.Spell == "Sacrifice")
                    && !DebuffModule.KnownRemovals.Any(r => r.Name == "Curse2"),
                    "DB1a removal table covers legacy, no Mute, Zombie uses Sacrifice");

                var module = new DebuffModule(new FakeState());
                var settings = new CurePleaseSettings();
                settings.Debuffs.EnabledRemovals = new List<string> { "Helix" };

                var cands = new List<ActionCandidate>();
                module.AddCandidates(SchSnapshot(new short[] { 186 }, mainJob: 3), settings, cands);
                Check(cands.Count == 1 && cands[0].ActionName == "Erase",
                    "DB1b Helix -> Erase: " + string.Join(",", cands.Select(c => c.ActionName)));

                // An unchecked debuff produces nothing.
                module.AddCandidates(SchSnapshot(new short[] { 194 }, mainJob: 3), settings, cands = new List<ActionCandidate>());
                Check(cands.Count == 0, "DB1c unchecked Elegy not removed");

                settings.Debuffs.EnabledRemovals = new List<string> { "Evasion_Down", "Magic_Def_Down" };
                GameSnapshot party = SchSnapshot(new short[0], mainJob: 3);
                party.PartyMembers = new List<PartyMemberState>
                {
                    new PartyMemberState { Name = "Ally", Active = true, CurrentHP = 500, Zone = 0, TargetIndex = 100 },
                    new PartyMemberState { Name = "Other", Active = true, CurrentHP = 500, Zone = 0, TargetIndex = 101 },
                };
                party.PartyBuffs = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Ally"] = new short[] { (short)StatusEffect.Evasion_Down },
                    ["Other"] = new short[] { (short)StatusEffect.Magic_Def_Down },
                };
                module.AddCandidates(party, settings, cands = new List<ActionCandidate>());
                Check(cands.Count == 2 && cands.TrueForAll(c => c.ActionName == "Erase")
                    && cands.Exists(c => c.TargetName == "Ally") && cands.Exists(c => c.TargetName == "Other"),
                    "DB1d addon party debuffs produce per-member Erase candidates");

                party.PartyMembers = new List<PartyMemberState> { party.PartyMembers[0] };
                party.PartyBuffs = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Ally"] = new short[] { (short)StatusEffect.Evasion_Down },
                };
                var rangeState = new FakeState { NextEntityDistance = 30f };
                var rangeModule = new DebuffModule(rangeState);
                rangeModule.AddCandidates(party, settings, cands = new List<ActionCandidate>());
                Check(cands.Count == 0, "DB1e out-of-range removal is not offered");

                rangeState.NextEntityDistance = 5f;
                rangeModule.AddCandidates(party, settings, cands = new List<ActionCandidate>());
                Check(cands.Count == 1, "DB1f in-range removal is offered");
                rangeModule.OnActionExecuted(cands[0], Failed(cands[0], CastOutcome.NotStarted));
                rangeModule.AddCandidates(party, settings, cands = new List<ActionCandidate>());
                Check(cands.Count == 0, "DB1g failed removal has a transient retry window");
            }

            // --- DB1h: Mute and Silence stay distinct through every removal path ---
            {
                Check((short)StatusEffect.Silence == 6 && (short)StatusEffect.Mute == 29,
                    "DB1h1 Silence and Mute retain their distinct client status ids");

                var state = new FakeState();
                state.Owned.Add(4155); // Remedy
                state.Entities["Monitor"] = new EntityInfo { Index = 99, Name = "Monitor", Distance = 5f };
                state.Entities["Ally"] = new EntityInfo { Index = 100, Name = "Ally", Distance = 5f };
                var module = new DebuffModule(state);
                var settings = new CurePleaseSettings();
                settings.Debuffs.EnabledRemovals = DebuffModule.KnownRemovals.Select(r => r.Name)
                    .Concat(new[] { "Mute" }).ToList(); // Even a stale/imported Mute option must do nothing.
                settings.Debuffs.PlSilenceItemEnabled = true;
                settings.Debuffs.PlSilenceItem = "Remedy";
                settings.Debuffs.GroupRemovalMinCount = 0;

                var cands = new List<ActionCandidate>();
                module.AddCandidates(SchSnapshot(new short[] { (short)StatusEffect.Mute }, mainJob: 3), settings, cands);
                Check(cands.Count == 0,
                    "DB1h2 Muted PL produces no Silena, Remedy, or other removal: "
                    + string.Join(",", cands.Select(c => c.ActionName)));

                var observed = SchSnapshot(new short[0], mainJob: 3);
                observed.MonitoredName = "Monitor";
                observed.MonitoredBuffs = new short[] { (short)StatusEffect.Mute };
                observed.PartyMembers = new List<PartyMemberState>
                {
                    new PartyMemberState { Name = "Ally", Active = true, CurrentHP = 500, Zone = 0, TargetIndex = 100 },
                };
                observed.PartyBuffs = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Ally"] = new short[] { (short)StatusEffect.Mute },
                };
                module.AddCandidates(observed, settings, cands = new List<ActionCandidate>());
                Check(cands.Count == 0,
                    "DB1h3 Mute on monitored/party characters produces no removal candidate");

                module.AddCandidates(SchSnapshot(new short[] { (short)StatusEffect.Silence }, mainJob: 3), settings,
                    cands = new List<ActionCandidate>());
                Check(cands.Count == 1 && cands[0].ActionName == "Remedy"
                    && cands[0].RemovalBuff == StatusEffect.Silence,
                    "DB1h4 actual Silence still uses the configured PL item");

                observed.MonitoredBuffs = new short[] { (short)StatusEffect.Silence };
                observed.PartyBuffs = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Ally"] = new short[] { (short)StatusEffect.Silence },
                };
                module.AddCandidates(observed, settings, cands = new List<ActionCandidate>());
                Check(cands.Count == 2 && cands.TrueForAll(c => c.ActionName == "Silena"
                        && c.RemovalBuff == StatusEffect.Silence),
                    "DB1h5 actual Silence on monitored/party characters still uses Silena");
            }

            // --- DB1z: Zombie/ST20 requires Solace + Sacrifice, never Cursna ---
            {
                Check((short)StatusEffect.Curse2 == 20, "DB1z1 Zombie retains client status id 20");

                var state = new FakeState();
                var module = new DebuffModule(state);
                var settings = new CurePleaseSettings();
                settings.Debuffs.EnabledRemovals = new List<string> { "Zombie" };
                settings.Debuffs.GroupRemovalMinCount = 0;

                GameSnapshot ZombieSnap(short[] plBuffs)
                {
                    GameSnapshot snap = SchSnapshot(plBuffs, mainJob: 3);
                    snap.PartyMembers = new List<PartyMemberState>
                    {
                        new PartyMemberState { Name = "Ally", Active = true, CurrentHP = 500, Zone = 0, TargetIndex = 100 },
                    };
                    snap.PartyBuffs = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["Ally"] = new short[] { (short)StatusEffect.Curse2 },
                    };
                    return snap;
                }

                var cands = new List<ActionCandidate>();
                module.AddCandidates(ZombieSnap(new short[] { (short)StatusEffect.Afflatus_Solace }), settings, cands);
                Check(cands.Count == 1 && cands[0].ActionName == "Sacrifice" && cands[0].TargetName == "Ally"
                    && cands[0].RemovalBuff == StatusEffect.Curse2 && cands[0].Description.Contains("Zombie"),
                    "DB1z2 Zombie on an own-party member uses Sacrifice: "
                    + string.Join(",", cands.Select(c => c.Description)));

                cands = new List<ActionCandidate>();
                module.AddCandidates(SchSnapshot(new short[]
                {
                    (short)StatusEffect.Curse2, (short)StatusEffect.Afflatus_Solace,
                }, mainJob: 3), settings, cands);
                Check(cands.Count == 0, "DB1z3 Sacrifice is never attempted on the zombied PL");

                module = new DebuffModule(state);
                GameSnapshot waiting = ZombieSnap(new short[0]);
                module.AddCandidates(waiting, settings, cands = new List<ActionCandidate>());
                Check(cands.Count == 1 && cands[0].ActionName == "Afflatus Solace" && cands[0].IsJobAbility
                    && cands[0].PrepBuff == StatusEffect.Afflatus_Solace && cands[0].PrepForSpell == "Sacrifice",
                    "DB1z4 missing Solace preps the stance instead of casting Sacrifice");

                ActionCandidate solace = cands[0];
                module.OnActionExecuted(solace, Success(solace));
                module.AddCandidates(waiting, settings, cands = new List<ActionCandidate>());
                Check(cands.Count == 0, "DB1z5 Solace is not repeated during its verification window");

                waiting.Player.Buffs = new short[] { (short)StatusEffect.Afflatus_Solace };
                module.AddCandidates(waiting, settings, cands = new List<ActionCandidate>());
                Check(cands.Count == 1 && cands[0].ActionName == "Sacrifice",
                    "DB1z6 Sacrifice follows as soon as Solace is observed");

                GameSnapshot crossParty = ZombieSnap(new short[] { (short)StatusEffect.Afflatus_Solace });
                crossParty.PartyFromMonitored = true;
                module.AddCandidates(crossParty, settings, cands = new List<ActionCandidate>());
                Check(cands.Count == 0, "DB1z7 Sacrifice is not offered to another party through the monitor");

                var blockedState = new FakeState();
                blockedState.UnavailableAbilities.Add("Afflatus Solace");
                module = new DebuffModule(blockedState);
                module.AddCandidates(ZombieSnap(new short[0]), settings, cands = new List<ActionCandidate>());
                Check(cands.Count == 0, "DB1z8 unavailable Solace fails closed without a Sacrifice command");

                var whm = new WhmModule(state);
                var whmSettings = new CurePleaseSettings();
                whmSettings.Whm.Enabled = true;
                whmSettings.Whm.UseAfflatusMisery = true;
                whm.OnActionExecuted(solace, Success(solace));
                whm.AddCandidates(ZombieSnap(new short[0]), whmSettings, cands = new List<ActionCandidate>());
                Check(cands.Count == 0, "DB1z9 pending Solace cannot be overwritten by automatic Misery upkeep");

                var migrated = new CurePleaseSettings();
                migrated.Debuffs.EnabledRemovals = new List<string> { "Curse2" };
                new SettingsService().Adopt(migrated);
                Check(migrated.Debuffs.EnabledRemovals.Count == 1
                    && migrated.Debuffs.EnabledRemovals[0] == "Zombie",
                    "DB1z10 saved Curse2 options migrate to Zombie");

                var auditState = new FakeState();
                auditState.Unlearned.Add("any");
                auditState.UnavailableAbilities.Add("Afflatus Solace");
                var auditSettings = new CurePleaseSettings();
                auditSettings.Cures.Enabled = false;
                auditSettings.Curaga.Enabled = false;
                auditSettings.Debuffs.EnabledRemovals = new List<string> { "Zombie" };
                IReadOnlyList<string> issues = CapabilityAudit.FindIssues(
                    auditState, auditSettings, ZombieSnap(new short[0]).Player);
                Check(issues.Count == 2 && issues.Any(i => i.Contains("Sacrifice") && i.Contains("not learned"))
                    && issues.Any(i => i.Contains("Afflatus Solace") && i.Contains("not available")),
                    "DB1z11 capability audit covers both Sacrifice and its required Solace: "
                    + string.Join("|", issues));
            }

            // --- DB2: wake-sleep ---
            {
                var state = new FakeState();
                state.Entities["Ally"] = new EntityInfo { Index = 100, Name = "Ally", Distance = 5f };
                var module = new DebuffModule(state);
                var settings = new CurePleaseSettings(); // Sleep removal on by default
                settings.Debuffs.WakeSleepEnabled = true;

                var snap = SchSnapshot(new short[0], mainJob: 3);
                snap.MonitoredName = "Ally";
                snap.MonitoredBuffs = new short[] { (short)StatusEffect.Sleep2 };

                var cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                Check(cands.Count == 1 && cands[0].ActionName == "Curaga" && cands[0].TargetName == "Ally",
                    "DB2a sleeping monitored woken with Curaga: " + string.Join(",", cands.Select(c => c.ActionName + "->" + c.TargetName)));

                // Spell choice honored.
                settings.Debuffs.WakeSleepSpell = "Cure";
                cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                Check(cands.Count == 1 && cands[0].ActionName == "Cure",
                    "DB2b wake spell configurable: " + cands[0].ActionName);

                // Sleeping PL is never the target (a sleeping PL cannot cast).
                cands = new List<ActionCandidate>();
                module.AddCandidates(SchSnapshot(new short[] { (short)StatusEffect.Sleep }, mainJob: 3), settings, cands);
                Check(cands.Count == 0, "DB2c sleeping PL not woken");

                // Disabled -> nothing.
                settings.Debuffs.WakeSleepEnabled = false;
                cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                Check(cands.Count == 0, "DB2d wake-sleep off -> nothing");
            }

            // --- DB3: PL self-silence falls to items ---
            {
                var state = new FakeState();
                var module = new DebuffModule(state);
                var settings = new CurePleaseSettings();
                settings.Debuffs.PlSilenceItemEnabled = true;

                var silenced = SchSnapshot(new short[] { (short)StatusEffect.Silence }, mainJob: 3);

                // No Echo Drops owned -> nothing offered.
                var cands = new List<ActionCandidate>();
                module.AddCandidates(silenced, settings, cands);
                Check(cands.Count == 0, "DB3a no item candidate without the item in inventory");

                // Owned -> item candidate, no Silena self-cast.
                state.Owned.Add(4151); // Echo Drops
                cands = new List<ActionCandidate>();
                module.AddCandidates(silenced, settings, cands);
                Check(cands.Count == 1 && cands[0].Category == ActionCategory.Item
                    && cands[0].ActionName == "Echo Drops" && cands[0].TargetName == "<me>",
                    "DB3b Echo Drops offered for silenced PL: " + string.Join(",", cands.Select(c => c.Description)));

                // Item choice honored (Remedy).
                settings.Debuffs.PlSilenceItem = "Remedy";
                cands = new List<ActionCandidate>();
                module.AddCandidates(silenced, settings, cands);
                Check(cands.Count == 0, "DB3c Remedy chosen but not owned -> nothing");
                state.Owned.Add(4155);
                cands = new List<ActionCandidate>();
                module.AddCandidates(silenced, settings, cands);
                Check(cands.Count == 1 && cands[0].ActionName == "Remedy", "DB3d Remedy offered when owned");

                var logs = new List<string>();
                module.Log += logs.Add;
                ActionCandidate remedy = cands[0];
                CastResult remedyResult = Success(remedy);
                remedyResult.Recipients = new[] { "Self" };
                module.OnActionExecuted(remedy, remedyResult);
                cands = new List<ActionCandidate>();
                module.AddCandidates(silenced, settings, cands);
                Check(cands.Count == 0, "DB3e completed Remedy cannot repeat during item verification");
                ExpireRemovalVerification(module);
                cands = new List<ActionCandidate>();
                module.AddCandidates(silenced, settings, cands);
                Check(cands.Count == 0 && logs.Any(l => l.Contains("Silence") && l.Contains("Self")
                        && l.Contains("landing targets: Self")),
                    "DB3f persistent Silence logs and backs off instead of consuming another Remedy");
                ExpireRemovalVerification(module);
                cands = new List<ActionCandidate>();
                module.AddCandidates(silenced, settings, cands);
                Check(cands.Count == 1 && cands[0].ActionName == "Remedy",
                    "DB3g Remedy becomes eligible after verification and retry delays");
            }

            // --- DB3h: completed spells verify the targeted debuff before repeating ---
            {
                var state = new FakeState();
                var module = new DebuffModule(state);
                var settings = new CurePleaseSettings();
                settings.Debuffs.EnabledRemovals = new List<string> { "Plague" };
                var plagued = SchSnapshot(new short[] { (short)StatusEffect.Plague }, mainJob: 3);
                var logs = new List<string>();
                module.Log += logs.Add;

                var cands = new List<ActionCandidate>();
                module.AddCandidates(plagued, settings, cands);
                Check(cands.Count == 1 && cands[0].ActionName == "Viruna"
                    && cands[0].RemovalBuff == StatusEffect.Plague,
                    "DB3h1 Plague removal carries its verification status");
                CastResult result = Success(cands[0]);
                result.Recipients = new[] { "Self", "Ally" };
                module.OnActionExecuted(cands[0], result);
                cands = new List<ActionCandidate>();
                module.AddCandidates(plagued, settings, cands);
                Check(cands.Count == 0, "DB3h2 completed Viruna waits for a fresh debuff state");
                ExpireRemovalVerification(module);
                cands = new List<ActionCandidate>();
                module.AddCandidates(plagued, settings, cands);
                Check(cands.Count == 0 && logs.Any(l => l.Contains("Plague")
                        && l.Contains("Self,Ally") && l.Contains("retry delay 3s")),
                    "DB3h3 persistent Plague reports landing recipients and starts a bounded retry delay");
                ExpireRemovalVerification(module);
                cands = new List<ActionCandidate>();
                module.AddCandidates(plagued, settings, cands);
                Check(cands.Count == 1 && cands[0].ActionName == "Viruna",
                    "DB3h4 persistent debuff can retry after verification and backoff");
            }

            // --- DB3i: repeated persistent removals trigger a spell-wide aura circuit breaker ---
            {
                var module = new DebuffModule(new FakeState());
                var settings = new CurePleaseSettings();
                settings.Debuffs.EnabledRemovals = new List<string> { "Plague" };
                var plagued = SchSnapshot(new short[] { (short)StatusEffect.Plague }, mainJob: 3);
                var logs = new List<string>();
                module.Log += logs.Add;
                var cands = new List<ActionCandidate>();

                for (int attempt = 1; attempt <= 3; attempt++)
                {
                    cands = new List<ActionCandidate>();
                    module.AddCandidates(plagued, settings, cands);
                    if (cands.Count != 1)
                    {
                        Check(false, "DB3i precondition: Viruna unavailable before attempt " + attempt);
                        break;
                    }

                    module.OnActionExecuted(cands[0], Success(cands[0]));
                    ExpireRemovalVerification(module);
                    cands = new List<ActionCandidate>();
                    module.AddCandidates(plagued, settings, cands);
                    ExpireRemovalVerification(module);
                }

                Check(cands.Count == 0 && logs.Any(l => l.Contains("Viruna") && l.Contains("30s")
                        && l.Contains("aura suspected")),
                    "DB3i1 three distinct persistent Viruna attempts trigger 30-second suppression");
                ExpireAuraSuppression(module);
                cands = new List<ActionCandidate>();
                module.AddCandidates(plagued, settings, cands);
                Check(cands.Count == 1 && cands[0].ActionName == "Viruna",
                    "DB3i2 one probe is allowed after aura suppression expires");
            }

            // --- DB3j: an available PL cure suppresses routine Erase at the safety threshold ---
            {
                var module = new DebuffModule(new FakeState());
                var settings = new CurePleaseSettings();
                settings.Debuffs.EnabledRemovals = new List<string> { "Bio", "Poison" };
                settings.Cures.PlSafetyHpPercent = 60;
                GameSnapshot injured = SchSnapshot(new short[]
                {
                    (short)StatusEffect.Bio, (short)StatusEffect.Poison,
                }, mainJob: 3);
                injured.Player.HP = 600;
                injured.Player.HPMax = 1000;
                injured.Player.HPP = 60;
                var plCure = new ActionCandidate
                {
                    Category = ActionCategory.Cure, ActionName = "Cure IV", TargetName = injured.Player.Name,
                };
                var cands = new List<ActionCandidate> { plCure };
                module.AddCandidates(injured, settings, cands);
                Check(cands.Contains(plCure) && !cands.Any(c => c.ActionName == "Erase")
                        && cands.Any(c => c.ActionName == "Poisona"),
                    "DB3j1 PL safety defers Erase without blocking other removals");

                cands = new List<ActionCandidate>();
                module.AddCandidates(injured, settings, cands);
                Check(cands.Any(c => c.ActionName == "Erase"),
                    "DB3j2 safety gate does not fabricate or assume a PL cure");

                cands = new List<ActionCandidate>
                {
                    new ActionCandidate { Category = ActionCategory.Cure, ActionName = "Cure IV", TargetName = "Ally" },
                };
                module.AddCandidates(injured, settings, cands);
                Check(cands.Any(c => c.ActionName == "Erase"),
                    "DB3j3 another member's cure does not activate PL safety");

                settings.Cures.PlSafetyHpPercent = 59;
                cands = new List<ActionCandidate> { plCure };
                module.AddCandidates(injured, settings, cands);
                Check(cands.Any(c => c.ActionName == "Erase"),
                    "DB3j4 safety threshold is inclusive and configurable");
            }

            // --- DB4: PL doom item outranks Cursna ---
            {
                var state = new FakeState();
                var module = new DebuffModule(state);
                var settings = new CurePleaseSettings(); // Doom removal on by default
                settings.Debuffs.PlDoomItemEnabled = true;
                state.Owned.Add(4154); // Holy Water

                var doomed = SchSnapshot(new short[] { (short)StatusEffect.Doom }, mainJob: 3);
                var cands = new List<ActionCandidate>();
                module.AddCandidates(doomed, settings, cands);
                var item = cands.Find(c => c.Category == ActionCategory.Item);
                var cursna = cands.Find(c => c.ActionName == "Cursna");
                Check(item != null && item.ActionName == "Holy Water" && cursna != null && item.Score > cursna.Score,
                    "DB4a Holy Water outranks Cursna: " + string.Join(",", cands.Select(c => c.Description)));

                settings.Debuffs.PlDoomItem = "Hallowed Water";
                state.Owned.Add(5306);
                cands = new List<ActionCandidate>();
                module.AddCandidates(doomed, settings, cands);
                Check(cands.Exists(c => c.ActionName == "Hallowed Water"), "DB4b Hallowed Water honored");
            }

            // --- DB5: legacy import of the debuff options ---
            {
                string xml = "<MySettings>"
                    + "<plStrDown>true</plStrDown><monitoredHelix>true</monitoredHelix><naErase>true</naErase>"
                    + "<na_MndDown>true</na_MndDown><na_EvasionDown>true</na_EvasionDown>"
                    + "<na_MagicDefenseDown>true</na_MagicDefenseDown><na_MagicAttackDown>true</na_MagicAttackDown>"
                    + "<plCurse2>true</plCurse2>"
                    + "<wakeSleepEnabled>true</wakeSleepEnabled><wakeSleepSpell>2</wakeSleepSpell>"
                    + "<plSilenceItemEnabled>true</plSilenceItemEnabled><plSilenceItem>1</plSilenceItem>"
                    + "<plDoomEnabled>true</plDoomEnabled><plDoomitem>1</plDoomitem>"
                    + "<EnableAddOn>true</EnableAddOn>"
                    + "</MySettings>";
                string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "legacy_debuff_test.xml");
                System.IO.File.WriteAllText(path, xml);
                var result = LegacySettingsImporter.Import(path);
                Check(result.Settings.Debuffs.EnabledRemovals.Contains("STR_Down")
                    && result.Settings.Debuffs.EnabledRemovals.Contains("Helix")
                    && result.Settings.Debuffs.EnabledRemovals.Contains("MND_Down")
                    && result.Settings.Debuffs.EnabledRemovals.Contains("Evasion_Down")
                    && result.Settings.Debuffs.EnabledRemovals.Contains("Magic_Def_Down")
                    && result.Settings.Debuffs.EnabledRemovals.Contains("Magic_Atk_Down")
                    && result.Settings.Debuffs.EnabledRemovals.Contains("Sleep")
                    && result.Settings.Debuffs.EnabledRemovals.Contains("Zombie")
                    && !result.Settings.Debuffs.EnabledRemovals.Contains("Curse2")
                    && !result.Settings.Debuffs.EnabledRemovals.Contains("Bind"),
                    "DB5a removals honor na_* selections and migrate legacy Curse2 to Zombie");
                Check(result.Settings.Debuffs.WakeSleepEnabled
                    && result.Settings.Debuffs.WakeSleepSpell == "Curaga",
                    "DB5b wake-sleep mapped");
                Check(result.Settings.Debuffs.PlSilenceItemEnabled
                    && result.Settings.Debuffs.PlSilenceItem == "Echo Drops",
                    "DB5c silence item mapped");
                Check(result.Settings.Debuffs.PlDoomItemEnabled
                    && result.Settings.Debuffs.PlDoomItem == "Hallowed Water",
                    "DB5d doom item mapped");
                Check(result.Settings.Addon.Enabled
                    && !result.Warnings.Any(w => w.Contains("not ported")),
                    "DB5e addon party tracking enabled without a stale warning");
                Check(result.IgnoredCount == 0,
                    "DB5f import counters include fields processed after the main mappings");

                System.IO.File.WriteAllText(path, "<MySettings><naErase>false</naErase><na_Weight>true</na_Weight></MySettings>");
                result = LegacySettingsImporter.Import(path);
                Check(!result.Settings.Debuffs.EnabledRemovals.Contains("Weight"),
                    "DB5g na_* selection does not bypass a disabled naErase master");
                System.IO.File.Delete(path);
            }

            // --- LI1: legacy general/PL-buff parity and current-model gating ---
            {
                string xml = "<MySettings>"
                    + "<pauseOnZoneBox>true</pauseOnZoneBox><autoFollowName>Tank</autoFollowName>"
                    + "<autoFollowDistance>4.9</autoFollowDistance><autoFollow_Warning>true</autoFollow_Warning>"
                    + "<FFXIDefaultAutoFollow>true</FFXIDefaultAutoFollow>"
                    + "<Accession>true</Accession><Perpetuance>true</Perpetuance>"
                    + "<plReraise>true</plReraise><plReraise_Level>4</plReraise_Level>"
                    + "<plProtect>true</plProtect><autoProtect_Spell>3</autoProtect_Spell><autoProtect_Minutes>27.5</autoProtect_Minutes>"
                    + "<plProtectra>true</plProtectra><plProtectra_Level>5</plProtectra_Level>"
                    + "<plShell>false</plShell><autoShell_Spell>4</autoShell_Spell>"
                    + "<plShellra>true</plShellra><plShellra_Level>2</plShellra_Level><autoShellMinutes>26</autoShellMinutes>"
                    + "<plBlink>true</plBlink><blinkAccession>true</blinkAccession><blinkPerpetuance>true</blinkPerpetuance>"
                    + "<plPhalanx>true</plPhalanx><phalanxAccession>true</phalanxAccession><phalanxPerpetuance>true</phalanxPerpetuance>"
                    + "<plRefresh>true</plRefresh><plRefresh_Level>3</plRefresh_Level><refreshAccession>true</refreshAccession><refreshPerpetuance>true</refreshPerpetuance>"
                    + "<plRegen>true</plRegen><plRegen_Level>2</plRegen_Level><regenAccession>true</regenAccession><regenPerpetuance>true</regenPerpetuance><autoRegen_Minutes>4.5</autoRegen_Minutes>"
                    + "<plAdloquium>true</plAdloquium><adloquiumAccession>true</adloquiumAccession><adloquiumPerpetuance>true</adloquiumPerpetuance>"
                    + "<plStoneskin>true</plStoneskin><stoneskinAccession>true</stoneskinAccession><stoneskinPerpetuance>true</stoneskinPerpetuance>"
                    + "<plAquaveil>true</plAquaveil><aquaveilAccession>true</aquaveilAccession><aquaveilPerpetuance>true</aquaveilPerpetuance>"
                    + "<plBarElement>true</plBarElement><plBarElement_Spell>4</plBarElement_Spell><AOE_Barelemental>false</AOE_Barelemental>"
                    + "<barspellAccession>true</barspellAccession><barspellPerpetuance>true</barspellPerpetuance>"
                    + "<plBarStatus>true</plBarStatus><plBarStatus_Spell>1</plBarStatus_Spell><AOE_Barstatus>true</AOE_Barstatus>"
                    + "<barstatusAccession>true</barstatusAccession><barstatusPerpetuance>true</barstatusPerpetuance>"
                    + "<plGainBoost>true</plGainBoost><plGainBoost_Spell>13</plGainBoost_Spell>"
                    + "<plStormSpell>true</plStormSpell><plStormSpell_Spell>6</plStormSpell_Spell><stormspellAccession>true</stormspellAccession><stormspellPerpetuance>true</stormspellPerpetuance>"
                    + "<plHaste>true</plHaste><plHaste_Level>2</plHaste_Level><autoHasteMinutes>3.5</autoHasteMinutes>"
                    + "<plEnspell>true</plEnspell><plEnspell_Spell>6</plEnspell_Spell><enspellAccession>true</enspellAccession><enspellPerpetuance>true</enspellPerpetuance>"
                    + "<plAuspice>true</plAuspice><plTemper>true</plTemper>"
                    + "<Devotion>true</Devotion><DevotionTargetType>1</DevotionTargetType><DevotionTargetName>StaleName</DevotionTargetName>"
                    + "</MySettings>";
                string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "legacy_current_model_test.xml");
                System.IO.File.WriteAllText(path, xml);
                var imported = LegacySettingsImporter.Import(path);
                var s = imported.Settings;

                Check(s.General.PauseOnZone && s.General.FollowTargetName == "Tank"
                    && s.General.FollowDistance == 4 && s.General.FollowWarning && s.General.FollowUseNative,
                    "LI1a pause/follow settings map from legacy");
                Check(BuffEntryOf(s, "Reraise IV").Enabled && BuffEntryOf(s, "Protect IV").Enabled
                    && !BuffEntryOf(s, "Protectra V").Enabled && BuffEntryOf(s, "Shellra II").Enabled
                    && !BuffEntryOf(s, "Shell V").Enabled && BuffEntryOf(s, "Haste II").Enabled
                    && BuffEntryOf(s, "Regen II").Enabled && BuffEntryOf(s, "Refresh III").Enabled
                    && BuffEntryOf(s, "Barblizzard").Enabled && BuffEntryOf(s, "Barvira").Enabled
                    && BuffEntryOf(s, "Boost-CHR").Enabled && BuffEntryOf(s, "Voidstorm").Enabled
                    && BuffEntryOf(s, "Enfire II").Enabled && BuffEntryOf(s, "Auspice").Enabled,
                    "LI1b persisted PL enables, 0/1-based tiers, AoE bars, and single-over-ra resolution");
                Check(BuffEntryOf(s, "Protect IV").DurationMinutes == 27.5
                    && BuffEntryOf(s, "Shellra II").DurationMinutes == 26
                    && BuffEntryOf(s, "Regen II").DurationMinutes == 4.5
                    && BuffEntryOf(s, "Haste II").DurationMinutes == 3.5,
                    "LI1c durations land on the selected PL tiers");
                Check(BuffEntryOf(s, "Blink").UseAccession && BuffEntryOf(s, "Blink").UsePerpetuance
                    && BuffEntryOf(s, "Regen II").UseAccession && BuffEntryOf(s, "Regen II").UsePerpetuance
                    && BuffEntryOf(s, "Barblizzard").UseAccession && BuffEntryOf(s, "Barblizzard").UsePerpetuance
                    && !BuffEntryOf(s, "Barvira").UseAccession && BuffEntryOf(s, "Barvira").UsePerpetuance
                    && !BuffEntryOf(s, "Refresh III").UseAccession && !BuffEntryOf(s, "Refresh III").UsePerpetuance
                    && !BuffEntryOf(s, "Enfire II").UseAccession && !BuffEntryOf(s, "Enfire II").UsePerpetuance,
                    "LI1d stratagem masters and per-spell flags respect current compatibility");
                Check(s.Buffs.PriorityOrder.SequenceEqual(new[]
                    {
                        "Reraise IV", "Protect IV", "Blink", "Phalanx", "Refresh III", "Regen II",
                        "Adloquium", "Stoneskin", "Aquaveil", "Shellra II", "Barblizzard", "Barvira",
                        "Boost-CHR", "Voidstorm", "Haste II", "Enfire II", "Auspice",
                    }),
                    "LI1e imported PL priority matches legacy casting order: " + string.Join("|", s.Buffs.PriorityOrder));
                Check(s.Whm.DevotionTarget.Length == 0 && imported.Warnings.Any(w => w.Contains("Temper")),
                    "LI1f Devotion any-target ignores stale names and unsupported buffs warn");

                System.IO.File.WriteAllText(path, "<MySettings>"
                    + "<EnableGeoSpells>false</EnableGeoSpells><IndiSpell_Spell>10</IndiSpell_Spell><IndiWhenEngaged>false</IndiWhenEngaged>"
                    + "<EnableLuopanSpells>false</EnableLuopanSpells><GeoSpell_Spell>25</GeoSpell_Spell>"
                    + "<Entrust>true</Entrust><DevotionTargetType>0</DevotionTargetType><DevotionTargetName>Tank</DevotionTargetName>"
                    + "</MySettings>");
                imported = LegacySettingsImporter.Import(path);
                Check(!imported.Settings.Geo.IndiOnlyWhenEngaged
                    && imported.Settings.Geo.IndiSpell == "Indi-Fury" && imported.Settings.Geo.GeoSpell == "Geo-Frailty"
                    && imported.Settings.Geo.Enabled && imported.Settings.Geo.UseEntrust,
                    "LI1g disabled GEO sections retain selections and Entrust keeps the module active");
                Check(imported.Settings.Whm.DevotionTarget == "Tank",
                    "LI1h Devotion specific-target mode retains its name");
                System.IO.File.Delete(path);
            }

            // ================= GEO ENMITY ASSIST =================

            // --- GE0: catalog content and sub-job filtering ---
            {
                Check(EnmitySpellCatalog.For(false, 0).Contains("Cure")
                    && !EnmitySpellCatalog.For(false, 0).Contains("Stone"),
                    "GE0a player list: Cure in, nukes out");
                Check(EnmitySpellCatalog.For(true, 0).Contains("Dia")
                    && EnmitySpellCatalog.For(true, 0).Contains("Stone")   // GEO native
                    && !EnmitySpellCatalog.For(true, 0).Contains("Cure"),
                    "GE0b enemy list: Dia + GEO-native Stone in, Cure out");
                Check(!EnmitySpellCatalog.For(false, 4).Contains("Cure")   // BLM sub grants no cures
                    && EnmitySpellCatalog.For(false, 5).Contains("Cure"),  // RDM sub does
                    "GE0c sub-job filter on the player list");
                Check(EnmitySpellCatalog.For(true, 5).Contains("Diaga")    // RDM 15 sub
                    && !EnmitySpellCatalog.For(true, 5).Contains("Sleepga") // BLM 31 only
                    && EnmitySpellCatalog.For(true, 5).Contains("Stone"),   // GEO native survives any filter
                    "GE0d sub-job filter on the enemy list");
                Check(EnmitySpellCatalog.JobNames.Count == 23 && EnmitySpellCatalog.JobNames[0] == "Any"
                    && EnmitySpellCatalog.JobNames[5] == "RDM" && EnmitySpellCatalog.JobNames[21] == "GEO",
                    "GE0e JobNames index == Windower job id");
            }

            // --- GE1: correlated party-mode hate, placement, and spawn observation ---
            {
                var state = new FakeState();
                state.SpellValidTargets["Geo-Frailty"] = 32; // offensive luopon
                state.Entities["Ally"] = new EntityInfo { Index = 100, Name = "Ally", Status = 1, TargetIndex = 500 };
                state.EntitiesByIndex[500] = new EntityInfo { Index = 500, Name = "Lust Lydia", ServerId = 999, Status = 1 };

                var module = new GeoModule(state);
                var settings = GeoSettingsOf(s =>
                {
                    s.LuopanEnabled = true;
                    s.GeoSpell = "Geo-Frailty";
                    s.EnmityAssist = true;
                    s.EnmityPlayerName = "Ally";
                });
                var snap = GeoSnapshot(new short[0]);

                var cands = GeoTick(module, snap, settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Cure" && cands[0].TargetName == "Ally",
                    "GE1a assist precedes the bubble: " + string.Join(",", cands.Select(c => c.ActionName + "->" + c.TargetName)));
                GeoComplete(module, cands[0], Success(cands[0]));

                cands = GeoTick(module, snap, settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Geo-Frailty",
                    "GE1b bubble placed after the correlated assist: " + string.Join(",", cands.Select(c => c.ActionName)));
                GeoComplete(module, cands[0], Success(cands[0]));

                cands = GeoTick(module, snap, settings);
                Check(cands.Count == 0 && GeoPrivate<object>(module, "_pendingGeoSpawn") != null,
                    "GE1c spawn window suppresses a duplicate bubble and blind hate re-arm");
                snap.Pet = PetSnapshot.FromEntity(new EntityInfo
                {
                    Index = 100, ServerId = 4242, Name = "Luopan", HealthPercent = 100, Type = 2,
                });
                cands = GeoTick(module, snap, settings);
                Check(cands.Count == 0 && GeoPrivate<object>(module, "_pendingGeoSpawn") == null,
                    "GE1d observed new luopan reconciles the pending spawn");

                state.EntitiesByIndex[500] = new EntityInfo { Index = 500, Name = "Lust Lydia", ServerId = 1000, Status = 1 };
                cands = GeoTick(module, snap, settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Cure",
                    "GE1e new exact enemy ID triggers another assist: " + string.Join(",", cands.Select(c => c.ActionName)));
            }

            // --- GE2: enemy-mode assist casts on the enemy by name ---
            {
                var state = new FakeState();
                state.SpellValidTargets["Geo-Frailty"] = 32;
                state.Entities["Ally"] = new EntityInfo { Index = 100, Name = "Ally", Status = 1, TargetIndex = 500 };
                state.EntitiesByIndex[500] = new EntityInfo { Index = 500, Name = "Lust Lydia", ServerId = 999, Status = 1 };

                var module = new GeoModule(state);
                var settings = GeoSettingsOf(s =>
                {
                    s.LuopanEnabled = true;
                    s.GeoSpell = "Geo-Frailty";
                    s.EnmityAssist = true;
                    s.EnmityPlayerName = "Ally";
                    s.EnmityCastOnEnemy = true;
                    s.EnmitySpell = "Dia";
                });

                var cands = GeoTick(module, GeoSnapshot(new short[0]), settings);
                Check(cands.Count == 1 && cands[0].ActionName == "Dia" && cands[0].TargetName == "Lust Lydia",
                    "GE2 enemy mode targets the enemy by name: " + string.Join(",", cands.Select(c => c.ActionName + "->" + c.TargetName)));
            }

            // --- GE3: watcher not engaged / unknown -> no assist, bubble proceeds ---
            {
                var state = new FakeState();
                state.SpellValidTargets["Geo-Frailty"] = 32;
                state.Entities["Ally"] = new EntityInfo { Index = 100, Name = "Ally", Status = 0 }; // idle

                var module = new GeoModule(state);
                var settings = GeoSettingsOf(s =>
                {
                    s.LuopanEnabled = true;
                    s.GeoSpell = "Geo-Frailty";
                    s.EnmityAssist = true;
                    s.EnmityPlayerName = "Ally";
                });

                var cands = GeoTick(module, GeoSnapshot(new short[0]), settings);
                Check(cands.Count == 0,
                    "GE3 idle watcher fails closed instead of placing without hate: " + string.Join(",", cands.Select(c => c.ActionName)));
            }

            // --- GE4: beneficial bubble never triggers the assist ---
            {
                var state = new FakeState();
                state.Entities["Ally"] = new EntityInfo { Index = 100, Name = "Ally", Status = 1, TargetIndex = 500 };
                state.EntitiesByIndex[500] = new EntityInfo { Index = 500, Name = "Lust Lydia", ServerId = 999, Status = 1 };

                var module = new GeoModule(state);
                var settings = GeoSettingsOf(s =>
                {
                    s.LuopanEnabled = true;
                    s.GeoSpell = "Geo-Regen"; // targets default to 5 (party) in FakeState
                    s.EnmityAssist = true;
                    s.EnmityPlayerName = "Ally";
                });

                var cands = GeoTick(module, GeoSnapshot(new short[0]), settings);
                Check(cands.TrueForAll(c => c.ActionName != "Cure") && cands.Exists(c => c.ActionName == "Geo-Regen"),
                    "GE4 beneficial luopan skips the assist: " + string.Join(",", cands.Select(c => c.ActionName)));
            }

            // --- GE5: legacy import of the hate establisher ---
            {
                string xml = "<MySettings>"
                    + "<autoTarget>true</autoTarget><autoTarget_Target>Ally</autoTarget_Target>"
                    + "<autoTargetSpell>Cure II</autoTargetSpell><Hate_SpellType>1</Hate_SpellType>"
                    + "</MySettings>";
                string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "legacy_geo_enmity_test.xml");
                System.IO.File.WriteAllText(path, xml);
                var result = LegacySettingsImporter.Import(path);
                Check(result.Settings.Geo.EnmityAssist
                    && result.Settings.Geo.EnmityPlayerName == "Ally"
                    && result.Settings.Geo.EnmitySpell == "Cure II"
                    && !result.Settings.Geo.EnmityCastOnEnemy,
                    "GE5a party-based hate establisher mapped");

                System.IO.File.WriteAllText(path, "<MySettings><autoTarget>true</autoTarget>"
                    + "<autoTarget_Target></autoTarget_Target><Hate_SpellType>0</Hate_SpellType></MySettings>");
                result = LegacySettingsImporter.Import(path);
                Check(result.Settings.Geo.EnmityAssist && result.Settings.Geo.EnmityCastOnEnemy,
                    "GE5b enemy-based mode mapped (target-switching replaced by name targeting)");
                System.IO.File.Delete(path);
            }

            // --- GE6: EngagedTargetName accepts a delimited list; the ENGAGED one is targeted ---
            {
                var state = new FakeState();
                state.SpellValidTargets["Geo-Frailty"] = 32;
                state.Entities["Alpha"] = new EntityInfo { Index = 400, Name = "Alpha", Status = 0 }; // idle
                state.Entities["Lust Lydia"] = new EntityInfo { Index = 500, Name = "Lust Lydia", Status = 1 }; // engaged

                var module = new GeoModule(state);
                var settings = GeoSettingsOf(s =>
                {
                    s.LuopanEnabled = true;
                    s.GeoSpell = "Geo-Frailty";
                    s.EngagedTargetName = "Alpha; Lust Lydia";
                    s.LuopanOnlyWhenEngaged = true;
                });

                var cands = GeoTick(module, GeoSnapshot(new short[0]), settings);
                Check(cands.Count == 1 && cands[0].TargetName == "Lust Lydia",
                    "GE6a engaged enemy from the list is targeted: " + string.Join(",", cands.Select(c => c.ActionName + "->" + c.TargetName)));

                // Single name (no delimiter) still works; idle -> no placement.
                settings.Geo.EngagedTargetName = "Alpha";
                cands = GeoTick(module, GeoSnapshot(new short[0]), settings);
                Check(cands.Count == 0, "GE6b single idle enemy: nothing offered");

                // New lines are delimiters too.
                settings.Geo.EngagedTargetName = "Alpha\nLust Lydia";
                cands = GeoTick(module, GeoSnapshot(new short[0]), settings);
                Check(cands.Count == 1 && cands[0].TargetName == "Lust Lydia",
                    "GE6c new-line delimiter: " + string.Join(",", cands.Select(c => c.ActionName + "->" + c.TargetName)));
            }

            // --- PR1: Priorities page edit model name-list splitting ---
            {
                var priorities = new PrioritySettings();
                var model = new PrioritiesEditModel(priorities);
                model.HighPriorityNames = "Alpha\nBeta\r\n alpha \n\n";
                Check(priorities.HighPriorityMembers.Count == 2
                    && priorities.HighPriorityMembers[0] == "Alpha"
                    && priorities.HighPriorityMembers[1] == "Beta",
                    "PR1a names split/trimmed/deduped: " + string.Join(",", priorities.HighPriorityMembers));

                priorities.HighPriorityMembers = new List<string> { "Zed", "Yuna" };
                Check(model.HighPriorityNames == "Zed" + Environment.NewLine + "Yuna",
                    "PR1b names join back to multi-line text: " + model.HighPriorityNames.Replace(Environment.NewLine, "|"));

                model.HighPriorityNames = null;
                Check(priorities.HighPriorityMembers.Count == 0, "PR1c null clears the list");
            }

            // --- AL1/AL2: alliance cures reach other parties; Curaga stays own-party ---
            {
                PartyMemberState Hurt(string name, byte hpp, byte partyIndex) => new PartyMemberState
                {
                    Active = true, Name = name, Zone = 0, CurrentHP = 1000, CurrentHPP = hpp,
                    TargetIndex = 42, MemberNumber = (byte)(partyIndex * 6), PartyIndex = partyIndex,
                };

                var cure = new CureModule(new FakeState());
                var curaga = new CuragaModule(new FakeState());
                var settings = new CurePleaseSettings();

                var snap = SchSnapshot(new short[0], mainJob: 3); // WHM
                snap.PartyMembers = new List<PartyMemberState> { Hurt("Ally", 50, 1) }; // alliance party 1
                var cands = new List<ActionCandidate>();
                cure.AddCandidates(snap, settings, cands);
                Check(cands.Any(c => c.Category == ActionCategory.Cure && c.TargetName == "Ally"),
                    "AL1a alliance member is a cure candidate by default");

                settings.Cures.CureAllianceEnabled = false;
                cands = new List<ActionCandidate>();
                cure.AddCandidates(snap, settings, cands);
                Check(!cands.Any(c => c.TargetName == "Ally"),
                    "AL1b CureAllianceEnabled=false suppresses alliance cures");
                settings.Cures.CureAllianceEnabled = true;

                // Curaga: 3 injured alliance members must NOT trigger it...
                snap.PartyMembers = new List<PartyMemberState> { Hurt("A1", 50, 1), Hurt("A2", 50, 2), Hurt("A3", 50, 2) };
                cands = new List<ActionCandidate>();
                curaga.AddCandidates(snap, settings, cands);
                Check(!cands.Any(c => c.Category == ActionCategory.Curaga),
                    "AL2a alliance-only injured never trigger Curaga: " + string.Join(",", cands.Select(c => c.ActionName)));

                // ...but 3 injured own-party members do.
                snap.PartyMembers = new List<PartyMemberState> { Hurt("P1", 50, 0), Hurt("P2", 50, 0), Hurt("P3", 50, 0) };
                cands = new List<ActionCandidate>();
                curaga.AddCandidates(snap, settings, cands);
                Check(cands.Any(c => c.Category == ActionCategory.Curaga),
                    "AL2b three injured own-party members trigger Curaga");

                Check(new CurePleaseSettings().Cures.Enabled, "HEAL1 healing master defaults on");
                settings.Cures.Enabled = false;
                settings.Cures.UseMajesty = true;
                settings.Cures.UseDivineSeal = true;
                settings.Curaga.UseAccession = true;
                settings.Sch.UseRapture = true;
                settings.Debuffs.GroupRemovalUseAccession = false;
                settings.Debuffs.GroupRemovalUseDivineSeal = false;
                cands = new List<ActionCandidate>();
                cure.AddCandidates(snap, settings, cands);
                curaga.AddCandidates(snap, settings, cands);
                Check(cands.Count == 0, "HEAL2 healing master suppresses cures, Curaga, and cure prep abilities");
                Check(CapabilityAudit.FindIssues(new FakeState(), settings, snap.Player).Count == 0,
                    "HEAL3 disabled healing adds no unavailable-action audit entries");
                HashSet<string> selected = PlActionPriority.SelectedAbilities(settings);
                Check(!selected.Contains("Divine Seal") && !selected.Contains("Majesty")
                      && !selected.Contains("Accession") && !selected.Contains("Rapture"),
                    "HEAL4 disabled healing removes its dependent abilities from PL priority");
            }

            // --- CURSELF: direct PL HP/HPP/max-HP override stale party-slot data ---
            {
                GameSnapshot SelfSnap(uint hp, uint hpp, uint hpMax, byte partyHpp)
                {
                    GameSnapshot s = Snapshot(new short[0]);
                    s.Player.MainJob = 3;
                    s.Player.HP = hp;
                    s.Player.HPP = hpp;
                    s.Player.HPMax = hpMax;
                    s.PartyMembers = new List<PartyMemberState>
                    {
                        new PartyMemberState
                        {
                            Active = true, Name = s.Player.Name, CurrentHP = hp, CurrentHPP = partyHpp,
                            Zone = 0, PartyIndex = 0, TargetIndex = 42,
                        },
                    };
                    return s;
                }

                var module = new CureModule(new FakeState());
                var settings = new CurePleaseSettings();
                var cands = new List<ActionCandidate>();
                module.AddCandidates(SelfSnap(1500, 75, 2000, 100), settings, cands);
                Check(cands.Count == 1 && cands[0].TargetName == "Self" && cands[0].ActionName == "Cure III",
                    "CURSELF1 in-party PL cures self using direct HP and actual 500 HP loss: "
                    + string.Join(",", cands.Select(c => c.ActionName)));

                cands = new List<ActionCandidate>();
                module.AddCandidates(SelfSnap(1900, 95, 2000, 60), settings, cands);
                Check(!cands.Any(c => c.Category == ActionCategory.Cure),
                    "CURSELF2 recovered PL does not cure-spam from a stale lower party-slot HPP");

                var partyModule = new CuragaModule(new FakeState());
                var partySettings = new CurePleaseSettings();
                partySettings.Curaga.Enabled = true;
                partySettings.Curaga.RequiredMembers = 2;
                GameSnapshot partySnap = SelfSnap(1000, 50, 2000, 100);
                partySnap.PartyMembers = new List<PartyMemberState>(partySnap.PartyMembers)
                {
                    new PartyMemberState
                    {
                        Active = true, Name = "Ally", CurrentHP = 500, CurrentHPP = 50,
                        Zone = 0, PartyIndex = 0, TargetIndex = 43,
                    },
                };
                cands = new List<ActionCandidate>();
                partyModule.AddCandidates(partySnap, partySettings, cands);
                Check(cands.Any(c => c.Category == ActionCategory.Curaga && c.TargetName == "Self"),
                    "CURSELF3 Curaga counts direct PL injury even when the self party slot says full HP");

                var gearState = new FakeState();
                var gearModule = new CureModule(gearState);
                var gearLogs = new List<string>();
                gearModule.Log += gearLogs.Add;
                cands = new List<ActionCandidate>();
                gearModule.AddCandidates(SelfSnap(1500, 75, 2000, 75), settings, cands);
                Check(cands.Count == 1 && cands[0].ActionName == "Cure III",
                    "CURSELF4a initial 500 HP loss selects Cure III");
                gearState.NextSnapshot = SelfSnap(1588, 79, 2000, 79);
                CastResult gearResult = Success(cands[0]);
                gearResult.MinimumObservedHpMax = 1588;
                gearModule.OnActionExecuted(cands[0], gearResult);
                cands = new List<ActionCandidate>();
                gearModule.AddCandidates(SelfSnap(1588, 79, 2000, 79), settings, cands);
                Check(!cands.Any(c => c.Category == ActionCategory.Cure)
                    && gearLogs.Any(l => l.Contains("88 HP") && l.Contains("500 HP")),
                    "CURSELF4b an 88 HP gain against a 500 HP deficit suppresses an immediate repeat: "
                    + string.Join("|", gearLogs));

                string skip = gearModule.SelfCureSkipReason(SelfSnap(1538, 77, 2000, 77).Player, settings);
                Check(skip != null && skip.Contains("waiting for 50 more damage"),
                    "CURSELF4b1 the withheld self-cure reports the damage still required: " + skip);
                Check(gearModule.SelfCureSkipReason(SelfSnap(1588, 10, 2000, 10).Player, settings) == null,
                    "CURSELF4b1b an emergency never reports a deliberate skip");

                cands = new List<ActionCandidate>();
                gearModule.AddCandidates(SelfSnap(1588, 10, 2000, 10), settings, cands);
                Check(cands.Any(c => c.Category == ActionCategory.Cure && c.IsEmergency),
                    "CURSELF4b2 emergency self-cures bypass the gear-cap guard");

                cands = new List<ActionCandidate>();
                gearModule.AddCandidates(SelfSnap(1538, 77, 2000, 77), settings, cands);
                Check(!cands.Any(c => c.Category == ActionCategory.Cure),
                    "CURSELF4c1 50 chip damage does not re-enable a low-progress self-cure");
                cands = new List<ActionCandidate>();
                gearModule.AddCandidates(SelfSnap(1450, 72, 2000, 72), settings, cands);
                Check(cands.Count == 1 && cands[0].ActionName == "Cure"
                    && cands[0].Description.Contains("~138 missing")
                    && gearLogs.Any(l => l.Contains("138 additional damage") && l.Contains("required 100")),
                    "CURSELF4c2 the next cure uses the learned healing-set deficit instead of idle max HP");
                Check(gearModule.SelfCureSkipReason(SelfSnap(1450, 72, 2000, 72).Player, settings) == null,
                    "CURSELF4c3 a castable self-cure reports no skip reason");
                skip = gearModule.SelfCureSkipReason(SelfSnap(1580, 79, 2000, 79).Player, settings);
                Check(skip != null && skip.Contains("only about 8 HP") && skip.Contains("1588"),
                    "CURSELF4c4 a gear-capped deficit reports the healing-set max HP: " + skip);

                // The engine reports the deliberate skip instead of listing every tier as ready.
                var skipState = new FakeState();
                var skipService = new SettingsService();
                skipService.Current.General.TickIntervalMs = 50;
                var skipEngine = new Engine(skipState, new CastingService(skipState), skipService);
                skipEngine.RegisterModule(new CureModule(skipState));
                var skipLogs = new List<string>();
                skipEngine.Log += skipLogs.Add;
                skipState.NextSnapshot = SelfSnap(5, 50, 10, 50);
                skipEngine.Start();
                Check(SpinUntil(() => skipLogs.ToArray().Any(l => l != null && l.Contains("PL self-cure skipped")), 1500)
                    && !skipLogs.ToArray().Any(l => l != null && l.Contains("none is eligible")),
                    "CURSELF4c5 the engine log gives the skip reason: " + string.Join("|", skipLogs.ToArray()));
                skipEngine.StopAsync().GetAwaiter().GetResult();

                var normalState = new FakeState();
                var normalModule = new CureModule(normalState);
                cands = new List<ActionCandidate>();
                normalModule.AddCandidates(SelfSnap(1000, 50, 2000, 50), settings, cands);
                normalState.NextSnapshot = SelfSnap(1500, 75, 2000, 75);
                normalModule.OnActionExecuted(cands[0], Success(cands[0]));
                cands = new List<ActionCandidate>();
                normalModule.AddCandidates(SelfSnap(1500, 75, 2000, 75), settings, cands);
                Check(cands.Count == 1 && cands[0].ActionName == "Cure III",
                    "CURSELF4d a normal partial cure does not arm the gear-cap guard");

                // --- CURSELF5: the PL's HP updates later than the cast finishes ---
                DateTime now = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                var lateLogs = new List<string>();
                CureModule CuredButNotVisible(uint hpAtFinish)
                {
                    lateLogs.Clear();
                    var lateState = new FakeState();
                    var late = new CureModule(lateState, () => now);
                    late.Log += lateLogs.Add;
                    var offered = new List<ActionCandidate>();
                    late.AddCandidates(SelfSnap(1000, 50, 2000, 50), settings, offered);
                    lateState.NextSnapshot = SelfSnap(hpAtFinish, hpAtFinish / 20, 2000, 50);
                    CastResult lateResult = Success(offered[0]);
                    lateResult.MinimumObservedHpMax = 1900;
                    late.OnActionExecuted(offered[0], lateResult);
                    return late;
                }

                bool CuresAt(CureModule late, uint hp, uint hpp)
                {
                    var offered = new List<ActionCandidate>();
                    late.AddCandidates(SelfSnap(hp, hpp, 2000, 50), settings, offered);
                    return offered.Any(c => c.Category == ActionCategory.Cure);
                }

                CureModule lateModule = CuredButNotVisible(1000);
                Check(lateModule.IsSelfCureSettling && !CuresAt(lateModule, 1000, 50) && lateLogs.Count == 0,
                    "CURSELF5a an unseen cure result is neither judged nor repeated");
                now += TimeSpan.FromMilliseconds(600);
                Check(CuresAt(lateModule, 1500, 75) && lateLogs.Count == 0,
                    "CURSELF5b a late HP update counts as a good cure and the next one is free");

                lateModule = CuredButNotVisible(1000);
                now += TimeSpan.FromMilliseconds(600);
                Check(CuresAt(lateModule, 1000, 20), "CURSELF5c an emergency cure does not wait for the HP update");

                lateModule = CuredButNotVisible(1000);
                now += TimeSpan.FromMilliseconds(600);
                Check(CuresAt(lateModule, 850, 42) && lateLogs.Count == 0,
                    "CURSELF5d new damage ends the wait at once");

                lateModule = CuredButNotVisible(1000);
                now += TimeSpan.FromMilliseconds(600);
                bool early = CuresAt(lateModule, 1080, 54);
                now += TimeSpan.FromMilliseconds(1500);
                Check(!early && !CuresAt(lateModule, 1050, 52)
                    && lateLogs.Count == 1 && lateLogs[0].Contains("restored 80 HP"),
                    "CURSELF5e a cure that did little is judged by the best HP seen: " + string.Join("|", lateLogs));
                Check(CuresAt(lateModule, 980, 49), "CURSELF5f the required damage counts from that HP");

                lateModule = CuredButNotVisible(700);
                now += TimeSpan.FromMilliseconds(600);
                Check(CuresAt(lateModule, 1250, 62) && lateLogs.Count == 0,
                    "CURSELF5g damage taken during the cast does not count against the cure");
            }

            // --- AC: cure-side Accession (CuragaModule) ---
            {
                PartyMemberState Hurt(string name, byte hpp) => new PartyMemberState
                {
                    Active = true, Name = name, Zone = 0, CurrentHP = 1000, CurrentHPP = hpp, TargetIndex = 42,
                };

                // SCH main 99, 3 injured own-party members (Light Arts = 358, Accession = 366).
                GameSnapshot AcSnap(short[] buffs, byte mainJob = 20)
                {
                    GameSnapshot s = SchSnapshot(buffs, mainJob: mainJob);
                    s.PartyMembers = new List<PartyMemberState> { Hurt("P1", 50), Hurt("P2", 50), Hurt("P3", 50) };
                    return s;
                }

                CurePleaseSettings AcSettings()
                {
                    var s = new CurePleaseSettings();
                    s.Curaga.UseAccession = true;
                    return s;
                }

                // AC1: default off -> native Curaga, no Accession even on SCH
                {
                    var module = new CuragaModule(new FakeState());
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(AcSnap(new short[] { 358 }), new CurePleaseSettings(), cands);
                    Check(cands.Exists(c => c.Category == ActionCategory.Curaga)
                        && !cands.Exists(c => c.ActionName == "Accession"),
                        "AC1 default off: native Curaga, no Accession");
                }

                // AC2: Light Arts + charges -> Accession JA only (cure held until the buff lands)
                {
                    var module = new CuragaModule(new FakeState());
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(AcSnap(new short[] { 358 }), AcSettings(), cands);
                    ActionCandidate accession = cands.Find(c => c.ActionName == "Accession");
                    Check(cands.Count == 1 && accession != null && accession.IsJobAbility
                        && accession.TargetName == "<me>",
                        "AC2 Accession prepped, cure held: " + string.Join(",", cands.Select(c => c.ActionName)));
                }

                // AC3: Accession up -> accessioned Cure IV on the center (loss 1000 caps at IV)
                {
                    var module = new CuragaModule(new FakeState());
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(AcSnap(new short[] { 358, 366 }), AcSettings(), cands);
                    Check(cands.Count == 1 && cands[0].ActionName == "Cure IV"
                        && cands[0].Category == ActionCategory.Curaga
                        && cands[0].Description.Contains("Accession"),
                        "AC3 Accession up -> Cure IV as the party heal: "
                        + string.Join(",", cands.Select(c => c.ActionName)));

                    GameSnapshot emergency = AcSnap(new short[] { 358, 366 });
                    emergency.PartyMembers[0].CurrentHPP = 20;
                    cands = new List<ActionCandidate>();
                    module.AddCandidates(emergency, AcSettings(), cands);
                    Check(cands.Count == 1 && cands[0].IsEmergency,
                        "AC3b an Accession party cure retains the cluster's emergency state");
                }

                // AC3c-e: Accession prep yields to direct heals and to a blocked follow-up
                {
                    var state = new FakeState();
                    CurePleaseSettings settings = AcSettings();
                    settings.Curaga.RequiredMembers = 2;
                    GameSnapshot dying = AcSnap(new short[] { 358 });
                    dying.PartyMembers = new List<PartyMemberState> { Hurt("P1", 20), Hurt("P2", 20) };
                    var cands = new List<ActionCandidate>();
                    new CureModule(state).AddCandidates(dying, settings, cands);
                    new CuragaModule(state).AddCandidates(dying, settings, cands);
                    ActionCandidate prep = cands.Single(c => c.ActionName == "Accession");
                    ActionCandidate best = PlActionPriority.SelectBest(settings, cands);
                    Check(!prep.IsEmergency && best.IsEmergency && !best.IsJobAbility,
                        "AC3c a direct emergency heal precedes Accession prep: " + best.Description);

                    var pendingModule = new CuragaModule(state);
                    pendingModule.OnActionExecuted(prep, new CastResult());
                    List<ActionCandidate> WhilePending(byte hpp)
                    {
                        dying.PartyMembers = new List<PartyMemberState> { Hurt("P1", hpp), Hurt("P2", hpp) };
                        var offered = new List<ActionCandidate>();
                        pendingModule.AddCandidates(dying, settings, offered);
                        return offered;
                    }
                    Check(WhilePending(50).Count == 0, "AC3f a routine party heal waits for a pending Accession");
                    List<ActionCandidate> urgent = WhilePending(20);
                    Check(urgent.Count == 1 && urgent[0].IsEmergency && urgent[0].ActionName.StartsWith("Curaga"),
                        "AC3g an emergency cluster gets native Curaga while Accession is pending");
                    state.SpellMpCosts["Curaga V"] = state.SpellMpCosts["Curaga IV"] = state.SpellMpCosts["Curaga III"]
                        = state.SpellMpCosts["Curaga II"] = 9000;
                    Check(WhilePending(20).Count == 0, "AC3h an undersized Curaga still waits for a pending Accession");
                    state.SpellMpCosts.Clear();
                    dying.PartyMembers = new List<PartyMemberState> { Hurt("P1", 20), Hurt("P2", 20) };

                    foreach (bool silenced in new[] { true, false })
                    {
                        var engineState = new FakeState();
                        var service = new SettingsService();
                        service.Current.General.TickIntervalMs = 50;
                        service.Current.Curaga.UseAccession = true;
                        service.Current.Curaga.RequiredMembers = 2;
                        var engine = new Engine(engineState, new CastingService(engineState), service);
                        var curaga = new CuragaModule(engineState);
                        var probe = new StubModule();
                        engine.RegisterModule(curaga);
                        engine.RegisterModule(probe);
                        int ticks = 0;
                        engine.SnapshotReady += _ => System.Threading.Interlocked.Increment(ref ticks);
                        engineState.NextSnapshot = AcSnap(silenced
                            ? new short[] { 358, (short)StatusEffect.Silence }
                            : new short[] { 358 });
                        engine.Start();
                        bool dispatched = SpinUntil(() => probe.DispatchCount > 0 || silenced && ticks >= 5, 1500)
                            && probe.DispatchCount > 0;
                        engine.StopAsync().GetAwaiter().GetResult();
                        Check(dispatched != silenced && (!silenced || ticks >= 5),
                            "AC3d Accession prep is " + (silenced ? "held while silenced" : "dispatched normally"));
                    }

                    DateTime now = DateTime.UtcNow;
                    var breaker = new SpellCircuitBreaker(() => now);
                    var cure = new ActionCandidate { Category = ActionCategory.Cure, ActionName = "Cure", TargetName = "P1" };
                    for (int i = 0; i < 3; i++)
                    {
                        breaker.Observe(dying, cure, new CastResult { Outcome = CastOutcome.Unknown });
                    }
                    var otherPrep = new ActionCandidate { IsJobAbility = true, TargetName = "<me>", PrepForTarget = "P2" };
                    var blockedPrep = new ActionCandidate { IsJobAbility = true, TargetName = "<me>", PrepForTarget = "P1" };
                    var preps = new List<ActionCandidate> { otherPrep, blockedPrep };
                    breaker.FilterCandidates(dying, preps);
                    bool quarantineOk = preps.Count == 1 && preps[0] == otherPrep;
                    breaker.Observe(dying, cure, new CastResult { Outcome = CastOutcome.SendFailed });
                    breaker.FilterCandidates(dying, preps);
                    Check(quarantineOk && preps.Count == 0,
                        "AC3e quarantine and spell suspension also hold the dependent prep");
                }

                // AC4: no stratagem charges -> native Curaga fallback
                {
                    var state = new FakeState { NextStratagemRecast = 240 }; // 0 charges
                    var module = new CuragaModule(state);
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(AcSnap(new short[] { 358 }), AcSettings(), cands);
                    Check(cands.Exists(c => c.Category == ActionCategory.Curaga)
                        && !cands.Exists(c => c.ActionName == "Accession"),
                        "AC4 0 charges -> native Curaga fallback");
                }

                // AC5: no White Grimoire -> native Curaga fallback
                {
                    var module = new CuragaModule(new FakeState());
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(AcSnap(new short[0]), AcSettings(), cands);
                    Check(cands.Exists(c => c.Category == ActionCategory.Curaga)
                        && !cands.Exists(c => c.ActionName == "Accession"),
                        "AC5 no Light Arts -> native Curaga fallback");
                }

                // AC6: not SCH -> native Curaga, Accession never considered
                {
                    var module = new CuragaModule(new FakeState());
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(AcSnap(new short[0], mainJob: 3), AcSettings(), cands);
                    Check(cands.Exists(c => c.Category == ActionCategory.Curaga)
                        && !cands.Exists(c => c.ActionName == "Accession"),
                        "AC6 WHM without /SCH -> native Curaga");
                }

                // AC7: verify window holds the party heal after the JA fires
                {
                    var module = new CuragaModule(new FakeState());
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(AcSnap(new short[] { 358 }), AcSettings(), cands);
                    ActionCandidate accession = cands.Find(c => c.ActionName == "Accession");
                    Check(accession != null, "AC7 pre-condition: Accession offered");
                    module.OnActionExecuted(accession, Success(accession));
                    cands = new List<ActionCandidate>();
                    module.AddCandidates(AcSnap(new short[] { 358 }), AcSettings(), cands);
                    Check(cands.Count == 0, "AC7 verify window: no re-offer, no premature Curaga");
                }

                // AC8: CureModule caps at Cure IV while Accession is up (loss 1500 -> VI uncapped)
                {
                    GameSnapshot big = SchSnapshot(new short[0]);
                    big.PartyMembers = new List<PartyMemberState>
                    {
                        new PartyMemberState
                        {
                            Active = true, Name = "Ally", Zone = 0,
                            CurrentHP = 500, CurrentHPP = 25, TargetIndex = 42,
                        },
                    };

                    var module = new CureModule(new FakeState());
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(big, new CurePleaseSettings(), cands);
                    Check(cands.Exists(c => c.ActionName == "Cure VI"),
                        "AC8a no Accession -> Cure VI for a 1500 HP loss");

                    big.Player.Buffs = new short[] { 366 };
                    cands = new List<ActionCandidate>();
                    module.AddCandidates(big, new CurePleaseSettings(), cands);
                    Check(cands.Exists(c => c.ActionName == "Cure IV")
                        && !cands.Exists(c => c.ActionName == "Cure V" || c.ActionName == "Cure VI"),
                        "AC8b Accession up -> capped at Cure IV: "
                        + string.Join(",", cands.Select(c => c.ActionName)));
                }

                // AC9: fewer injured than required -> no Accession prep, no Curaga
                {
                    var module = new CuragaModule(new FakeState());
                    GameSnapshot two = AcSnap(new short[] { 358 });
                    two.PartyMembers = new List<PartyMemberState> { Hurt("P1", 50), Hurt("P2", 50) };
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(two, AcSettings(), cands);
                    Check(cands.Count == 0, "AC9 two injured (< required 3) -> nothing");

                    var rangeState = new FakeState();
                    rangeState.EntityDistances[101] = 30f;
                    rangeState.EntityDistances[102] = 30f;
                    module = new CuragaModule(rangeState);
                    GameSnapshot mixed = AcSnap(new short[] { 358 });
                    mixed.PartyMembers = new List<PartyMemberState>
                    {
                        Hurt("Near", 50), Hurt("Far1", 50), Hurt("Far2", 50),
                    };
                    mixed.PartyMembers[0].TargetIndex = 100;
                    mixed.PartyMembers[1].TargetIndex = 101;
                    mixed.PartyMembers[2].TargetIndex = 102;
                    module.AddCandidates(mixed, AcSettings(), cands = new List<ActionCandidate>());
                    Check(cands.Count == 0, "AC9b out-of-range injured members do not satisfy Curaga count");

                    CurePleaseSettings zeroSettings = AcSettings();
                    zeroSettings.Curaga.RequiredMembers = 0;
                    GameSnapshot empty = AcSnap(new short[0]);
                    empty.PartyMembers = new List<PartyMemberState>();
                    module.AddCandidates(empty, zeroSettings, cands = new List<ActionCandidate>());
                    Check(cands.Count == 0, "AC9c zero required members is clamped instead of throwing");
                }

                // AC10: capability audit flags an unavailable Accession when enabled
                {
                    var state = new FakeState();
                    var auditSettings = new CurePleaseSettings();
                    foreach (CureTierSettings tier in auditSettings.Cures.Tiers) tier.Enabled = false;
                    foreach (CureTierSettings tier in auditSettings.Curaga.Tiers) tier.Enabled = false;
                    auditSettings.Debuffs.Enabled = false;
                    auditSettings.Curaga.UseAccession = true;
                    GameSnapshot schSnap = Snapshot(new short[0]);
                    schSnap.Player.MainJob = 20;
                    schSnap.Player.SubJob = 0;
                    state.UnavailableAbilities.Add("Accession");
                    IReadOnlyList<string> issues = CapabilityAudit.FindIssues(state, auditSettings, schSnap.Player);
                    Check(issues.Count == 1 && issues[0].Contains("Curaga: Accession — not available"),
                        "AC10 unavailable Accession is audited: " + string.Join("|", issues));
                }
            }

            // --- DG: group -na removal (Yagrush / Accession / Divine Seal) ---
            {
                // Poison = 3, Light Arts = 358, Accession = 366, Addendum: White = 401, Divine Seal = 78.
                GameSnapshot DgSnap(short[] plBuffs, byte mainJob, params string[] poisoned)
                {
                    GameSnapshot s = Snapshot(plBuffs);
                    s.Player.MainJob = mainJob;
                    var partyBuffs = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase);
                    var members = new List<PartyMemberState>();
                    int targetIndex = 100;
                    foreach (string name in poisoned)
                    {
                        partyBuffs[name] = new short[] { 3 };
                        members.Add(new PartyMemberState
                        {
                            Name = name, Active = true, CurrentHP = 500, Zone = 0, TargetIndex = (uint)targetIndex++,
                        });
                    }

                    s.PartyMembers = members;
                    s.PartyBuffs = partyBuffs;
                    return s;
                }

                // DG1: no mechanism available (WHM main, DS grouping off) -> plain individuals
                {
                    var module = new DebuffModule(new FakeState());
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(DgSnap(new short[0], 3, "P1", "P2"), new CurePleaseSettings(), cands);
                    Check(cands.Count == 2 && cands.TrueForAll(c => c.ActionName == "Poisona"),
                        "DG1 no mechanism -> per-member removals: " + string.Join(",", cands.Select(c => c.ActionName)));
                }

                // DG2: SCH main gates -na behind Addendum: White — JA offered, cast held
                {
                    var module = new DebuffModule(new FakeState());
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(DgSnap(new short[] { 358 }, 20, "P1", "P2"), new CurePleaseSettings(), cands);
                    Check(cands.Count == 1 && cands[0].ActionName == "Addendum: White" && cands[0].IsJobAbility,
                        "DG2 SCH main without addendum -> Addendum: White prep: "
                        + string.Join(",", cands.Select(c => c.ActionName)));
                }

                // DG3: addendum up -> Accession prep, individuals held
                {
                    var module = new DebuffModule(new FakeState());
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(DgSnap(new short[] { 358, 401 }, 20, "P1", "P2"), new CurePleaseSettings(), cands);
                    Check(cands.Count == 1 && cands[0].ActionName == "Accession",
                        "DG3 addendum up -> Accession prep: " + string.Join(",", cands.Select(c => c.ActionName)));
                }

                // DG4: Accession up -> one grouped cast, no JA
                {
                    var module = new DebuffModule(new FakeState());
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(DgSnap(new short[] { 358, 401, 366 }, 20, "P1", "P2"), new CurePleaseSettings(), cands);
                    Check(cands.Count == 1 && cands[0].ActionName == "Poisona"
                        && cands[0].Description.Contains("Accession"),
                        "DG4 Accession up -> single AoE Poisona: " + string.Join(",", cands.Select(c => c.ActionName)));
                }

                // DG5: Yagrush equipped -> free AoE, no prep JA at all
                {
                    var state = new FakeState();
                    state.Equipped[0] = 18993; // Yagrush (75) — main hand
                    var module = new DebuffModule(state);
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(DgSnap(new short[0], 3, "P1", "P2"), new CurePleaseSettings(), cands);
                    Check(cands.Count == 1 && cands[0].ActionName == "Poisona"
                        && cands[0].Description.Contains("Yagrush"),
                        "DG5 Yagrush -> single AoE Poisona, no JA: " + string.Join(",", cands.Select(c => c.ActionName)));
                }

                // DG5b: WHM main with Yagrush in a portable container -> no Accession
                {
                    var state = new FakeState();
                    state.Owned.Add(18993);
                    var module = new DebuffModule(state);
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(DgSnap(new short[0], 3, "P1", "P2"), new CurePleaseSettings(), cands);
                    Check(cands.Count == 1 && cands[0].ActionName == "Poisona"
                        && cands[0].Description.Contains("Yagrush"),
                        "DG5b inventory Yagrush auto-detected on WHM main: " + string.Join(",", cands.Select(c => c.ActionName)));
                }

                // DG5c: ownership on another main job does not bypass the WHM gate
                {
                    var state = new FakeState();
                    state.Owned.Add(18993);
                    var module = new DebuffModule(state);
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(DgSnap(new short[] { 358, 401 }, 20, "P1", "P2"), new CurePleaseSettings(), cands);
                    Check(cands.Count == 1 && cands[0].ActionName == "Accession",
                        "DG5c inventory Yagrush on SCH main still uses Accession");
                }

                // DG5d: explicit opt-out disables inventory detection
                {
                    var state = new FakeState();
                    state.Owned.Add(18993);
                    var module = new DebuffModule(state);
                    var settings = new CurePleaseSettings();
                    settings.Debuffs.UseYagrush = false;
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(DgSnap(new short[0], 3, "P1", "P2"), settings, cands);
                    Check(cands.Count == 2 && cands.All(c => c.ActionName == "Poisona"),
                        "DG5d Yagrush opt-out restores individual removals");
                }

                // DG6: Divine Seal grouping (WHM main 50+) — and the cure-critical reservation
                {
                    var module = new DebuffModule(new FakeState());
                    var settings = new CurePleaseSettings();
                    settings.Debuffs.GroupRemovalUseDivineSeal = true;
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(DgSnap(new short[0], 3, "P1", "P2"), settings, cands);
                    Check(cands.Count == 1 && cands[0].ActionName == "Divine Seal" && cands[0].IsJobAbility,
                        "DG6 DS grouping prep: " + string.Join(",", cands.Select(c => c.ActionName)));

                    // A critical cure target reserves the shared 10-minute recast.
                    settings.Cures.UseDivineSeal = true;
                    GameSnapshot critical = DgSnap(new short[0], 3, "P1", "P2");
                    critical.PartyMembers = critical.PartyMembers.Concat(new[]
                    {
                        new PartyMemberState
                        {
                            Active = true, Name = "Tank", Zone = 0, CurrentHP = 500, CurrentHPP = 20, TargetIndex = 42,
                        },
                    }).ToList();
                    cands = new List<ActionCandidate>();
                    module.AddCandidates(critical, settings, cands);
                    Check(cands.Count == 2 && cands.TrueForAll(c => c.ActionName == "Poisona"),
                        "DG6b critical cure pending -> DS reserved, plain removals: "
                        + string.Join(",", cands.Select(c => c.ActionName)));
                }

                // DG7: Divine Seal buff up -> one grouped cast
                {
                    var module = new DebuffModule(new FakeState());
                    var settings = new CurePleaseSettings();
                    settings.Debuffs.GroupRemovalUseDivineSeal = true;
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(DgSnap(new short[] { 78 }, 3, "P1", "P2"), settings, cands);
                    Check(cands.Count == 1 && cands[0].ActionName == "Poisona"
                        && cands[0].Description.Contains("Divine Seal"),
                        "DG7 DS up -> single AoE Poisona: " + string.Join(",", cands.Select(c => c.ActionName)));
                }

                // DG8: verify window holds the group after the JA fires
                {
                    var module = new DebuffModule(new FakeState());
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(DgSnap(new short[] { 358, 401 }, 20, "P1", "P2"), new CurePleaseSettings(), cands);
                    ActionCandidate accession = cands.Find(c => c.ActionName == "Accession");
                    Check(accession != null, "DG8 pre-condition: Accession offered");
                    module.OnActionExecuted(accession, Success(accession));
                    cands = new List<ActionCandidate>();
                    module.AddCandidates(DgSnap(new short[] { 358, 401 }, 20, "P1", "P2"), new CurePleaseSettings(), cands);
                    Check(cands.Count == 0, "DG8 verify window: no re-offer, individuals held");
                }

                // DG9: grouping disabled (threshold < 2) -> individuals
                {
                    var module = new DebuffModule(new FakeState());
                    var settings = new CurePleaseSettings();
                    settings.Debuffs.GroupRemovalMinCount = 1;
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(DgSnap(new short[] { 358, 401, 366 }, 20, "P1", "P2"), settings, cands);
                    Check(cands.Count == 2 && cands.TrueForAll(c => c.ActionName == "Poisona"),
                        "DG9 grouping off -> per-member removals even with Accession up");
                }

                // DG10: sub job provides the spell -> no addendum gate (SCH/WHM)
                {
                    var state = new FakeState();
                    var levels = new short[24];
                    levels[3] = 6;   // WHM 6
                    levels[20] = 10; // SCH 10 (addendum)
                    state.SpellLevels["Poisona"] = levels;
                    var module = new DebuffModule(state);
                    GameSnapshot snap = DgSnap(new short[] { 358 }, 20, "P1", "P2");
                    snap.Player.SubJob = 3;
                    snap.Player.SubJobLevel = 49;
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(snap, new CurePleaseSettings(), cands);
                    Check(cands.Exists(c => c.ActionName == "Accession")
                        && !cands.Exists(c => c.ActionName == "Addendum: White"),
                        "DG10 SCH/WHM: /WHM provides Poisona, addendum not prepped: "
                        + string.Join(",", cands.Select(c => c.ActionName)));
                }

                // DG11: capability audit warns when a SCH main lacks the addendum upkeep
                {
                    var state = new FakeState();
                    var auditSettings = new CurePleaseSettings();
                    foreach (CureTierSettings tier in auditSettings.Cures.Tiers) tier.Enabled = false;
                    foreach (CureTierSettings tier in auditSettings.Curaga.Tiers) tier.Enabled = false;
                    auditSettings.Curaga.Enabled = false;
                    GameSnapshot schSnap = Snapshot(new short[0]);
                    schSnap.Player.MainJob = 20;
                    IReadOnlyList<string> issues = CapabilityAudit.FindIssues(state, auditSettings, schSnap.Player);
                    Check(issues.Count == 1 && issues[0].Contains("Addendum: White"),
                        "DG11 SCH main without addendum upkeep -> audit warning: " + string.Join("|", issues));

                    auditSettings.Sch.AddendumWhite = true;
                    auditSettings.Sch.Enabled = true;
                    issues = CapabilityAudit.FindIssues(state, auditSettings, schSnap.Player);
                    Check(issues.Count == 0, "DG11b addendum upkeep configured -> no warning");
                }
            }

            // --- DS: Divine Seal doubling of critical cures (CureModule) ---
            {
                PartyMemberState Hurt(string name, byte hpp) => new PartyMemberState
                {
                    Active = true, Name = name, Zone = 0, CurrentHP = 1000, CurrentHPP = hpp, TargetIndex = 42,
                };

                CurePleaseSettings DsSettings()
                {
                    var s = new CurePleaseSettings();
                    s.Cures.UseDivineSeal = true;
                    return s;
                }

                // DS1: WHM main, member critical (20%) -> DS above the cure
                {
                    var module = new CureModule(new FakeState());
                    GameSnapshot snap = Snapshot(new short[0]);
                    snap.Player.MainJob = 3;
                    snap.PartyMembers = new List<PartyMemberState> { Hurt("Ally", 20) };
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(snap, DsSettings(), cands);
                    ActionCandidate ds = cands.Find(c => c.ActionName == "Divine Seal");
                    ActionCandidate cure = cands.Find(c => c.Category == ActionCategory.Cure);
                    Check(ds != null && cure != null && ds.IsJobAbility && ds.Score > cure.Score,
                        "DS1 critical target -> Divine Seal above the cure: "
                        + string.Join(",", cands.Select(c => c.ActionName)));
                }

                // DS2: member hurt but above the critical threshold -> no DS
                {
                    var module = new CureModule(new FakeState());
                    GameSnapshot snap = Snapshot(new short[0]);
                    snap.Player.MainJob = 3;
                    snap.PartyMembers = new List<PartyMemberState> { Hurt("Ally", 60) };
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(snap, DsSettings(), cands);
                    Check(cands.Exists(c => c.Category == ActionCategory.Cure)
                        && !cands.Exists(c => c.ActionName == "Divine Seal"),
                        "DS2 60% HP -> plain cure, DS saved");
                }

                // DS3: /WHM sub provides Divine Seal (level 15 JA)
                {
                    var module = new CureModule(new FakeState());
                    GameSnapshot snap = Snapshot(new short[0]);
                    snap.Player.MainJob = 20;
                    snap.Player.SubJob = 3;
                    snap.Player.SubJobLevel = 49;
                    snap.PartyMembers = new List<PartyMemberState> { Hurt("Ally", 20) };
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(snap, DsSettings(), cands);
                    Check(cands.Exists(c => c.ActionName == "Divine Seal"), "DS3 /WHM 49 -> Divine Seal offered");
                }

                // DS4: buff already up -> not re-offered
                {
                    var module = new CureModule(new FakeState());
                    GameSnapshot snap = Snapshot(new short[] { 78 });
                    snap.Player.MainJob = 3;
                    snap.PartyMembers = new List<PartyMemberState> { Hurt("Ally", 20) };
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(snap, DsSettings(), cands);
                    Check(!cands.Exists(c => c.ActionName == "Divine Seal"), "DS4 buff up -> not re-offered");
                }

                // DS5: verify window blocks an immediate re-offer
                {
                    var module = new CureModule(new FakeState());
                    GameSnapshot snap = Snapshot(new short[0]);
                    snap.Player.MainJob = 3;
                    snap.PartyMembers = new List<PartyMemberState> { Hurt("Ally", 20) };
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(snap, DsSettings(), cands);
                    ActionCandidate ds = cands.Find(c => c.ActionName == "Divine Seal");
                    Check(ds != null, "DS5 pre-condition: DS offered");
                    module.OnActionExecuted(ds, Success(ds));
                    cands = new List<ActionCandidate>();
                    module.AddCandidates(snap, DsSettings(), cands);
                    Check(!cands.Exists(c => c.ActionName == "Divine Seal"), "DS5 verify window blocks re-offer");
                }

                // DS6: capability audit covers the ability for either use
                {
                    var state = new FakeState();
                    var auditSettings = new CurePleaseSettings();
                    foreach (CureTierSettings tier in auditSettings.Cures.Tiers) tier.Enabled = false;
                    foreach (CureTierSettings tier in auditSettings.Curaga.Tiers) tier.Enabled = false;
                    auditSettings.Curaga.Enabled = false;
                    auditSettings.Debuffs.Enabled = false;
                    auditSettings.Cures.UseDivineSeal = true;
                    GameSnapshot whmSnap = Snapshot(new short[0]);
                    whmSnap.Player.MainJob = 3;
                    state.UnavailableAbilities.Add("Divine Seal");
                    IReadOnlyList<string> issues = CapabilityAudit.FindIssues(state, auditSettings, whmSnap.Player);
                    Check(issues.Count == 1 && issues[0].Contains("Divine Seal"),
                        "DS6 unavailable Divine Seal is audited: " + string.Join("|", issues));
                }
            }

            // --- PB: per-player session buffs (PlayerBuffModule) ---
            {
                var state = new FakeState();
                var assignments = new PlayerBuffAssignments();
                var module = new PlayerBuffModule(state, assignments);
                var settings = new CurePleaseSettings();

                PartyMemberState Member(string name, byte partyIndex) => new PartyMemberState
                {
                    Active = true, Name = name, Zone = 0, CurrentHP = 1000, CurrentHPP = 100,
                    TargetIndex = 42, MemberNumber = (byte)(partyIndex * 6), PartyIndex = partyIndex,
                };

                assignments.SetSpell("TierTest", "Regen", true);
                assignments.SetSpell("TierTest", "Regen II", true);
                Check(assignments.GetSpells("TierTest").SequenceEqual(new[] { "Regen II" }),
                    "PB0a selecting a tier replaces other tiers in the same group");
                assignments.Clear();

                var concurrent = new PlayerBuffAssignments();
                var concurrencyErrors = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
                var writer = System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        for (int i = 0; i < 2000; i++)
                        {
                            concurrent.SetSpell("Ally", i % 2 == 0 ? "Regen" : "Regen II", true);
                        }
                    }
                    catch (Exception ex) { concurrencyErrors.Enqueue(ex); }
                });
                try
                {
                    for (int i = 0; i < 2000; i++) concurrent.Snapshot();
                }
                catch (Exception ex) { concurrencyErrors.Enqueue(ex); }
                writer.GetAwaiter().GetResult();
                Check(concurrencyErrors.IsEmpty, "PB0b concurrent UI writes and engine snapshots are synchronized");

                // PB1: observable member (addon buffs) missing the buff -> offered
                assignments.SetSpell("Ally", "Haste", true);
                var snap = SchSnapshot(new short[0], mainJob: 3); // PL "Altsch", WHM
                snap.PartyMembers = new List<PartyMemberState> { Member("Ally", 0) };
                snap.PartyBuffs = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase) { ["Ally"] = new short[0] };
                var cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                Check(cands.Any(c => c.ActionName == "Haste" && c.TargetName == "Ally"),
                    "PB1 missing buff on observable member offered: " + string.Join(",", cands.Select(c => c.ActionName + "->" + c.TargetName)));

                // PB2: buff present -> nothing
                snap.PartyBuffs = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase) { ["Ally"] = new short[] { 33 } }; // Haste
                cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                Check(!cands.Any(c => c.ActionName == "Haste"), "PB2 buff present: not re-offered");

                // PB3: alliance targets reject party-only spells; alliance-capable spells use timer mode
                assignments.SetSpell("Xvolcanix", "Regen", true);
                snap.PartyMembers = new List<PartyMemberState> { Member("Xvolcanix", 1) };
                snap.PartyBuffs = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase);
                cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                Check(!cands.Any(c => c.ActionName == "Regen" && c.TargetName == "Xvolcanix")
                    && BuffCatalog.Find("Regen").PartyTargetable && !BuffCatalog.Find("Regen").AllianceTargetable,
                    "PB3a party-only Regen is never offered to another party");

                assignments.SetSpell("Xvolcanix", "Haste", true);
                cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                ActionCandidate haste = cands.Find(c => c.ActionName == "Haste" && c.TargetName == "Xvolcanix");
                Check(haste != null && BuffCatalog.Find("Haste").AllianceTargetable,
                    "PB3b alliance-capable Haste uses timer-mode offer");
                if (haste != null)
                {
                    module.OnActionExecuted(haste, Success(haste));
                    cands = new List<ActionCandidate>();
                    module.AddCandidates(snap, settings, cands);
                    Check(!cands.Any(c => c.ActionName == "Haste" && c.TargetName == "Xvolcanix"),
                        "PB3c confirmed landing holds the timer (no immediate re-offer)");
                }

                assignments.SetSpell("MonitoredAlly", "Regen", true);
                assignments.SetSpell("MonitoredAlly", "Haste", true);
                snap.PartyMembers = new List<PartyMemberState> { Member("MonitoredAlly", 0) };
                snap.PartyFromMonitored = true;
                cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                Check(!cands.Any(c => c.ActionName == "Regen")
                    && cands.Any(c => c.ActionName == "Haste" && c.TargetName == "MonitoredAlly"),
                    "PB3d monitored party is also other-party when the PL is not in it");
                snap.PartyFromMonitored = false;

                Exception popupError = null;
                var popupThread = new System.Threading.Thread(() =>
                {
                    try
                    {
                        const System.Reflection.BindingFlags Flags = System.Reflection.BindingFlags.NonPublic
                            | System.Reflection.BindingFlags.Instance;
                        string[] Listed(bool partyOnlyTargetable, bool currentJobOnly = false)
                        {
                            var popup = new PlayerBuffsPopup("Xvolcanix", assignments, partyOnlyTargetable,
                                3, 99, 20, 49);
                            var filter = (System.Windows.Controls.CheckBox)typeof(PlayerBuffsPopup)
                                .GetField("CurrentJobFilter", Flags).GetValue(popup);
                            filter.IsChecked = currentJobOnly;
                            var list = (System.Windows.Controls.ItemsControl)typeof(PlayerBuffsPopup)
                                .GetField("BuffList", Flags).GetValue(popup);
                            string[] listed = list.Items.Cast<System.Windows.Controls.StackPanel>()
                                .SelectMany(panel => panel.Children.Cast<System.Windows.UIElement>())
                                .OfType<System.Windows.Controls.CheckBox>()
                                .Select(box => box.Content.ToString()).ToArray();
                            popup.Close();
                            return listed;
                        }

                        string[] otherParty = Listed(false);
                        string[] ownParty = Listed(true);
                        Check(!otherParty.Any(text => text.StartsWith("Regen", StringComparison.Ordinal))
                            && otherParty.Any(text => text.StartsWith("Haste", StringComparison.Ordinal))
                            && ownParty.Any(text => text.StartsWith("Regen", StringComparison.Ordinal)),
                            "PB3e popup hides party-only spells only for other-party targets");
                        string[] whmSch = Listed(true, true);
                        string[] otherPartyWhmSch = Listed(false, true);
                        Check(whmSch.Any(text => text.StartsWith("Protect V", StringComparison.Ordinal))
                            && whmSch.Any(text => text.StartsWith("Haste", StringComparison.Ordinal))
                            && !whmSch.Any(text => text.StartsWith("Refresh", StringComparison.Ordinal))
                            && !whmSch.Any(text => text.StartsWith("Regen V", StringComparison.Ordinal))
                            && otherPartyWhmSch.Any(text => text.StartsWith("Haste", StringComparison.Ordinal))
                            && !otherPartyWhmSch.Any(text => text.StartsWith("Regen", StringComparison.Ordinal)),
                            "PB3f current-job filter uses PL main/sub levels and preserves other-party restrictions");
                    }
                    catch (Exception ex)
                    {
                        popupError = ex;
                    }
                });
                popupThread.SetApartmentState(System.Threading.ApartmentState.STA);
                popupThread.Start();
                popupThread.Join();
                if (popupError != null)
                {
                    Check(false, "PB3 popup UI thread: " + popupError);
                }

                // PB4: the PL is never a player-buff target (PL Buff Upkeep owns self)
                assignments.SetSpell("Altsch", "Refresh", true);
                snap.PartyMembers = new List<PartyMemberState> { Member("Altsch", 0) };
                cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                Check(!cands.Any(c => c.TargetName == "Altsch"), "PB4 PL assignment ignored");

                // PB5: family conflict on the target — Firestorm (178) up, Windstorm assigned
                assignments.SetSpell("Ally", "Windstorm", true);
                snap.PartyMembers = new List<PartyMemberState> { Member("Ally", 0) };
                snap.PartyBuffs = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase) { ["Ally"] = new short[] { 178 } };
                cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                Check(!cands.Any(c => c.ActionName == "Windstorm"),
                    "PB5 another storm up on the target: not offered (no silent overwrite)");

                assignments.SetSpell("Dead", "Protect", true);
                PartyMemberState dead = Member("Dead", 0);
                dead.CurrentHP = 0;
                snap.PartyMembers = new List<PartyMemberState> { dead };
                cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                Check(!cands.Any(c => c.TargetName == "Dead"), "PB6 dead player-buff targets are skipped");
            }

            // --- WH6: Devotion is own-party only ---
            {
                var module = new WhmModule(new FakeState());
                var settings = new CurePleaseSettings();
                settings.Whm.Enabled = true;
                settings.Whm.UseDevotion = true;
                GameSnapshot snap = SchSnapshot(new short[0], mainJob: 3);
                snap.PartyMembers = new List<PartyMemberState>
                {
                    new PartyMemberState
                    {
                        Active = true, Name = "Ally", CurrentHP = 500, CurrentHPP = 100,
                        CurrentMP = 100, CurrentMPP = 20, Zone = 0, PartyIndex = 1, TargetIndex = 42,
                    },
                };
                var cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                Check(!cands.Any(c => c.ActionName == "Devotion"), "WH6a Devotion skips alliance recipients");

                snap.PartyMembers[0].PartyIndex = 0;
                snap.PartyFromMonitored = true;
                cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                Check(!cands.Any(c => c.ActionName == "Devotion"), "WH6b Devotion skips a monitored party the PL is not in");
            }

            // --- MJ1: Majesty precedes an AoE-worthy cure ---
            {
                var module = new CureModule(new FakeState());
                var settings = new CurePleaseSettings();
                settings.Cures.UseMajesty = true;

                PartyMemberState Hurt(string name, byte hpp) => new PartyMemberState
                {
                    Active = true, Name = name, Zone = 0, CurrentHP = 1000, CurrentHPP = hpp, TargetIndex = 42,
                };

                var snap = SchSnapshot(new short[0], mainJob: 7); // PLD
                snap.PartyMembers = new List<PartyMemberState> { Hurt("Ally", 50), Hurt("Zed", 50) };
                var cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                var majesty = cands.Find(c => c.ActionName == "Majesty");
                var cure = cands.Find(c => c.Category == ActionCategory.Cure);
                Check(majesty != null && cure != null && majesty.IsJobAbility && majesty.Score > cure.Score,
                    "MJ1a Majesty offered above the cure with 2 injured: " + string.Join(",", cands.Select(c => c.ActionName)));

                snap.PartyMembers = new List<PartyMemberState> { Hurt("Ally", 50) };
                cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                Check(cands.Count == 1 && cands[0].Category == ActionCategory.Cure,
                    "MJ1b no Majesty for a single cure target");

                snap.PartyMembers = new List<PartyMemberState> { Hurt("Ally", 50), Hurt("Zed", 50) };
                cands = new List<ActionCandidate>();
                module.AddCandidates(SchSnapshot(new short[] { 621 }, mainJob: 7), settings, cands);
                Check(cands.TrueForAll(c => c.ActionName != "Majesty"), "MJ1c no Majesty while its buff is up");

                cands = new List<ActionCandidate>();
                var notPld = SchSnapshot(new short[0], mainJob: 3);
                notPld.PartyMembers = new List<PartyMemberState> { Hurt("Ally", 50), Hurt("Zed", 50) };
                module.AddCandidates(notPld, settings, cands);
                Check(cands.TrueForAll(c => c.ActionName != "Majesty"), "MJ1d gated off PLD");

                var alliance = SchSnapshot(new short[0], mainJob: 7);
                alliance.PartyMembers = new List<PartyMemberState> { Hurt("Ally", 50), Hurt("Zed", 50) };
                foreach (PartyMemberState member in alliance.PartyMembers) member.PartyIndex = 1;
                cands = new List<ActionCandidate>();
                module.AddCandidates(alliance, settings, cands);
                Check(cands.Exists(c => c.Category == ActionCategory.Cure)
                      && cands.TrueForAll(c => c.ActionName != "Majesty"),
                    "MJ1e alliance injuries do not trigger party-only Majesty");
            }

            // --- RP: Rapture before qualifying cures ---
            {
                PartyMemberState Hurt(string name, byte hpp) => new PartyMemberState
                {
                    Active = true, Name = name, Zone = 0, CurrentHP = 500, CurrentHPP = hpp, TargetIndex = 100,
                };

                // SCH main 99 (Light Arts = 358, Rapture = 364, Addendum: White = 401),
                // one qualifying member: 25% HP -> ~1500 estimated loss.
                GameSnapshot RaptureSnap(short[] buffs)
                {
                    GameSnapshot s = SchSnapshot(buffs);
                    s.PartyMembers = new List<PartyMemberState> { Hurt("Ally", 25) };
                    return s;
                }

                // RP1: default off -> cure only
                {
                    var module = new CureModule(new FakeState());
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(RaptureSnap(new short[] { 358 }), SchSettingsOf(), cands);
                    Check(cands.Exists(c => c.Category == ActionCategory.Cure)
                        && !cands.Exists(c => c.ActionName == "Rapture"),
                        "RP1 default off: cure offered, no Rapture");
                }

                // RP2: Light Arts + qualifying target -> Rapture above the cure
                {
                    var module = new CureModule(new FakeState());
                    CurePleaseSettings settings = SchSettingsOf(s => s.UseRapture = true);
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(RaptureSnap(new short[] { 358 }), settings, cands);
                    ActionCandidate rapture = cands.Find(c => c.ActionName == "Rapture");
                    ActionCandidate cure = cands.Find(c => c.Category == ActionCategory.Cure);
                    Check(rapture != null && cure != null && rapture.IsJobAbility && rapture.Score > cure.Score,
                        "RP2 Rapture offered above the cure: " + string.Join(",", cands.Select(c => c.ActionName)));
                }

                // RP3: White Grimoire required (Light Arts or Addendum: White)
                {
                    var module = new CureModule(new FakeState());
                    CurePleaseSettings settings = SchSettingsOf(s => s.UseRapture = true);
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(RaptureSnap(new short[0]), settings, cands);
                    Check(!cands.Exists(c => c.ActionName == "Rapture"), "RP3 no White Grimoire -> no Rapture");

                    cands = new List<ActionCandidate>();
                    module.AddCandidates(RaptureSnap(new short[] { 401 }), settings, cands);
                    Check(cands.Exists(c => c.ActionName == "Rapture"),
                        "RP3b Addendum: White counts as White Grimoire");
                }

                // RP4: Rapture buff already up -> not re-offered
                {
                    var module = new CureModule(new FakeState());
                    CurePleaseSettings settings = SchSettingsOf(s => s.UseRapture = true);
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(RaptureSnap(new short[] { 358, 364 }), settings, cands);
                    Check(!cands.Exists(c => c.ActionName == "Rapture"), "RP4 Rapture already up -> not re-offered");
                }

                // RP5/RP6: charge reserve (SCH 99: 5 max, 48s recharge)
                {
                    var state = new FakeState { NextStratagemRecast = 145 }; // 5 - ceil(145/48) = 1 charge
                    var module = new CureModule(state);
                    CurePleaseSettings settings = SchSettingsOf(s => s.UseRapture = true);
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(RaptureSnap(new short[] { 358 }), settings, cands);
                    Check(!cands.Exists(c => c.ActionName == "Rapture"),
                        "RP5 only the reserve charge left -> no Rapture");

                    state.NextStratagemRecast = 96; // 5 - ceil(96/48) = 3 charges
                    cands = new List<ActionCandidate>();
                    module.AddCandidates(RaptureSnap(new short[] { 358 }), settings, cands);
                    Check(cands.Exists(c => c.ActionName == "Rapture"), "RP6 3 charges -> Rapture offered");

                    settings.Sch.RaptureReserveCharges = 0;
                    state.NextStratagemRecast = 145;
                    cands = new List<ActionCandidate>();
                    module.AddCandidates(RaptureSnap(new short[] { 358 }), settings, cands);
                    Check(cands.Exists(c => c.ActionName == "Rapture"), "RP6b reserve 0 -> last charge usable");
                }

                // RP7: /SCH requires effective level 55+ AND a master-leveled main job
                {
                    var module = new CureModule(new FakeState());
                    CurePleaseSettings settings = SchSettingsOf(s => s.UseRapture = true);
                    GameSnapshot sub = RaptureSnap(new short[] { 358 });
                    sub.Player.MainJob = 3;
                    sub.Player.SubJob = 20;
                    sub.Player.SubJobLevel = 55;
                    sub.Player.MainJobMasterLevel = 0;
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(sub, settings, cands);
                    Check(!cands.Exists(c => c.ActionName == "Rapture"),
                        "RP7 /SCH 55 without a master-leveled main -> blocked");

                    sub.Player.MainJobMasterLevel = 1;
                    cands = new List<ActionCandidate>();
                    module.AddCandidates(sub, settings, cands);
                    Check(cands.Exists(c => c.ActionName == "Rapture"),
                        "RP7b master-leveled main -> /SCH 55 Rapture offered");
                }

                // RP8: full-charge harvest with no qualifying cure
                {
                    var module = new CureModule(new FakeState()); // recast 0 -> 5/5 charges
                    CurePleaseSettings settings = SchSettingsOf(s => s.UseRapture = true);
                    GameSnapshot healthy = SchSnapshot(new short[] { 358 });
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(healthy, settings, cands);
                    Check(cands.Exists(c => c.ActionName == "Rapture" && c.Description.Contains("harvest")),
                        "RP8 full charges -> harvest pre-charge offered: "
                        + string.Join(",", cands.Select(c => c.ActionName)));

                    settings.Sch.RaptureHarvestAtFullCharge = false;
                    cands = new List<ActionCandidate>();
                    module.AddCandidates(healthy, settings, cands);
                    Check(!cands.Exists(c => c.ActionName == "Rapture"),
                        "RP8b harvest disabled -> nothing without a qualifying cure");
                }

                // RP9: the 10s verify window blocks an immediate re-offer after execution
                {
                    var module = new CureModule(new FakeState());
                    CurePleaseSettings settings = SchSettingsOf(s => s.UseRapture = true);
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(RaptureSnap(new short[] { 358 }), settings, cands);
                    ActionCandidate rapture = cands.Find(c => c.ActionName == "Rapture");
                    Check(rapture != null, "RP9 pre-condition: Rapture offered");
                    module.OnActionExecuted(rapture, Success(rapture));
                    cands = new List<ActionCandidate>();
                    module.AddCandidates(RaptureSnap(new short[] { 358 }), settings, cands);
                    Check(!cands.Exists(c => c.ActionName == "Rapture"),
                        "RP9 verify window blocks an immediate re-offer");
                }
            }

            // ================= STRATAGEM CHARGES (shared timer 231) =================

            // --- ST1: max charges by SCH level ---
            Check(Stratagems.MaxChargesForLevel(9) == 0
                && Stratagems.MaxChargesForLevel(10) == 1
                && Stratagems.MaxChargesForLevel(30) == 2
                && Stratagems.MaxChargesForLevel(50) == 3
                && Stratagems.MaxChargesForLevel(70) == 4
                && Stratagems.MaxChargesForLevel(90) == 5
                && Stratagems.MaxChargesForLevel(99) == 5,
                "ST1 max-charge table");

            // --- ST2: available = max - ceil(recast / per-charge seconds) ---
            Check(Stratagems.AvailableCharges(0, 5) == 5
                && Stratagems.AvailableCharges(48, 5) == 4
                && Stratagems.AvailableCharges(49, 5) == 3
                && Stratagems.AvailableCharges(240, 1) == 0,
                "ST2 charge formula");

            // --- ST3: Addendum offered with partial charges (recast counts to NEXT charge) ---
            {
                var state = new FakeState { NextStratagemRecast = 48 };
                var module = new SchModule(state);
                var settings = SchSettingsOf(s => { s.LightArts = true; s.AddendumWhite = true; });
                var cands = SchTick(module, SchSnapshot(new short[] { 358 }), settings);
                Check(cands.Exists(c => c.ActionName == "Addendum: White"),
                    "ST3 Addendum offered while 4/5 charges remain: " + string.Join(",", cands.Select(c => c.ActionName)));
            }

            // --- ST4: timer at a full recharge cycle -> 0 charges, no Addendum ---
            {
                var state = new FakeState { NextStratagemRecast = 240 };
                var module = new SchModule(state);
                var settings = SchSettingsOf(s => { s.LightArts = true; s.AddendumWhite = true; });
                var cands = SchTick(module, SchSnapshot(new short[] { 358 }), settings);
                Check(!cands.Exists(c => c.ActionName == "Addendum: White"),
                    "ST4 no Addendum with 0 charges (240s on the shared timer)");
            }

            // --- ST5: Perpetuance (buff module) gated on charges too ---
            {
                var state = new FakeState();
                var module = new BuffUpkeepModule(state);
                var settings = new CurePleaseSettings();
                BuffEntryOf(settings, "Regen III", e => { e.Enabled = true; e.UsePerpetuance = true; });

                // SCH 99 main, Light Arts up.
                state.NextStratagemRecast = 96; // 5 - ceil(96/48) = 3 charges
                var cands = new List<ActionCandidate>();
                module.AddCandidates(SchSnapshot(new short[] { 358 }), settings, cands);
                Check(cands.Count == 1 && cands[0].ActionName == "Perpetuance",
                    "ST5a Perpetuance offered with 3 charges: " + string.Join(",", cands.Select(c => c.ActionName)));

                state.NextStratagemRecast = 240; // 0 charges
                cands = new List<ActionCandidate>();
                module.AddCandidates(SchSnapshot(new short[] { 358 }), settings, cands);
                Check(cands.Count == 1 && cands[0].ActionName == "Regen III",
                    "ST5b 0 charges -> plain cast, no Perpetuance: " + string.Join(",", cands.Select(c => c.ActionName)));
            }

            // --- ST6: 550 SCH job points shorten the recharge (SCH main only) ---
            {
                var state = new FakeState { NextStratagemRecast = 145 };
                var module = new SchModule(state);
                var settings = SchSettingsOf(s => { s.LightArts = true; s.AddendumWhite = true; });

                // 145s: without the JP bonus ceil(145/48) = 4 used -> 1 left; with it ceil(145/33) = 5 -> 0 left.
                var cands = SchTick(module, SchSnapshot(new short[] { 358 }), settings);
                Check(cands.Exists(c => c.ActionName == "Addendum: White"),
                    "ST6a charge left at 145s without the JP bonus");

                state.NextSpentJobPoints = 550;
                cands = SchTick(module, SchSnapshot(new short[] { 358 }), settings);
                Check(!cands.Exists(c => c.ActionName == "Addendum: White"),
                    "ST6b 550 JP: 145s means 0 charges at the 33s rate");

                // Sub job SCH: job points never apply.
                state.NextSpentJobPoints = 0;
                var subbed = SchSnapshot(new short[] { 358 }, mainJob: 3);
                subbed.Player.SubJob = 20;
                subbed.Player.SubJobLevel = 99;
                state.NextStratagemRecast = 200; // 5 - ceil(200/48) = 0
                cands = SchTick(module, subbed, settings);
                Check(!cands.Exists(c => c.ActionName == "Addendum: White"),
                    "ST6c sub SCH 99: 0 charges at 200s on the 48s rate");
            }

            // ================= BUFF UPKEEP V2 =================

            // --- BU1: catalog sanity (ids from Windower spells.lua status=) ---
            Check(BuffCatalog.Find("Barfire").BuffId == 100
                && BuffCatalog.Find("Baramnesia").BuffId == 286
                && BuffCatalog.Find("Flurry").BuffId == 581
                && BuffCatalog.Find("Adloquium").BuffId == 170
                && BuffCatalog.Find("nonsense") == null
                && BuffCatalog.BuffIdsOfFamily(BuffFamily.BarElement).Count == 6
                && BuffCatalog.BuffIdsOfFamily(BuffFamily.Enspell).Count == 14 // Enlight/Endark II share the NQ id
                && BuffCatalog.BuffIdsOfFamily(BuffFamily.Storm).Count == 16,
                "BU1a catalog ids and families");

            // Perpetuance: only spells an SCH main can cast (native, or WHM/RDM/PLD <= 49).
            Check(BuffCatalog.Find("Haste").PerpetuanceCompatible          // WHM 40 -> SCH/WHM
                && BuffCatalog.Find("Flurry").PerpetuanceCompatible        // RDM 48 -> SCH/RDM 98
                && !BuffCatalog.Find("Phalanx II").PerpetuanceCompatible   // RDM 75 main
                && !BuffCatalog.Find("Refresh II").PerpetuanceCompatible   // RDM 82 main
                && !BuffCatalog.Find("Gain-STR").PerpetuanceCompatible     // RDM 93 main
                && !BuffCatalog.Find("Boost-STR").PerpetuanceCompatible    // WHM 93 main
                && !BuffCatalog.Find("Haste II").PerpetuanceCompatible     // RDM 96 main
                && !BuffCatalog.Find("Baramnesia").PerpetuanceCompatible   // RDM 78 main
                && !BuffCatalog.Find("Enfire II").PerpetuanceCompatible    // RDM 58 main
                && BuffCatalog.Find("Enfire").PerpetuanceCompatible        // RDM 24
                && BuffCatalog.Find("Firestorm II").PerpetuanceCompatible, // SCH 100 native
                "BU1b Perpetuance compatibility matrix");

            // Accession: the BG-wiki list; tier-1 enspells included (SCH self-cast
            // hits party in range), tier-2/Enlight/Endark excluded (other-main-job-only).
            Check(BuffCatalog.Find("Protect V").AccessionCompatible
                && !BuffCatalog.Find("Haste").AccessionCompatible      // excluded by Square
                && BuffCatalog.Find("Enfire").AccessionCompatible      // tier-1 enspell
                && !BuffCatalog.Find("Enfire II").AccessionCompatible  // RDM main only
                && !BuffCatalog.Find("Enlight").AccessionCompatible    // PLD main only
                && !BuffCatalog.Find("Flurry").AccessionCompatible     // not on the list
                && BuffCatalog.Find("Barfire").AccessionCompatible
                && BuffCatalog.Find("Firestorm").AccessionCompatible   // party-targetable
                && !BuffCatalog.Find("Baramnesia").AccessionCompatible, // RDM main only, same rule as En-II
                "BU1d Accession compatibility matrix");

            // Groups: one row per line, element-grouped enspells/storms.
            var groups = BuffCatalog.Groups();
            Check(groups.Any(g => g.Key == "Protect" && g.Value.Count == 5)
                && groups.Any(g => g.Key == "Bar (element)" && g.Value.Count == 6)
                && groups.Any(g => g.Key == "Bar (status)" && g.Value.Count == 8)
                && groups.Any(g => g.Key == "Enspell (Fire)" && g.Value.Select(m => m.Spell).SequenceEqual(new[] { "Enfire", "Enfire II" }))
                && groups.Any(g => g.Key == "Storm (Dark)" && g.Value.Select(m => m.Spell).SequenceEqual(new[] { "Voidstorm", "Voidstorm II" }))
                && groups.Any(g => g.Key == "Gain (MND)")
                && groups.Any(g => g.Key == "Boost (MND)"),
                "BU1c groups by line/element");

            // --- BU2: family exclusivity — no Barfire while Barblizzard is up ---
            {
                var module = new BuffUpkeepModule(new FakeState());
                var settings = new CurePleaseSettings();
                BuffEntryOf(settings, "Barfire", e => e.Enabled = true);

                var cands = new List<ActionCandidate>();
                module.AddCandidates(Snapshot(new short[] { 101 }), settings, cands); // Barblizzard up
                Check(cands.Count == 0, "BU2a no Barfire while Barblizzard (same family) is up");

                module.AddCandidates(Snapshot(new short[] { 100 }), settings, cands = new List<ActionCandidate>());
                Check(cands.Count == 0, "BU2b no Barfire while Barfire is up");

                module.AddCandidates(Snapshot(new short[] { 109 }), settings, cands = new List<ActionCandidate>());
                Check(cands.Count == 1 && cands[0].ActionName == "Barfire",
                    "BU2c Barblind (other family) does not block Barfire");

                module.OnLifecycleReset("SettingsChanged");
                module.AddCandidates(Snapshot(new short[] { 101 }), settings, cands = new List<ActionCandidate>());
                Check(cands.Count == 1 && cands[0].ActionName == "Barfire",
                    "BU2d settings save replaces Barblizzard with selected Barfire");
                module.AddCandidates(Snapshot(new short[] { 101 }), settings, cands = new List<ActionCandidate>());
                Check(cands.Count == 1 && cands[0].ActionName == "Barfire",
                    "BU2e family recheck survives until the selected buff is observed");
                module.AddCandidates(Snapshot(new short[] { 100 }), settings, cands = new List<ActionCandidate>());
                Check(cands.Count == 0, "BU2f selected Barfire stops the recheck once observed");

                var statusModule = new BuffUpkeepModule(new FakeState());
                var statusSettings = new CurePleaseSettings();
                BuffEntryOf(statusSettings, "Baramnesia", e => e.Enabled = true);
                short barsleep = BuffCatalog.Find("Barsleep").BuffId;
                statusModule.AddCandidates(Snapshot(new short[] { barsleep }), statusSettings,
                    cands = new List<ActionCandidate>());
                Check(cands.Count == 0, "BU2g bar-status family remains protected during normal upkeep");
                statusModule.OnLifecycleReset("SettingsChanged");
                statusModule.OnLifecycleReset("Pause");
                statusModule.AddCandidates(Snapshot(new short[] { barsleep }), statusSettings,
                    cands = new List<ActionCandidate>());
                Check(cands.Count == 1 && cands[0].ActionName == "Baramnesia",
                    "BU2h saved bar-status selection replaces Barsleep even across pause");
            }

            // --- BU3: Perpetuance full sequence on SCH main (self buff) ---
            {
                var state = new FakeState();
                var module = new BuffUpkeepModule(state);
                var settings = new CurePleaseSettings();
                settings.Sch.PerpetuanceMultiplier = 2.5;
                BuffEntryOf(settings, "Protect V", e => { e.Enabled = true; e.UsePerpetuance = true; });

                // Light Arts up, Protect missing -> Perpetuance preps, cast held.
                var cands = new List<ActionCandidate>();
                module.AddCandidates(SchSnapshot(new short[] { 358 }), settings, cands);
                Check(cands.Count == 1 && cands[0].ActionName == "Perpetuance" && cands[0].IsJobAbility,
                    "BU3a Perpetuance preps, cast held: " + string.Join(",", cands.Select(c => c.ActionName)));
                module.OnActionExecuted(cands[0], Success(cands[0]));

                // Perpetuance buff visible -> the cast goes out, flagged as extended.
                cands = new List<ActionCandidate>();
                module.AddCandidates(SchSnapshot(new short[] { 358, 469 }), settings, cands);
                Check(cands.Count == 1 && cands[0].ActionName == "Protect V"
                    && cands[0].TargetName == "Altsch" && cands[0].Description.Contains("Perpetuance"),
                    "BU3b cast under Perpetuance: " + string.Join(",", cands.Select(c => c.Description)));

                // Confirmed landing + buff visible -> nothing more offered.
                module.OnActionExecuted(cands[0], Success(cands[0]));
                cands = new List<ActionCandidate>();
                module.AddCandidates(SchSnapshot(new short[] { 358, 40 }), settings, cands);
                Check(cands.Count == 0, "BU3d covered after the landing");
            }

            // --- BU4: Perpetuance never offered for a spell SCH main cannot cast ---
            {
                var module = new BuffUpkeepModule(new FakeState());
                var settings = new CurePleaseSettings();
                BuffEntryOf(settings, "Phalanx II", e => { e.Enabled = true; e.UsePerpetuance = true; });

                // SCH/RDM 99: Phalanx II IS castable here (RDM 75 sub? no — RDM sub caps
                // at 49... FakeState's MeetsSpellLevelRequirement is permissive, so the
                // cast itself passes; the Perpetuance gate is what we're testing).
                var cands = new List<ActionCandidate>();
                module.AddCandidates(SchSnapshot(new short[] { 358 }), settings, cands);
                Check(cands.Count == 1 && cands[0].ActionName == "Phalanx II",
                    "BU4 no Perpetuance for an SCH-incompatible spell: " + string.Join(",", cands.Select(c => c.ActionName)));
            }

            // --- BU5: Perpetuance gated off without SCH main 87 ---
            {
                var module = new BuffUpkeepModule(new FakeState());
                var settings = new CurePleaseSettings();
                BuffEntryOf(settings, "Regen III", e => { e.Enabled = true; e.UsePerpetuance = true; });

                var snap = SchSnapshot(new short[] { 358 }, mainJob: 3); // WHM/SCH
                snap.Player.SubJob = 20;
                snap.Player.SubJobLevel = 49;

                var cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                Check(cands.Count == 1 && cands[0].ActionName == "Regen III",
                    "BU5 sub SCH gets a plain cast, no Perpetuance: " + string.Join(",", cands.Select(c => c.ActionName)));
            }

            // --- BU6: buffs only ever target the PL ---
            {
                var module = new BuffUpkeepModule(new FakeState());
                var settings = new CurePleaseSettings();
                BuffEntryOf(settings, "Enfire", e => e.Enabled = true);
                BuffEntryOf(settings, "Aquaveil", e => e.Enabled = true);

                var snap = SchSnapshot(new short[0]);
                snap.PartyMembers = new List<PartyMemberState>
                {
                    new PartyMemberState { Active = true, Name = "Ally", Zone = 0, CurrentHP = 1000, CurrentHPP = 100, TargetIndex = 42 },
                };

                var cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                Check(cands.Count == 2 && cands.TrueForAll(c => c.TargetName == "Altsch"),
                    "BU6 party members never targeted: " + string.Join(",", cands.Select(c => c.ActionName + "->" + c.TargetName)));
            }

            // --- BU7: Accession prep sequence on WHM main / SCH sub ---
            {
                var module = new BuffUpkeepModule(new FakeState());
                var settings = new CurePleaseSettings();
                BuffEntryOf(settings, "Protect V", e => { e.Enabled = true; e.UseAccession = true; });

                var snap = SchSnapshot(new short[] { 358 }, mainJob: 3); // WHM/SCH, Light Arts up
                snap.Player.SubJob = 20;
                snap.Player.SubJobLevel = 49;

                // Accession preps, cast held.
                var cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                Check(cands.Count == 1 && cands[0].ActionName == "Accession" && cands[0].IsJobAbility,
                    "BU7a Accession preps, cast held: " + string.Join(",", cands.Select(c => c.ActionName)));
                module.OnActionExecuted(cands[0], Success(cands[0]));

                // Accession buff visible -> the cast goes out on self, flagged.
                var snap2 = SchSnapshot(new short[] { 358, 366 }, mainJob: 3);
                snap2.Player.SubJob = 20;
                snap2.Player.SubJobLevel = 49;
                cands = new List<ActionCandidate>();
                module.AddCandidates(snap2, settings, cands);
                Check(cands.Count == 1 && cands[0].ActionName == "Protect V"
                    && cands[0].TargetName == "Altsch" && cands[0].Description.Contains("Accession"),
                    "BU7b cast under Accession: " + string.Join(",", cands.Select(c => c.Description)));
            }

            // --- BU8: Accession never fires for an incompatible spell ---
            {
                var module = new BuffUpkeepModule(new FakeState());
                var settings = new CurePleaseSettings();
                BuffEntryOf(settings, "Haste", e => { e.Enabled = true; e.UseAccession = true; });

                var snap = SchSnapshot(new short[] { 358 }, mainJob: 3); // WHM/SCH, Light Arts up
                snap.Player.SubJob = 20;
                snap.Player.SubJobLevel = 49;

                var cands = new List<ActionCandidate>();
                module.AddCandidates(snap, settings, cands);
                Check(cands.Count == 1 && cands[0].ActionName == "Haste"
                    && !cands[0].Description.Contains("Accession"),
                    "BU8 Haste casts plain, no Accession: " + string.Join(",", cands.Select(c => c.ActionName)));
            }

            // --- BU9: UI exclusivity — one Gain, one Boost, one enspell ---
            {
                var settings = new CurePleaseSettings();
                var model = new BuffsEditModel(settings);

                BuffGroupEditModel RowOf(string group) => model.Rows.First(r => r.Group == group);

                RowOf("Gain (STR)").Enabled = true;
                RowOf("Gain (MND)").Enabled = true;
                Check(!RowOf("Gain (STR)").Enabled && RowOf("Gain (MND)").Enabled,
                    "BU9a only one Gain-* enabled");

                RowOf("Boost (VIT)").Enabled = true;
                RowOf("Boost (MND)").Enabled = true;
                Check(!RowOf("Boost (VIT)").Enabled && RowOf("Boost (MND)").Enabled,
                    "BU9b only one Boost-* enabled");

                RowOf("Enspell (Fire)").Enabled = true;
                RowOf("Enlight").Enabled = true;
                Check(!RowOf("Enspell (Fire)").Enabled && RowOf("Enlight").Enabled,
                    "BU9c enspell rows exclusive with Enlight/Endark");

                // A non-exclusive row must not disturb or be disturbed.
                RowOf("Protect").Enabled = true;
                Check(RowOf("Gain (MND)").Enabled && RowOf("Protect").Enabled,
                    "BU9d unrelated rows untouched");

                // Bar single vs bar-ra rows grant the same status ids — one or the other.
                RowOf("Bar (element)").Enabled = true;
                RowOf("Bar-ra (element)").Enabled = true;
                Check(!RowOf("Bar (element)").Enabled && RowOf("Bar-ra (element)").Enabled,
                    "BU9e bar-element: single and -ra rows exclusive");
                RowOf("Bar (status)").Enabled = true;
                RowOf("Bar-ra (status)").Enabled = true;
                Check(!RowOf("Bar (status)").Enabled && RowOf("Bar-ra (status)").Enabled,
                    "BU9f bar-status: single and -ra rows exclusive");

                // Protect/Shell vs their -ra versions share status ids too.
                RowOf("Protectra").Enabled = true;
                Check(!RowOf("Protect").Enabled && RowOf("Protectra").Enabled,
                    "BU9g Protect and Protectra exclusive");
                RowOf("Shell").Enabled = true;
                RowOf("Shellra").Enabled = true;
                Check(!RowOf("Shell").Enabled && RowOf("Shellra").Enabled,
                    "BU9h Shell and Shellra exclusive");

                // Storms: one at a time across all elements.
                RowOf("Storm (Fire)").Enabled = true;
                RowOf("Storm (Dark)").Enabled = true;
                Check(!RowOf("Storm (Fire)").Enabled && RowOf("Storm (Dark)").Enabled,
                    "BU9i only one storm row enabled");
            }

            // --- BU12: draggable PL buff and job-ability priority ---
            {
                var settings = new CurePleaseSettings();
                BuffEntryOf(settings, "Protect V", e => e.Enabled = true);
                BuffEntryOf(settings, "Haste", e => { e.Enabled = true; e.UseAccession = false; });
                BuffEntryOf(settings, "Aquaveil", e => e.Enabled = true);
                settings.Whm.UseAfflatusSolace = true;
                settings.Sch.LightArts = true;
                settings.Debuffs.GroupRemovalUseAccession = false;
                settings.Buffs.PriorityOrder = new List<string>
                    { "Aquaveil", "Afflatus Solace", "Protect V", "Light Arts", "Haste" };

                var model = new BuffPriorityEditModel(settings, 3, 20);
                Check(model.Rows.Select(r => r.ActionName).SequenceEqual(new[]
                        { "Aquaveil", "Afflatus Solace", "Protect V", "Light Arts", "Haste" })
                    && model.Rows.Select(r => r.Priority).SequenceEqual(new[] { 1, 2, 3, 4, 5 })
                    && model.Rows[1].ActionType == "Job Ability",
                    "BU12a priority page lists enabled buffs and selected job abilities highest first");

                model.Move(model.Rows[4], model.Rows[0]);
                Check(model.Rows.Select(r => r.ActionName).SequenceEqual(new[]
                        { "Haste", "Aquaveil", "Afflatus Solace", "Protect V", "Light Arts" })
                    && model.Rows.Select(r => r.Priority).SequenceEqual(new[] { 1, 2, 3, 4, 5 })
                    && settings.Buffs.PriorityOrder.SequenceEqual(new[]
                        { "Haste", "Aquaveil", "Afflatus Solace", "Protect V", "Light Arts" }),
                    "BU12b drag move renumbers mixed rows and persists their order");

                BuffEntryOf(settings, "Aquaveil").Enabled = false;
                settings.Whm.UseAfflatusSolace = false;
                model.Refresh();
                Check(model.Rows.Select(r => r.ActionName).SequenceEqual(new[] { "Haste", "Protect V", "Light Arts" })
                    && settings.Buffs.PriorityOrder.SequenceEqual(new[]
                        { "Haste", "Aquaveil", "Afflatus Solace", "Protect V", "Light Arts" }),
                    "BU12c disabling hides buffs and abilities but retains their stored positions");
                BuffEntryOf(settings, "Aquaveil").Enabled = true;
                settings.Whm.UseAfflatusSolace = true;
                BuffEntryOf(settings, "Stoneskin", e => e.Enabled = true);
                model.Refresh();
                Check(model.Rows.Select(r => r.ActionName).SequenceEqual(new[]
                        { "Haste", "Aquaveil", "Afflatus Solace", "Protect V", "Light Arts", "Stoneskin" }),
                    "BU12d re-enabled actions return to their slots and a new buff appends");

                var module = new BuffUpkeepModule(new FakeState());
                var cands = new List<ActionCandidate>();
                module.AddCandidates(Snapshot(new short[0]), settings, cands);
                Check(cands.Select(c => c.ActionName).SequenceEqual(new[] { "Haste", "Aquaveil", "Protect V", "Stoneskin" })
                    && cands.All(c => c.Score == settings.Priorities.BuffWeight)
                    && PlActionPriority.SelectBest(settings, cands).ActionName == "Haste",
                    "BU12e shared selection picks the top buff without changing category scores: "
                    + string.Join(",", cands.Select(c => c.ActionName)));

                var legacy = new CurePleaseSettings();
                BuffEntryOf(legacy, "Protect V", e => e.Enabled = true);
                BuffEntryOf(legacy, "Aquaveil", e => e.Enabled = true);
                cands = new List<ActionCandidate>();
                new BuffUpkeepModule(new FakeState()).AddCandidates(Snapshot(new short[0]), legacy, cands);
                Check(cands.Select(c => c.ActionName).SequenceEqual(legacy.Buffs.Entries
                        .Where(e => e.Enabled).Select(e => e.Spell)),
                    "BU12f profiles without a saved priority retain catalog order");

                var nav = SettingsNavigation.Build(false, 3, 20).Where(i => !i.IsHeader).Select(i => i.PageKey).ToList();
                int upkeepAt = nav.IndexOf("PL Buff Upkeep");
                Check(upkeepAt >= 0 && upkeepAt + 1 < nav.Count && nav[upkeepAt + 1] == "PL Buff Priority",
                    "BU12g PL Buff Priority follows renamed PL Buff Upkeep in feature navigation");

                var all = new CurePleaseSettings();
                all.Cures.UseDivineSeal = true;
                all.Cures.UseMajesty = true;
                all.Debuffs.UseDivineCaress = true;
                all.Debuffs.GroupRemovalUseDivineSeal = true;
                all.Whm.UseAfflatusSolace = true;
                all.Whm.UseAfflatusMisery = true;
                all.Whm.UseDevotion = true;
                all.Rdm.UseComposure = true;
                all.Rdm.UseConvert = true;
                all.Sch.LightArts = true;
                all.Sch.AddendumWhite = true;
                all.Sch.DarkArts = true;
                all.Sch.AddendumBlack = true;
                all.Sch.Sublimation = true;
                all.Sch.UseRapture = true;
                all.Bard.UseSoulVoice = true;
                all.Bard.UseNitro = true;
                all.Bard.UseMarcato = true;
                all.Bard.UseClarionCall = true;
                all.Bard.PianissimoTargets.Add(new PianissimoTarget { Song = "Mage's Ballad", Target = "Target" });
                all.Geo.UseEntrust = true;
                all.Geo.UseBlazeOfGlory = true;
                all.Geo.UseEclipticAttrition = true;
                all.Geo.UseDematerialize = true;
                all.Geo.UseLifeCycle = true;
                all.Geo.UseFullCircle = true;
                all.Geo.UseRadialArcana = true;
                BuffEntryOf(all, "Protect V", e =>
                {
                    e.Enabled = true;
                    e.UseAccession = true;
                    e.UsePerpetuance = true;
                });
                HashSet<string> allSelected = PlActionPriority.SelectedAbilities(all);
                Check(PlActionPriority.ManagedAbilities.All(allSelected.Contains)
                    && allSelected.Count == PlActionPriority.ManagedAbilities.Count,
                    "BU12h every selectable job ability is available to priority selection");
                var allModel = new BuffPriorityEditModel(all);
                Check(allSelected.All(name => allModel.Rows.Any(r => r.ActionName == name)
                        == PlActionPriority.IncludeInPriority(name))
                    && !allModel.Rows.Any(r => r.ActionName == "Accession")
                    && !allModel.Rows.Any(r => r.ActionName == "Marcato")
                    && allModel.Rows.Any(r => r.ActionName == "Nightingale")
                    && allModel.Rows.Any(r => r.ActionName == "Dematerialize"),
                    "BU12h2 one-spell preparation buffs are hidden without affecting other abilities");

                var subJob = new CurePleaseSettings();
                subJob.Bard.UseSoulVoice = true;
                subJob.Bard.UseNitro = true;
                var subModel = new BuffPriorityEditModel(subJob, 3, 10);
                var mainModel = new BuffPriorityEditModel(subJob, 10, 3);
                Check(subModel.Rows.Count == 0
                    && mainModel.Rows.Any(r => r.ActionName == "Soul Voice")
                    && mainModel.Rows.Any(r => r.ActionName == "Nightingale")
                    && mainModel.Rows.Any(r => r.ActionName == "Troubadour"),
                    "BU12i sub-job 1-hour and merit abilities hidden; main-job abilities remain");

                settings.Rdm.UseComposure = true;
                settings.Buffs.PriorityOrder = new List<string> { "Haste", "Composure" };
                var mixed = new List<ActionCandidate>
                {
                    new ActionCandidate { Category = ActionCategory.BuffUpkeep, ActionName = "Haste", Score = 20 },
                    new ActionCandidate { Category = ActionCategory.JobAbility, ActionName = "Composure", IsJobAbility = true, Score = 22 },
                    new ActionCandidate { Category = ActionCategory.Song, ActionName = "Valor Minuet IV", Score = 20 },
                };
                Check(PlActionPriority.SelectBest(settings, mixed).ActionName == "Haste",
                    "BU12j mixed drag order chooses among PL actions eligible against other scores");
                mixed[2].Score = 21;
                Check(PlActionPriority.SelectBest(settings, mixed).ActionName == "Composure",
                    "BU12k a lower-scored buff cannot jump ahead of a higher-scored external action");
                settings.Cures.UseDivineSeal = true;
                mixed[2].Score = 100;
                mixed.Add(new ActionCandidate
                {
                    Category = ActionCategory.JobAbility, ActionName = "Divine Seal", IsJobAbility = true, Score = 105,
                });
                Check(PlActionPriority.SelectBest(settings, mixed).ActionName == "Divine Seal",
                    "BU12l preparation score boost remains ahead of its urgent dependent action");

                var assignmentCasts = new List<ActionCandidate>
                {
                    new ActionCandidate
                    {
                        Category = ActionCategory.BuffUpkeep, OwnerModule = "PlayerBuffs",
                        ActionName = "Haste", TargetName = "Ally", Score = 20,
                    },
                    new ActionCandidate
                    {
                        Category = ActionCategory.JobAbility, ActionName = "Composure", IsJobAbility = true, Score = 22,
                    },
                };
                Check(PlActionPriority.SelectBest(settings, assignmentCasts).ActionName == "Composure",
                    "BU12m per-player assignments do not inherit PL-only priority order");

                var emergencies = new List<ActionCandidate>
                {
                    new ActionCandidate
                    {
                        Category = ActionCategory.DebuffRemoval, ActionName = "Blindna", TargetName = "Alternate", Score = 144,
                    },
                    new ActionCandidate
                    {
                        Category = ActionCategory.JobAbility, ActionName = "Rapture", IsJobAbility = true, Score = 101,
                    },
                    new ActionCandidate
                    {
                        Category = ActionCategory.Cure, ActionName = "Cure VI", TargetName = "Tihien", Score = 96,
                        IsEmergency = true,
                    },
                };
                Check(PlActionPriority.SelectBest(settings, emergencies).TargetName == "Tihien",
                    "BU12n emergency cure outranks higher-scored removals and optional prep");
                emergencies.Add(new ActionCandidate
                {
                    Category = ActionCategory.Cure, ActionName = "Cure V", TargetName = "Bazek", Score = 98,
                    IsEmergency = true,
                });
                Check(PlActionPriority.SelectBest(settings, emergencies).TargetName == "Bazek",
                    "BU12o highest-scored valid emergency wins when several members are critical");
                emergencies.RemoveAll(c => c.IsEmergency);
                Check(PlActionPriority.SelectBest(settings, emergencies).ActionName == "Blindna",
                    "BU12p ordinary score arbitration resumes without an emergency");
            }

            // --- BU10: -ra party AoE rows ---
            {
                // Catalog: natively AoE -> never Accession; Perpetuance only where
                // SCH has access (WHM sub cap 49).
                Check(!BuffCatalog.Find("Protectra V").AccessionCompatible
                    && !BuffCatalog.Find("Barfira").AccessionCompatible
                    && !BuffCatalog.Find("Baramnesra").AccessionCompatible
                    && BuffCatalog.Find("Protectra III").PerpetuanceCompatible   // WHM 47
                    && !BuffCatalog.Find("Protectra IV").PerpetuanceCompatible   // WHM 63
                    && BuffCatalog.Find("Shellra II").PerpetuanceCompatible      // WHM 37
                    && !BuffCatalog.Find("Shellra III").PerpetuanceCompatible    // WHM 57
                    && BuffCatalog.Find("Barfira").PerpetuanceCompatible         // WHM 17
                    && BuffCatalog.Find("Barpetra").PerpetuanceCompatible        // WHM 43
                    && !BuffCatalog.Find("Baramnesra").PerpetuanceCompatible,    // WHM 78 main
                    "BU10a -ra compatibility flags");

                // Groups exist with the right members.
                var raGroups = BuffCatalog.Groups();
                Check(raGroups.Any(g => g.Key == "Protectra" && g.Value.Count == 5)
                    && raGroups.Any(g => g.Key == "Shellra" && g.Value.Count == 5)
                    && raGroups.Any(g => g.Key == "Bar-ra (element)" && g.Value.Count == 6)
                    && raGroups.Any(g => g.Key == "Bar-ra (status)" && g.Value.Count == 8),
                    "BU10b -ra groups");

                // Engine: self-cast while missing; same status id satisfies both
                // the -ra row and the single-target row.
                var module = new BuffUpkeepModule(new FakeState());
                var settings = new CurePleaseSettings();
                BuffEntryOf(settings, "Protectra V", e => e.Enabled = true);
                BuffEntryOf(settings, "Barfira", e => e.Enabled = true);

                var cands = new List<ActionCandidate>();
                module.AddCandidates(Snapshot(new short[0]), settings, cands);
                Check(cands.Count == 2 && cands.TrueForAll(c => c.TargetName == "Self"),
                    "BU10c -ra offered on self: " + string.Join(",", cands.Select(c => c.ActionName + "->" + c.TargetName)));

                // Protect status (40) up from any source -> Protectra satisfied.
                module.AddCandidates(Snapshot(new short[] { 40, 100 }), settings, cands = new List<ActionCandidate>());
                Check(cands.Count == 0, "BU10d shared status ids satisfy the -ra rows");

                // Family exclusivity: Barblizzard (101) blocks Barfira.
                module.AddCandidates(Snapshot(new short[] { 101 }), settings, cands = new List<ActionCandidate>());
                Check(cands.Count == 1 && cands[0].ActionName == "Protectra V",
                    "BU10e bar-element family blocks Barfira: " + string.Join(",", cands.Select(c => c.ActionName)));
            }

            // --- BU11: -ra coverage repair (missed member / mid-cycle dispel) ---
            {
                PartyMemberState Member(string name, uint serverId) => new PartyMemberState
                {
                    MemberNumber = 1, PartyIndex = 0, Name = name, ServerId = serverId,
                    TargetIndex = 100, CurrentHP = 500, CurrentHPP = 100, Zone = 0, Active = true,
                };

                // BU11a: missed Protectra/Shellra -> recast the original -ra, even with singles disabled.
                {
                    var state = new FakeState();
                    var module = new BuffUpkeepModule(state);
                    var settings = new CurePleaseSettings();
                    BuffEntryOf(settings, "Protectra V", e => e.Enabled = true);
                    BuffEntryOf(settings, "Shellra V", e => e.Enabled = true);

                    var partyBuffs = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["Ally"] = new short[0],
                    };
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(Snapshot(new short[] { 40, 41 }, partyBuffs,
                        new List<PartyMemberState> { Member("Ally", 11) }), settings, cands);
                    Check(cands.Count == 2 && cands.Any(c => c.ActionName == "Protectra V" && c.TargetName == "Self")
                        && cands.Any(c => c.ActionName == "Shellra V" && c.TargetName == "Self")
                        && !BuffEntryOf(settings, "Protect V").Enabled && !BuffEntryOf(settings, "Shell V").Enabled
                        && cands.TrueForAll(c => !c.IsJobAbility),
                        "BU11a Protectra/Shellra gaps -> original -ra recasts with singles disabled: "
                        + string.Join(",", cands.Select(c => c.ActionName + "->" + c.TargetName)));
                }

                // BU11a-off: option suppresses only gap repair, not normal missing-buff upkeep.
                {
                    var module = new BuffUpkeepModule(new FakeState());
                    var settings = new CurePleaseSettings();
                    settings.Buffs.CoverageRepairEnabled = false;
                    BuffEntryOf(settings, "Protectra V", e => e.Enabled = true);
                    var partyBuffs = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["Ally"] = new short[0],
                    };
                    var members = new List<PartyMemberState> { Member("Ally", 11) };
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(Snapshot(new short[] { 40 }, partyBuffs, members), settings, cands);
                    Check(cands.Count == 0 && !settings.DeepClone().Buffs.CoverageRepairEnabled,
                        "BU11a-off1 disabled coverage option suppresses repair and persists its value");

                    module.AddCandidates(Snapshot(new short[0], partyBuffs, members), settings, cands = new List<ActionCandidate>());
                    Check(cands.Count == 1 && cands[0].ActionName == "Protectra V" && cands[0].TargetName == "Self",
                        "BU11a-off2 disabled coverage does not suppress normal buff upkeep");
                }

                // BU11b: bar-ra gap -> recast the -ra on self (singles are self-only).
                {
                    var state = new FakeState();
                    var module = new BuffUpkeepModule(state);
                    var settings = new CurePleaseSettings();
                    BuffEntryOf(settings, "Barfira", e => e.Enabled = true);

                    var partyBuffs = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["Ally"] = new short[0],
                    };
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(Snapshot(new short[] { 100 }, partyBuffs,
                        new List<PartyMemberState> { Member("Ally", 11) }), settings, cands);
                    Check(cands.Count == 1 && cands[0].ActionName == "Barfira" && cands[0].TargetName == "Self",
                        "BU11b bar-ra gap -> -ra recast on self: "
                        + string.Join(",", cands.Select(c => c.ActionName + "->" + c.TargetName)));
                }

                // BU11c: range gates — all native -ra repairs require a missed member within 10'.
                {
                    var state = new FakeState { NextEntityDistance = 15f };
                    var module = new BuffUpkeepModule(state);
                    var settings = new CurePleaseSettings();
                    BuffEntryOf(settings, "Barfira", e => e.Enabled = true);
                    BuffEntryOf(settings, "Protectra V", e => e.Enabled = true);

                    var partyBuffs = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["Ally"] = new short[0],
                    };
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(Snapshot(new short[] { 40, 100 }, partyBuffs,
                        new List<PartyMemberState> { Member("Ally", 11) }), settings, cands);
                    Check(cands.Count == 0,
                        "BU11c at 15': no Protectra or bar-ra repair outside AoE: "
                        + string.Join(",", cands.Select(c => c.ActionName + "->" + c.TargetName)));

                    state.NextEntityDistance = 25f;
                    cands = new List<ActionCandidate>();
                    module.AddCandidates(Snapshot(new short[] { 40, 100 }, partyBuffs,
                        new List<PartyMemberState> { Member("Ally", 11) }), settings, cands);
                    Check(cands.Count == 0, "BU11d at 25': no repair offered");
                }

                // BU11e: no addon data for the member -> no repair.
                {
                    var state = new FakeState();
                    var module = new BuffUpkeepModule(state);
                    var settings = new CurePleaseSettings();
                    BuffEntryOf(settings, "Protectra V", e => e.Enabled = true);

                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(Snapshot(new short[] { 40 }, null,
                        new List<PartyMemberState> { Member("Ally", 11) }), settings, cands);
                    Check(cands.Count == 0, "BU11e no addon feed -> no repair");
                }

                // BU11f: settle window right after the -ra landed -> no repair yet.
                {
                    var state = new FakeState();
                    var module = new BuffUpkeepModule(state);
                    var settings = new CurePleaseSettings();
                    BuffEntryOf(settings, "Protectra V", e => e.Enabled = true);

                    var cast = new ActionCandidate { Category = ActionCategory.BuffUpkeep, ActionName = "Protectra V", TargetName = "Self" };
                    module.OnActionExecuted(cast, Success(cast));

                    var partyBuffs = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["Ally"] = new short[0],
                    };
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(Snapshot(new short[] { 40 }, partyBuffs,
                        new List<PartyMemberState> { Member("Ally", 11) }), settings, cands);
                    Check(cands.Count == 0, "BU11f settle window suppresses repair right after the AoE");
                }

                // BU11g/h: accessioned bar single — repair goes through a fresh stratagem.
                {
                    var state = new FakeState();
                    var module = new BuffUpkeepModule(state);
                    var settings = new CurePleaseSettings();
                    BuffEntryOf(settings, "Barfire", e => { e.Enabled = true; e.UseAccession = true; });

                    var partyBuffs = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["Ally"] = new short[0],
                    };
                    var members = new List<PartyMemberState> { Member("Ally", 11) };

                    // WHM/SCH with Light Arts up, no Accession yet -> offer the stratagem.
                    var snap = Snapshot(new short[] { 100, 358 }, partyBuffs, members);
                    snap.Player.SubJob = 20; snap.Player.SubJobLevel = 50;
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(snap, settings, cands);
                    Check(cands.Count == 1 && cands[0].IsJobAbility && cands[0].ActionName == "Accession",
                        "BU11g accessioned bar gap -> Accession JA first: "
                        + string.Join(",", cands.Select(c => c.ActionName)));

                    // Accession up -> the self-cast is offered as the repair.
                    snap = Snapshot(new short[] { 100, 358, 366 }, partyBuffs, members);
                    snap.Player.SubJob = 20; snap.Player.SubJobLevel = 50;
                    cands = new List<ActionCandidate>();
                    module.AddCandidates(snap, settings, cands);
                    Check(cands.Count == 1 && cands[0].ActionName == "Barfire" && cands[0].TargetName == "Self"
                        && !cands[0].IsJobAbility,
                        "BU11h Accession up -> accessioned self-cast repairs the member: "
                        + string.Join(",", cands.Select(c => c.ActionName + "->" + c.TargetName)));
                }

                // BU11i: accessioned Protect single — patched with a plain single, no stratagem.
                {
                    var state = new FakeState();
                    var module = new BuffUpkeepModule(state);
                    var settings = new CurePleaseSettings();
                    BuffEntryOf(settings, "Protect V", e => { e.Enabled = true; e.UseAccession = true; });

                    var partyBuffs = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["Ally"] = new short[0],
                    };
                    var snap = Snapshot(new short[] { 40 }, partyBuffs, new List<PartyMemberState> { Member("Ally", 11) });
                    snap.Player.SubJob = 20; snap.Player.SubJobLevel = 50;
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(snap, settings, cands);
                    Check(cands.Count == 1 && cands[0].ActionName == "Protect V" && cands[0].TargetName == "Ally"
                        && !cands[0].IsJobAbility,
                        "BU11i accessioned Protect gap -> plain single patch (no stratagem): "
                        + string.Join(",", cands.Select(c => c.ActionName + "->" + c.TargetName)));
                }

                // BU11j: dead / alliance / other-zone members are not repaired.
                {
                    var state = new FakeState();
                    var module = new BuffUpkeepModule(state);
                    var settings = new CurePleaseSettings();
                    BuffEntryOf(settings, "Protectra V", e => e.Enabled = true);

                    var dead = Member("Ally", 11); dead.CurrentHP = 0;
                    var ally = Member("Imperfect", 12); ally.PartyIndex = 1; ally.MemberNumber = 6;
                    var zoned = Member("Outzone", 13); zoned.Zone = 999;
                    var partyBuffs = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["Ally"] = new short[0],
                        ["Imperfect"] = new short[0],
                        ["Outzone"] = new short[0],
                    };
                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(Snapshot(new short[] { 40 }, partyBuffs,
                        new List<PartyMemberState> { dead, ally, zoned }), settings, cands);
                    Check(cands.Count == 0, "BU11j dead/alliance/other-zone members skipped");
                }

                // BU11k: repeated unsuccessful coverage is suppressed per member, not globally.
                {
                    var state = new FakeState { NextEntityDistance = 5f };
                    var module = new BuffUpkeepModule(state);
                    var logs = new List<string>();
                    module.Log += logs.Add;
                    var settings = new CurePleaseSettings();
                    BuffEntryOf(settings, "Barfira", e => e.Enabled = true);
                    var partyBuffs = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["Ally"] = new short[0],
                    };
                    var members = new List<PartyMemberState> { Member("Ally", 11) };
                    const System.Reflection.BindingFlags PrivateInstance = System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
                    var attempts = (System.Collections.IDictionary)typeof(BuffUpkeepModule)
                        .GetField("_lastAttempt", PrivateInstance).GetValue(module);
                    var landings = (System.Collections.IDictionary)typeof(BuffUpkeepModule)
                        .GetField("_lastLanded", PrivateInstance).GetValue(module);
                    void AgeCastTracking()
                    {
                        attempts["Barfira"] = DateTime.UtcNow.AddSeconds(-16);
                        object landing = landings["Barfira"];
                        landing.GetType().GetField("When").SetValue(landing, DateTime.UtcNow.AddSeconds(-7));
                    }

                    var cands = new List<ActionCandidate>();
                    module.AddCandidates(Snapshot(new short[] { 100 }, partyBuffs, members), settings, cands);
                    Check(cands.Count == 1 && cands[0].CoverageRepairTarget == "Ally"
                        && cands[0].Description.Contains("5.0 yalms"),
                        "BU11k1 repair carries member identity and range diagnostics");
                    module.OnActionExecuted(cands[0], Success(cands[0]));
                    AgeCastTracking();
                    module.AddCandidates(Snapshot(new short[] { 100 }, partyBuffs, members), settings,
                        cands = new List<ActionCandidate>());
                    Check(cands.Count == 1, "BU11k2 first unconfirmed repair may retry");
                    module.OnActionExecuted(cands[0], Success(cands[0]));
                    AgeCastTracking();
                    module.AddCandidates(Snapshot(new short[] { 100 }, partyBuffs, members), settings,
                        cands = new List<ActionCandidate>());
                    Check(cands.Count == 0 && logs.Any(log => log.Contains("paused for 60s")
                        && log.Contains("Barfira") && log.Contains("Ally")),
                        "BU11k3 third unconfirmed repair is suppressed with a diagnostic");

                    partyBuffs["Other"] = new short[0];
                    members.Add(Member("Other", 12));
                    module.AddCandidates(Snapshot(new short[] { 100 }, partyBuffs, members), settings,
                        cands = new List<ActionCandidate>());
                    Check(cands.Count == 1 && cands[0].CoverageRepairTarget == "Other",
                        "BU11k4 another member remains eligible during Ally backoff");

                    module.OnLifecycleReset("SettingsChanged");
                    module.AddCandidates(Snapshot(new short[] { 100 }, partyBuffs, members), settings,
                        cands = new List<ActionCandidate>());
                    Check(cands.Any(candidate => candidate.CoverageRepairTarget == "Ally"),
                        "BU11k5 explicit settings recheck clears member repair backoff");

                    partyBuffs["Ally"] = new short[] { 100 };
                    module.AddCandidates(Snapshot(new short[] { 100 }, partyBuffs, members), settings,
                        cands = new List<ActionCandidate>());
                    partyBuffs["Ally"] = new short[0];
                    module.AddCandidates(Snapshot(new short[] { 100 }, partyBuffs, members), settings,
                        cands = new List<ActionCandidate>());
                    Check(cands.Any(candidate => candidate.CoverageRepairTarget == "Ally"),
                        "BU11k6 observing the buff clears earlier repair history");
                }
            }

            // AD1: addon protocol v2 name-keyed parsers.
            {
                Check(AddonListener.TryParseCastEvent("CUREPLEASE_casting2_Self_finished", out string caster1, out CastEventKind kind1)
                    && caster1 == "Self" && kind1 == CastEventKind.Finished,
                    "AD1a v2 finished with caster name");

                Check(AddonListener.TryParseCastEvent("CUREPLEASE_casting2_Imperfect_interrupted", out string caster2, out CastEventKind kind2)
                    && caster2 == "Imperfect" && kind2 == CastEventKind.Interrupted,
                    "AD1b v2 interrupted");

                Check(AddonListener.TryParseCastEvent("CUREPLEASE_casting2_Ally_blocked", out string caster3, out CastEventKind kind3)
                    && caster3 == "Ally" && kind3 == CastEventKind.Blocked,
                    "AD1c v2 blocked");

                // Legacy v1 messages still parse, with no caster name.
                Check(AddonListener.TryParseCastEvent("CUREPLEASE_casting_finished", out string caster4, out CastEventKind kind4)
                    && caster4 == null && kind4 == CastEventKind.Finished,
                    "AD1d v1 legacy message parses with null caster");

                // Malformed / unknown outcomes rejected.
                Check(!AddonListener.TryParseCastEvent("CUREPLEASE_casting2_Self", out _, out _)
                    && !AddonListener.TryParseCastEvent("CUREPLEASE_casting2__finished", out _, out _)
                    && !AddonListener.TryParseCastEvent("CUREPLEASE_casting2_Self_bogus", out _, out _),
                    "AD1e malformed casting2 rejected");

                Check(AddonListener.TryParseHandshake("CUREPLEASE_confirmed", out string hs1)
                    && hs1 == null,
                    "AD1f bare handshake");

                Check(AddonListener.TryParseHandshake("CUREPLEASE_confirmed_Ally", out string hs2)
                    && hs2 == "Ally",
                    "AD1g name-keyed handshake");

                Check(!AddonListener.TryParseHandshake("CUREPLEASE_confirmed_", out _)
                    && !AddonListener.TryParseHandshake("CUREPLEASE_confirm", out _),
                    "AD1h malformed handshake rejected");

                Check(AddonListener.TryParseVersion("CUREPLEASE_version_Alternate_2.4", out string versionName,
                        out string addonVersion)
                    && versionName == "Alternate" && addonVersion == "2.4"
                    && !AddonListener.TryParseVersion("CUREPLEASE_version__2.4", out _, out _)
                    && !AddonListener.TryParseVersion("CUREPLEASE_version_Alternate_", out _, out _),
                    "AD1i addon version handshake parses and rejects malformed packets");
            }

            // --- AD2: PL-only addon control command parsing ---
            {
                Check(AddonListener.TryParseCommand("CUREPLEASE_command_Alt_start",
                        out string starter, out AddonCommand start)
                    && starter == "Alt" && start == AddonCommand.Start,
                    "AD2a name-keyed /start command");
                Check(AddonListener.TryParseCommand("CUREPLEASE_command_Alt_stop", out string stopper, out AddonCommand stop)
                    && stopper == "Alt" && stop == AddonCommand.Stop
                    && AddonListener.TryParseCommand("CUREPLEASE_command_Alt_pause", out string pauser, out AddonCommand pause)
                    && pauser == "Alt" && pause == AddonCommand.Pause,
                    "AD2b name-keyed /stop and /pause commands");
                Check(!AddonListener.TryParseCommand("CUREPLEASE_command_start", out _, out _)
                    && !AddonListener.TryParseCommand("CUREPLEASE_command__start", out _, out _)
                    && !AddonListener.TryParseCommand("CUREPLEASE_command_Alt_resume", out _, out _)
                    && !AddonListener.TryParseCommand("CUREPLEASE_command_Alt_start_extra", out _, out _)
                    && !AddonListener.TryParseCommand(null, out _, out _),
                    "AD2c anonymous, malformed, and unsupported commands rejected");
            }

            // --- ZN: zone detection, module reset, pause-on-zone ---
            {
                var state = new FakeState();
                var casting = new CastingService(state);
                var service = new SettingsService();
                service.Current.General.TickIntervalMs = 50;
                var engine = new Engine(state, casting, service);
                var stub = new StubModule();
                engine.RegisterModule(stub);
                var executed = new System.Threading.ManualResetEventSlim(false);
                int snapshots = 0;
                engine.ActionExecuted += _ => executed.Set();
                engine.SnapshotReady += _ => snapshots++;

                stub.ToOffer = new List<ActionCandidate>
                {
                    new ActionCandidate { Category = ActionCategory.Cure, Score = 10, ActionName = "Cure", TargetName = "<me>" },
                };

                state.SetLoginStatus(2); // LoggedIn
                state.NextSnapshot = Snapshot(new short[0]);
                engine.Start();
                Check(executed.Wait(TimeSpan.FromSeconds(2)), "ZN1a engine acts before zoning");

                // Zone edge: snapshot drops out while LoginStatus = Loading.
                state.NextSnapshot = null;
                state.SetLoginStatus(1);
                Check(SpinUntil(() => stub.ZoneResets == 1, 2000), "ZN1b Loading edge triggers module zone reset");

                // Zone back in; PauseOnZone off -> automatic resume.
                executed.Reset();
                state.SetLoginStatus(2);
                state.NextSnapshot = Snapshot(new short[0]);
                Check(executed.Wait(TimeSpan.FromSeconds(2)), "ZN2a auto-resume after zone-in (PauseOnZone off)");
                Check(!engine.PausedByZone, "ZN2b no pause latch when PauseOnZone off");

                // PauseOnZone on: zone again.
                service.Current.General.PauseOnZone = true;
                state.NextSnapshot = null;
                state.SetLoginStatus(1);
                Check(SpinUntil(() => stub.ZoneResets == 2, 2000), "ZN3a second zone edge resets modules again");
                Check(SpinUntil(() => engine.PausedByZone, 2000), "ZN3b pause latch engages");

                executed.Reset();
                state.SetLoginStatus(2);
                state.NextSnapshot = Snapshot(new short[0]);
                Check(!executed.Wait(TimeSpan.FromMilliseconds(600)), "ZN3c paused: no actions after zone-in");
                engine.ResumeFromZone();
                Check(executed.Wait(TimeSpan.FromSeconds(2)), "ZN3d manual resume restores actions");
                service.Current.General.PauseOnZone = false;

                // Zone-id change between two valid snapshots (no Loading observed).
                int resets = stub.ZoneResets;
                var warped = Snapshot(new short[0]);
                warped.Player.ZoneId = 100;
                state.NextSnapshot = warped;
                Check(SpinUntil(() => stub.ZoneResets == resets + 1, 2000), "ZN4 zone-id change without Loading edge resets");

                // Main-window Pause button drives this same setting. Let an in-flight
                // action finish and a paused tick complete before measuring new actions.
                int beforePause = snapshots;
                service.Current.General.PauseActions = true;
                SpinUntil(() => snapshots > beforePause && !casting.IsCasting, 2000);
                executed.Reset();
                Check(!executed.Wait(TimeSpan.FromMilliseconds(600)), "ZN6a PauseActions blocks new actions");
                int pausedSnapshots = snapshots;
                Check(SpinUntil(() => snapshots > pausedSnapshots, 2000), "ZN6b snapshots continue while paused");
                service.Current.General.PauseActions = false;
                Check(executed.Wait(TimeSpan.FromSeconds(2)), "ZN6c unpausing resumes actions");

                Check(!new CurePleaseSettings().General.PauseOnDeath, "ZN7a pause-on-death is opt-in");
                service.Current.General.PauseOnDeath = true;
                var dead = Snapshot(new short[0]);
                dead.Player.HP = 0;
                dead.Player.HPP = 0;
                state.NextSnapshot = dead;
                Check(SpinUntil(() => engine.PausedByDeath, 2000), "ZN7b death latches the pause when enabled");
                state.NextSnapshot = Snapshot(new short[0]);
                executed.Reset();
                Check(!executed.Wait(TimeSpan.FromMilliseconds(600)), "ZN7c raising does not automatically resume actions");
                engine.ResumeFromDeath();
                Check(executed.Wait(TimeSpan.FromSeconds(2)), "ZN7d manual resume restores actions after raising");
                state.NextSnapshot = dead;
                Check(SpinUntil(() => engine.PausedByDeath, 2000), "ZN7e death can latch again");

                engine.StopAsync().GetAwaiter().GetResult();
                Check(!engine.PausedByZone && !engine.PausedByDeath, "ZN5 Stop clears zone and death pause latches");
            }

            // --- STW: why a selected stance is missing ---
            {
                var state = new FakeState();
                DateTime now = new DateTime(2027, 1, 2, 12, 0, 0, DateTimeKind.Utc);
                var watch = new StanceWatch(state, () => now);
                var said = new List<string>();
                watch.Log += said.Add;
                var settings = new CurePleaseSettings();
                settings.Whm.Enabled = true;
                settings.Whm.UseAfflatusSolace = true;
                const short Solace = (short)StatusEffect.Afflatus_Solace;
                const short Misery = (short)StatusEffect.Afflatus_Misery;

                GameSnapshot On(byte mainJob, byte subJob, params short[] buffs)
                {
                    GameSnapshot snap = Snapshot(buffs);
                    snap.Player.MainJob = mainJob;
                    snap.Player.SubJob = subJob;
                    snap.Player.SubJobLevel = 59;
                    return snap;
                }

                // What is said when the state has lasted 31 seconds.
                string Ask(GameSnapshot snap, string held = null)
                {
                    watch.Reset();
                    said.Clear();
                    watch.Update(snap, settings, held);
                    now = now.AddSeconds(31);
                    watch.Update(snap, settings, held);
                    watch.Update(snap, settings, held);
                    return string.Join("|", said);
                }

                const string SolaceMissing = "Afflatus Solace is missing and not being renewed: ";
                watch.Update(On(3, 0), settings, "paused");
                now = now.AddSeconds(29);
                watch.Update(On(3, 0), settings, "paused");
                Check(said.Count == 0, "STW1 nothing is said in the first 30 seconds");
                Check(Ask(On(3, 0), "paused") == SolaceMissing + "paused", "STW2 a pause is named, once");
                Check(Ask(On(3, 0, Solace)) == "" && Ask(On(5, 3)) == "" && Ask(On(3, 0, Misery)).Contains("Afflatus Misery is active"),
                    "STW3 silent when it is up or the job cannot use it; the other stance is named");

                state.AbilityRecasts["Afflatus Solace"] = 45;
                Check(Ask(On(3, 0)) == SolaceMissing + "it is on recast (45s)", "STW4 recast is named with its seconds");
                state.AbilityRecasts["Afflatus Solace"] = -1;
                Check(Ask(On(3, 0)) == SolaceMissing + "its recast cannot be read", "STW5 an unreadable recast is named");
                state.AbilityRecasts.Clear();
                state.UnavailableAbilities.Add("Afflatus Solace");
                Check(Ask(On(3, 0)).Contains("does not list it"), "STW6 an unavailable ability is named");
                state.UnavailableAbilities.Clear();
                Check(Ask(On(3, 0)).Contains("other actions are going first"), "STW7 a ready stance that loses out is named");
                Check(Ask(On(3, 0, (short)StatusEffect.Amnesia)).Contains("Amnesia"), "STW8 amnesia is named");
                GameSnapshot resting = On(3, 0);
                resting.Player.EntityStatus = EntityStatus.Healing;
                Check(Ask(resting).Contains("resting"), "STW9 resting is named");

                settings.Whm.Enabled = false;
                Check(Ask(On(3, 0)).Contains("turned off on the White Mage page"), "STW10 a page that is turned off is named");
                settings.Whm.Enabled = true;

                Ask(On(3, 0), "paused");
                watch.Update(On(3, 0), settings, null);
                watch.Update(On(3, 0), settings, "paused");
                Check(said.Count == 2, "STW11 a new reason is said, an old one is not repeated");
                watch.Update(On(3, 0, Solace), settings, null);
                watch.Update(On(3, 0), settings, "paused");
                now = now.AddSeconds(31);
                watch.Update(On(3, 0), settings, "paused");
                Check(said.Count == 3, "STW12 it is said again after the stance was up in between");

                var ja = new ActionCandidate { ActionName = "Afflatus Solace", IsJobAbility = true };
                watch.Reset();
                said.Clear();
                watch.Update(On(3, 0), settings, null);
                now = now.AddSeconds(31);
                watch.OnActionExecuted(ja, new CastResult { Outcome = CastOutcome.NotStarted });
                watch.Update(On(3, 0), settings, null);
                watch.OnActionExecuted(ja, new CastResult { Outcome = CastOutcome.Success });
                watch.Update(On(3, 0), settings, null);
                Check(said.Count == 2 && said[0].Contains("did not work (NotStarted)") && said[1].Contains("buff did not appear"),
                    "STW13 a failed try, and a try without a buff, are named");

                GameSnapshot dead = On(3, 0);
                dead.Player.HP = 0;
                Check(Ask(dead) == "", "STW14 nothing is said about a dead healer");
                watch.Reset();
                said.Clear();
                watch.Update(On(3, 0), settings, null);
                now = now.AddSeconds(31);
                watch.RestartWait();
                watch.Update(On(3, 0), settings, null);
                Check(said.Count == 0, "STW15 zoning starts the wait again");

                settings.Whm.UseAfflatusMisery = true;
                Check(Ask(On(3, 0, Misery)) == "" && !Ask(On(3, 0)).Contains("Misery"), "STW16 with both selected, either one is enough");
                settings.Whm.UseAfflatusMisery = false;

                settings.Sch.Enabled = true;
                settings.Sch.LightArts = true;
                settings.Sch.AddendumWhite = true;
                string arts = Ask(On(3, 20, Solace));
                Check(arts.StartsWith("Light Arts is missing") && !arts.Contains("Addendum"), "STW17 Arts come before their addendum");
                state.NextStratagemRecast = 240;
                Check(Ask(On(3, 20, Solace, (short)StatusEffect.Light_Arts)) == "Addendum: White is missing and not being renewed: no stratagem charge is left (240s)",
                    "STW18 an addendum without a charge is named");
                Check(Ask(On(3, 20, Solace, (short)StatusEffect.Addendum_White)) == "", "STW19 an addendum counts as its Arts");
                settings.Rdm.Enabled = true;
                settings.Rdm.UseComposure = true;
                Check(Ask(On(5, 0)).StartsWith("Composure is missing") && Ask(On(3, 5, Solace)) == "",
                    "STW20 Composure is watched on RDM main only");

                // A stance that wears off is used again, and the real loop reports a pause.
                var service = new SettingsService();
                service.Current.General.TickIntervalMs = 50;
                service.Current.Whm.Enabled = true;
                service.Current.Whm.UseAfflatusSolace = true;
                var engineState = new FakeState { NextSnapshot = On(3, 0, Solace) };
                var engine = new Engine(engineState, new CastingService(engineState), service);
                engine.RegisterModule(new WhmModule(engineState));
                var used = new System.Collections.Concurrent.ConcurrentQueue<string>();
                engine.ActionStarted += a => used.Enqueue(a.ActionName);
                var clock = typeof(StanceWatch).GetField("_utcNow", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                object engineWatch = typeof(Engine).GetField("_stances", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(engine);
                long skew = 0;
                clock.SetValue(engineWatch, (Func<DateTime>)(() => DateTime.UtcNow.AddSeconds(System.Threading.Interlocked.Read(ref skew))));
                var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
                int ticks = 0;
                engine.Log += lines.Enqueue;
                engine.SnapshotReady += _ => System.Threading.Interlocked.Increment(ref ticks);
                engine.Start();
                Check(SpinUntil(() => System.Threading.Volatile.Read(ref ticks) >= 3, 2000) && used.IsEmpty, "STW21 a stance that is up is left alone");
                engineState.NextSnapshot = On(3, 0);
                Check(SpinUntil(() => used.Contains("Afflatus Solace"), 2000), "STW22 a stance that wears off is used again");
                service.Current.General.PauseActions = true;
                int before = System.Threading.Volatile.Read(ref ticks);
                SpinUntil(() => System.Threading.Volatile.Read(ref ticks) >= before + 3, 8000);
                System.Threading.Interlocked.Exchange(ref skew, 60);
                Check(SpinUntil(() => lines.Any(l => l == SolaceMissing + "Cure Please is paused; press Resume"), 3000),
                    "STW23 the engine says that the pause is why: " + string.Join("|", lines));
                engine.StopAsync().GetAwaiter().GetResult();
            }

            // --- MEMFAIL: validated player reads and transient read recovery ---
            {
                var validInfo = new EliteAPI.PlayerInfo
                {
                    HPMax = 4000,
                    MPMax = 1000,
                    MainJob = 3,
                    MainJobLevel = 99,
                    SubJob = 20,
                    SubJobLevel = 59,
                    Buffs = new short[32],
                };
                Check(GameStateService.TryValidatePlayerInfo(validInfo, out _),
                    "MEMVAL1 valid WHM/SCH player info accepted");
                Check(!GameStateService.TryValidatePlayerInfo(new EliteAPI.PlayerInfo(), out string zeroReason)
                    && zeroReason.Contains("main job"),
                    "MEMVAL2 zero-filled player info rejected: " + zeroReason);
                var badSub = new EliteAPI.PlayerInfo
                {
                    HPMax = 4000,
                    MPMax = 1000,
                    MainJob = 3,
                    MainJobLevel = 99,
                    SubJob = 20,
                    SubJobLevel = 0,
                };
                Check(!GameStateService.TryValidatePlayerInfo(badSub, out string subReason)
                    && subReason.Contains("sub job"),
                    "MEMVAL3 inconsistent sub-job level rejected");

                Type instanceType = typeof(EliteAPI).Assembly.GetType("FFXI.Memory.Engine.Instance");
                object resolver = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(instanceType);
                var validator = instanceType.GetMethod("ValidPlayerStruct");
                byte[] raw = new byte[0xB0];
                void Write(uint value, int offset) => BitConverter.GetBytes(value).CopyTo(raw, offset);
                Write(0x01020304, 0x00);
                Write(1176, 0x04);
                System.Text.Encoding.ASCII.GetBytes("Alternate").CopyTo(raw, 0x08);
                Write(1000, 0x5C);
                Write(4000, 0x60);
                Write(100, 0x68);
                Write(1000, 0x6C);
                raw[0x94] = 3;
                raw[0x98] = 99;
                raw[0x9C] = 20;
                raw[0xA0] = 59;
                bool Valid(uint id = 0x01020304, string name = "Alternate") => (bool)validator.Invoke(resolver,
                    new object[] { raw, 1176u, (byte)3, (byte)20, id, name });
                Check(Valid(), "MEMVAL4 identity-verified live player record accepted");
                Write(0, 0x5C);
                Check(Valid(), "MEMVAL5 dead player retains valid job data");
                Write(5000, 0x5C);
                Check(Valid(), "MEMVAL6 gear-transition HP above max does not erase job data");
                Write(2000, 0x68);
                Check(Valid(), "MEMVAL7 gear-transition MP above max does not erase job data");
                Check(!Valid(0x01020305) && !Valid(name: "Other"),
                    "MEMVAL8 stale same-index record with wrong identity rejected");
                Write(0, 0x60);
                Check(!Valid(), "MEMVAL9 record without a valid max-HP field rejected");

                var pureState = new GameStateService();
                var purePlayer = new PlayerState { MainJob = 3, MainJobLevel = 99, SubJob = 20, SubJobLevel = 59 };
                var pureSpell = new EliteAPI.ISpell { LevelRequired = new short[23] };
                pureSpell.LevelRequired[3] = 99;
                Check(pureState.MeetsSpellLevelRequirement(pureSpell, purePlayer),
                    "MEMVAL10 snapshot spell-level check needs no second live player read");

                var partyPlayer = new PlayerState
                {
                    Name = "Alternate",
                    ServerId = 1234,
                    MainJob = 3,
                    MainJobLevel = 99,
                    SubJob = 20,
                    SubJobLevel = 59,
                };
                var partyRoster = new List<PartyMemberState>
                {
                    new PartyMemberState
                    {
                        MemberNumber = 0,
                        Active = true,
                        Name = "Alternate",
                        ServerId = 1234,
                        MainJob = 3,
                        MainJobLevel = 99,
                        SubJob = 20,
                        SubJobLevel = 59,
                    },
                };
                Check(GameStateService.TryValidatePlayerPartyIdentity(partyPlayer, partyRoster, out _),
                    "MEMVAL11 matching player and party identity accepted");
                partyRoster[0].MainJobLevel = 1;
                Check(!GameStateService.TryValidatePlayerPartyIdentity(partyPlayer, partyRoster, out string mismatchReason)
                    && mismatchReason.Contains("job mismatch"),
                    "MEMVAL12 valid-looking player data rejected on party job mismatch: " + mismatchReason);

                var diagnosticState = (GameStateService)System.Runtime.CompilerServices.RuntimeHelpers
                    .GetUninitializedObject(typeof(GameStateService));
                var diagnostics = new List<string>();
                diagnosticState.PlayerDataDiagnostic += diagnostics.Add;
                var secondaryLogger = typeof(GameStateService).GetMethod("LogSecondaryJobReadFailure",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                secondaryLogger.Invoke(diagnosticState, new object[] { "synthetic read failure", null });
                secondaryLogger.Invoke(diagnosticState, new object[] { "synthetic read failure", null });
                Check(diagnostics.Count == 1 && diagnostics[0].Contains("Secondary job/level memory read failed")
                    && diagnostics[0].Contains("party slot 0"),
                    "MEMVAL13 secondary job-read failure logs explicit rate-limited diagnostics");

                var state = new FakeState { NextSnapshot = Snapshot(new short[0]) };
                var service = new SettingsService();
                service.Current.General.TickIntervalMs = 50;
                var engine = new Engine(state, new CastingService(state), service);
                var stub = new StubModule();
                stub.ToOffer.Add(new ActionCandidate
                {
                    Category = ActionCategory.Cure,
                    Score = 10,
                    ActionName = "Cure",
                    TargetName = "<me>",
                });
                engine.RegisterModule(stub);
                var executed = new System.Threading.ManualResetEventSlim(false);
                var logs = new List<string>();
                int snapshots = 0;
                engine.ActionExecuted += _ => executed.Set();
                engine.SnapshotReady += _ => snapshots++;
                engine.Log += logs.Add;
                state.SetLoginStatus(2);
                engine.Start();
                Check(executed.Wait(TimeSpan.FromSeconds(2)), "MEMFAIL1 valid snapshot acts before outage");

                executed.Reset();
                int resets = stub.ZoneResets;
                int beforeOutage = snapshots;
                state.DataUnavailable = true;
                state.NextSnapshot = null;
                Check(SpinUntil(() => snapshots > beforeOutage + 1, 2000),
                    "MEMFAIL2 unreadable ticks continue without publishing job zero");
                Check(!executed.Wait(TimeSpan.FromMilliseconds(600))
                    && stub.ZoneResets == resets && !engine.PausedByZone
                    && !logs.Any(line => line.StartsWith("Capability audit:")),
                    "MEMFAIL3 outage holds actions without zoning or a false capability audit");

                state.DataUnavailable = false;
                state.NextSnapshot = Snapshot(new short[0]);
                Check(executed.Wait(TimeSpan.FromSeconds(2)) && stub.ZoneResets == resets,
                    "MEMFAIL4 valid read resumes decisions without a spurious zone reset");
                engine.StopAsync().GetAwaiter().GetResult();
            }

            // --- GS: global settings / job-combo nav filtering ---
            {
                // GS1: combo parsing from profile names.
                Check(ProfileService.TryComboFromProfileName("WHM_SCH", out byte m1, out byte s1) && m1 == 3 && s1 == 20,
                    "GS1a WHM_SCH -> WHM/SCH");
                Check(ProfileService.TryComboFromProfileName("Self_BRD_NIN", out byte m2, out byte s2) && m2 == 10 && s2 == 13,
                    "GS1b character-prefixed combo");
                Check(ProfileService.TryComboFromProfileName("WHM", out byte m3, out byte s3) && m3 == 3 && s3 == 0,
                    "GS1c solo job");
                Check(!ProfileService.TryComboFromProfileName("default", out _, out _)
                    && !ProfileService.TryComboFromProfileName("MySettings", out _, out _)
                    && !ProfileService.TryComboFromProfileName(null, out _, out _),
                    "GS1d unparseable names fail open");
                // Case-sensitive: a lowercase trailing token is a name, not a job.
                Check(!ProfileService.TryComboFromProfileName("Ally_whm", out _, out _),
                    "GS1e lowercase token is not a job abbreviation");

                // GS2: nav matrix. Default (filter off) shows everything.
                var all = SettingsNavigation.Build(false, 3, 20);
                Check(all.Count(i => !i.IsHeader && i.JobId != 0) == 5
                    && all.Count(i => i.IsHeader) == 4,
                    "GS2a filter off -> all 5 job pages, all headers");

                var filtered = SettingsNavigation.Build(true, 3, 20);
                var filteredPages = filtered.Where(i => !i.IsHeader && i.JobId != 0).ToList();
                Check(filteredPages.Count == 2
                    && filteredPages.Any(i => i.PageKey == "White Mage" && i.Label == "White Mage")
                    && filteredPages.Any(i => i.PageKey == "Scholar" && i.Label == "Scholar (sub)"),
                    "GS2b WHM_SCH filter -> WHM + Scholar (sub), sub labeled: "
                    + string.Join(",", filteredPages.Select(i => i.Label)));
                Check(filtered.Any(i => i.IsHeader && i.Label.Contains("Jobs")),
                    "GS2c Jobs header kept when job pages remain");

                var brdOnly = SettingsNavigation.Build(true, 10, 13);
                Check(brdOnly.Count(i => !i.IsHeader && i.JobId != 0) == 1
                    && brdOnly.Any(i => i.PageKey == "Bard"),
                    "GS2d BRD_NIN filter -> Bard only");

                var failOpen = SettingsNavigation.Build(true, 0, 0);
                Check(failOpen.Count(i => !i.IsHeader && i.JobId != 0) == 5,
                    "GS2e unknown combo fails open (all pages)");

                var forced = SettingsNavigation.Build(true, 3, 20, "Bard");
                Check(forced.Any(i => i.PageKey == "Bard"),
                    "GS2f deep-link beats the filter (forced page included)");

                var solo = SettingsNavigation.Build(true, 3, 0);
                Check(solo.Count(i => !i.IsHeader && i.JobId != 0) == 1
                    && solo.Any(i => i.PageKey == "White Mage"),
                    "GS2g solo WHM -> WHM only");
            }

            // --- CA: capability audit + engine-side suppression ---
            {
                var state = new FakeState();
                var auditSettings = new CurePleaseSettings();
                foreach (CureTierSettings tier in auditSettings.Cures.Tiers) tier.Enabled = false;
                foreach (CureTierSettings tier in auditSettings.Curaga.Tiers) tier.Enabled = false;
                auditSettings.Curaga.Enabled = false;
                auditSettings.Debuffs.Enabled = false;
                auditSettings.Cures.Tiers[2].Enabled = true; // Cure IV
                auditSettings.Whm.Enabled = true;
                auditSettings.Whm.UseDevotion = true;

                GameSnapshot whmSnap = Snapshot(new short[0]);
                whmSnap.Player.MainJob = 3;
                whmSnap.Player.SubJob = 0;
                state.Unlearned.Add("any");
                state.UnavailableAbilities.Add("Devotion");
                IReadOnlyList<string> issues = CapabilityAudit.FindIssues(state, auditSettings, whmSnap.Player);
                Check(issues.Count == 2
                      && issues.Any(i => i.Contains("Cures: Cure IV — not learned"))
                      && issues.Any(i => i.Contains("White Mage: Devotion — not available")),
                    "CA1 reports unavailable configured spell and ability: " + string.Join("|", issues));

                state.Unlearned.Clear();
                state.UnavailableAbilities.Clear();
                state.SpellLevelOk = false;
                issues = CapabilityAudit.FindIssues(state, auditSettings, whmSnap.Player);
                Check(issues.Count == 1 && issues[0].Contains("current main/sub job levels"),
                    "CA2 job/level gate is audited: " + string.Join("|", issues));

                state.SpellLevelOk = true;
                state.UnavailableAbilities.Add("any");
                whmSnap.Player.MainJob = 10;
                whmSnap.Player.SubJob = 13;
                issues = CapabilityAudit.FindIssues(state, auditSettings, whmSnap.Player);
                Check(issues.Count == 0, "CA3 retained settings for unrelated jobs are ignored");

                state.UnavailableAbilities.Clear();
                var bardSettings = new CurePleaseSettings();
                foreach (CureTierSettings tier in bardSettings.Cures.Tiers) tier.Enabled = false;
                foreach (CureTierSettings tier in bardSettings.Curaga.Tiers) tier.Enabled = false;
                bardSettings.Curaga.Enabled = false;
                bardSettings.Debuffs.Enabled = false;
                bardSettings.Bard.Enabled = true;
                bardSettings.Bard.PartySongs.Add("Honor March");
                GameSnapshot brdSnap = Snapshot(new short[0]);
                Check(CapabilityAudit.FindIssues(state, bardSettings, brdSnap.Player).Count == 0,
                    "CA4 instrument-granted Honor March is exempt from the resource check");

                // CA4b: enabled Rapture is audited like any other ability
                var schAuditSettings = new CurePleaseSettings();
                foreach (CureTierSettings tier in schAuditSettings.Cures.Tiers) tier.Enabled = false;
                foreach (CureTierSettings tier in schAuditSettings.Curaga.Tiers) tier.Enabled = false;
                schAuditSettings.Curaga.Enabled = false;
                schAuditSettings.Debuffs.Enabled = false;
                schAuditSettings.Sch.Enabled = true;
                schAuditSettings.Sch.UseRapture = true;
                GameSnapshot schSnap = Snapshot(new short[0]);
                schSnap.Player.MainJob = 20;
                schSnap.Player.SubJob = 0;
                state.UnavailableAbilities.Add("Rapture");
                issues = CapabilityAudit.FindIssues(state, schAuditSettings, schSnap.Player);
                Check(issues.Count == 1 && issues[0].Contains("Scholar: Rapture — not available"),
                    "CA4b unavailable Rapture is audited: " + string.Join("|", issues));
                state.UnavailableAbilities.Clear();

                var gateState = new FakeState();
                var gateSettings = new SettingsService();
                gateSettings.Current.General.TickIntervalMs = 50;
                var gateEngine = new Engine(gateState, new CastingService(gateState), gateSettings);
                var gateStub = new StubModule();
                gateStub.ToOffer.Add(new ActionCandidate
                {
                    Category = ActionCategory.Cure,
                    Score = 10,
                    ActionName = "Cure",
                    TargetName = "<me>",
                });
                gateEngine.RegisterModule(gateStub);
                var gateExecuted = new System.Threading.ManualResetEventSlim(false);
                var logs = new List<string>();
                gateEngine.ActionExecuted += _ => gateExecuted.Set();
                gateEngine.Log += logs.Add;
                gateState.SetLoginStatus(2);
                gateState.NextSnapshot = Snapshot(new short[0]);
                gateState.Unlearned.Add("any");
                gateEngine.Start();
                Check(SpinUntil(() => logs.Any(l => l.StartsWith("Capability audit:")), 2000),
                    "CA5 audit runs at engine start");

                Check(!gateExecuted.Wait(TimeSpan.FromMilliseconds(500)), "CA6 inaccessible candidate is suppressed");
                gateState.Unlearned.Clear();
                Check(gateExecuted.Wait(TimeSpan.FromSeconds(2)), "CA7 accessible candidate passes the gate");

                int audits = logs.Count(l => l.StartsWith("Capability audit:"));
                gateState.Unlearned.Add("any");
                GameSnapshot jobChange = Snapshot(new short[0]);
                jobChange.Player.MainJob = 3;
                gateState.NextSnapshot = jobChange;
                Check(SpinUntil(() => logs.Count(l => l.StartsWith("Capability audit:")) == audits + 1, 2000),
                    "CA8 job change re-runs the audit");

                CurePleaseSettings changed = gateSettings.Current.DeepClone();
                changed.General.TickIntervalMs = 51;
                gateSettings.Adopt(changed);
                Check(SpinUntil(() => logs.Count(l => l.StartsWith("Capability audit:")) == audits + 2, 2000),
                    "CA9 settings change re-runs the audit");

                jobChange.Player.MainJobMasterLevel = 1;
                Check(SpinUntil(() => logs.Count(l => l.StartsWith("Capability audit:")) == audits + 3, 2000),
                    "CA10 master-level change re-runs the audit");
                gateEngine.StopAsync().GetAwaiter().GetResult();
            }

            // --- PS: sticky manual profiles when global auto-switch is off ---
            {
                string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cp_profile_switch_test");
                if (System.IO.Directory.Exists(dir))
                {
                    System.IO.Directory.Delete(dir, true);
                }

                var settings = new SettingsService();
                var profiles = new ProfileService(settings, dir);
                var brd = new CurePleaseSettings();
                var whm = new CurePleaseSettings();
                settings.Save(brd, System.IO.Path.Combine(dir, "BRD_NIN.json"));
                settings.Save(whm, System.IO.Path.Combine(dir, "WHM_SCH.json"));

                GameSnapshot Context(byte mainJob, byte subJob)
                {
                    GameSnapshot snap = Snapshot(new short[0]);
                    snap.Player.MainJob = mainJob;
                    snap.Player.SubJob = subJob;
                    return snap;
                }

                int switches = 0;
                string suppressed = null;
                profiles.ProfileSwitched += _ => switches++;
                profiles.SwitchSuppressed += candidate => suppressed = candidate;

                Check(new GlobalSettings().AutoSwitchProfiles, "PS1 global auto-switch defaults on");
                Check(profiles.ConsiderSnapshot(Context(10, 13)) && profiles.ActiveName == "BRD_NIN",
                    "PS2 matching context auto-switches by default");
                Check(profiles.SwitchTo("WHM_SCH") && switches == 2, "PS3 manual profile selection succeeds");

                profiles.AutoSwitchEnabled = false;
                Check(!profiles.ConsiderSnapshot(Context(3, 20)) && profiles.ActiveName == "WHM_SCH"
                      && switches == 2 && suppressed == null,
                    "PS4a same-context matching profile is not spuriously suppressed");
                Check(!profiles.ConsiderSnapshot(Context(10, 13)) && profiles.ActiveName == "WHM_SCH"
                      && switches == 2 && suppressed == "BRD_NIN",
                    "PS4b context change stays on manual profile and reports candidate");
                suppressed = null;
                Check(!profiles.ConsiderSnapshot(Context(10, 13)) && suppressed == null,
                    "PS4c repeated snapshot does not repeat suppression notice");
                Check(!profiles.ConsiderSnapshot(Context(21, 1)) && profiles.ActiveName == "WHM_SCH"
                      && suppressed == null,
                    "PS4d context without a matching profile stays silent");

                profiles.AutoSwitchEnabled = true;
                Check(profiles.ConsiderSnapshot(Context(10, 13)) && profiles.ActiveName == "BRD_NIN"
                      && switches == 3,
                    "PS5 re-enabling resumes switching on the next context change");

                string retryPath = System.IO.Path.Combine(dir, "RDM_NIN.json");
                System.IO.File.WriteAllText(retryPath, "{ invalid json");
                Check(!profiles.ConsiderSnapshot(Context(5, 13)), "PS6a corrupt automatic profile load fails");
                settings.Save(new CurePleaseSettings(), retryPath);
                Check(profiles.ConsiderSnapshot(Context(5, 13)) && profiles.ActiveName == "RDM_NIN",
                    "PS6b the same job context retries after the profile becomes readable");
                Check(Stratagems.AvailableCharges(-1, 5) == 0,
                    "PS7 unreadable stratagem recast produces zero charges");

                System.IO.Directory.Delete(dir, true);
            }

            // --- SI: stratagem intent registry ---
            {
                var intents = new StratagemIntents();
                var claimLogs = new List<string>();
                intents.ClaimAdded += claimLogs.Add;

                Check(intents.Count == 0 && !intents.IsHeldByOther(StatusEffect.Accession, "Buffs"),
                    "SI1a empty registry holds nothing");

                intents.Add(StatusEffect.Accession, "Buffs", "Protect V", "Accession (before Protect V)");
                Check(intents.Count == 1 && claimLogs.Count == 1 && claimLogs[0].Contains("Buffs"),
                    "SI1b claim recorded and logged");
                Check(intents.IsHeldByOther(StatusEffect.Accession, "Cures")
                      && !intents.IsHeldByOther(StatusEffect.Accession, "Buffs"),
                    "SI1c IsHeldByOther distinguishes owner from others");

                // Consumption blocking: another module's Cure IV eats Accession -> blocked.
                Check(intents.BlocksSpell("Cure IV", "Cures"), "SI2a other module's cure blocked by Accession claim");
                Check(!intents.BlocksSpell("Cure V", "Cures"), "SI2b Cure V/VI are not Accession-compatible -> not blocked");
                Check(intents.BlocksSpell("Poisona", "Debuffs"), "SI2c -na removal blocked by Accession claim");
                Check(!intents.BlocksSpell("Fire", "Cures"), "SI2d non-consuming spell not blocked");

                // Owner: the intended spell passes, a different Accession-compatible spell is held.
                Check(!intents.BlocksSpell("Protect V", "Buffs"), "SI3a owner's intended spell passes");
                Check(intents.BlocksSpell("Regen", "Buffs"), "SI3b owner's other compatible buff held");

                // Prune: unseen claim survives (JA packet lag); seen-then-gone clears.
                intents.Prune(new short[0]);
                Check(intents.Count == 1, "SI4a unseen claim survives prune");
                intents.Prune(new short[] { (short)StatusEffect.Accession });
                intents.Prune(new short[0]);
                Check(intents.Count == 0, "SI4b consumed buff clears the claim");

                // Divine Seal: cures are never blocked by a DS claim.
                intents.Add(StatusEffect.Divine_Seal, "Debuffs", "Poisona", "Divine Seal (before group Poisona)");
                Check(!intents.BlocksSpell("Cure IV", "Cures"), "SI5a cures ignore DS claims (life-saver wins)");
                Check(intents.IsHeldByOther(StatusEffect.Divine_Seal, "Cures"), "SI5b competing DS prep still suppressed");
                intents.Clear();
                Check(intents.Count == 0, "SI6 Clear empties the registry");

                // SpellConsumes mapping spot checks.
                Check(StratagemIntents.SpellConsumes("Curaga", StatusEffect.Rapture)
                      && StratagemIntents.SpellConsumes("Protect", StatusEffect.Majesty)
                      && !StratagemIntents.SpellConsumes("Protectra V", StatusEffect.Majesty)
                      && !StratagemIntents.SpellConsumes("Poisona", StatusEffect.Perpetuance),
                    "SI7 SpellConsumes mapping (Rapture/Majesty/Perpetuance)");
            }

            // --- SI-E: engine-level intent flow (claim -> suppression -> emergency override) ---
            {
                var state = new FakeState();
                state.SendOk = true;
                state.NextCastBarPercent = 1f; // ignored: action packets drive outcomes
                var casting = new CastingService(state);
                var service = new SettingsService();
                service.Current.General.TickIntervalMs = 50;
                var engine = new Engine(state, casting, service);
                var buffs = new StubModule { ModuleName = "Buffs" };
                var cures = new StubModule { ModuleName = "Cures" };
                var removals = new StubModule { ModuleName = "Debuffs" };
                engine.RegisterModule(buffs);
                engine.RegisterModule(cures);
                engine.RegisterModule(removals);
                var executed = new List<string>();
                engine.ActionExecuted += r => executed.Add(r.SpellName);
                var logs = new List<string>();
                engine.Log += logs.Add;
                state.SetLoginStatus(2);
                state.NextSnapshot = Snapshot(new short[0]);

                // Buffs preps Accession for Protect V; claim records on JA success.
                buffs.ToOffer = new List<ActionCandidate>
                {
                    new ActionCandidate
                    {
                        Category = ActionCategory.JobAbility, Score = 10, ActionName = "Accession",
                        TargetName = "<me>", IsJobAbility = true,
                        PrepBuff = StatusEffect.Accession, PrepForSpell = "Protect V",
                        Description = "Accession (before Protect V)",
                    },
                };
                engine.Start();
                var eventCts = new System.Threading.CancellationTokenSource();
                Task eventPump = Task.Run(async () =>
                {
                    while (!eventCts.IsCancellationRequested)
                    {
                        if (state.SentCommands.Any(c => c.StartsWith("/ma ", StringComparison.Ordinal)))
                        {
                            casting.NotifyCastEvent(CastEventKind.Finished);
                        }
                        await Task.Delay(25);
                    }
                });
                Check(SpinUntil(() => executed.Contains("Accession"), 6000), "SIE1 prep JA executes");
                Check(SpinUntil(() => logs.Any(l => l.Contains("claimed by Buffs")), 2000), "SIE2 claim recorded");

                // Non-emergency cure from another module is suppressed while the claim lives.
                buffs.ToOffer = new List<ActionCandidate>
                {
                    new ActionCandidate
                    {
                        Category = ActionCategory.BuffUpkeep, Score = 10, ActionName = "Protect V",
                        TargetName = "<me>", Description = "Protect V",
                    },
                };
                cures.ToOffer = new List<ActionCandidate>
                {
                    new ActionCandidate
                    {
                        Category = ActionCategory.Cure, Score = 50, ActionName = "Cure IV",
                        TargetName = "<me>", Description = "Cure IV -> Self",
                    },
                };
                Check(SpinUntil(() => executed.Contains("Protect V"), 8000), "SIE3 owner's intended cast fires");
                Check(!executed.Contains("Cure IV"), "SIE4 non-emergency cure suppressed by claim");

                // Emergency cure bypasses the claim and a higher-scored routine removal.
                cures.ToOffer = new List<ActionCandidate>
                {
                    new ActionCandidate
                    {
                        Category = ActionCategory.Cure, Score = 50, ActionName = "Cure IV",
                        TargetName = "<me>", IsEmergency = true, Description = "Cure IV -> Self (emergency)",
                    },
                };
                removals.ToOffer = new List<ActionCandidate>
                {
                    new ActionCandidate
                    {
                        Category = ActionCategory.DebuffRemoval, Score = 144, ActionName = "Blindna",
                        TargetName = "<me>", Description = "Blindna -> Self",
                    },
                };
                Check(SpinUntil(() => executed.Contains("Cure IV"), 8000), "SIE5 emergency cure breaks through");
                int emergencyIndex = executed.IndexOf("Cure IV");
                Check(emergencyIndex >= 0 && !executed.Take(emergencyIndex).Contains("Blindna"),
                    "SIE6 emergency cure executes before a higher-scored routine removal");
                Check(logs.Any(l => l.Contains("Emergency dispatch: Cure IV -> <me>")
                        && l.Contains("PL HP=") && l.Contains("locks=") && l.Contains("Cure IV=")),
                    "SIE7 emergency dispatch logs PL state and cure readiness before the outcome");

                engine.StopAsync().GetAwaiter().GetResult();
                eventCts.Cancel();
                eventPump.GetAwaiter().GetResult();
                eventCts.Dispose();
            }

            // --- MP: out-of-party PL uses the monitored client's party ---
            {
                PartyMemberState Member(string name, byte number, byte hpp = 100) => new PartyMemberState
                {
                    Active = true, Name = name, MemberNumber = number, PartyIndex = 0,
                    CurrentHP = 400, CurrentHPP = hpp, Zone = 0, TargetIndex = (uint)(100 + number),
                };

                var plSolo = new List<PartyMemberState> { Member("Pl", 0) };
                var plParty = new List<PartyMemberState> { Member("Pl", 0), Member("Other", 1) };
                var monitoredParty = new List<PartyMemberState>
                {
                    Member("Tank", 0, 40), Member("Ally", 1, 50), Member("Third", 2, 60),
                };

                Check(GameStateService.ShouldUseMonitoredParty("Pl", "Tank", plSolo, monitoredParty),
                    "MP1 solo PL selects the monitored party");
                Check(GameStateService.ShouldUseMonitoredParty("Pl", "Tank", new List<PartyMemberState>(), monitoredParty),
                    "MP2 empty PL roster selects the monitored party");
                Check(!GameStateService.ShouldUseMonitoredParty("Pl", "Tank", plParty, monitoredParty),
                    "MP3 PL's own party takes precedence");
                Check(!GameStateService.ShouldUseMonitoredParty("Pl", "Tank", plSolo,
                        new List<PartyMemberState> { Member("Ally", 1) })
                      && !GameStateService.ShouldUseMonitoredParty("Pl", null, plSolo, monitoredParty),
                    "MP4 monitored character must be attached and in the roster");

                GameSnapshot CrossSnapshot(short[] buffs, byte mainJob = 20)
                {
                    GameSnapshot snap = SchSnapshot(buffs, mainJob: mainJob);
                    snap.Player.Name = "Pl";
                    snap.MonitoredName = "Tank";
                    snap.PartyFromMonitored = true;
                    snap.PartyMembers = monitoredParty;
                    return snap;
                }

                var cureSettings = new CurePleaseSettings();
                cureSettings.Cures.UseMajesty = true;
                var cureModule = new CureModule(new FakeState());
                var cureCandidates = new List<ActionCandidate>();
                cureModule.AddCandidates(CrossSnapshot(new short[0], mainJob: 7), cureSettings, cureCandidates);
                Check(cureCandidates.Any(c => c.Category == ActionCategory.Cure && c.TargetName == "Ally")
                      && cureCandidates.Any(c => c.Category == ActionCategory.Cure && c.TargetName == "Tank")
                      && !cureCandidates.Any(c => c.ActionName == "Majesty"),
                    "MP5 monitored roster yields named cures but no Majesty");

                var curagaModule = new CuragaModule(new FakeState());
                var curagaCandidates = new List<ActionCandidate>();
                curagaModule.AddCandidates(CrossSnapshot(new short[0]), new CurePleaseSettings(), curagaCandidates);
                Check(curagaCandidates.Count == 0, "MP6 native Curaga stays blocked outside the PL's party");

                var accessionSettings = new CurePleaseSettings();
                accessionSettings.Curaga.UseAccession = true;
                curagaModule.AddCandidates(CrossSnapshot(new short[] { (short)StatusEffect.Light_Arts }),
                    accessionSettings, curagaCandidates = new List<ActionCandidate>());
                Check(curagaCandidates.Count == 0, "MP7 cross-party Accession is opt-in");

                accessionSettings.Curaga.UseAccessionOnMonitoredParty = true;
                curagaModule.AddCandidates(CrossSnapshot(new short[] { (short)StatusEffect.Light_Arts }),
                    accessionSettings, curagaCandidates = new List<ActionCandidate>());
                Check(curagaCandidates.Count == 1 && curagaCandidates[0].ActionName == "Accession"
                      && curagaCandidates[0].IsJobAbility,
                    "MP8 opt-in preps Accession for the monitored party");

                curagaModule.AddCandidates(CrossSnapshot(new short[]
                    {
                        (short)StatusEffect.Light_Arts, (short)StatusEffect.Accession,
                    }), accessionSettings, curagaCandidates = new List<ActionCandidate>());
                Check(curagaCandidates.Count == 1
                      && curagaCandidates[0].Category == ActionCategory.Curaga
                      && curagaCandidates[0].ActionName.StartsWith("Cure", StringComparison.Ordinal)
                      && !curagaCandidates[0].ActionName.StartsWith("Curaga", StringComparison.Ordinal)
                      && curagaCandidates[0].TargetName == "Tank",
                    "MP9 Accession cure targets an injured monitored-party member");

                var noChargeState = new FakeState { NextStratagemRecast = 240 };
                curagaModule = new CuragaModule(noChargeState);
                curagaModule.AddCandidates(CrossSnapshot(new short[] { (short)StatusEffect.Light_Arts }),
                    accessionSettings, curagaCandidates = new List<ActionCandidate>());
                Check(curagaCandidates.Count == 0, "MP10 no-charge case never falls back to native Curaga");

                string legacyPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "legacy_monitored_accession_test.xml");
                System.IO.File.WriteAllText(legacyPath, "<MySettings><accessionCure>true</accessionCure></MySettings>");
                LegacySettingsImporter.ImportResult imported = LegacySettingsImporter.Import(legacyPath);
                Check(imported.Settings.Curaga.UseAccession
                      && imported.Settings.Curaga.UseAccessionOnMonitoredParty,
                    "MP11 legacy Accession-cure import enables monitored-party path");
                System.IO.File.Delete(legacyPath);
                Check(!new CurePleaseSettings().Curaga.UseAccessionOnMonitoredParty,
                    "MP12 new profiles default cross-party Accession off");

                var state = new FakeState
                {
                    SendOk = true,
                    NextCastBarPercent = 1f,
                    NextSnapshot = CrossSnapshot(new short[0], mainJob: 3),
                };
                state.SetLoginStatus((int)LoginStatus.LoggedIn);
                var settingsService = new SettingsService();
                settingsService.Current.General.TickIntervalMs = 50;
                var engine = new Engine(state, new CastingService(state), settingsService);
                engine.RegisterModule(new CureModule(state));
                engine.Start();
                Check(SpinUntil(() => state.SentCommands.Any(c => c.StartsWith("/ma \"Cure", StringComparison.Ordinal)
                        && c.EndsWith(" Tank", StringComparison.Ordinal)), 6000),
                    "MP13 engine sends the PL's named cure to the monitored party: "
                    + string.Join("|", state.SentCommands));
                engine.StopAsync().GetAwaiter().GetResult();
            }

            // --- PK: packet-only cast outcomes and exact buff remaining times ---
            {
                var state = new FakeState { SendOk = true, NextCastBarPercent = 0.25f };
                var casting = new CastingService(state);

                Task<CastResult> cast = casting.CastAsync("Victory March", "<me>", System.Threading.CancellationToken.None);
                Check(SpinUntil(() => state.SentCommands.Count == 1, 1000),
                    "PK1 command does not wait for stale cast-bar progress");
                casting.NotifyCastEvent(CastEventKind.Finished);
                CastResult result = cast.GetAwaiter().GetResult();
                Check(result.Succeeded && result.Elapsed < TimeSpan.FromSeconds(2),
                    "PK2 action packet resolves a fast-cast song immediately: " + result.Elapsed.TotalSeconds.ToString("0.00") + "s");

                cast = casting.CastAsync("Valor Minuet IV", "<me>", System.Threading.CancellationToken.None);
                SpinUntil(() => state.SentCommands.Count == 2, 1000);
                casting.NotifyCastEvent(CastEventKind.Blocked);
                System.Threading.Thread.Sleep(100);
                casting.NotifyCastEvent(CastEventKind.Finished);
                result = cast.GetAwaiter().GetResult();
                Check(result.Succeeded && result.Detail.Contains("rejected first"),
                    "PK3 stray blocked packet is superseded by the real finish");

                cast = casting.CastAsync("Army's Paeon", "<me>", System.Threading.CancellationToken.None);
                SpinUntil(() => state.SentCommands.Count == 3, 1000);
                casting.NotifyCastEvent(CastEventKind.Blocked);
                result = cast.GetAwaiter().GetResult();
                Check(result.Outcome == CastOutcome.NotStarted && result.Elapsed < TimeSpan.FromSeconds(3),
                    "PK4 genuine blocked packet fails within the grace window");

                cast = casting.CastAsync("Valor Minuet V", "<me>", System.Threading.CancellationToken.None,
                    TimeSpan.FromMilliseconds(1400));
                SpinUntil(() => state.SentCommands.Count == 4, 1000);
                casting.NotifyCastEvent(CastEventKind.Finished);
                result = cast.GetAwaiter().GetResult();
                Check(result.Succeeded && result.Elapsed >= TimeSpan.FromMilliseconds(1300)
                      && result.Elapsed < TimeSpan.FromSeconds(3),
                    "PK4b song-specific 1.4-second post-completion settle: "
                    + result.Elapsed.TotalSeconds.ToString("0.00") + "s");
                Check(state.CastBarReads == 0, "PK5 cast outcome never reads the cast bar");

                Check(AddonListener.TryParseBuffTimeMessage(
                        "CUREPLEASE_bufftimes_Self_198:42,198:17,214:90",
                        out string timedName, out BuffTimeRemaining[] times)
                      && timedName == "Self" && times.Length == 3
                      && times[0].Seconds == 42 && times[1].Seconds == 17 && times[2].BuffId == 214,
                    "PK6 buff-time parser preserves duplicate song families");
                Check(AddonListener.TryParseBuffTimeMessage("CUREPLEASE_bufftimes_Self_",
                        out timedName, out times) && times.Length == 0,
                    "PK7 empty buff-time report clears local timers");
                Check(!AddonListener.TryParseBuffTimeMessage("CUREPLEASE_bufftimes_Self_198:-1",
                        out timedName, out times),
                    "PK8 malformed negative buff time rejected");

                var dataSources = typeof(EliteAPI).Assembly.GetType("FFXI.Memory.Engine.DataSources");
                var buildBuffTimes = dataSources.GetMethod("BuildBuffTimes",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                const long sampleNow = 1795153553;
                uint sampleTicks = unchecked((uint)((sampleNow - 1009810800L) * 60L));
                byte[] rawBuffs = new byte[0xC0];
                Action<int, short, uint> setBuff = (slot, buffId, expiry) =>
                {
                    BitConverter.GetBytes(buffId).CopyTo(rawBuffs, slot * 2);
                    BitConverter.GetBytes(expiry).CopyTo(rawBuffs, 0x40 + slot * 4);
                };
                setBuff(0, 198, sampleTicks + 342 * 60 + 24);
                setBuff(1, 198, sampleTicks + 17 * 60);
                setBuff(2, 214, sampleTicks + 90 * 60);
                var memoryTimes = (EliteAPI.BuffTimeRemaining[])buildBuffTimes.Invoke(
                    null, new object[] { rawBuffs, sampleNow });
                Check(memoryTimes.Length == 3 && memoryTimes[0].BuffId == 198
                      && memoryTimes[0].Seconds == 342 && memoryTimes[1].Seconds == 17
                      && memoryTimes[2].Seconds == 90,
                    "PK8b memory buff times preserve slots, duplicates, and exact countdowns");
                setBuff(2, 214, sampleTicks - 120);
                memoryTimes = (EliteAPI.BuffTimeRemaining[])buildBuffTimes.Invoke(
                    null, new object[] { rawBuffs, sampleNow });
                Check(memoryTimes[2].Seconds == 0, "PK8c expired memory buff clamps to zero");
                memoryTimes = (EliteAPI.BuffTimeRemaining[])buildBuffTimes.Invoke(
                    null, new object[] { new byte[0xC0], sampleNow });
                Check(memoryTimes.Length == 0, "PK8d valid empty memory block stays empty");
                Check(buildBuffTimes.Invoke(null, new object[] { new byte[1], sampleNow }) == null,
                    "PK8e malformed memory block reports unavailable");

                const long wrapNow = 1081393588; // 60 Hz Vana'diel clock = 0xFFFFFFF0
                rawBuffs = new byte[0xC0];
                BitConverter.GetBytes((short)198).CopyTo(rawBuffs, 0);
                BitConverter.GetBytes((uint)0x68).CopyTo(rawBuffs, 0x40);
                memoryTimes = (EliteAPI.BuffTimeRemaining[])buildBuffTimes.Invoke(
                    null, new object[] { rawBuffs, wrapNow });
                Check(memoryTimes.Length == 1 && memoryTimes[0].Seconds == 2,
                    "PK8f memory buff countdown handles clock wraparound");

                const int port = 19783;
                using (var listener = new AddonListener())
                using (var sender = new System.Net.Sockets.UdpClient())
                {
                    listener.Start(port);
                    byte[] bytes = System.Text.Encoding.UTF8.GetBytes(
                        listener.AddAuthentication("CUREPLEASE_bufftimes_Self_198:42,198:17,214:90"));
                    sender.Send(bytes, bytes.Length, new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, port));
                    BuffTimeRemaining[] received = null;
                    SpinUntil(() => (received = listener.GetBuffTimeSnapshot("Self", TimeSpan.FromSeconds(5))).Length == 3, 2000);
                    Check(received != null && received.Length == 3 && received[0].BuffId == 198 && received[1].BuffId == 198,
                        "PK9 UDP buff-time feed reaches the snapshot provider");
                    int before = received[0].Seconds;
                    System.Threading.Thread.Sleep(1100);
                    BuffTimeRemaining[] aged = listener.GetBuffTimeSnapshot("Self", TimeSpan.FromSeconds(5));
                    Check(aged.Length == 3 && aged[0].Seconds < before,
                        "PK9b remaining seconds count down after packet arrival");
                }

                var bardState = new FakeState();
                var bard = new BardModule(bardState);
                CurePleaseSettings settings = Settings(b =>
                {
                    b.UseNitro = false;
                    b.PartySongs = new List<string> { "Victory March" };
                });
                List<ActionCandidate> candidates = Tick(bard, Snapshot(new short[0]), settings);
                Check(candidates.Count == 1, "PK10 precondition: initial song offered");
                bard.OnActionExecuted(candidates[0], Success(candidates[0]));

                GameSnapshot fresh = Snapshot(new short[] { 214 });
                candidates = Tick(bard, fresh, settings);
                Check(candidates.Count == 0, "PK11 configured duration fallback keeps a fresh song");

                fresh.PlayerBuffTimes = new[]
                {
                    new BuffTimeRemaining { BuffId = 214, Seconds = 10 },
                };
                candidates = Tick(bard, fresh, settings);
                Check(candidates.Count == 1 && candidates[0].ActionName == "Victory March",
                    "PK12 exact 10-second expiry triggers the refresh margin");
                bard.OnActionDispatched(candidates[0]);
                bard.OnActionExecuted(candidates[0], Success(candidates[0]));

                fresh.PlayerBuffTimes = new[]
                {
                    new BuffTimeRemaining { BuffId = 214, Seconds = 90 },
                };
                candidates = Tick(bard, fresh, settings);
                Check(candidates.Count == 0, "PK13 exact 90-second expiry suppresses a premature refresh");
            }

            // --- SEL: legacy per-member enable selections ---
            {
                var selections = new PartyMemberSelections();
                Check(selections.IsEnabled("Ally"), "SEL1 members default to checked");
                selections.SetEnabled("Ally", false);
                Check(!selections.IsEnabled("ally"), "SEL2 selection is case-insensitive");

                PartyMemberState Hurt(string name, uint targetIndex) => new PartyMemberState
                {
                    Active = true, Name = name, CurrentHP = 400, CurrentHPP = 50,
                    Zone = 0, TargetIndex = targetIndex, PartyIndex = 0,
                };

                GameSnapshot snap = SchSnapshot(new short[0], mainJob: 3);
                snap.PartyMemberSelections = selections;
                snap.PartyMembers = new List<PartyMemberState> { Hurt("Ally", 100), Hurt("Other", 101) };

                var cure = new CureModule(new FakeState());
                var candidates = new List<ActionCandidate>();
                cure.AddCandidates(snap, new CurePleaseSettings(), candidates);
                Check(!candidates.Any(c => c.TargetName == "Ally")
                      && candidates.Any(c => c.Category == ActionCategory.Cure && c.TargetName == "Other"),
                    "SEL3 unchecked member is excluded from single-target cures");

                var curagaSettings = new CurePleaseSettings();
                curagaSettings.Curaga.RequiredMembers = 2;
                var curaga = new CuragaModule(new FakeState());
                candidates = new List<ActionCandidate>();
                curaga.AddCandidates(snap, curagaSettings, candidates);
                Check(candidates.Count == 0, "SEL4 unchecked member does not satisfy the Curaga count");
                selections.SetEnabled("ALLY", true);
                candidates = new List<ActionCandidate>();
                curaga.AddCandidates(snap, curagaSettings, candidates);
                Check(candidates.Any(c => c.Category == ActionCategory.Curaga),
                    "SEL5 rechecking restores Curaga eligibility");

                selections.SetEnabled("Ally", false);
                snap.PartyBuffs = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Ally"] = new short[] { (short)StatusEffect.Poison },
                    ["Other"] = new short[] { (short)StatusEffect.Poison },
                };
                var debuffSettings = new CurePleaseSettings();
                debuffSettings.Debuffs.Enabled = true;
                debuffSettings.Debuffs.EnabledRemovals = new List<string> { "Poison" };
                debuffSettings.Debuffs.GroupRemovalMinCount = 0;
                var debuff = new DebuffModule(new FakeState());
                candidates = new List<ActionCandidate>();
                debuff.AddCandidates(snap, debuffSettings, candidates);
                Check(!candidates.Any(c => c.TargetName == "Ally")
                      && candidates.Any(c => c.TargetName == "Other"),
                    "SEL6 unchecked member is excluded from debuff removal");

                var bard = new BardModule(new FakeState());
                CurePleaseSettings bardSettings = Settings(b =>
                {
                    b.UseNitro = false;
                    b.PartySongs = new List<string> { "Victory March" };
                });
                candidates = Tick(bard, Snapshot(new short[0]), bardSettings);
                bard.OnActionExecuted(candidates[0], Success(candidates[0]));
                GameSnapshot bardSnap = Snapshot(new short[] { 214 });
                bardSnap.PartyMemberSelections = selections;
                bardSnap.PartyMembers = new List<PartyMemberState> { Hurt("Ally", 100) };
                bardSnap.PartyBuffs = new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Ally"] = new short[0],
                };
                candidates = Tick(bard, bardSnap, bardSettings);
                Check(candidates.Count == 0, "SEL7 unchecked member does not trigger a recovery song");
                selections.SetEnabled("Ally", true);
                candidates = Tick(bard, bardSnap, bardSettings);
                Check(candidates.Any(c => c.ActionName == "Pianissimo"),
                    "SEL8 checked member triggers targeted Pianissimo recovery");

                selections.SetEnabled("Ally", false);
                selections.Clear();
                Check(selections.IsEnabled("Ally"), "SEL9 clearing selections restores default checked");
            }

            // --- GP: configurable global cast grace period ---
            {
                var settings = new CurePleaseSettings();
                var model = new CurePlease.Settings.Pages.GeneralEditModel(settings);
                Check(settings.General.CastGracePeriodSeconds == 2.6 && model.GracePeriodText == "2.6",
                    "GP1 grace period defaults to 2.6 seconds");
                Check(CurePlease.Settings.Pages.GeneralEditModel.TryParseGracePeriod(" 2.75 ", out double parsed)
                      && parsed == 2.75
                      && CurePlease.Settings.Pages.GeneralEditModel.TryParseGracePeriod("0", out parsed)
                      && parsed == 0,
                    "GP2 decimal values and zero are accepted");
                Check(!CurePlease.Settings.Pages.GeneralEditModel.TryParseGracePeriod("-1", out _)
                      && !CurePlease.Settings.Pages.GeneralEditModel.TryParseGracePeriod("1.234", out _)
                      && !CurePlease.Settings.Pages.GeneralEditModel.TryParseGracePeriod("1e2", out _)
                      && !CurePlease.Settings.Pages.GeneralEditModel.TryParseGracePeriod("60.01", out _)
                      && !CurePlease.Settings.Pages.GeneralEditModel.TryParseGracePeriod("abc", out _),
                    "GP3 out-of-range, excess-precision, exponent, and text inputs are rejected");

                model.GracePeriodText = "2.75";
                Check(model.ValidateGracePeriod() && settings.General.CastGracePeriodSeconds == 2.75
                      && model.GracePeriodError == null,
                    "GP4 valid input updates the General settings");
                model.GracePeriodText = "1.234";
                Check(!model.ValidateGracePeriod() && settings.General.CastGracePeriodSeconds == 2.75
                      && model.GracePeriodError != null,
                    "GP5 invalid input is rejected without changing the prior value");

                var persistence = new SettingsService();
                string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cp_grace_" + Guid.NewGuid().ToString("N"));
                var rounded = new CurePleaseSettings();
                rounded.General.CastGracePeriodSeconds = 1.235;
                Check(persistence.Save(rounded, System.IO.Path.Combine(dir, "rounded.json"))
                      && persistence.Current.General.CastGracePeriodSeconds == 1.24,
                    "GP6 persisted numeric values are normalized to two decimals");
                var invalid = new CurePleaseSettings();
                invalid.General.CastGracePeriodSeconds = -5;
                persistence.Adopt(invalid);
                Check(persistence.Current.General.CastGracePeriodSeconds == 2.6,
                    "GP7 invalid persisted values restore the default");
                string legacyPath = System.IO.Path.Combine(dir, "legacy.json");
                System.IO.File.WriteAllText(legacyPath, "{\"Version\":1,\"Bard\":{\"SongGracePeriodSeconds\":2.75}}");
                var migrated = persistence.Load(legacyPath);
                Check(migrated.General.CastGracePeriodSeconds == 2.75
                      && !SettingsService.SerializeForComparison(migrated).Contains("SongGracePeriodSeconds"),
                    "GP7b legacy Bard value migrates to General and is not re-emitted");

                string profilePath = System.IO.Path.Combine(dir, "profile.json");
                double LoadGrace(string json)
                {
                    System.IO.File.WriteAllText(profilePath, json);
                    return persistence.Load(profilePath).General.CastGracePeriodSeconds;
                }

                Check(LoadGrace("{\"Version\":1,\"General\":{\"CastGracePeriodSeconds\":0.4}}") == 2.6
                      && persistence.Current.Version == 2,
                    "GP7c the old 0.4-second default is raised when a version 1 profile loads");
                Check(LoadGrace("{\"Version\":1,\"General\":{\"CastGracePeriodSeconds\":2.5}}") == 2.5
                      && LoadGrace("{\"Version\":1,\"General\":{\"CastGracePeriodSeconds\":0}}") == 0,
                    "GP7d a grace period the user chose is kept");
                Check(LoadGrace("{\"Version\":2,\"General\":{\"CastGracePeriodSeconds\":0.4}}") == 0.4,
                    "GP7e 0.4 seconds chosen after the upgrade is kept");
                var chosen = new CurePleaseSettings();
                chosen.General.CastGracePeriodSeconds = 0.4;
                Check(persistence.Save(chosen, profilePath)
                      && persistence.Load(profilePath).General.CastGracePeriodSeconds == 0.4,
                    "GP7f a saved 0.4-second choice survives a reload");
                System.IO.Directory.Delete(dir, true);

                var service = new SettingsService();
                service.Current.General.CastGracePeriodSeconds = 0.75;
                CastResult RunGraceCast(ActionCategory category)
                {
                    var state = new FakeState { SendOk = true, NextSnapshot = Snapshot(new short[0]) };
                    state.SetLoginStatus(2);
                    var casting = new CastingService(state);
                    var engine = new Engine(state, casting, service);
                    engine.RegisterModule(new StubModule
                    {
                        ToOffer = new List<ActionCandidate>
                        {
                            new ActionCandidate
                            {
                                Category = category, Score = 1,
                                ActionName = category == ActionCategory.Song ? "Victory March" : "Cure",
                                TargetName = "<me>", Description = "grace test",
                            },
                        },
                    });
                    CastResult result = null;
                    engine.ActionExecuted += r => result = r;
                    engine.Start();
                    if (!SpinUntil(() => state.SentCommands.Count > 0, 1000))
                    {
                        engine.StopAsync().GetAwaiter().GetResult();
                        return null;
                    }
                    casting.NotifyCastEvent(CastEventKind.Finished);
                    SpinUntil(() => result != null, 3000);
                    engine.StopAsync().GetAwaiter().GetResult();
                    return result;
                }

                CastResult song = RunGraceCast(ActionCategory.Song);
                CastResult cure = RunGraceCast(ActionCategory.Cure);
                Check(song != null && cure != null
                      && song.Elapsed >= TimeSpan.FromMilliseconds(650)
                      && cure.Elapsed >= TimeSpan.FromMilliseconds(650)
                      && song.Elapsed < TimeSpan.FromSeconds(3)
                      && cure.Elapsed < TimeSpan.FromSeconds(3),
                    "GP8 songs and non-song spells both use the configured General grace period");
            }

            // --- BPLAN: pure per-step slot simulation and canonical rebuild templates ---
            {
                string Actions(BardPlanBuildResult result)
                {
                    return result.Plan == null ? string.Empty : string.Join("|", result.Plan.Steps.Select(step => step.ActionName));
                }

                string[] real4 = { "Honor March", "Valor Minuet IV", "Valor Minuet V", "Victory March" };
                string[] dummy5 = { "Army's Paeon", "Army's Paeon II", "Army's Paeon III", "Army's Paeon IV", "Army's Paeon V" };
                BardSettings PlanSettings(string placement, string[] songs, string[] dummies, string clarion = null) => Settings(b =>
                {
                    b.OwnedInstruments = new List<string> { "Marsyas", "Daurdabla (99)" };
                    b.PartySongs = new List<string>(songs);
                    b.DummySongs = new List<string>(dummies);
                    b.DummyPlacement = placement;
                    b.UseClarionCall = clarion != null;
                    b.ClarionSong = clarion ?? string.Empty;
                }).Bard;

                BardPlanBuildResult middle4 = BardSlotPlanner.BuildFreshRebuild(
                    PlanSettings("Middle", real4, dummy5.Take(2).ToArray()),
                    BardPlanCapabilities.ForDeclared("Marsyas", "Daurdabla (99)"), new BardJaPlanInput());
                Check(Actions(middle4) == "Honor March|Valor Minuet IV|Army's Paeon|Army's Paeon II|Valor Minuet V|Victory March",
                    "BPLAN1 Middle four-song sequence: " + Actions(middle4));

                BardPlanBuildResult middle5 = BardSlotPlanner.BuildFreshRebuild(
                    PlanSettings("Middle", real4, dummy5.Take(2).ToArray(), "Blade Madrigal"),
                    BardPlanCapabilities.ForDeclared("Marsyas", "Daurdabla (99)"),
                    new BardJaPlanInput { ClarionReady = true });
                Check(Actions(middle5) == "Honor March|Valor Minuet IV|Army's Paeon|Army's Paeon II|Valor Minuet V|Victory March|Clarion Call|Army's Paeon|Blade Madrigal",
                    "BPLAN2 Middle five-song sequence reuses D1 after Clarion: " + Actions(middle5));

                BardSettings firstSettings = PlanSettings("First", real4, dummy5, "Blade Madrigal");
                firstSettings.UseNitro = true;
                BardPlanBuildResult first5 = BardSlotPlanner.BuildFreshRebuild(firstSettings,
                    BardPlanCapabilities.ForDeclared("Marsyas", "Daurdabla (99)"),
                    new BardJaPlanInput { ClarionReady = true, NightingaleReady = true, TroubadourReady = true });
                Check(Actions(first5) == "Army's Paeon|Army's Paeon II|Army's Paeon III|Army's Paeon IV|Clarion Call|Army's Paeon V|Nightingale|Troubadour|Honor March|Valor Minuet IV|Valor Minuet V|Victory March|Blade Madrigal",
                    "BPLAN3 First five-song sequence delays NiTro: " + Actions(first5));

                BardPlanBuildResult stage5 = BardSlotPlanner.BuildFreshRebuild(
                    PlanSettings("Middle", real4, dummy5.Take(2).ToArray()),
                    BardPlanCapabilities.ForDeclared("Marsyas", "Loughnashade (119 III)"), new BardJaPlanInput());
                Check(Actions(stage5) == "Honor March|Valor Minuet IV|Valor Minuet V|Victory March"
                      && stage5.Plan.Steps[2].InstrumentRole == BardInstrumentRole.LoughnashadeIII
                      && stage5.Plan.Steps[3].InstrumentRole == BardInstrumentRole.LoughnashadeIII,
                    "BPLAN4 Loughnashade III opens real slots without dummies");

                string[] ariaLast = { "Valor Minuet IV", "Victory March", "Aria of Passion" };
                BardPlanBuildResult ariaOpening = BardSlotPlanner.BuildFreshRebuild(
                    PlanSettings("Middle", ariaLast, dummy5.Take(1).ToArray()),
                    BardPlanCapabilities.ForDeclared("Loughnashade (119 II)"), new BardJaPlanInput());
                Check(Actions(ariaOpening) == "Valor Minuet IV|Victory March|Aria of Passion",
                    "BPLAN5 Aria on the slot-opening step eliminates its dummy");

                string[] ariaFirst = { "Aria of Passion", "Valor Minuet IV", "Victory March" };
                BardPlanBuildResult ariaEarly = BardSlotPlanner.BuildFreshRebuild(
                    PlanSettings("Middle", ariaFirst, dummy5.Take(1).ToArray()),
                    BardPlanCapabilities.ForDeclared("Loughnashade (119 II)"), new BardJaPlanInput());
                Check(Actions(ariaEarly) == "Aria of Passion|Valor Minuet IV|Army's Paeon|Victory March",
                    "BPLAN6 early Aria requires a simulated dummy instead of a shortcut: " + Actions(ariaEarly));

                BardPlanBuildResult marcato = BardSlotPlanner.BuildFreshRebuild(
                    PlanSettings("Middle", real4, dummy5.Take(2).ToArray()),
                    BardPlanCapabilities.ForDeclared("Marsyas", "Daurdabla (99)"),
                    new BardJaPlanInput { MarcatoReady = true });
                Check(Actions(marcato) == "Honor March|Valor Minuet IV|Army's Paeon|Army's Paeon II|Valor Minuet V|Victory March",
                    "BPLAN7 disabled Marcato setting leaves the plan unchanged");

                BardSettings marcatoSettings = PlanSettings("Middle", real4, dummy5.Take(2).ToArray());
                marcatoSettings.UseMarcato = true;
                marcatoSettings.MarcatoSong = "Valor Minuet V";
                BardPlanBuildResult marcatoNamed = BardSlotPlanner.BuildFreshRebuild(marcatoSettings,
                    BardPlanCapabilities.ForDeclared("Marsyas", "Daurdabla (99)"),
                    new BardJaPlanInput { MarcatoReady = true });
                int marcatoIndex = marcatoNamed.Plan.Steps.ToList().FindIndex(step => step.ActionName == "Marcato");
                Check(marcatoIndex >= 0 && marcatoNamed.Plan.Steps[marcatoIndex + 1].ActionName == "Valor Minuet V",
                    "BPLAN8 Marcato is immediately before its named song");

                marcatoSettings.UseSoulVoice = true;
                BardPlanBuildResult suppressed = BardSlotPlanner.BuildFreshRebuild(marcatoSettings,
                    BardPlanCapabilities.ForDeclared("Marsyas", "Daurdabla (99)"),
                    new BardJaPlanInput { MarcatoReady = true, SoulVoiceReady = true });
                Check(suppressed.Plan.Steps.Count(step => step.ActionName == "Soul Voice") == 1
                      && suppressed.Plan.Steps.All(step => step.ActionName != "Marcato"),
                    "BPLAN9 Soul Voice suppresses Marcato");

                BardSettings collisionSettings = PlanSettings("Middle", real4, dummy5.Take(2).ToArray(), "Honor March");
                BardPlanBuildResult collision = BardSlotPlanner.BuildFreshRebuild(collisionSettings,
                    BardPlanCapabilities.ForDeclared("Marsyas", "Daurdabla (99)"),
                    new BardJaPlanInput { ClarionReady = true });
                Check(!collision.Succeeded && collision.Errors.Any(error => error.Contains("duplicates")),
                    "BPLAN10 Clarion/base collision is rejected before a JA");

                BardSettings dummyCollisionSettings = PlanSettings("Middle", real4, new[] { "Honor March" });
                BardPlanBuildResult dummyCollision = BardSlotPlanner.BuildFreshRebuild(dummyCollisionSettings,
                    BardPlanCapabilities.ForDeclared("Marsyas", "Daurdabla (99)"), new BardJaPlanInput());
                Check(!dummyCollision.Succeeded && dummyCollision.Errors.Any(error => error.Contains("Dummy song")),
                    "BPLAN11 dummy/real collision is rejected");

                BardSettings subSettings = PlanSettings("Middle", real4, dummy5, "Blade Madrigal");
                subSettings.UseNitro = true;
                subSettings.UseSoulVoice = true;
                BardPlanCapabilities subCapabilities = BardPlanCapabilities.ForDeclared("Marsyas", "Daurdabla (99)");
                subCapabilities.IsSubJob = true;
                BardPlanBuildResult sub = BardSlotPlanner.BuildFreshRebuild(subSettings, subCapabilities,
                    new BardJaPlanInput { ClarionReady = true, NightingaleReady = true, TroubadourReady = true, SoulVoiceReady = true });
                Check(Actions(sub) == "Honor March|Valor Minuet IV",
                    "BPLAN12 sub-BRD is capped at two songs with every JA disabled");

                var initial = new BardSimulatedRecipientState();
                BardSimulatedRecipientState one = BardSlotPlanner.SimulateStep(initial, "Honor March", 214, 0, false, 100);
                BardSimulatedRecipientState two = BardSlotPlanner.SimulateStep(one, "Valor Minuet V", 198, 0, false, 100);
                BardSimulatedRecipientState refreshed = BardSlotPlanner.SimulateStep(two, "Honor March", 214, 0, false, 200, 5);
                Check(refreshed.RefreshedSong && refreshed.RemovedSong == null && refreshed.Songs.Count == 2,
                    "BPLAN13 same-song refresh never overwrites another song at capacity");

                BardSimulatedRecipientState dummy = BardSlotPlanner.SimulateStep(two, "Army's Paeon", 195, 2, false, 0);
                BardSimulatedRecipientState replaced = BardSlotPlanner.SimulateStep(dummy, "Victory March", 214, 0, false, 100);
                Check(replaced.RemovedSong != null && replaced.RemovedSong.SongName == "Army's Paeon"
                      && replaced.Songs.Count == 3,
                    "BPLAN14 different real song overwrites the shortest dummy");
            }

            // --- BMIG: stage-aware instruments and canonical Clarion migration ---
            {
                CurePleaseSettings MigrateBard(Action<BardSettings> tune)
                {
                    var settings = Settings(tune);
                    new SettingsService().Adopt(settings);
                    return settings;
                }

                CurePleaseSettings blank = MigrateBard(b =>
                {
                    b.PartySongs = new List<string> { "Honor March", "Valor Minuet IV", "Valor Minuet V", "Victory March", "Blade Madrigal" };
                });
                Check(blank.Bard.ClarionSong == "Blade Madrigal" && blank.Bard.PartySongs.Count == 4,
                    "BMIG1 fifth song moves into a blank Clarion field");

                CurePleaseSettings duplicate = MigrateBard(b =>
                {
                    b.PartySongs = new List<string> { "Honor March", "Valor Minuet IV", "Valor Minuet V", "Victory March", "Blade Madrigal" };
                    b.ClarionSong = "Blade Madrigal";
                });
                Check(duplicate.Bard.PartySongs.Count == 4 && duplicate.Bard.ClarionSong == "Blade Madrigal"
                      && BardSettingsMigration.GetIssues(duplicate.Bard).Count == 0,
                    "BMIG2 duplicate fifth song normalizes without a collision");

                CurePleaseSettings conflict = MigrateBard(b =>
                {
                    b.PartySongs = new List<string> { "Honor March", "Valor Minuet IV", "Valor Minuet V", "Victory March", "Blade Madrigal" };
                    b.ClarionSong = "Mage's Ballad III";
                });
                Check(conflict.Bard.PartySongs.Count == 5 && conflict.Bard.ClarionSong == "Mage's Ballad III"
                      && BardSettingsMigration.GetIssues(conflict.Bard).Any(issue => issue.Contains("conflicts")),
                    "BMIG3 conflicting fifth and Clarion songs are preserved with a warning");

                CurePleaseSettings excess = MigrateBard(b =>
                {
                    b.PartySongs = new List<string> { "Honor March", "Valor Minuet IV", "Valor Minuet V", "Victory March", "Blade Madrigal", "Mage's Ballad III" };
                    b.ClarionSong = "Blade Madrigal";
                });
                Check(excess.Bard.PartySongs.Count == 5 && excess.Bard.PartySongs[4] == "Mage's Ballad III",
                    "BMIG4 migration normalizes only the original fifth entry before excess validation");

                CurePleaseSettings ambiguous = MigrateBard(b =>
                    b.OwnedInstruments = new List<string> { "Loughnashade", "Daurdabla" });
                IReadOnlyList<string> issues = BardSettingsMigration.GetIssues(ambiguous.Bard);
                Check(issues.Count == 2 && BardInstrumentCatalog.ResolveDeclared("Loughnashade") == null
                      && BardInstrumentCatalog.ResolveDeclared("Daurdabla") == null,
                    "BMIG5 both ambiguous legacy instruments remain unresolved with warnings");
                Check(BardInstrumentCatalog.ResolveDeclared("Loughnashade (119 II)").BonusSlots == 1
                      && BardInstrumentCatalog.ResolveDeclared("Loughnashade (119 III)").BonusSlots == 2
                      && BardInstrumentCatalog.ResolveDeclared("Daurdabla (90/95)").BonusSlots == 1
                      && BardInstrumentCatalog.ResolveDeclared("Daurdabla (99)").BonusSlots == 2,
                    "BMIG6 canonical versions resolve to their exact slot capabilities");
                Check(BardInstrumentCatalog.ResolveItem(22306).GrantsAria
                      && BardInstrumentCatalog.ResolveItem(22307).GrantsAria
                      && !BardInstrumentCatalog.ResolveItem(22305).GrantsAria,
                    "BMIG7 only unconditional Aria stages pass the planner gate");
                Check(BardInstrumentCatalog.KnownNames.Contains("Loughnashade (119 II)")
                      && BardInstrumentCatalog.KnownNames.Contains("Daurdabla (90/95)"),
                    "BMIG8 stage/version choices are exposed to the Bard picker");
            }

            // --- ROT: exact four-song rebuild with lost outcome packets ---
            {
                var module = new BardModule(new FakeState());
                CurePleaseSettings settings = Settings(b =>
                {
                    b.UseNitro = false;
                    b.OwnedInstruments = new List<string> { "Marsyas", "Daurdabla (99)" };
                    b.PartySongs = new List<string>
                    {
                        "Honor March", "Valor Minuet IV", "Valor Minuet V", "Victory March",
                    };
                    b.DummySongs = new List<string> { "Army's Paeon", "Army's Paeon II" };
                    b.DummyPlacement = "Middle";
                });

                List<ActionCandidate> candidates = Tick(module, Snapshot(new short[0]), settings);
                Check(candidates.Count == 1 && candidates[0].ActionName == "Honor March",
                    "ROT1 rebuild starts with Honor March");
                module.OnActionExecuted(candidates[0], Failed(candidates[0], CastOutcome.Unknown));

                candidates = Tick(module, Snapshot(new short[] { 214 }), settings);
                Check(candidates.Count == 1 && candidates[0].ActionName == "Valor Minuet IV",
                    "ROT2 observed Honor March advances to Minuet IV");
                module.OnActionExecuted(candidates[0], Failed(candidates[0], CastOutcome.Unknown));

                candidates = Tick(module, Snapshot(new short[] { 214, 198 }), settings);
                Check(candidates.Count == 1 && candidates[0].ActionName == "Army's Paeon",
                    "ROT3 observed Minuet IV advances to first dummy instead of stalling");
                module.OnActionExecuted(candidates[0], Failed(candidates[0], CastOutcome.Unknown));

                candidates = Tick(module, Snapshot(new short[] { 214, 198, 195 }), settings);
                Check(candidates.Count == 1 && candidates[0].ActionName == "Army's Paeon II",
                    "ROT4 first observed dummy advances to second dummy");
                module.OnActionExecuted(candidates[0], Failed(candidates[0], CastOutcome.Unknown));

                candidates = Tick(module, Snapshot(new short[] { 214, 198, 195, 195 }), settings);
                Check(candidates.Count == 1 && candidates[0].ActionName == "Valor Minuet V",
                    "ROT5 both observed dummies advance to Minuet V");
                module.OnActionExecuted(candidates[0], Failed(candidates[0], CastOutcome.Unknown));

                candidates = Tick(module, Snapshot(new short[] { 214, 198, 198, 195 }), settings);
                Check(candidates.Count == 1 && candidates[0].ActionName == "Victory March",
                    "ROT6 overwritten dummy is not re-sung before Victory March");
                module.OnActionExecuted(candidates[0], Failed(candidates[0], CastOutcome.Unknown));

                candidates = Tick(module, Snapshot(new short[] { 214, 214, 198, 198 }), settings);
                Check(candidates.Count == 0,
                    "ROT7 final four real songs complete without dummy recovery: "
                    + string.Join(",", candidates.Select(c => c.ActionName)));
            }

            // --- ROT-RESUME: interrupted fresh plans retain dummy placement ---
            {
                var module = new BardModule(new FakeState());
                var logs = new List<string>();
                module.Log += logs.Add;
                CurePleaseSettings settings = Settings(b =>
                {
                    b.UseNitro = false;
                    b.OwnedInstruments = new List<string> { "Marsyas", "Daurdabla (99)" };
                    b.PartySongs = new List<string>
                    {
                        "Honor March", "Valor Minuet IV", "Valor Minuet V", "Victory March",
                    };
                    b.DummySongs = new List<string> { "Army's Paeon", "Army's Paeon II" };
                    b.DummyPlacement = "Middle";
                });

                List<ActionCandidate> candidates = Tick(module, Snapshot(new short[0]), settings);
                Check(candidates.Count == 1 && candidates[0].ActionName == "Honor March",
                    "RRESUME1 fresh six-step plan starts with Honor March");
                module.OnActionExecuted(candidates[0], Success(candidates[0]));

                CurePleaseSettings pauseChanged = settings.DeepClone();
                pauseChanged.General.PauseActions = !pauseChanged.General.PauseActions;
                module.OnLifecycleReset("SettingsChanged");
                candidates = Tick(module, Snapshot(new short[] { 214 }), pauseChanged);
                Check(candidates.Count == 1 && candidates[0].ActionName == "Valor Minuet IV"
                      && candidates[0].StepId == 1
                      && logs.Any(log => log.Contains("resuming interrupted rebuild")),
                    "RRESUME2 non-Bard settings change resumes after the observed first song");
                module.OnActionExecuted(candidates[0], Success(candidates[0]));

                ExpectStep(module, pauseChanged, new short[] { 214, 198 }, "Army's Paeon",
                    "RRESUME3 first dummy remains in the resumed plan");
                ExpectStep(module, pauseChanged, new short[] { 214, 198, 195 }, "Army's Paeon II",
                    "RRESUME4 second dummy remains in the resumed plan");
                ExpectStep(module, pauseChanged, new short[] { 214, 198, 195, 195 }, "Valor Minuet V",
                    "RRESUME5 third real song replaces the first dummy");
                ExpectStep(module, pauseChanged, new short[] { 214, 198, 198, 195 }, "Victory March",
                    "RRESUME6 fourth real song replaces the second dummy");
                Check(Tick(module, Snapshot(new short[] { 214, 214, 198, 198 }), pauseChanged).Count == 0,
                    "RRESUME7 resumed plan converges without a Victory March loop");

                var changedSettingsModule = new BardModule(new FakeState());
                var changedSettingsLogs = new List<string>();
                changedSettingsModule.Log += changedSettingsLogs.Add;
                ExpectStep(changedSettingsModule, settings, new short[0], "Honor March",
                    "RRESUME8 second fresh plan starts normally");
                changedSettingsModule.OnLifecycleReset("SettingsChanged");
                CurePleaseSettings bardChanged = settings.DeepClone();
                bardChanged.Bard.RefreshMarginSeconds--;
                candidates = Tick(changedSettingsModule, Snapshot(new short[] { 214 }), bardChanged);
                Check(candidates.Count == 1 && candidates[0].ActionName == "Victory March",
                    "RRESUME9 changed Bard settings use reconciliation instead of the stale checkpoint");
                changedSettingsModule.OnActionExecuted(candidates[0], Success(candidates[0]));
                Tick(changedSettingsModule, Snapshot(new short[] { 214, 214 }), bardChanged);
                candidates = Tick(changedSettingsModule, Snapshot(new short[] { 214, 214 }), bardChanged);
                Check(candidates.Count == 0
                      && changedSettingsLogs.Any(log => log.Contains("requires dummy-slot preparation")),
                    "RRESUME10 maintenance cannot add a third real song with a two-song casting instrument: "
                    + string.Join(",", candidates.Select(candidate => candidate.ActionName))
                    + "; logs=" + string.Join("|", changedSettingsLogs));
            }

            // --- PI: Pianissimo picker excludes enemy-target songs ---
            {
                Check(CurePlease.Settings.Pages.BardEditModel.KnownPianissimoSongs.Contains("Honor March")
                      && CurePlease.Settings.Pages.BardEditModel.KnownPianissimoSongs.Contains("Valor Minuet IV")
                      && CurePlease.Settings.Pages.BardEditModel.KnownPianissimoSongs.Contains("Mage's Ballad III"),
                    "PI1 beneficial songs remain in the Pianissimo picker");
                Check(!CurePlease.Settings.Pages.BardEditModel.KnownPianissimoSongs.Contains("Foe Requiem")
                      && !CurePlease.Settings.Pages.BardEditModel.KnownPianissimoSongs.Contains("Foe Requiem VII")
                      && !CurePlease.Settings.Pages.BardEditModel.KnownPianissimoSongs.Contains("Carnage Elegy")
                      && !CurePlease.Settings.Pages.BardEditModel.KnownPianissimoSongs.Contains("Fire Threnody")
                      && !CurePlease.Settings.Pages.BardEditModel.KnownPianissimoSongs.Contains("Foe Lullaby")
                      && !CurePlease.Settings.Pages.BardEditModel.KnownPianissimoSongs.Contains("Maiden's Virelai")
                      && !CurePlease.Settings.Pages.BardEditModel.KnownPianissimoSongs.Contains("Magic Finale"),
                    "PI2 offensive and instant-effect songs are excluded");
                Check(CurePlease.Settings.Pages.BardEditModel.KnownSongs.Contains("Foe Requiem"),
                    "PI3 party/enemy catalog remains unchanged");
                Check(CurePlease.Settings.Pages.BardEditModel.KnownPartySongs.Contains("Army's Paeon")
                      && CurePlease.Settings.Pages.BardEditModel.KnownPartySongs.Contains("Honor March")
                      && !CurePlease.Settings.Pages.BardEditModel.KnownPartySongs.Contains("Foe Requiem VII")
                      && !CurePlease.Settings.Pages.BardEditModel.KnownPartySongs.Contains("Carnage Elegy")
                      && !CurePlease.Settings.Pages.BardEditModel.KnownPartySongs.Contains("Fire Threnody")
                      && !CurePlease.Settings.Pages.BardEditModel.KnownPartySongs.Contains("Horde Lullaby II")
                      && !CurePlease.Settings.Pages.BardEditModel.KnownPartySongs.Contains("Maiden's Virelai")
                      && !CurePlease.Settings.Pages.BardEditModel.KnownPartySongs.Contains("Magic Finale"),
                    "PI4 party and dummy picker catalog contains beneficial songs only");
            }

            // --- CE: spell-correlated outcomes and Unknown recovery ---
            {
                Check(AddonListener.TryParseCastEvent("CUREPLEASE_casting3_Alt_397_started",
                        out string caster, out int spellId, out CastEventKind kind)
                      && caster == "Alt" && spellId == 397 && kind == CastEventKind.Started,
                    "CE1 casting3 carries caster, spell id, and Started");
                Check(AddonListener.TryParseCastEvent("CUREPLEASE_casting3_Alt_398_rejected",
                        out caster, out spellId, out kind)
                      && spellId == 398 && kind == CastEventKind.Rejected,
                    "CE2 casting3 carries Rejected");
                Check(AddonListener.TryParseCastEvent("CUREPLEASE_casting3_Alt_0_rejected",
                        out caster, out spellId, out kind)
                      && caster == "Alt" && spellId == 0 && kind == CastEventKind.Rejected,
                    "CE2b text-based rejection fallback preserves caster with wildcard spell id");
                Check(AddonListener.TryParseCastEvent("CUREPLEASE_casting2_Alt_finished",
                        out caster, out spellId, out kind)
                      && spellId == 0 && kind == CastEventKind.Finished,
                    "CE3 casting2 remains compatible with spell id zero");

                var health = new AddonListener();
                typeof(AddonListener).GetMethod("Dispatch", System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance)
                    .Invoke(health, new object[] { health.AddAuthentication("CUREPLEASE_casting3_Alt_100_started") });
                Check(health.ConnectedFor("Alt") && health.LastPacketFor("Alt").HasValue
                    && !health.ConnectedFor("Other") && !health.LastPacketFor("Other").HasValue,
                    "CE3c name-keyed action traffic provides per-character health without a fresh handshake");

                var state = new FakeState { SendOk = true };
                var casting = new CastingService(state);
                Task<CastResult> cast = casting.CastAsync("Valor Minuet IV", "<me>", System.Threading.CancellationToken.None);
                Check(SpinUntil(() => state.SentCommands.Count == 1, 1000), "CE4 precondition: command sent");
                casting.NotifyCastEvent(CastEventKind.Started, 100);
                System.Threading.Thread.Sleep(100);
                Check(!cast.IsCompleted, "CE5 Started is progress, not completion");
                casting.NotifyCastEvent(CastEventKind.Finished, 999);
                System.Threading.Thread.Sleep(100);
                Check(!cast.IsCompleted, "CE6 unrelated spell completion is ignored");
                casting.NotifyCastEvent(CastEventKind.Finished, 100);
                casting.NotifySpellLanded(100, new[] { "Self", "Ally" });
                CastResult result = cast.GetAwaiter().GetResult();
                Check(result.Succeeded && result.Recipients.SequenceEqual(new[] { "Self", "Ally" }),
                    "CE7 matching completion resolves the cast and preserves landing recipients");

                Check(AddonListener.TryParseActionCompletion("CUREPLEASE_action4_Alt_6_123",
                        out string completedBy, out int category, out int actionId)
                    && completedBy == "Alt" && category == 6 && actionId == 123,
                    "CE7a action4 carries item/JA execution evidence");
                Check(!AddonListener.TryParseActionCompletion("CUREPLEASE_action4_Alt_5_0",
                    out _, out _, out _), "CE7b action4 rejects an unresolved action id");
                Check(AddonListener.TryParseAction3Message("CUREPLEASE_action3_Alt_1_399_123:0:656",
                        out ActionLanding immunity)
                    && immunity.Targets[0].Outcome == ActionTargetOutcome.Immune,
                    "CE7c complete-resist message 656 reaches Bard as Immune");
                Check(BuffCatalog.Find("Boost-CHR").BuffId == 125,
                    "CE7d Boost-CHR uses CHR Boost 2");

                var queueState = new FakeState { SendOk = true };
                var queueCasting = new CastingService(queueState);
                Task<CastResult> queued = queueCasting.CastAsync("Cure", "<me>", System.Threading.CancellationToken.None);
                SpinUntil(() => queueState.SentCommands.Count == 1, 1000);
                queueCasting.NotifyCastEvent(CastEventKind.Finished, 100);
                queueCasting.NotifyCastEvent(CastEventKind.Rejected, 100);
                result = queued.GetAwaiter().GetResult();
                Check(result.Succeeded, "CE7e queued rejection cannot overwrite an earlier completion");

                var hpState = new FakeState
                {
                    SendOk = true,
                    NextSnapshot = new GameSnapshot
                    {
                        Player = new PlayerState { HP = 1000, HPMax = 2000 },
                    },
                };
                var hpCasting = new CastingService(hpState);
                Task<CastResult> hpCast = hpCasting.CastAsync(
                    "Cure", "<me>", System.Threading.CancellationToken.None);
                SpinUntil(() => hpState.SentCommands.Count == 1, 1000);
                hpState.NextSnapshot.Player.HPMax = 1500;
                System.Threading.Thread.Sleep(120);
                hpState.NextSnapshot.Player.HPMax = 2000;
                hpCasting.NotifyCastEvent(CastEventKind.Finished, 100);
                result = hpCast.GetAwaiter().GetResult();
                Check(result.Succeeded && result.MinimumObservedHpMax == 1500,
                    "CE7e2 cast watcher preserves the in-cast healing-set max HP");

                var actionState = new FakeState { SendOk = true, SimulateAbilityRecastOnSend = false };
                actionState.AbilityIds["Accession"] = 123;
                actionState.ItemIds["Remedy"] = 456;
                var actionCasting = new CastingService(actionState);
                Task<CastResult> ability = actionCasting.JobAbilityAsync(
                    "Accession", "<me>", System.Threading.CancellationToken.None);
                SpinUntil(() => actionState.SentCommands.Count == 1, 1000);
                actionCasting.NotifyActionCompleted(6, 123);
                result = ability.GetAwaiter().GetResult();
                Check(result.Succeeded, "CE7f matching JA action packet proves execution");

                Task<CastResult> item = actionCasting.UseItemAsync(
                    "Remedy", "<me>", System.Threading.CancellationToken.None);
                SpinUntil(() => actionState.SentCommands.Count == 2, 1000);
                actionCasting.NotifyActionCompleted(5, 456);
                result = item.GetAwaiter().GetResult();
                Check(result.Succeeded, "CE7g matching item action packet proves execution");
                Check(actionState.OwnedItemCacheInvalidations == 1,
                    "CE7g2 item use invalidates cached ownership after the outcome resolves");

                var unverifiedState = new FakeState { SendOk = true, SimulateAbilityRecastOnSend = false };
                var unverifiedCasting = new CastingService(unverifiedState);
                result = unverifiedCasting.JobAbilityAsync(
                    "Accession", "<me>", System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                Check(result.Outcome == CastOutcome.Unknown && !result.Succeeded,
                    "CE7h command acceptance without execution evidence is Unknown");

                unverifiedState.AbilityRecasts["Accession"] = 30;
                result = unverifiedCasting.JobAbilityAsync(
                    "Accession", "<me>", System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                Check(result.Outcome == CastOutcome.Unknown && !result.Succeeded,
                    "CE7i an already-running shared recast is not fresh execution evidence");

                cast = casting.CastAsync("Valor Minuet V", "<me>", System.Threading.CancellationToken.None);
                SpinUntil(() => state.SentCommands.Count == 2, 1000);
                casting.NotifyCastEvent(CastEventKind.Rejected, 100);
                result = cast.GetAwaiter().GetResult();
                Check(result.Outcome == CastOutcome.NotStarted
                      && result.Elapsed >= TimeSpan.FromSeconds(2) && result.Elapsed < TimeSpan.FromSeconds(3),
                    "CE8 rejection returns NotStarted after the 2.2-second recovery window");

                cast = casting.CastAsync("Army's Paeon", "<me>", System.Threading.CancellationToken.None);
                SpinUntil(() => state.SentCommands.Count == 3, 1000);
                result = cast.GetAwaiter().GetResult();
                Check(result.Outcome == CastOutcome.Unknown
                      && result.Elapsed >= TimeSpan.FromSeconds(3.8) && result.Elapsed < TimeSpan.FromSeconds(6)
                      && result.Detail.Contains("no matching action-packet start"),
                    "CE9 no-start outcome retries after four seconds instead of twenty");

                cast = casting.CastAsync("Cure", "<me>", System.Threading.CancellationToken.None);
                SpinUntil(() => state.SentCommands.Count == 4, 1000);
                casting.NotifyCastEvent(CastEventKind.Interrupted, 100);
                result = cast.GetAwaiter().GetResult();
                Check(result.Outcome == CastOutcome.Interrupted
                      && result.Elapsed >= TimeSpan.FromSeconds(2) && result.Elapsed < TimeSpan.FromSeconds(4),
                    "CE9b interruption holds the next action for the 2.2-second recovery window");

                var textState = new FakeState { SendOk = true };
                var textCasting = new CastingService(textState);
                Task<CastResult> textCast = textCasting.CastAsync("Cure", "<me>", System.Threading.CancellationToken.None);
                SpinUntil(() => textState.SentCommands.Count == 1, 1000);
                textCasting.NotifyCastEvent(CastEventKind.Started, 100);
                System.Threading.Thread.Sleep(50);
                textCasting.NotifyCommandRejected("interrupted");
                CastResult textResult = textCast.GetAwaiter().GetResult();
                Check(textResult.Outcome == CastOutcome.Interrupted && textResult.Elapsed < TimeSpan.FromSeconds(4)
                    && textResult.Detail.Contains("reason=interrupted") && textResult.Detail.Contains("+0."),
                    "CE9b2 local interruption text resolves a started cast with timestamped evidence");

                state.SpellCastTimes["Cure"] = 4; // Four quarter-second units = one second.
                cast = casting.CastAsync("Cure", "<me>", System.Threading.CancellationToken.None);
                SpinUntil(() => state.SentCommands.Count == 5, 1000);
                casting.NotifyCastEvent(CastEventKind.Started, 100);
                result = cast.GetAwaiter().GetResult();
                Check(result.Outcome == CastOutcome.Unknown
                      && result.Elapsed >= TimeSpan.FromSeconds(4) && result.Elapsed < TimeSpan.FromSeconds(7)
                      && result.Detail.Contains("after start") && result.Detail.Contains("base cast 1.0s"),
                    "CE9c started cast uses base cast time + grace + packet allowance, not a 20-second stall");

                var diagnosticState = new FakeState { NextEntityDistance = 30f };
                var diagnosticEngine = new Engine(diagnosticState, new CastingService(diagnosticState), new SettingsService());
                var diagnosticLogs = new List<string>();
                diagnosticEngine.Log += diagnosticLogs.Add;
                var emergency = new ActionCandidate
                {
                    ActionName = "Cure VI", TargetName = "Ally", IsEmergency = true,
                };
                GameSnapshot diagnosticSnapshot = Snapshot(new short[0]);
                diagnosticSnapshot.PartyMembers = new List<PartyMemberState>
                {
                    new PartyMemberState
                    {
                        Name = "Ally", Active = true, CurrentHP = 500, CurrentHPP = 50, TargetIndex = 42, Zone = 0,
                    },
                };
                const System.Reflection.BindingFlags PrivateInstance = System.Reflection.BindingFlags.NonPublic
                    | System.Reflection.BindingFlags.Instance;
                string reason = (string)typeof(Engine).GetMethod("EmergencyUnavailableReason", PrivateInstance)
                    .Invoke(diagnosticEngine, new object[] { diagnosticSnapshot, new CurePleaseSettings(), emergency });
                Check(reason.Contains("out of range") && reason.Contains("30.0"),
                    "CE9d emergency candidate diagnostics explain an out-of-range target");
                typeof(Engine).GetMethod("LogCastDiagnostics", PrivateInstance).Invoke(diagnosticEngine,
                    new object[] { diagnosticSnapshot, emergency, new CastResult { Outcome = CastOutcome.Unknown } });
                Check(diagnosticLogs.Any(l => l.Contains("Cure VI") && l.Contains("MP=800")
                        && l.Contains("30.0 yalms") && l.Contains("addon=not configured")
                        && l.Contains("server id=") && l.Contains("status=")),
                    "CE9e failure diagnostics include action, target identity/range, PL status/MP, and addon health");

                var module = new BardModule(new FakeState());
                CurePleaseSettings settings = Settings(b =>
                {
                    b.UseNitro = false;
                    b.PartySongs = new List<string> { "Victory March" };
                });
                var candidates = Tick(module, Snapshot(new short[0]), settings);
                module.OnActionExecuted(candidates[0], Failed(candidates[0], CastOutcome.Unknown));
                candidates = Tick(module, Snapshot(new short[0]), settings);
                Check(candidates.Count == 0, "CE10 Unknown uses a short reconciliation delay");
                var failures = (System.Collections.IDictionary)typeof(BardModule).GetField("_failures",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(module);
                Check(failures.Count == 0, "CE11 Unknown never increments genuine failures");
                var retry = (System.Collections.IDictionary)typeof(BardModule).GetField("_shortRetry",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(module);
                retry.Clear();
                object plan = typeof(BardModule).GetField("_plan", System.Reflection.BindingFlags.NonPublic
                    | System.Reflection.BindingFlags.Instance).GetValue(module);
                plan.GetType().GetProperty("NextEligibleUtc").SetValue(plan, DateTime.MinValue);
                candidates = Tick(module, Snapshot(new short[0]), settings);
                Check(candidates.Count == 1 && candidates[0].ActionName == "Victory March",
                    "CE12 Unknown is not the 15-second failure backoff");
            }

            // --- RJ: Read Current Job button uses live providers and refreshes the model ---
            {
                Exception uiError = null;
                var thread = new System.Threading.Thread(() =>
                {
                    try
                    {
                        var model = new BuffsEditModel(new CurePleaseSettings());
                        int reads = 0;
                        bool attached = true;
                        var page = new BuffsPage
                        {
                            CurrentJobProvider = () =>
                            {
                                reads++;
                                return new BuffFilterPreset { MainJob = 5, MainLevel = 99, SubJob = 3, SubLevel = 49 };
                            },
                            AttachmentProvider = () => attached,
                            DataContext = model,
                        };
                        const System.Reflection.BindingFlags Flags = System.Reflection.BindingFlags.NonPublic
                            | System.Reflection.BindingFlags.Instance;
                        var button = (System.Windows.Controls.Button)typeof(BuffsPage)
                            .GetField("ReadJobButton", Flags).GetValue(page);
                        Check(button.IsEnabled, "RJ1 button enabled from attachment without consuming job data");
                        Check(reads == 0, "RJ2 page initialization does not require a snapshot read");
                        typeof(BuffsPage).GetMethod("ReadJob_Click", Flags).Invoke(page,
                            new object[] { button, new System.Windows.RoutedEventArgs() });
                        Check(reads == 1 && model.FilterMainJob == 5 && model.FilterMainLevel == 99
                              && model.FilterSubJob == 3 && model.FilterSubLevel == 49,
                            "RJ3 click reads and applies current main/sub jobs and levels");
                        attached = false;
                        typeof(BuffsPage).GetMethod("UpdateReadJobButton", Flags).Invoke(page, null);
                        Check(!button.IsEnabled, "RJ4 button disables when detached");

                        var coverage = (System.Windows.Controls.CheckBox)typeof(BuffsPage)
                            .GetField("CoverageRepairBox", Flags).GetValue(page);
                        Check(model.Settings.Buffs.CoverageRepairEnabled,
                            "RJ5 coverage repair is enabled by default in the settings model");
                        var coverageBinding = System.Windows.Data.BindingOperations.GetBinding(coverage,
                            System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty);
                        Check(coverageBinding != null
                            && coverageBinding.Path.Path == "Settings.Buffs.CoverageRepairEnabled"
                            && coverageBinding.UpdateSourceTrigger == System.Windows.Data.UpdateSourceTrigger.PropertyChanged,
                            "RJ6 coverage checkbox binds directly to the settings clone");

                        // --- ACT: activity log views ---
                        string[] Shown(ActivityLog log, ActivityFilter filter) => log.Lines(filter).Select(l => l.Text).ToArray();
                        var shortLog = new ActivityLog(3);
                        shortLog.Add("Engine started");
                        for (int i = 1; i <= 6; i++)
                        {
                            shortLog.Add("line " + i);
                        }

                        Check(Shown(shortLog, ActivityFilter.Everything).SequenceEqual(new[] { "line 4", "line 5", "line 6" })
                            && Shown(shortLog, ActivityFilter.Actions).SequenceEqual(new[] { "Healing started" }),
                            "ACT1 each view keeps its newest lines, and detail does not push out the actions");

                        var activity = new ActivityLog(100, () => new DateTime(2027, 1, 2, 3, 4, 5));
                        activity.AddAction(new CastResult { Outcome = CastOutcome.Success, SpellName = "Cure IV", TargetName = "Ally" }, "62% HP");
                        activity.AddAction(new CastResult { Outcome = CastOutcome.Success, SpellName = "Auspice", TargetName = "<me>" }, "");
                        activity.AddAction(new CastResult { Outcome = CastOutcome.Interrupted, SpellName = "Cure V", TargetName = "Tank" }, "30% HP, emergency");
                        activity.AddAction(new CastResult { Outcome = CastOutcome.Cancelled, SpellName = "Erase", TargetName = "Ally" }, null);
                        Check(Shown(activity, ActivityFilter.Actions).SequenceEqual(new[]
                            {
                                "Cure IV → Ally  (62% HP)", "Auspice", "Cure V → Tank  (30% HP, emergency): interrupted", "Erase → Ally: cancelled",
                            })
                            && Shown(activity, ActivityFilter.Problems).SequenceEqual(new[] { "Cure V → Tank  (30% HP, emergency): interrupted" })
                            && Shown(activity, ActivityFilter.Everything).Length == 0,
                            "ACT2 actions are one plain line each; only failures are also problems");
                        Check(activity.Lines(ActivityFilter.Actions)[0].ToString() == "03:04:05  Cure IV → Ally  (62% HP)",
                            "ACT3 a copied line starts with its time");

                        void Say(string message, string actions, string problems, string name)
                        {
                            var log = new ActivityLog();
                            log.Add(message);
                            Check(string.Join("|", Shown(log, ActivityFilter.Everything)) == message
                                && string.Join("|", Shown(log, ActivityFilter.Actions)) == (actions ?? "")
                                && string.Join("|", Shown(log, ActivityFilter.Problems)) == (problems ?? ""),
                                "ACT4 " + name + ": " + string.Join("|", Shown(log, ActivityFilter.Actions))
                                    + " / " + string.Join("|", Shown(log, ActivityFilter.Problems)));
                        }

                        Say("PL self-cure skipped: HP=2079/2434 (85%), threshold=85%; waiting.", null, null, "routine detail");
                        Say("[22.0] Cure V -> Tank — Interrupted (moved)", null, null, "the engine's own result line");
                        Say("Cast diagnostics (Unknown): Cure V failed", null, null, "diagnostics");
                        Say("Something nobody wrote a rule for", null, null, "an unknown message");
                        Say("Monitored Tank (1234)", "Watching Tank (1234)", null, "watching");
                        Say("Monitored character detached", "Stopped watching", null, "stopped watching");
                        Say("Monitored attach failed: no access", "Could not attach to the watched character: no access",
                            "Could not attach to the watched character: no access", "failed attach");
                        Say("Afflatus Solace is missing and not being renewed: it is on recast (45s)", null,
                            "Afflatus Solace is missing and not being renewed: it is on recast (45s)", "a missing stance");
                        Say("Actions held by PL incapacitation: Terror; PL HP=1/2 (50%)", "Your healer cannot act: Terror",
                            "Your healer cannot act: Terror", "incapacitation");
                        Say("PL needs a cure but none is eligible: HP=900/2400 (38%), threshold=85%, MP=4; locks=none; cures=none",
                            null, "Your healer is at 38% HP, but no cure can be cast. Everything shows why.", "no cure available");
                        Say("Capability audit: 1 enabled action is unavailable in this context", null,
                            "1 enabled action cannot be used on this job or level. Everything lists them.", "capability audit");
                        Say("Target quarantined for 30s: Tank has 3 spell failures with no addon acknowledgment", null,
                            "No spells on Tank for 30s: several got no response", "quarantine");
                        Say("Coverage repair paused for 60s: Haste II -> Ally remains missing after two confirmed casts", null,
                            "Haste II is still missing on Ally after two casts; waiting 60s", "coverage repair");
                        Say("Debuffs: Paralyna suppressed for 30s on Tank (Paralysis) after 3 removals", null,
                            "Paralyna on Tank stopped for 30s: Paralysis keeps coming back", "aura");
                        Say("Debuffs: Erase suppressed party-wide for 30s (Bio) after 3 removals", null,
                            "Erase stopped for 30s: Bio keeps coming back across the party", "party aura");
                        Say("Follow: Tank is 31 yalms away — too far to follow", null,
                            "Tank is 31 yalms away, too far to follow", "follow distance");
                        Say("High priority on for Tank", "High priority on for Tank", null, "a menu choice");
                        Say("Settings saved to profile Healer_WHM", "Settings saved to profile Healer_WHM", null, "saved settings");
                        Say("WARNING: settings change could not be written", "Settings change could not be written",
                            "Settings change could not be written", "a warning");

                        foreach (string error in new[]
                        {
                            "Geomancer cancellation feedback error: X: y", "Cures feedback error: X: y", "White Mage module error: X: y",
                            "Red Mage dispatch error: X: y", "Bard zone-reset error: X: y", "PlayerBuffs lifecycle-reset error: X: y",
                        })
                        {
                            Say(error, null, error, "a module error");
                        }

                        var breakerLog = new ActivityLog();
                        foreach (string line in new[]
                        {
                            "Spell dispatch suspended for 15s: repeated spell commands produced no addon acknowledgment",
                            "Command delivery recovered: addon confirmed Cure",
                        })
                        {
                            breakerLog.Add(line);
                        }

                        Check(Shown(breakerLog, ActivityFilter.Problems).SequenceEqual(new[]
                            { "No spells for 15s: commands are not reaching the game", "Commands are reaching the game again" }),
                            "ACT5 a delivery problem and its end are both shown");

                        var repeating = new ActivityLog();
                        int countChanges = 0;
                        repeating.NewProblemsChanged += () => countChanges++;
                        for (int i = 0; i < 3; i++)
                        {
                            repeating.Add("Follow: not moving — possibly stuck");
                        }

                        Check(Shown(repeating, ActivityFilter.Problems).SequenceEqual(new[] { "Your healer may be stuck while following  (3 times)" })
                            && Shown(repeating, ActivityFilter.Everything).Length == 3 && repeating.NewProblems == 1 && countChanges == 1,
                            "ACT6 a repeated problem stays on one line and is counted once");
                        var terror = new ActivityLog();
                        terror.Add("Actions held by PL incapacitation: Terror; PL HP=1/2 (50%)");
                        terror.Add("Actions held by PL incapacitation: Terror; PL HP=1/3 (33%)");
                        terror.AddAction(new CastResult { Outcome = CastOutcome.Success, SpellName = "Auspice" }, null);
                        terror.AddAction(new CastResult { Outcome = CastOutcome.Success, SpellName = "Auspice" }, null);
                        Check(Shown(terror, ActivityFilter.Actions).SequenceEqual(new[]
                            { "Your healer cannot act: Terror  (2 times)", "Auspice", "Auspice" }),
                            "ACT8 repeated problems share a line in Actions too; every successful action keeps its own");
                        repeating.Filter = ActivityFilter.Problems;
                        int whileOpen = repeating.NewProblems;
                        repeating.Add("PL died — actions paused; press Resume after being raised");
                        int stillOpen = repeating.NewProblems;
                        repeating.Filter = ActivityFilter.Actions;
                        repeating.Add("PL died — actions paused; press Resume after being raised");
                        Check(whileOpen == 0 && stillOpen == 0 && repeating.NewProblems == 1,
                            "ACT7 opening Problems marks them as read; one that happens again counts as new");

                        object view = System.Runtime.CompilerServices.RuntimeHelpers
                            .GetUninitializedObject(typeof(InstanceView));
                        var jobs = new PlayerJobsWindow(new FakeState());
                        var popup = new PlayerBuffsPopup("Ally", new PlayerBuffAssignments());
                        bool jobsClosed = false;
                        bool popupClosed = false;
                        jobs.Closed += (s, args) => jobsClosed = true;
                        popup.Closed += (s, args) => popupClosed = true;
                        typeof(InstanceView).GetField("_jobsWindow", Flags).SetValue(view, jobs);
                        var popups = new Dictionary<string, PlayerBuffsPopup>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["Ally"] = popup,
                        };
                        typeof(InstanceView).GetField("_buffPopups", Flags).SetValue(view, popups);
                        typeof(InstanceView).GetMethod("CloseAuxiliaryWindows", Flags).Invoke(view, null);
                        Check(jobsClosed && popupClosed && popups.Count == 0
                            && typeof(InstanceView).GetField("_jobsWindow", Flags).GetValue(view) == null,
                            "UI2 tab cleanup closes Character Info and every Buffs popup");

                        object ackView = System.Runtime.CompilerServices.RuntimeHelpers
                            .GetUninitializedObject(typeof(InstanceView));
                        var ackActivity = new ActivityLog();
                        string AckLog(ActivityFilter filter) => string.Join("|", Shown(ackActivity, filter));
                        typeof(InstanceView).GetField("_activity", Flags).SetValue(ackView, ackActivity);
                        typeof(InstanceView).GetField("_log", Flags).SetValue(ackView, Serilog.Log.Logger);
                        typeof(InstanceView).GetField("_addonVersion", Flags).SetValue(ackView, "2.4");
                        var trackAck = typeof(InstanceView).GetMethod("TrackCommandAcknowledgment", Flags);
                        for (int i = 0; i < 10; i++)
                        {
                            trackAck.Invoke(ackView, new object[] { new CastResult() });
                        }
                        Check(AckLog(ActivityFilter.Everything).Contains("acknowledgments are not arriving")
                            && AckLog(ActivityFilter.Everything).Contains("addon 2.4")
                            && AckLog(ActivityFilter.Problems).Contains("The addon is not reporting"),
                            "UI7 missing acknowledgment health warning includes addon version");
                        trackAck.Invoke(ackView, new object[]
                        {
                            new CastResult { CommandAcknowledged = true },
                        });
                        Check(AckLog(ActivityFilter.Everything).Contains("acknowledgments recovered")
                            && AckLog(ActivityFilter.Problems).Contains("reporting commands again"),
                            "UI8 acknowledgment recovery clears the health warning state");

                        var monitoredParty = new GameSnapshot
                        {
                            PartyFromMonitored = true,
                            Player = new PlayerState
                            {
                                Name = "Alternate",
                                ServerId = 100,
                                HP = 1500,
                                HPP = 83,
                                MP = 800,
                                MPP = 64,
                                TP = 125,
                                MainJob = 3,
                                MainJobLevel = 99,
                                SubJob = 20,
                                SubJobLevel = 49,
                            },
                            PartyMembers = new List<PartyMemberState>
                            {
                                new PartyMemberState { Active = true, Name = "Bazek", ServerId = 200 },
                                new PartyMemberState { Active = true, Name = "Imperfect", ServerId = 201, MemberNumber = 1 },
                            },
                        };
                        System.Reflection.MethodInfo buildRows = typeof(InstanceView).GetMethod("BuildPartyRows",
                            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                        object[] rowArgs =
                        {
                            monitoredParty, new PlayerBuffAssignments(), new PartyMemberSelections(), string.Empty,
                        };
                        var rows = ((System.Collections.IEnumerable)buildRows.Invoke(null, rowArgs))
                            .Cast<object>().ToList();
                        object RowValue(object row, string property) =>
                            row.GetType().GetProperty(property).GetValue(row);
                        Check(rows.Count == 3 && (string)RowValue(rows[0], "Name") == "Alternate"
                            && (string)RowValue(rows[0], "GroupName") == "YOUR HEALER"
                            && (string)RowValue(rows[1], "GroupName") == "WATCHED PARTY",
                            "UI3 monitored-party view prepends a separately labelled PL row");
                        Check((bool)RowValue(rows[0], "IsSelf") && !(bool)RowValue(rows[0], "CanFollow")
                            && (string)RowValue(rows[0], "JobDisplay") == "WHM99/SCH49"
                            && (int)RowValue(rows[0], "HPP") == 83 && (int)RowValue(rows[0], "MPP") == 64
                            && ((string)RowValue(rows[0], "BuffButtonTooltip")).Contains("PL Buff Upkeep"),
                            "UI4 synthetic PL row uses live player data and existing self-buff behavior");
                        Check(monitoredParty.PartyMembers.Count == 2
                            && monitoredParty.PartyMembers.All(m => m.Name != "Alternate"),
                            "UI5 display row does not alter the engine party roster");

                        ((List<PartyMemberState>)monitoredParty.PartyMembers).Add(new PartyMemberState
                        {
                            Active = true, Name = "Alternate", ServerId = 100, MemberNumber = 2,
                        });
                        rows = ((System.Collections.IEnumerable)buildRows.Invoke(null, rowArgs))
                            .Cast<object>().ToList();
                        object selfRow = rows.Single(row => (string)RowValue(row, "Name") == "Alternate");
                        Check(rows.Count == 3 && (string)RowValue(selfRow, "GroupName") == "WATCHED PARTY",
                            "UI6 PL already in the monitored party is not duplicated or relabelled");

                        // --- PROW: the party list updates in place ---
                        var selections = new PartyMemberSelections();
                        PartyRow Row(uint id, string name, uint hp, byte party = 0, byte job = 3, uint mp = 100) =>
                            new PartyRow(new PartyMemberState
                            {
                                Active = true, ServerId = id, Name = name, CurrentHP = hp, CurrentHPP = 50,
                                CurrentMP = mp, PartyIndex = party, MainJob = job, MainJobLevel = 99,
                            }, "Healer", new PlayerBuffAssignments(), selections, "Ally", "Tank", false);
                        var shown = new System.Collections.ObjectModel.ObservableCollection<PartyRow>();
                        PartyRow.Merge(shown, new[] { Row(1, "Healer", 10), Row(2, "Tank", 20), Row(3, "Ally", 30) });
                        PartyRow tankRow = shown[1];
                        int listChanges = 0;
                        var changedProperties = new List<string>();
                        shown.CollectionChanged += (s, e) => listChanges++;
                        tankRow.PropertyChanged += (s, e) => changedProperties.Add(e.PropertyName);
                        PartyRow.Merge(shown, new[] { Row(1, "Healer", 10), Row(2, "Tank", 1250), Row(3, "Ally", 30) });
                        Check(listChanges == 0 && ReferenceEquals(shown[1], tankRow)
                            && tankRow.HpText == 1250.ToString("N0")
                            && changedProperties.Contains("HpText") && !changedProperties.Contains("JobDisplay"),
                            "PROW1 a new snapshot updates the row on screen instead of replacing it");
                        Check(shown[0].IsSelf && !shown[0].CanFollow && tankRow.IsWatched && shown[2].IsFollowTarget
                            && shown[2].FollowLabel == "Stop",
                            "PROW2 healer, watched, and followed characters are marked");

                        PartyRow.Merge(shown, new[] { Row(3, "Ally", 30), Row(4, "New", 40), Row(2, "Tank", 20) });
                        Check(shown.Select(x => x.Name).SequenceEqual(new[] { "Ally", "New", "Tank" })
                            && ReferenceEquals(shown[2], tankRow),
                            "PROW3 joining, leaving, and reordering keep the remaining rows");
                        PartyRow.Merge(shown, new[] { Row(2, "Tank", 20, party: 1) });
                        Check(shown.Count == 1 && shown[0].GroupName == "ALLIANCE PARTY 2"
                            && !ReferenceEquals(shown[0], tankRow),
                            "PROW4 a character who changes party moves to the other group");
                        changedProperties.Clear();
                        shown[0].PropertyChanged += (s, e) => changedProperties.Add(e.PropertyName);
                        shown[0].IsSelected = false;
                        Check(changedProperties.SequenceEqual(new[] { "IsSelected" }),
                            "PROW7 unticking a character updates the row at once");
                        PartyRow.Merge(shown, new[] { Row(2, "Tank", 21, party: 1) });
                        Check(!shown[0].IsSelected && !selections.IsEnabled("Tank"),
                            "PROW5 an unticked character stays unticked after the next snapshot");
                        Check(!Row(5, "Archer", 1, job: 11, mp: 0).HasMp && Row(6, "Mage", 1, job: 4, mp: 0).HasMp,
                            "PROW6 a job without MP is told apart from a mage with no MP left");

                        // --- MENU: per-member choices edit the same settings as the settings pages ---
                        const byte whmJob = 3, rdmJob = 5, geoJob = 21;
                        var menuSettings = new CurePleaseSettings();
                        PartyRow healerRow = Row(1, "Healer", 10), menuTank = Row(2, "Tank", 20),
                            menuAlly = Row(3, "Ally", 30), outsider = Row(4, "Outsider", 40, party: 1);
                        string Roles(PartyRow row, byte job) => string.Join(",",
                            MemberMenu.Items(row, menuSettings, job, false).Select(i => i.Role));
                        Check(Roles(menuTank, rdmJob) == "HighPriority,Follow"
                            && Roles(menuTank, geoJob) == "HighPriority,Follow,GeoTarget,EntrustTarget"
                            && Roles(menuTank, whmJob) == "HighPriority,Follow,DevotionTarget",
                            "MENU1 job choices appear only for a healer on that job");
                        Check(Roles(healerRow, geoJob) == "HighPriority,GeoTarget" && Roles(healerRow, whmJob) == "HighPriority"
                            && Roles(outsider, geoJob) == "HighPriority,Follow,GeoTarget" && Roles(outsider, whmJob) == "HighPriority,Follow",
                            "MENU2 the healer cannot follow, Entrust, or Devote to itself, and other parties get no party-only choices");

                        menuSettings.Priorities.HighPriorityMembers.Add(" tank ");
                        menuSettings.Priorities.HighPriorityMembers.Add("Elsewhere");
                        Check(MemberMenu.Has(menuSettings, MemberRole.HighPriority, menuTank)
                            && !MemberMenu.Has(menuSettings, MemberRole.HighPriority, menuAlly), "MENU3 names match whatever their case");
                        MemberMenu.Set(menuSettings, MemberRole.HighPriority, menuAlly, true);
                        MemberMenu.Set(menuSettings, MemberRole.HighPriority, menuAlly, true);
                        MemberMenu.Set(menuSettings, MemberRole.HighPriority, menuTank, false);
                        Check(menuSettings.Priorities.HighPriorityMembers.SequenceEqual(new[] { "Elsewhere", "Ally" }),
                            "MENU4 high priority can be several characters, without duplicates, and leaves the others alone");

                        foreach (MemberRole role in new[] { MemberRole.Follow, MemberRole.GeoTarget, MemberRole.EntrustTarget, MemberRole.DevotionTarget })
                        {
                            MemberMenu.Set(menuSettings, role, menuTank, true);
                            MemberMenu.Set(menuSettings, role, menuAlly, true);
                            MemberMenu.Set(menuSettings, role, menuTank, false);
                            Check(MemberMenu.Has(menuSettings, role, menuAlly) && !MemberMenu.Has(menuSettings, role, menuTank),
                                "MENU5 " + role + " moves to the new character, and unticking another does not clear it");
                        }

                        Check(menuSettings.General.FollowTargetName == "Ally" && menuSettings.Geo.LuopanTarget == "Ally"
                            && menuSettings.Geo.EntrustTarget == "Ally" && menuSettings.Whm.DevotionTarget == "Ally",
                            "MENU6 each choice is written to the setting its module reads");
                        Check(MemberMenu.Describe(menuAlly, menuSettings, geoJob) == "High priority · Geo · Entrust"
                            && MemberMenu.Describe(menuAlly, menuSettings, whmJob) == "High priority · Devotion"
                            && MemberMenu.Describe(menuTank, menuSettings, geoJob).Length == 0,
                            "MENU7 the row names the roles that matter on the current job");
                        MemberMenu.Set(menuSettings, MemberRole.GeoTarget, healerRow, true);
                        Check(menuSettings.Geo.LuopanTarget == "<me>" && MemberMenu.Has(menuSettings, MemberRole.GeoTarget, healerRow),
                            "MENU8 a Geo spell can be placed on the healer itself");
                        string Header(PartyRow row, byte job, MemberRole role, bool offensive = false) =>
                            MemberMenu.Items(row, menuSettings, job, offensive).First(i => i.Role == role).Header;
                        bool saidOff = Header(menuTank, geoJob, MemberRole.EntrustTarget).Contains("off")
                            && Header(menuTank, geoJob, MemberRole.GeoTarget).Contains("off")
                            && Header(menuTank, whmJob, MemberRole.DevotionTarget).Contains("off");
                        menuSettings.Geo.Enabled = menuSettings.Geo.LuopanEnabled = menuSettings.Geo.UseEntrust = true;
                        menuSettings.Geo.EntrustSpell = "Indi-Fury";
                        menuSettings.Geo.GeoSpell = "Geo-Fury";
                        menuSettings.Whm.Enabled = menuSettings.Whm.UseDevotion = true;
                        Check(saidOff && Header(menuTank, geoJob, MemberRole.EntrustTarget) == "Entrust target"
                            && Header(menuTank, geoJob, MemberRole.GeoTarget) == "Geo spell target"
                            && Header(menuTank, whmJob, MemberRole.DevotionTarget) == "Devotion target"
                            && Header(menuTank, geoJob, MemberRole.GeoTarget, true).Contains("targets enemies"),
                            "MENU9 the menu says when a choice is not used with the current settings");

                        var spaced = new CurePleaseSettings();
                        spaced.Priorities.HighPriorityMembers = new List<string> { " tank ", null, " ", "Tank", "Ally" };
                        var spacedService = new SettingsService();
                        spacedService.Adopt(spaced);
                        var noNames = new CurePleaseSettings();
                        noNames.Priorities.HighPriorityMembers = null;
                        var noNamesService = new SettingsService();
                        noNamesService.Adopt(noNames);
                        Check(spacedService.Current.Priorities.HighPriorityMembers.SequenceEqual(new[] { "tank", "Ally" })
                            && noNamesService.Current.Priorities.HighPriorityMembers.Count == 0,
                            "MENU11 stored names are cleaned up before use, so healing and the menu agree");

                        var spacedTargets = new CurePleaseSettings();
                        spacedTargets.General.FollowTargetName = " Tank ";
                        spacedTargets.Geo.LuopanTarget = " <me> ";
                        spacedTargets.Geo.EntrustTarget = "Ally ";
                        spacedTargets.Geo.EnmityPlayerName = " Tank";
                        spacedTargets.Whm.DevotionTarget = null;
                        var targetsService = new SettingsService();
                        targetsService.Adopt(spacedTargets);
                        CurePleaseSettings cleaned = targetsService.Current;
                        var followedRow = new PartyRow(new PartyMemberState { Active = true, ServerId = 2, Name = "Tank", MainJob = 7 },
                            "Healer", new PlayerBuffAssignments(), selections, cleaned.General.FollowTargetName, "", false);
                        Check(followedRow.IsFollowTarget && MemberMenu.Has(cleaned, MemberRole.Follow, followedRow)
                            && cleaned.Geo.LuopanTarget == "<me>" && cleaned.Geo.EntrustTarget == "Ally"
                            && cleaned.Geo.EnmityPlayerName == "Tank" && cleaned.Whm.DevotionTarget == "",
                            "MENU12 stored target names are cleaned up, so the row, its menu, and the healer agree");

                        PartyRow rolesRow = Row(2, "Tank", 20), latestRow = Row(2, "Tank", 20);
                        latestRow.Roles = "High priority";
                        var rolesShown = new System.Collections.ObjectModel.ObservableCollection<PartyRow> { rolesRow };
                        PartyRow.Merge(rolesShown, new[] { latestRow });
                        Check(ReferenceEquals(rolesShown[0], rolesRow) && rolesRow.RolesSuffix.Contains("High priority"),
                            "MENU10 roles are kept up to date on the row already shown");

                        // --- THEME: loads, and never decides how a grid behaves ---
                        var theme = new System.Windows.ResourceDictionary
                        {
                            Source = new Uri("pack://application:,,,/CurePlease;component/Themes/DarkTheme.xaml"),
                        };
                        var gridStyle = (System.Windows.Style)theme[typeof(System.Windows.Controls.DataGrid)];
                        var editableGrid = new System.Windows.Controls.DataGrid { Style = gridStyle };
                        Check(!editableGrid.IsReadOnly && editableGrid.AutoGenerateColumns && editableGrid.CanUserAddRows,
                            "THEME1 the theme leaves grids editable, so cure amounts and buff minutes can be changed");
                        Check(Enum.GetValues(typeof(StatusLevel)).Cast<StatusLevel>()
                            .All(level => theme[HealerStatus.LevelBrushKey(level)] is System.Windows.Media.Brush),
                            "THEME2 every status level has a color");

                        var converter = new PercentBarBrushConverter();
                        object invalid = converter.Convert("not-a-number", typeof(System.Windows.Media.Brush), null,
                            System.Globalization.CultureInfo.InvariantCulture);
                        object valid = converter.Convert(80, typeof(System.Windows.Media.Brush), null,
                            System.Globalization.CultureInfo.InvariantCulture);
                        Check(ReferenceEquals(invalid, System.Windows.Data.Binding.DoNothing)
                            && valid is System.Windows.Media.Brush,
                            "CV1 invalid percentage input preserves the binding; valid input still produces a brush");
                    }
                    catch (Exception ex)
                    {
                        uiError = ex;
                    }
                });
                thread.SetApartmentState(System.Threading.ApartmentState.STA);
                thread.Start();
                thread.Join();
                if (uiError != null)
                {
                    Check(false, "RJ UI thread: " + uiError);
                }
            }

            // --- MOV: live movement polling during the pre-cast settle window ---
            {
                var state = new MovementFakeState { SendOk = true };
                var casting = new CastingService(state);
                Task<CastResult> cast = casting.CastAsync("Cure", "<me>", System.Threading.CancellationToken.None);
                Check(SpinUntil(() => state.MovementRefreshes >= 5, 1000)
                      && state.SentCommands.Count == 0,
                    "MOV1 continued movement keeps the spell command blocked");
                state.Moving = false;
                Check(SpinUntil(() => state.SentCommands.Count == 1, 1500),
                    "MOV2 cast proceeds after a fresh 500 ms stationary interval");
                casting.NotifyCastEvent(CastEventKind.Finished, 100);
                Check(cast.GetAwaiter().GetResult().Succeeded, "MOV3 stationary cast completes normally");

                state = new MovementFakeState { SendOk = true, ReadOk = false };
                casting = new CastingService(state);
                CastResult result = casting.CastAsync("Cure", "<me>", System.Threading.CancellationToken.None)
                    .GetAwaiter().GetResult();
                Check(result.Outcome == CastOutcome.NotStarted && state.SentCommands.Count == 0,
                    "MOV4 unavailable live position fails safely without casting");
            }

            // --- HPFIX: high-priority concurrency and lifecycle review regressions ---
            {
                var queuedBard = new BardModule(new FakeState());
                for (int i = 0; i < 100; i++)
                {
                    queuedBard.OnSpellLanded(i + 1, new[] { "Self" });
                }
                var queuedLandings = (System.Collections.ICollection)typeof(BardModule).GetField("_spellLandingEvents",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(queuedBard);
                Check(queuedLandings.Count == 64, "HPFIX1 Bard UDP landing queue is bounded");

                var lifecycleState = new FakeState { NextSnapshot = Snapshot(new short[0]) };
                var lifecycleSettings = new SettingsService();
                lifecycleSettings.Current.General.TickIntervalMs = 50;
                var lifecycleEngine = new Engine(lifecycleState, new CastingService(lifecycleState), lifecycleSettings);
                var lifecycleProbe = new StubModule { BlockTicks = true };
                lifecycleEngine.RegisterModule(lifecycleProbe);
                int engineStarts = 0;
                lifecycleEngine.Log += message => { if (message == "Engine started") engineStarts++; };
                int callerThread = System.Threading.Thread.CurrentThread.ManagedThreadId;
                lifecycleEngine.Start();
                Check(lifecycleProbe.TickEntered.Wait(2000), "HPFIX2 lifecycle probe entered the engine tick");
                int blockedThread = lifecycleProbe.AddThreadId;
                lifecycleEngine.Stop();
                Check(!lifecycleEngine.IsRunning && lifecycleProbe.ResetCount == 0,
                    "HPFIX3 Stop does not reset module state on the caller thread");
                lifecycleProbe.BlockTicks = false;
                lifecycleEngine.Start();
                Check(lifecycleEngine.IsRunning, "HPFIX4 Start during unwind is a restart, not a pause");
                lifecycleProbe.ReleaseTicks.Set();
                Check(SpinUntil(() => engineStarts >= 2 && lifecycleProbe.ResetCount >= 1, 3000),
                    "HPFIX5 restarted loop chains after the previous loop reset");
                Check(lifecycleProbe.ResetThreadId == blockedThread && lifecycleProbe.ResetThreadId != callerThread
                    && !lifecycleProbe.ResetOverlappedTick,
                    "HPFIX6 stop reset runs on the loop thread without overlapping a tick");
                lifecycleEngine.StopAsync().GetAwaiter().GetResult();

                var cancelState = new FakeState { SendOk = true, NextSnapshot = Snapshot(new short[0]) };
                var cancelSettings = new SettingsService();
                cancelSettings.Current.General.TickIntervalMs = 50;
                var cancelEngine = new Engine(cancelState, new CastingService(cancelState), cancelSettings);
                var cancelProbe = new StubModule();
                cancelProbe.ToOffer.Add(new ActionCandidate
                {
                    Category = ActionCategory.Cure, Score = 10, ActionName = "Cure", TargetName = "<me>",
                });
                cancelEngine.RegisterModule(cancelProbe);
                int cancelledFeedbackEvents = 0;
                cancelEngine.ActionExecuted += _ => cancelledFeedbackEvents++;
                var cancelLog = new ActivityLog();
                cancelEngine.Log += cancelLog.Add;
                cancelEngine.ActionCancelled += r => cancelLog.AddAction(r, null);
                cancelEngine.Start();
                Check(SpinUntil(() => cancelState.SentCommands.Count > 0, 2000),
                    "HPFIX7 cancellation probe started a real cast");
                cancelEngine.StopAsync().GetAwaiter().GetResult();
                Check(cancelProbe.ExecutionResults.Count == 0 && cancelledFeedbackEvents == 0,
                    "HPFIX8 cancelled casts produce no module or ActionExecuted feedback");
                Check(cancelLog.Lines(ActivityFilter.Actions).Count(l => l.Text == "Cure: cancelled") == 1
                    && cancelLog.Lines(ActivityFilter.Everything).Count(l => l.Text.EndsWith("— Cancelled", StringComparison.Ordinal)) == 1
                    && cancelLog.Lines(ActivityFilter.Problems).Count == 0,
                    "ACT9 a cast cut short by stopping appears once in Actions and Everything, and is not a problem");

                var queueState = new FakeState();
                var queueCasting = new CastingService(queueState);
                for (int i = 0; i < 80; i++)
                {
                    queueCasting.NotifyCastEvent(CastEventKind.Started, i);
                    queueCasting.NotifyActionCompleted(6, i + 1);
                }
                const System.Reflection.BindingFlags PrivateInstance = System.Reflection.BindingFlags.NonPublic
                    | System.Reflection.BindingFlags.Instance;
                var castQueue = (System.Collections.ICollection)typeof(CastingService)
                    .GetField("_addonCastEvents", PrivateInstance).GetValue(queueCasting);
                var actionQueue = (System.Collections.ICollection)typeof(CastingService)
                    .GetField("_actionCompletions", PrivateInstance).GetValue(queueCasting);
                Check(castQueue.Count == 64 && actionQueue.Count == 64,
                    "HPFIX9 idle addon cast and action queues are bounded");

                var correlatedCasting = new CastingService(queueState);
                correlatedCasting.NotifyActionCompleted(6, 999);
                correlatedCasting.NotifyActionCompleted(6, 123);
                var takeCompletion = typeof(CastingService).GetMethod("TakeActionCompletion", PrivateInstance);
                Check((bool)takeCompletion.Invoke(correlatedCasting, new object[] { 6, 123 })
                    && !(bool)takeCompletion.Invoke(correlatedCasting, new object[] { 6, 123 }),
                    "HPFIX10 action completion search finds a later match exactly once");
                actionQueue = (System.Collections.ICollection)typeof(CastingService)
                    .GetField("_actionCompletions", PrivateInstance).GetValue(correlatedCasting);
                Check(actionQueue.Count == 1, "HPFIX11 nonmatching action completion remains queued");

                string saveDirectory = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                    "cp_save_immutable_" + Guid.NewGuid().ToString("N"));
                try
                {
                    var saveService = new SettingsService();
                    var input = new CurePleaseSettings { Version = 0 };
                    input.General.TickIntervalMs = 1;
                    bool saved = saveService.Save(input, System.IO.Path.Combine(saveDirectory, "profile.json"));
                    Check(saved && input.Version == 0 && input.General.TickIntervalMs == 1
                        && !ReferenceEquals(input, saveService.Current)
                        && saveService.Current.Version == CurePleaseSettings.CurrentVersion
                        && saveService.Current.General.TickIntervalMs == 50,
                        "HPFIX12 Save migrates and publishes a clone without mutating its input");
                }
                finally
                {
                    if (System.IO.Directory.Exists(saveDirectory))
                    {
                        System.IO.Directory.Delete(saveDirectory, true);
                    }
                }

                int addonPort;
                using (var reservation = new System.Net.Sockets.UdpClient(0))
                {
                    addonPort = ((System.Net.IPEndPoint)reservation.Client.LocalEndPoint).Port;
                }
                var addon = new AddonListener();
                var sender = new System.Net.Sockets.UdpClient();
                try
                {
                    addon.Start(addonPort);
                    void SendAddon(string text)
                    {
                        byte[] payload = System.Text.Encoding.UTF8.GetBytes(addon.AddAuthentication(text));
                        sender.Send(payload, payload.Length, new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, addonPort));
                    }
                    SendAddon("CUREPLEASE_buffs_Ally_214");
                    SendAddon("CUREPLEASE_bufftimes_Self_214:123");
                    Check(SpinUntil(() => addon.GetBuffSnapshot(TimeSpan.FromSeconds(30)).ContainsKey("Ally")
                        && addon.GetBuffTimeSnapshot("Self", TimeSpan.FromSeconds(30)).Length == 1, 2000),
                        "HPFIX13 addon snapshot data arrived before engine publication test");

                    var snapshotState = new FakeState();
                    snapshotState.NextSnapshot = Snapshot(new short[0], members: new List<PartyMemberState>
                    {
                        new PartyMemberState { Name = "Ally", Active = true },
                    });
                    var snapshotSettings = new SettingsService();
                    snapshotSettings.Current.General.TickIntervalMs = 50;
                    snapshotSettings.Current.Addon.Enabled = true;
                    var snapshotEngine = new Engine(snapshotState, new CastingService(snapshotState), snapshotSettings)
                    {
                        Addon = addon,
                    };
                    GameSnapshot published = null;
                    snapshotEngine.SnapshotReady += snapshot =>
                    {
                        if (published == null && snapshot != null)
                        {
                            published = snapshot;
                        }
                    };
                    snapshotEngine.Start();
                    Check(SpinUntil(() => published != null, 2000), "HPFIX14 engine published a snapshot");
                    snapshotEngine.StopAsync().GetAwaiter().GetResult();
                    Check(published != null && published.PartyBuffs.ContainsKey("Ally")
                        && published.PlayerBuffTimes.Any(buff => buff.BuffId == 214 && buff.Seconds > 0),
                        "HPFIX15 first published snapshot already includes addon buffs and timers");
                }
                finally
                {
                    addon.Dispose();
                    sender.Dispose();
                }
            }

            // --- REVIEW2: authenticated addon lifecycle and numeric settings validation ---
            {
                using (var listener = new AddonListener())
                using (var other = new AddonListener())
                {
                    Check(listener.SessionToken.Length == 64 && listener.SessionToken != other.SessionToken,
                        "REVIEW2-1 addon session tokens are random per listener");
                    var dispatch = typeof(AddonListener).GetMethod("Dispatch",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    const string RawCommand = "CUREPLEASE_command_Alt_start";
                    int commands = 0;
                    listener.Command += (_, __) => commands++;
                    dispatch.Invoke(listener, new object[] { RawCommand });
                    Check(listener.RejectedPacketCount == 1 && commands == 0 && !listener.LastPacketUtc.HasValue,
                        "REVIEW2-2 unsigned command cannot update listener state");
                    dispatch.Invoke(listener, new object[] { other.AddAuthentication(RawCommand) });
                    Check(listener.RejectedPacketCount == 2 && commands == 0,
                        "REVIEW2-3 wrong-token command is rejected");
                    dispatch.Invoke(listener, new object[] { listener.AddAuthentication(RawCommand) });
                    Check(commands == 1 && listener.ConnectedFor("Alt"),
                        "REVIEW2-4 authenticated command retains the existing protocol behavior");

                    for (int i = 0; i < 70; i++)
                    {
                        dispatch.Invoke(listener, new object[]
                        {
                            listener.AddAuthentication("CUREPLEASE_confirmed_Name" + i),
                        });
                    }
                    Check(listener.ConnectedFor("Name69") && !listener.ConnectedFor("Name0"),
                        "REVIEW2-5 full name tables evict the oldest character instead of blocking newcomers");
                }

                int addonTestPort;
                using (var reservation = new System.Net.Sockets.UdpClient(0))
                {
                    addonTestPort = ((System.Net.IPEndPoint)reservation.Client.LocalEndPoint).Port;
                }
                using (var listener = new AddonListener())
                using (var other = new AddonListener())
                using (var sender = new System.Net.Sockets.UdpClient())
                {
                    listener.Start(addonTestPort);
                    void SendRaw(string text)
                    {
                        byte[] payload = System.Text.Encoding.UTF8.GetBytes(text);
                        sender.Send(payload, payload.Length,
                            new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, addonTestPort));
                    }

                    int commands = 0;
                    int errors = 0;
                    listener.Command += (_, __) =>
                    {
                        commands++;
                        throw new InvalidOperationException("command subscriber failure");
                    };
                    listener.Error += _ =>
                    {
                        errors++;
                        throw new InvalidOperationException("error subscriber failure");
                    };
                    SendRaw("CUREPLEASE_command_Alt_start");
                    Check(SpinUntil(() => listener.RejectedPacketCount == 1, 2000) && commands == 0,
                        "REVIEW2-6 UDP listener drops an unsigned local command");
                    SendRaw(other.AddAuthentication("CUREPLEASE_command_Alt_start"));
                    Check(SpinUntil(() => listener.RejectedPacketCount == 2, 2000) && commands == 0,
                        "REVIEW2-7 UDP listener drops a wrong-token local command");
                    SendRaw(listener.AddAuthentication("CUREPLEASE_command_Alt_start"));
                    Check(SpinUntil(() => errors == 1, 2000),
                        "REVIEW2-8 dispatch failure reaches the error path");
                    SendRaw(listener.AddAuthentication("CUREPLEASE_buffs_Ally_6"));
                    Check(SpinUntil(() => listener.GetBuffSnapshot(TimeSpan.FromSeconds(5)).ContainsKey("Ally"), 2000)
                        && commands == 1 && listener.IsRunning,
                        "REVIEW2-9 throwing command and error subscribers do not kill the receive loop");
                    listener.Stop();
                    int stoppedErrors = errors;
                    System.Threading.Thread.Sleep(100);
                    Check(errors == stoppedErrors && !listener.IsRunning,
                        "REVIEW2-10 normal socket shutdown is quiet");
                }

                int bindErrors = 0;
                using (var blocker = new System.Net.Sockets.UdpClient(
                    new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0)))
                using (var failing = new AddonListener())
                {
                    int blockedPort = ((System.Net.IPEndPoint)blocker.Client.LocalEndPoint).Port;
                    failing.Error += _ =>
                    {
                        bindErrors++;
                        throw new InvalidOperationException("bind error subscriber failure");
                    };
                    failing.Start(blockedPort);
                    Check(bindErrors == 1 && !failing.IsRunning,
                        "REVIEW2-11 bind failure contains a throwing error subscriber");
                }

                var whole = new NumericValidationRule { Minimum = 0, Maximum = 100, WholeNumber = true };
                Check(whole.Validate("100", CultureInfo.InvariantCulture).IsValid
                    && !whole.Validate("101", CultureInfo.InvariantCulture).IsValid
                    && !whole.Validate("1.5", CultureInfo.InvariantCulture).IsValid
                    && !whole.Validate("NaN", CultureInfo.InvariantCulture).IsValid
                    && !whole.Validate("", CultureInfo.InvariantCulture).IsValid,
                    "REVIEW2-12 whole-number validation enforces syntax and range");
                var duration = new NumericValidationRule { Minimum = 0.1, Maximum = 1440 };
                Check(duration.Validate("0.1", CultureInfo.InvariantCulture).IsValid
                    && duration.Validate("9.9", CultureInfo.InvariantCulture).IsValid
                    && !duration.Validate("0", CultureInfo.InvariantCulture).IsValid
                    && !duration.Validate("1440.1", CultureInfo.InvariantCulture).IsValid,
                    "REVIEW2-13 decimal validation enforces inclusive limits");

                var uiThread = new System.Threading.Thread(() =>
                {
                    try
                    {
                        var settings = new CurePleaseSettings();
                        var model = new GeneralEditModel(settings);
                        int originalTick = settings.General.TickIntervalMs;
                        var textBox = new System.Windows.Controls.TextBox();
                        textBox.SetBinding(System.Windows.Controls.TextBox.TextProperty,
                            new System.Windows.Data.Binding("General.TickIntervalMs")
                            {
                                Source = model,
                                Mode = System.Windows.Data.BindingMode.TwoWay,
                                UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged,
                            });
                        var panel = new System.Windows.Controls.StackPanel();
                        panel.Children.Add(textBox);
                        NumericInput.Apply(panel);
                        Check(textBox.ToolTip != null && textBox.ToolTip.ToString().Contains("50")
                            && textBox.ToolTip.ToString().Contains("10000"),
                            "REVIEW2-14 numeric field tooltip exposes its allowed range");
                        textBox.Text = "1";
                        Check(SettingsWindow.HasValidationErrors(panel)
                            && settings.General.TickIntervalMs == originalTick,
                            "REVIEW2-15 invalid UI value is visible and never reaches the settings object");
                        textBox.Text = "200";
                        Check(!SettingsWindow.HasValidationErrors(panel) && settings.General.TickIntervalMs == 200,
                            "REVIEW2-16 correcting a field clears the error and updates the value");

                        var geoSettings = new GeoSettings();
                        var radialTextBox = new System.Windows.Controls.TextBox();
                        radialTextBox.SetBinding(System.Windows.Controls.TextBox.TextProperty,
                            new System.Windows.Data.Binding("RadialArcanaMpBelow")
                            {
                                Source = geoSettings,
                                Mode = System.Windows.Data.BindingMode.TwoWay,
                                UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged,
                            });
                        panel.Children.Add(radialTextBox);
                        NumericInput.Apply(panel);
                        radialTextBox.Text = "1750";
                        Check(geoSettings.RadialArcanaMpBelow == 1750
                            && !SettingsWindow.HasValidationErrors(panel),
                            "REVIEW2-18 Geomancy MP threshold binding updates its uint setting");

                        string uiTemp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cp_geo_ui_" + Guid.NewGuid().ToString("N"));
                        System.IO.Directory.CreateDirectory(uiTemp);
                        var uiSettings = new SettingsService();
                        var uiProfiles = new ProfileService(uiSettings, uiTemp);
                        var uiGlobals = new GlobalSettingsService(System.IO.Path.Combine(uiTemp, "global.json"));

                        // A failed port save keeps the window open and says so.
                        string notAFolder = System.IO.Path.Combine(uiTemp, "file");
                        System.IO.File.WriteAllText(notAFolder, string.Empty);
                        var lockedGlobals = new GlobalSettingsService(System.IO.Path.Combine(notAFolder, "global.json"));
                        lockedGlobals.Current.AddonPort = 20000;
                        const System.Reflection.BindingFlags hidden =
                            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                        var portWindow = new SettingsWindow(new SettingsService(),
                            new ProfileService(new SettingsService(), System.IO.Path.Combine(uiTemp, "port")), lockedGlobals);
                        portWindow.Show();
                        int freePort;
                        using (var probe = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0)))
                        {
                            freePort = ((System.Net.IPEndPoint)probe.Client.LocalEndPoint).Port;
                        }

                        ((GeneralEditModel)typeof(SettingsWindow).GetField("_generalModel", hidden).GetValue(portWindow)).AddonPort = freePort;
                        typeof(SettingsWindow).GetMethod("Save_Click", hidden).Invoke(portWindow, new object[] { null, null });
                        var portStatus = (System.Windows.Controls.TextBlock)typeof(SettingsWindow).GetField("StatusText", hidden).GetValue(portWindow);
                        Check(portWindow.IsVisible && portStatus.Text.Contains("addon port was not")
                            && lockedGlobals.Current.AddonPort == 20000,
                            "PORT12 Settings stays open and says so when the port could not be stored");
                        typeof(SettingsWindow).GetField("_closeConfirmed", hidden).SetValue(portWindow, true);
                        portWindow.Close();

                        var settingsWindow = new SettingsWindow(uiSettings, uiProfiles, uiGlobals);
                        settingsWindow.Show();
                        typeof(SettingsWindow).GetMethod("SelectPage", System.Reflection.BindingFlags.NonPublic
                            | System.Reflection.BindingFlags.Instance).Invoke(settingsWindow, new object[] { "Geomancy" });
                        settingsWindow.Dispatcher.Invoke(new Action(() => { }),
                            System.Windows.Threading.DispatcherPriority.Loaded);
                        System.Windows.Controls.TextBox FindRadialTextBox(System.Windows.DependencyObject root)
                        {
                            if (root is System.Windows.Controls.TextBox candidate
                                && System.Windows.Data.BindingOperations.GetBinding(candidate,
                                    System.Windows.Controls.TextBox.TextProperty)?.Path?.Path == "RadialArcanaMpBelow")
                            {
                                return candidate;
                            }

                            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
                            {
                                System.Windows.Controls.TextBox found = FindRadialTextBox(
                                    System.Windows.Media.VisualTreeHelper.GetChild(root, i));
                                if (found != null)
                                {
                                    return found;
                                }
                            }

                            return null;
                        }
                        var pageHost = typeof(SettingsWindow).GetField("PageHost", System.Reflection.BindingFlags.NonPublic
                            | System.Reflection.BindingFlags.Instance).GetValue(settingsWindow) as System.Windows.DependencyObject;
                        var loadedRadialTextBox = FindRadialTextBox(pageHost);
                        Check(loadedRadialTextBox != null, "REVIEW2-19 loaded Geomancy page exposes its MP threshold");
                        if (loadedRadialTextBox != null)
                        {
                            loadedRadialTextBox.Text = "1750";
                            var editedClone = (CurePleaseSettings)typeof(SettingsWindow).GetField("_clone",
                                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                                .GetValue(settingsWindow);
                            Check(editedClone.Geo.RadialArcanaMpBelow == 1750,
                                "REVIEW2-20 loaded Geomancy page commits the MP threshold to the editor clone");
                        }
                        typeof(SettingsWindow).GetField("_closeConfirmed", System.Reflection.BindingFlags.NonPublic
                            | System.Reflection.BindingFlags.Instance).SetValue(settingsWindow, true);
                        settingsWindow.Close();

                        // --- ADV: Advanced sections and percentage sliders ---
                        string advancedPath = System.IO.Path.Combine(uiTemp, "advanced.json");
                        var advancedGlobals = new GlobalSettingsService(advancedPath);
                        int usedPort;
                        using (var takenSocket = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0)))
                        {
                            usedPort = ((System.Net.IPEndPoint)takenSocket.Client.LocalEndPoint).Port;
                        }

                        advancedGlobals.Current.AddonPort = usedPort;
                        SettingsWindow OpenSettings(GlobalSettingsService globals)
                        {
                            var opened = new SettingsWindow(new SettingsService(),
                                new ProfileService(new SettingsService(), System.IO.Path.Combine(uiTemp, "adv")), globals);
                            opened.Show();
                            return opened;
                        }

                        void CloseSettings(SettingsWindow opened)
                        {
                            typeof(SettingsWindow).GetField("_closeConfirmed", hidden).SetValue(opened, true);
                            opened.Close();
                        }

                        System.Windows.DependencyObject ShowPage(SettingsWindow opened, string key)
                        {
                            typeof(SettingsWindow).GetMethod("SelectPage", hidden).Invoke(opened, new object[] { key });
                            opened.Dispatcher.Invoke(new Action(() => { }), System.Windows.Threading.DispatcherPriority.Background);
                            return (System.Windows.DependencyObject)((System.Windows.Controls.ContentControl)
                                typeof(SettingsWindow).GetField("PageHost", hidden).GetValue(opened)).Content;
                        }

                        System.Windows.Controls.TextBox BoxFor(System.Windows.DependencyObject page, string path) =>
                            (System.Windows.Controls.TextBox)NumericInput.Find(page, element => element is System.Windows.Controls.TextBox
                                && System.Windows.Data.BindingOperations.GetBinding(element,
                                    System.Windows.Controls.TextBox.TextProperty)?.Path?.Path == path);
                        System.Windows.Controls.Expander SectionOf(System.Windows.DependencyObject page) =>
                            (System.Windows.Controls.Expander)NumericInput.Find(page, element => element is System.Windows.Controls.Expander);
                        PercentSlider SliderFor(System.Windows.DependencyObject page, System.Windows.Controls.TextBox box) =>
                            (PercentSlider)NumericInput.Find(page, element => element is PercentSlider slider && slider.Input == box);
                        bool TrySave(SettingsWindow opened) =>
                            (bool)typeof(SettingsWindow).GetMethod("ValidateEditor", hidden).Invoke(opened, null);

                        SettingsWindow advanced = OpenSettings(advancedGlobals);
                        var sectionPages = new[] { "General", "Priorities", "Healing", "Debuff Removal", "Scholar", "Bard", "Geomancy" };
                        Check(sectionPages.All(key => SectionOf(ShowPage(advanced, key))?.IsExpanded == false),
                            "ADV1 Advanced sections start closed");

                        System.Windows.DependencyObject healing = ShowPage(advanced, "Healing");
                        var clone = (CurePleaseSettings)typeof(SettingsWindow).GetField("_clone", hidden).GetValue(advanced);
                        System.Windows.Controls.TextBox partyBox = BoxFor(healing, "Settings.Cures.CurePercentage");
                        PercentSlider partySlider = SliderFor(healing, partyBox);
                        Check(partySlider != null && partySlider.Value == clone.Cures.CurePercentage && partySlider.Maximum == 100,
                            "ADV2 a slider starts at the stored percentage");
                        partySlider.Value = 64;
                        Check(partyBox.Text == "64" && clone.Cures.CurePercentage == 64
                            && System.Windows.Data.BindingOperations.GetBinding(partyBox, System.Windows.Controls.TextBox.TextProperty) != null,
                            "ADV3 moving the slider changes the number and the setting");
                        partyBox.Text = "71";
                        Check(partySlider.Value == 71 && clone.Cures.CurePercentage == 71, "ADV4 typing a number moves the slider");
                        partyBox.Text = "150";
                        bool tooHigh = System.Windows.Controls.Validation.GetHasError(partyBox) && partySlider.Value == 71;
                        partyBox.Text = "";
                        Check(tooHigh && System.Windows.Controls.Validation.GetHasError(partyBox) && partySlider.Value == 71
                            && clone.Cures.CurePercentage == 71,
                            "ADV5 a number out of range or an empty field is an error, and neither moves the slider nor reaches the setting");
                        partySlider.Value = 72;
                        Check(!SettingsWindow.HasValidationErrors(healing) && clone.Cures.CurePercentage == 72,
                            "ADV6 moving the slider clears the error");

                        var percentBoxes = new Dictionary<string, string[]>
                        {
                            ["Healing"] = new[] { "Settings.Cures.CurePercentage", "Settings.Cures.PriorityCurePercentage",
                                "Settings.Cures.MonitoredCurePercentage", "Settings.Cures.IntentEmergencyHpPercent",
                                "Settings.Cures.PlSafetyHpPercent", "Settings.Cures.SeriousHpPercent",
                                "Settings.Cures.DivineSealHpBelowPercent", "Settings.Curaga.CurePercentage" },
                            ["Red Mage"] = new[] { "ConvertMpBelowPercent" },
                            ["Scholar"] = new[] { "RaptureCureHpBelowPercent" },
                            ["PL Buff Upkeep"] = new[] { "Settings.Buffs.MpReservePercent" },
                        };
                        var unmatched = new List<string>();
                        foreach (KeyValuePair<string, string[]> entry in percentBoxes)
                        {
                            System.Windows.DependencyObject page = ShowPage(advanced, entry.Key);
                            foreach (string path in entry.Value)
                            {
                                System.Windows.Controls.TextBox box = BoxFor(page, path);
                                PercentSlider slider = box == null ? null : SliderFor(page, box);
                                string shown = slider?.Value.ToString("0", CultureInfo.InvariantCulture);
                                if (shown == null || shown != box.Text)
                                {
                                    unmatched.Add(path + ": " + (shown ?? "no slider") + "/" + box?.Text);
                                }
                            }
                        }

                        Check(unmatched.Count == 0, "ADV7 every percentage has a slider that shows its value "
                            + string.Join(", ", unmatched));

                        // The empty line for a new entry in a table has no data behind it.
                        bool IsNewEntryLine(System.Windows.DependencyObject element)
                        {
                            while (element != null && !(element is System.Windows.Controls.DataGridRow))
                            {
                                element = System.Windows.Media.VisualTreeHelper.GetParent(element);
                            }

                            return element is System.Windows.Controls.DataGridRow row
                                && ((System.Windows.Controls.DataGrid)System.Windows.Controls.ItemsControl.ItemsControlFromItemContainer(row))
                                    .CanUserAddRows
                                && !(row.Item is PianissimoTarget);
                        }

                        var unbound = new List<string>();
                        foreach (string key in sectionPages.Concat(new[] { "PL Buff Upkeep", "PL Buff Priority", "White Mage", "Red Mage" }))
                        {
                            NumericInput.Find(ShowPage(advanced, key), element =>
                            {
                                System.Windows.LocalValueEnumerator values = element.GetLocalValueEnumerator();
                                while (values.MoveNext())
                                {
                                    if (values.Current.Value is System.Windows.Data.BindingExpression
                                        { Status: System.Windows.Data.BindingStatus.PathError } broken
                                        && !IsNewEntryLine(element))
                                    {
                                        unbound.Add(key + ": " + broken.ParentBinding.Path?.Path);
                                    }
                                }

                                return false;
                            });
                        }

                        Check(unbound.Count == 0, "ADV15 every field on every page is connected to a setting "
                            + string.Join(", ", unbound));
                        System.Windows.DependencyObject scholar = ShowPage(advanced, "Scholar");
                        BoxFor(scholar, "RaptureMinimumHpLoss").Text = "750";
                        BoxFor(scholar, "RaptureReserveCharges").Text = "2";
                        SliderFor(scholar, BoxFor(scholar, "RaptureCureHpBelowPercent")).Value = 45;
                        foreach (string path in new[] { "UseRapture", "RaptureHarvestAtFullCharge" })
                        {
                            var raptureBox = (System.Windows.Controls.CheckBox)NumericInput.Find(scholar, element =>
                                element is System.Windows.Controls.CheckBox && System.Windows.Data.BindingOperations.GetBinding(element,
                                    System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty)?.Path?.Path == path);
                            raptureBox.IsChecked = raptureBox.IsChecked != true;
                        }

                        var defaultScholar = new SchSettings();
                        Check(clone.Sch.UseRapture != defaultScholar.UseRapture && clone.Sch.RaptureMinimumHpLoss == 750
                            && clone.Sch.RaptureReserveCharges == 2 && clone.Sch.RaptureCureHpBelowPercent == 45
                            && clone.Sch.RaptureHarvestAtFullCharge != defaultScholar.RaptureHarvestAtFullCharge,
                            "ADV16 the Rapture options on the Scholar page change the settings");

                        healing = ShowPage(advanced, "Healing");
                        System.Windows.Controls.TextBox serious = BoxFor(healing, "Settings.Cures.SeriousHpPercent");
                        Check(serious.ToolTip is string range && range.Contains("Allowed range"),
                            "ADV8 fields in a closed section are validated too");
                        serious.Text = "101";
                        Check(!TrySave(advanced) && SectionOf(healing).IsExpanded && !advancedGlobals.Current.ShowAdvancedSettings,
                            "ADV9 a mistake in a closed section stops Save and opens the section, without remembering it as open");
                        serious.Text = "40";

                        // A mistake on a page the user left.
                        string PageShown(SettingsWindow opened) => (string)typeof(SettingsWindow).GetField("_pageKey", hidden).GetValue(opened);
                        bool HasErrors(SettingsWindow opened) =>
                            (bool)typeof(SettingsWindow).GetMethod("HasPageErrors", hidden).Invoke(opened, null);
                        serious.Text = "101";
                        ShowPage(advanced, "Scholar");
                        BoxFor(ShowPage(advanced, "Scholar"), "RaptureReserveCharges").Text = "9";
                        ShowPage(advanced, "White Mage");
                        bool unsavedSeen = HasErrors(advanced);
                        bool firstBlocked = !TrySave(advanced);
                        string firstPage = PageShown(advanced);
                        healing = ShowPage(advanced, "Healing");
                        Check(unsavedSeen && firstBlocked && firstPage == "Healing" && SectionOf(healing).IsExpanded
                            && BoxFor(healing, "Settings.Cures.SeriousHpPercent").Text == "101",
                            "ADV17 a mistake on a page the user left stops Save, and that page opens with it still there");
                        BoxFor(healing, "Settings.Cures.SeriousHpPercent").Text = "40";
                        bool secondBlocked = !TrySave(advanced);
                        string secondPage = PageShown(advanced);
                        scholar = ShowPage(advanced, "Scholar");
                        BoxFor(scholar, "RaptureReserveCharges").Text = "2";
                        ShowPage(advanced, "White Mage");
                        Check(secondBlocked && secondPage == "Scholar" && !HasErrors(advanced) && TrySave(advanced),
                            "ADV18 each page with a mistake is shown in turn, and Save works once all are corrected");

                        // The same, on a page the job filter has hidden since.
                        typeof(SettingsWindow).GetField("_comboMain", hidden).SetValue(advanced, (byte)3);
                        typeof(SettingsWindow).GetField("_comboSub", hidden).SetValue(advanced, (byte)5);
                        BoxFor(ShowPage(advanced, "Scholar"), "RaptureReserveCharges").Text = "9";
                        ShowPage(advanced, "General");
                        var filterBox = (System.Windows.Controls.CheckBox)typeof(SettingsWindow).GetField("ComboFilterBox", hidden).GetValue(advanced);
                        filterBox.IsChecked = true;
                        Check(!TrySave(advanced) && PageShown(advanced) == "Scholar",
                            "ADV19 a page hidden by the job filter is shown when its mistake stops Save");
                        filterBox.IsChecked = false;

                        // Loading another profile drops the mistakes with the other edits.
                        typeof(SettingsWindow).GetMethod("ReloadEditorFromProfile", hidden).Invoke(advanced, new object[] { "other" });
                        Check(!HasErrors(advanced) && BoxFor(ShowPage(advanced, "Scholar"), "RaptureReserveCharges").Text != "9",
                            "ADV20 loading a profile forgets mistakes made before it");
                        clone = (CurePleaseSettings)typeof(SettingsWindow).GetField("_clone", hidden).GetValue(advanced);

                        // A table cell being edited.
                        healing = ShowPage(advanced, "Healing");
                        SectionOf(healing).IsExpanded = true;
                        ShowPage(advanced, "Healing");
                        var tiers = (System.Windows.Controls.DataGrid)NumericInput.Find(healing, element => element is System.Windows.Controls.DataGrid);
                        tiers.CurrentCell = new System.Windows.Controls.DataGridCellInfo(tiers.Items[0], tiers.Columns[2]);
                        tiers.BeginEdit();
                        var cellBox = (System.Windows.Controls.TextBox)tiers.Columns[2].GetCellContent(tiers.Items[0]);
                        cellBox.Text = "-5";
                        ShowPage(advanced, "White Mage");
                        bool cellBlocked = !TrySave(advanced) && PageShown(advanced) == "Healing";
                        cellBox.Text = "1100";
                        tiers.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Row, true);
                        Check(cellBlocked && !HasErrors(advanced) && clone.Cures.Tiers[0].MinimumHpLoss == 1100,
                            "ADV21 a mistake in a table is kept too, and can be corrected");
                        SectionOf(healing).IsExpanded = false;

                        System.Windows.DependencyObject general = ShowPage(advanced, "General");
                        BoxFor(general, "GracePeriodText").Text = "x";
                        ShowPage(advanced, "Healing");
                        bool graceSaved = TrySave(advanced);
                        general = ShowPage(advanced, "General");
                        Check(!graceSaved && SectionOf(general).IsExpanded, "ADV10 a bad delay is shown from another page");
                        BoxFor(general, "GracePeriodText").Text = "2.6";

                        clone.Bard.RefreshMarginSeconds = clone.Bard.BaseDurationSeconds + 1;
                        bool marginSaved = TrySave(advanced);
                        Check(!marginSaved && SectionOf(ShowPage(advanced, "Bard")).IsExpanded, "ADV11 a bad song margin is shown");
                        clone.Bard.RefreshMarginSeconds = 30;

                        SectionOf(ShowPage(advanced, "Healing")).IsExpanded = true;
                        var reopenedGlobals = new GlobalSettingsService(advancedPath);
                        reopenedGlobals.Load();
                        Check(reopenedGlobals.Current.ShowAdvancedSettings
                            && SectionOf(ShowPage(advanced, "Geomancy")).IsExpanded,
                            "ADV12 a section the user opens stays open on other pages and after a restart");
                        SectionOf(ShowPage(advanced, "Geomancy")).IsExpanded = false;
                        reopenedGlobals.Load();
                        Check(!reopenedGlobals.Current.ShowAdvancedSettings
                            && !SectionOf(ShowPage(advanced, "Healing")).IsExpanded,
                            "ADV13 closing it is remembered too");
                        CloseSettings(advanced);

                        using (var occupied = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0)))
                        {
                            var takenGlobals = new GlobalSettingsService(System.IO.Path.Combine(uiTemp, "taken.json"));
                            takenGlobals.Current.AddonPort = ((System.Net.IPEndPoint)occupied.Client.LocalEndPoint).Port;
                            SettingsWindow taken = OpenSettings(takenGlobals);
                            Check(SectionOf(ShowPage(taken, "General")).IsExpanded && !takenGlobals.Current.ShowAdvancedSettings,
                                "ADV14 a port that is not available is visible as soon as General opens");
                            CloseSettings(taken);
                        }

                        System.IO.Directory.Delete(uiTemp, true);
                    }
                    catch (Exception ex)
                    {
                        Check(false, "REVIEW2 UI validation thread: " + ex);
                    }
                });
                uiThread.SetApartmentState(System.Threading.ApartmentState.STA);
                uiThread.Start();
                Check(uiThread.Join(10000), "REVIEW2-17 UI validation checks completed");
            }

            // --- LOGFIX: cast diagnostics, movement deferral, and aura reapplication regressions ---
            {
                Check(AddonListener.TryParseCastEvent("CUREPLEASE_casting4_Alt_5_rejected_9_28787",
                        out string detailedCaster, out int detailedSpell, out CastEventKind detailedKind,
                        out int detailedCategory, out int detailedParam)
                      && detailedCaster == "Alt" && detailedSpell == 5 && detailedKind == CastEventKind.Rejected
                      && detailedCategory == 9 && detailedParam == 28787,
                    "LOGFIX1 casting4 preserves spell, outcome, category, and raw action param");
                Check(!AddonListener.TryParseCastEvent("CUREPLEASE_casting4_Alt_5_rejected_9",
                    out _, out _, out _, out _, out _), "LOGFIX2 incomplete casting4 is rejected");

                var startedState = new FakeState { SendOk = true };
                var startedCasting = new CastingService(startedState);
                Task<CastResult> startedTask = startedCasting.CastAsync("Cure", "<me>", System.Threading.CancellationToken.None);
                Check(SpinUntil(() => startedState.SentCommands.Count == 1, 1000),
                    "LOGFIX3 rejection/start probe sent its command");
                startedCasting.NotifyCastEvent(CastEventKind.Rejected, 100, 9, 42);
                startedCasting.NotifyCastEvent(CastEventKind.Started, 100, 8, 24931);
                startedCasting.NotifyCastEvent(CastEventKind.Finished, 100, 4, 100);
                CastResult startedResult = startedTask.GetAwaiter().GetResult();
                Check(startedResult.Succeeded && startedResult.Detail.Contains("cast started"),
                    "LOGFIX4 Started disproves an earlier stray rejection and still awaits completion");

                var duplicateCasting = new CastingService(new FakeState());
                duplicateCasting.NotifyCastEvent(CastEventKind.Finished, 100, 4, 100);
                duplicateCasting.NotifyCastEvent(CastEventKind.Finished);
                var duplicateQueue = (System.Collections.ICollection)typeof(CastingService)
                    .GetField("_addonCastEvents", System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance).GetValue(duplicateCasting);
                Check(duplicateQueue.Count == 1, "LOGFIX5 duplicate legacy completion is suppressed");
                duplicateCasting.NotifyCastEvent(CastEventKind.Interrupted);
                Check(duplicateQueue.Count == 2, "LOGFIX6 unmatched legacy event remains available");

                var diagnosticState = new FakeState { SendOk = true };
                diagnosticState.SpellCastTimes["Cure"] = 4;
                var diagnosticCasting = new CastingService(diagnosticState);
                Task<CastResult> diagnosticTask = diagnosticCasting.CastAsync(
                    "Cure", "<me>", System.Threading.CancellationToken.None);
                SpinUntil(() => diagnosticState.SentCommands.Count == 1, 1000);
                diagnosticCasting.NotifyCastEvent(CastEventKind.Started, 100, 8, 24931);
                diagnosticCasting.NotifyCastEvent(CastEventKind.Rejected, 100, 9, 42);
                CastResult diagnosticResult = diagnosticTask.GetAwaiter().GetResult();
                Check(diagnosticResult.Outcome == CastOutcome.Unknown
                      && diagnosticResult.Detail.Contains("started=True")
                      && diagnosticResult.Detail.Contains("category=8, param=24931")
                      && diagnosticResult.Detail.Contains("category=9, param=42"),
                    "LOGFIX7 unresolved started cast reports raw packet evidence and ignores a later reject");

                var movementState = new MovementFakeState
                {
                    SendOk = true,
                    NextSnapshot = Snapshot(new short[0]),
                };
                movementState.NextSnapshot.Player.IsMoving = true;
                var movementSettings = new SettingsService();
                movementSettings.Current.General.TickIntervalMs = 50;
                movementSettings.Current.General.CastGracePeriodSeconds = 0.4;
                var movementCasting = new CastingService(movementState);
                var movementEngine = new Engine(movementState, movementCasting, movementSettings);
                var movementProbe = new StubModule();
                movementProbe.ToOffer.Add(new ActionCandidate
                {
                    Category = ActionCategory.Cure, Score = 10, ActionName = "Cure", TargetName = "<me>",
                });
                movementEngine.RegisterModule(movementProbe);
                var movementLogs = new List<string>();
                movementEngine.Log += movementLogs.Add;
                movementEngine.Start();
                System.Threading.Thread.Sleep(350);
                Check(movementState.SentCommands.Count == 0 && movementProbe.DispatchCount == 0
                      && movementLogs.Count(l => l.Contains("Casting deferred while PL is moving")) == 1,
                    "LOGFIX8 continuous movement keeps snapshots live without cast attempts or log spam");
                movementState.Moving = false;
                movementState.LastMoveUtc = DateTime.UtcNow;
                movementState.NextSnapshot.Player.IsMoving = false;
                Check(SpinUntil(() => movementState.SentCommands.Count == 1, 2000),
                    "LOGFIX9 deferred spell starts after the stationary settle interval");
                movementCasting.NotifyCastEvent(CastEventKind.Finished, 100, 4, 100);
                Check(SpinUntil(() => movementProbe.ExecutionResults.Count == 1, 2000)
                      && movementProbe.ExecutionResults[0].Succeeded,
                    "LOGFIX10 deferred cast publishes its normal successful result");
                movementEngine.StopAsync().GetAwaiter().GetResult();

                var auraModule = new DebuffModule(new FakeState());
                var auraSettings = new CurePleaseSettings();
                auraSettings.Debuffs.EnabledRemovals = new List<string> { "Poison" };
                var poisoned = SchSnapshot(new short[] { (short)StatusEffect.Poison }, mainJob: 3);
                var clean = SchSnapshot(new short[0], mainJob: 3);
                var auraLogs = new List<string>();
                auraModule.Log += auraLogs.Add;
                var auraCandidates = new List<ActionCandidate>();
                for (int attempt = 1; attempt <= 3; attempt++)
                {
                    auraCandidates = new List<ActionCandidate>();
                    auraModule.AddCandidates(poisoned, auraSettings, auraCandidates);
                    Check(auraCandidates.Count == 1 && auraCandidates[0].ActionName == "Poisona",
                        "LOGFIX11 reapplication probe available before attempt " + attempt);
                    auraModule.OnActionExecuted(auraCandidates[0], Success(auraCandidates[0]));
                    auraModule.AddCandidates(clean, auraSettings, new List<ActionCandidate>());
                    ExpireRemovalVerification(auraModule);
                    auraCandidates = new List<ActionCandidate>();
                    auraModule.AddCandidates(poisoned, auraSettings, auraCandidates);
                }

                Check(auraCandidates.Count == 0 && auraLogs.Any(l => l.Contains("Poisona")
                        && l.Contains("Poison") && l.Contains("aura suspected")),
                    "LOGFIX12 three successful clear/reapply cycles trigger scoped aura suppression");
                auraSettings.Debuffs.EnabledRemovals = new List<string> { "Poison", "Slow" };
                var poisonedAndSlowed = SchSnapshot(new short[]
                {
                    (short)StatusEffect.Poison, (short)StatusEffect.Slow,
                }, mainJob: 3);
                auraCandidates = new List<ActionCandidate>();
                auraModule.AddCandidates(poisonedAndSlowed, auraSettings, auraCandidates);
                Check(auraCandidates.Count == 1 && auraCandidates[0].ActionName == "Erase"
                      && auraCandidates[0].RemovalBuff == StatusEffect.Slow,
                    "LOGFIX13 Poisona suppression does not block unrelated Erase debuffs");

                var allyPoisoned = Snapshot(new short[0],
                    new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["Ally"] = new short[] { (short)StatusEffect.Poison },
                    },
                    new List<PartyMemberState>
                    {
                        new PartyMemberState
                        {
                            Name = "Ally", Active = true, CurrentHP = 1000, CurrentHPP = 100,
                            TargetIndex = 42, Zone = 0,
                        },
                    });
                auraCandidates = new List<ActionCandidate>();
                auraModule.AddCandidates(allyPoisoned, auraSettings, auraCandidates);
                Check(!auraCandidates.Any(c => c.ActionName == "Poisona" && c.TargetName == "Ally"),
                    "LOGFIX14 party-wide aura suppression covers another character with the same ailment");
                ExpireAuraSuppression(auraModule);
                auraCandidates = new List<ActionCandidate>();
                auraModule.AddCandidates(poisoned, auraSettings, auraCandidates);
                Check(auraCandidates.Any(c => c.ActionName == "Poisona"),
                    "LOGFIX15 scoped removal resumes after the aura cooldown");

                var crossPartyModule = new DebuffModule(new FakeState());
                var crossPartySettings = new CurePleaseSettings();
                crossPartySettings.Debuffs.EnabledRemovals = new List<string> { "Poison" };
                var crossPartyLogs = new List<string>();
                crossPartyModule.Log += crossPartyLogs.Add;
                var crossPartyCandidates = new List<ActionCandidate>();
                foreach (string name in new[] { "Ally", "Other", "Third" })
                {
                    GameSnapshot target = Snapshot(new short[0],
                        new Dictionary<string, short[]>(StringComparer.OrdinalIgnoreCase)
                        {
                            [name] = new short[] { (short)StatusEffect.Poison },
                        },
                        new List<PartyMemberState>
                        {
                            new PartyMemberState
                            {
                                Name = name, Active = true, CurrentHP = 1000, CurrentHPP = 100,
                                TargetIndex = 42, Zone = 0,
                            },
                        });
                    crossPartyCandidates = new List<ActionCandidate>();
                    crossPartyModule.AddCandidates(target, crossPartySettings, crossPartyCandidates);
                    Check(crossPartyCandidates.Count == 1 && crossPartyCandidates[0].ActionName == "Poisona",
                        "LOGFIX16 removal probe before cross-party report for " + name);
                    crossPartyModule.OnActionExecuted(crossPartyCandidates[0], Success(crossPartyCandidates[0]));
                    ExpireRemovalVerification(crossPartyModule);
                    crossPartyCandidates = new List<ActionCandidate>();
                    crossPartyModule.AddCandidates(target, crossPartySettings, crossPartyCandidates);
                }

                Check(crossPartyCandidates.Count == 0 && crossPartyLogs.Any(l => l.Contains("party-wide")
                        && l.Contains("Poisona") && l.Contains("Poison")),
                    "LOGFIX17 persistent removals across three members trigger party-wide aura suppression");
            }

            // --- DELIVERY: command transport, addon acknowledgments, and circuit breakers ---
            {
                Check(!EliteAPI.TrySendString(IntPtr.Zero, "/echo unavailable", out string unavailableError)
                      && unavailableError.Contains("unavailable"),
                    "DELIVERY1 public TrySendString reports an unavailable game instance");

                Type mmfType = typeof(EliteAPI).Assembly.GetType("FFXI.Memory.Engine.Mmf", true);
                var trySendString = mmfType.GetMethod("TrySendString", System.Reflection.BindingFlags.Public
                    | System.Reflection.BindingFlags.Static);
                IntPtr keyboard = System.Runtime.InteropServices.Marshal.AllocHGlobal(0x900);
                try
                {
                    for (int i = 0; i < 0x900; i++)
                    {
                        System.Runtime.InteropServices.Marshal.WriteByte(keyboard, i, 0);
                    }

                    System.Runtime.InteropServices.Marshal.WriteByte(keyboard, 4, 1);
                    object[] sendArgs = { keyboard, "/echo queued", null };
                    bool queued = (bool)trySendString.Invoke(null, sendArgs);
                    Check(queued && sendArgs[2] == null
                          && System.Runtime.InteropServices.Marshal.ReadInt32(keyboard, 0) == 1
                          && System.Runtime.InteropServices.Marshal.ReadByte(keyboard, 4) == 0,
                        "DELIVERY2 TrySendString writes and marks a ready channel busy");

                    System.Runtime.InteropServices.Marshal.WriteInt32(keyboard, 0, 0);
                    sendArgs = new object[] { keyboard, "/echo busy", null };
                    queued = (bool)trySendString.Invoke(null, sendArgs);
                    Check(!queued && ((string)sendArgs[2]).Contains("busy")
                          && System.Runtime.InteropServices.Marshal.ReadInt32(keyboard, 0) == 0,
                        "DELIVERY3 busy MMF returns false without queueing or overwriting the pending record");
                }
                finally
                {
                    System.Runtime.InteropServices.Marshal.FreeHGlobal(keyboard);
                }

                Check(AddonListener.TryParseCommandAcknowledgment(
                        "CUREPLEASE_ack_Alt_ma_Cure VI", out string ackName, out string ackKind, out string ackAction)
                      && ackName == "Alt" && ackKind == "ma" && ackAction == "Cure VI"
                      && !AddonListener.TryParseCommandAcknowledgment(
                          "CUREPLEASE_ack_Alt_start_Cure VI", out _, out _, out _)
                      && !AddonListener.TryParseCommandAcknowledgment(
                          "CUREPLEASE_ack_Alt_ma_", out _, out _, out _),
                    "DELIVERY4 acknowledgment parser preserves the action and rejects unknown or incomplete commands");
                Check(AddonListener.TryParseCommandRejection(
                        "CUREPLEASE_rejected_Alt_target is too far away", out string rejectedName, out string rejectedReason)
                      && rejectedName == "Alt" && rejectedReason == "target is too far away"
                      && !AddonListener.TryParseCommandRejection(
                          "CUREPLEASE_rejected_Alt_", out _, out _),
                    "DELIVERY5 client rejection parser preserves its plain-text reason");

                var busyState = new FakeState
                {
                    SendOk = false,
                    SendError = "Windower keyboard channel remained busy for 100 ms; command was not queued",
                };
                CastResult busyResult = new CastingService(busyState).CastAsync(
                    "Cure", "<me>", System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                Check(busyResult.Outcome == CastOutcome.SendFailed && busyResult.Detail.Contains("busy")
                      && !busyResult.CommandAcknowledged && !busyResult.ActionEventObserved,
                    "DELIVERY6 a busy MMF failure reaches the cast result verbatim");

                var ackState = new FakeState { SendOk = true };
                var ackCasting = new CastingService(ackState);
                Task<CastResult> ackTask = ackCasting.CastAsync("Cure", "<me>", System.Threading.CancellationToken.None);
                SpinUntil(() => ackState.SentCommands.Count == 1, 1000);
                ackCasting.NotifyCommandAcknowledged("ma", "Cure");
                ackCasting.NotifyCastEvent(CastEventKind.Finished, 100, 4, 100);
                CastResult ackResult = ackTask.GetAwaiter().GetResult();
                Check(ackResult.Succeeded && ackResult.CommandAcknowledged && ackResult.ActionEventObserved,
                    "DELIVERY7 matching outgoing acknowledgment and completion are correlated independently");

                var staleMovement = new StaleMovementFakeState { SendOk = true };
                CastResult staleResult = new CastingService(staleMovement).CastAsync(
                    "Cure", "<me>", System.Threading.CancellationToken.None).GetAwaiter().GetResult();
                Check(staleResult.Outcome == CastOutcome.NotStarted && staleMovement.SentCommands.Count == 0
                      && staleMovement.MovementRefreshes > 5 && staleResult.Detail.Contains("stationary"),
                    "DELIVERY8 stale stationary state cannot bypass the fresh movement check");

                DateTime now = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
                var guard = new SpellCircuitBreaker(() => now);
                var guardLogs = new List<string>();
                guard.Log += guardLogs.Add;
                GameSnapshot guardSnapshot = Snapshot(new short[0]);
                ActionCandidate Spell(string target) => new ActionCandidate
                {
                    Category = ActionCategory.Cure, ActionName = "Cure VI", TargetName = target, Score = 10,
                };
                ActionCandidate ability = new ActionCandidate
                {
                    Category = ActionCategory.JobAbility, ActionName = "Divine Seal", TargetName = "<me>", IsJobAbility = true,
                };
                ActionCandidate item = new ActionCandidate
                {
                    Category = ActionCategory.Item, ActionName = "Echo Drops", TargetName = "<me>",
                };
                CastResult Silent() => new CastResult { Outcome = CastOutcome.Unknown };
                ActionCandidate self = Spell("<me>");

                guard.Observe(guardSnapshot, self, Silent());
                guard.Observe(guardSnapshot, self, Silent());
                var beforeQuarantine = new List<ActionCandidate> { self, Spell("Ally") };
                guard.FilterCandidates(guardSnapshot, beforeQuarantine);
                Check(beforeQuarantine.Count == 2, "DELIVERY9 two silent failures do not quarantine a target prematurely");
                guard.Observe(guardSnapshot, self, Silent());
                var quarantined = new List<ActionCandidate> { self, Spell("Self"), Spell("Ally"), ability, item };
                guard.FilterCandidates(guardSnapshot, quarantined);
                Check(quarantined.Count == 3 && !quarantined.Any(c => c.Category == ActionCategory.Cure
                          && (c.TargetName == "<me>" || c.TargetName == "Self"))
                      && quarantined.Any(c => c.TargetName == "Ally") && quarantined.Contains(ability)
                      && quarantined.Contains(item)
                      && guardLogs.Any(l => l.Contains("Target quarantined")),
                    "DELIVERY10 third silent failure quarantines both forms of self target only");

                now = now.AddSeconds(31);
                var afterQuarantine = new List<ActionCandidate> { self };
                guard.FilterCandidates(guardSnapshot, afterQuarantine);
                Check(afterQuarantine.Count == 1, "DELIVERY11 target quarantine expires for a controlled probe");

                now = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
                guard = new SpellCircuitBreaker(() => now);
                guardLogs = new List<string>();
                guard.Log += guardLogs.Add;
                guard.Observe(guardSnapshot, Spell("Self"), Silent());
                guard.Observe(guardSnapshot, Spell("Ally"), Silent());
                guard.Observe(guardSnapshot, Spell("Other"), Silent());
                var suspended = new List<ActionCandidate> { Spell("Self"), Spell("Ally"), ability, item };
                guard.FilterCandidates(guardSnapshot, suspended);
                Check(suspended.Count == 2 && suspended.Contains(ability) && suspended.Contains(item)
                      && guardLogs.Count(l => l.Contains("Spell dispatch suspended")) == 1,
                    "DELIVERY12 cross-target silent failures suspend spells once but preserve JAs and items");

                now = now.AddSeconds(11);
                var probe = new List<ActionCandidate> { Spell("Self"), ability };
                guard.FilterCandidates(guardSnapshot, probe);
                Check(probe.Count == 2 && guardLogs.Any(l => l.Contains("cooldown ended")),
                    "DELIVERY13 global cooldown permits a delivery probe");
                guard.Observe(guardSnapshot, ability, new CastResult
                {
                    Outcome = CastOutcome.Unknown, CommandAcknowledged = true,
                });
                var recovered = new List<ActionCandidate> { Spell("Self") };
                guard.FilterCandidates(guardSnapshot, recovered);
                Check(recovered.Count == 1 && guardLogs.Any(l => l.Contains("Command delivery recovered")),
                    "DELIVERY14 fresh JA acknowledgment recovers spell dispatch");

                now = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
                guard = new SpellCircuitBreaker(() => now);
                for (int i = 0; i < 3; i++)
                {
                    guard.Observe(guardSnapshot, self, new CastResult
                    {
                        Outcome = CastOutcome.Unknown, ActionEventObserved = true,
                    });
                }
                var actionEvidence = new List<ActionCandidate> { self };
                guard.FilterCandidates(guardSnapshot, actionEvidence);
                Check(actionEvidence.Count == 1,
                    "DELIVERY15 unresolved casts with action evidence are not misclassified as delivery failures");

                guard.Observe(guardSnapshot, self, new CastResult
                {
                    Outcome = CastOutcome.SendFailed, Detail = "Windower keyboard channel busy",
                });
                var sendFailure = new List<ActionCandidate> { self, ability, item };
                guard.FilterCandidates(guardSnapshot, sendFailure);
                Check(sendFailure.Count == 2 && sendFailure.Contains(ability) && sendFailure.Contains(item),
                    "DELIVERY16 an unqueued command suspends spells immediately without disabling JAs or items");
            }

            Console.WriteLine(_failures == 0 ? "ALL PASSED" : _failures + " FAILURES");
            return _failures;
        }
    }
}
