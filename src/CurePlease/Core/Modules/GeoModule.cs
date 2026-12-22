using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using CurePlease.Settings;
using FFXI.Memory;

namespace CurePlease.Core.Modules
{
    /// <summary>
    /// Geomancer decisions from observed buff, entity, and pet state. Candidate offering
    /// is read-only; action intent changes only after exact dispatch/result correlation.
    /// Spell completion is determined from CastingService outcomes, never the cast bar.
    /// </summary>
    public sealed class GeoModule : IDecisionModule
    {
        private const byte JobGeomancer = 21;
        private const float MaxGeoCastRangeYalms = 20.5f;
        private const float RadialArcanaDistance = 9f;
        private const float FullCircleTriggerDistance = 10f;
        private const float FullCircleResetDistance = 8.5f;
        private const float FullCircleAnchorMovementDelta = 0.5f;

        private static readonly TimeSpan TransientRetry = TimeSpan.FromSeconds(1.5);
        private static readonly TimeSpan UncertainRetry = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan PrepRetry = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan PrepVerifyWindow = TimeSpan.FromSeconds(4);
        private static readonly TimeSpan GeoSpawnWindow = TimeSpan.FromSeconds(6);
        private static readonly TimeSpan GeoSpawnGrace = TimeSpan.FromSeconds(2.5);
        private static readonly TimeSpan PetRemovalWindow = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan FullCircleStationaryWindow = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan FullCircleCooldown = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan SkipLogInterval = TimeSpan.FromSeconds(30);

        private enum EntrustState
        {
            Ready,
            PendingVerification,
            ActiveBound,
            AwaitingBuffClear,
            UnknownEntrustIntent,
            Unavailable,
        }

        private enum BlazeState
        {
            Ready,
            PendingVerification,
            Active,
            Unavailable,
        }

        private sealed class EntrustIntent
        {
            public string SpellName { get; set; }
            public uint TargetServerId { get; set; }
            public string TargetName { get; set; }
            public bool IsProvisional { get; set; }
            public DateTime CreatedAt { get; set; }
            public DateTime ExpiresAt { get; set; }
        }

        private sealed class PendingGeoSpawn
        {
            public Guid AttemptId { get; set; }
            public bool UsedBlazeOfGlory { get; set; }
            public DateTime DispatchedAt { get; set; }
            public DateTime ResultAt { get; set; }
            public DateTime ExpiresAt { get; set; }
        }

        private sealed class DispatchedGeoAttempt
        {
            public Guid AttemptId { get; set; }
            public DateTime DispatchedAt { get; set; }
            public string ActionName { get; set; }
            public bool IsJobAbility { get; set; }
            public uint TargetServerId { get; set; }
            public string TargetName { get; set; }
            public uint OffensiveEnemyServerId { get; set; }
            public uint LuopanServerId { get; set; }
            public uint PreviousLuopanServerId { get; set; }
            public bool UsedBlazeOfGlory { get; set; }
            public string BoundEntrustSpell { get; set; }
            public uint BoundEntrustTargetServerId { get; set; }
            public string BoundEntrustTargetName { get; set; }
        }

        private sealed class EngagementContext
        {
            public EntityInfo BaseOffensiveTarget { get; set; }
            public EntityInfo EffectiveOffensiveTarget { get; set; }
            public EntityInfo HatePlayer { get; set; }
            public EntityInfo HatePlayerTarget { get; set; }
            public bool IsIndiEngaged { get; set; }
            public bool IsOffensiveEngaged { get; set; }
            public bool HateReconciliationFailed { get; set; }
        }

        private sealed class GeoTickContext
        {
            public GameSnapshot Snapshot { get; set; }
            public GeoSettings Settings { get; set; }
            public PlayerState Player { get; set; }
            public DateTime Now { get; set; }
            public double Score { get; set; }
            public EliteAPI.ISpell GeoSpell { get; set; }
            public bool IsOffensive { get; set; }
            public EngagementContext Engagement { get; set; }
            public EntityInfo GeoTarget { get; set; }
            public EntityInfo EntrustTarget { get; set; }
            public EntityInfo FullCircleAnchor { get; set; }
            public Vector3 FullCircleAnchorPosition { get; set; }
            public bool FullCircleAnchorValid { get; set; }
            public bool SpellsLocked { get; set; }
            public bool AbilitiesLocked { get; set; }
            public EntrustState EntrustState { get; set; }
            public EntrustIntent EntrustIntent { get; set; }
            public BlazeState BlazeState { get; set; }
            public bool PetPendingRemoval { get; set; }
            public bool PendingGeoSpawn { get; set; }
            public bool BlockOffensivePlacement { get; set; }
        }

        private readonly GameStateService _state;
        private readonly Dictionary<string, DateTime> _retryUntil = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _skipLogged = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private Func<DateTime> _now = () => DateTime.UtcNow;

        private DispatchedGeoAttempt _activeAttempt;
        private EntrustIntent _entrustIntent;
        private bool _entrustPendingVerification;
        private bool _unknownEntrustIntent;
        private bool _entrustBuffObserved;
        private DateTime _entrustVerifyUntil;
        private DateTime _entrustRetryUntil;
        private DateTime _entrustBuffClearGraceUntil;

        private bool _blazeBuffObserved;
        private bool _blazePendingVerification;
        private DateTime _blazeVerifyUntil;
        private DateTime _blazeRetryUntil;

        private PendingGeoSpawn _pendingGeoSpawn;
        private DateTime _postGeoSpawnGraceUntil;
        private DateTime _postGeoSpawnBackoffUntil;
        private DateTime _petPendingRemovalUntil;

        private uint _lastLuopanServerId;
        private bool _currentLuopanSpawnedWithBoG;
        private uint _eclipticConfirmedOnLuopanServerId;
        private uint _lastHateEnemyServerId;
        private bool _hateEstablishedForBubble;
        private DateTime _lastHateConfirmedAt = DateTime.MinValue;

        private string _fullCircleAnchorKey;
        private Vector3 _fullCircleLastAnchorPosition;
        private DateTime _fullCircleAnchorStationarySince;
        private bool _fullCircleOffPosition;
        private DateTime _postFullCircleCooldownUntil;

        public event Action<string> Log;

        public GeoModule(GameStateService state)
        {
            _state = state;
        }

        public string Name => "Geomancer";

        public static readonly IReadOnlyList<string> KnownColureSuffixes = new[]
        {
            "Voidance", "Precision", "Regen", "Haste", "Attunement", "Focus", "Barrier", "Refresh",
            "CHR", "MND", "Fury", "INT", "AGI", "Fend", "VIT", "DEX", "Acumen", "STR",
            "Poison", "Slow", "Torpor", "Slip", "Languor", "Paralysis", "Vex", "Frailty",
            "Wilt", "Malaise", "Gravity", "Fade",
        };

        public static readonly IReadOnlyList<string> KnownIndiSpells = WithPrefix("Indi-");
        public static readonly IReadOnlyList<string> KnownGeoSpells = WithPrefix("Geo-");

        private static IReadOnlyList<string> WithPrefix(string prefix)
        {
            var list = new List<string>(KnownColureSuffixes.Count);
            foreach (string suffix in KnownColureSuffixes)
            {
                list.Add(prefix + suffix);
            }

            return list;
        }

        private DateTime Now => _now();

        private void LogSkip(string key, string message)
        {
            if (Log == null)
            {
                return;
            }

            DateTime now = Now;
            if (_skipLogged.TryGetValue(key, out DateTime logged) && now - logged < SkipLogInterval)
            {
                return;
            }

            _skipLogged[key] = now;
            Log.Invoke(message);
        }

        public void AddCandidates(GameSnapshot snapshot, CurePleaseSettings settings, List<ActionCandidate> candidates)
        {
            if (snapshot?.Player == null)
            {
                return;
            }

            ReconcileObservedState(snapshot, settings.Geo);
            GeoTickContext context = BuildGeoTickContext(snapshot, settings);
            PlayerState pl = context.Player;
            GeoSettings geo = context.Settings;

            if (!geo.Enabled || (pl.MainJob != JobGeomancer && pl.SubJob != JobGeomancer)
                || pl.HP == 0 || pl.EntityStatus == EntityStatus.Healing
                || HasAnyBuff(pl, StatusEffect.Sleep, StatusEffect.Sleep2, StatusEffect.Petrification,
                    StatusEffect.Stun, StatusEffect.Charm1, StatusEffect.Charm2, StatusEffect.Terror))
            {
                return;
            }

            // 1. Radial Arcana remains available independently of placement enablement.
            if (pl.MainJob == JobGeomancer && geo.UseRadialArcana && snapshot.Pet.Classification == LuopanState.VerifiedLuopan
                && !context.PetPendingRemoval && pl.MP <= geo.RadialArcanaMpBelow
                && Distance3D(PlayerPosition(pl), snapshot.Pet.Position) <= RadialArcanaDistance)
            {
                EntityInfo self = ResolveSelf(snapshot);
                if (TryOfferJa(context, "Radial Arcana", context.Score + 5, candidates,
                    validationTarget: self, validationRange: RadialArcanaDistance, validTargets: 1))
                {
                    return;
                }
            }

            bool suppressSelfIndi = context.EntrustState == EntrustState.ActiveBound
                || context.EntrustState == EntrustState.PendingVerification
                || context.EntrustState == EntrustState.AwaitingBuffClear
                || context.EntrustState == EntrustState.UnknownEntrustIntent;

            // 2A. An observed Entrust buff can only complete a previously bound intent.
            if (context.EntrustState == EntrustState.ActiveBound)
            {
                EntrustIntent intent = context.EntrustIntent;
                EntityInfo recipient = ResolveBoundEntrustTarget(context, intent);
                if (recipient != null && TryOfferSpell(context, intent.SpellName, recipient, intent.TargetName,
                    context.Score + 15, "entrusted indi", candidates))
                {
                    return;
                }

                LogSkip("entrust-bound-target", "Geo: entrusted Indi held; its bound recipient or spell is unavailable");
            }
            else if (context.EntrustState == EntrustState.PendingVerification)
            {
                LogSkip("entrust-pending", "Geo: waiting up to 4 seconds for Entrust to appear");
            }
            else if (context.EntrustState == EntrustState.UnknownEntrustIntent)
            {
                LogSkip("entrust-unknown", "Geo: Entrust is active without a known recipient/spell; self-Indi is held");
            }
            else if (pl.MainJob == JobGeomancer && context.EntrustState == EntrustState.Ready && geo.UseEntrust
                && !string.IsNullOrWhiteSpace(geo.EntrustSpell) && context.EntrustTarget != null
                && !OnBackoff(geo.EntrustSpell.Trim() + "|" + context.EntrustTarget.Name, context.Now)
                && CanOfferSpell(context, geo.EntrustSpell.Trim(), context.EntrustTarget,
                    "entrust recipient", out _))
            {
                // 2B. Bind the recipient and spell at dispatch, not after the result arrives.
                if (TryOfferJa(context, "Entrust", context.Score, candidates,
                    StatusEffect.Entrust, geo.EntrustSpell.Trim(), context.EntrustTarget))
                {
                    return;
                }
            }

            // Active Entrust deliberately falls through to non-Indi work when its bound cast is unavailable.
            if (context.EntrustState == EntrustState.ActiveBound)
            {
                suppressSelfIndi = true;
            }

            // 3. Self Indicolure upkeep.
            if (!suppressSelfIndi && !string.IsNullOrWhiteSpace(geo.IndiSpell)
                && !pl.HasBuff(StatusEffect.Colure_Active)
                && (!geo.IndiOnlyWhenEngaged || context.Engagement.IsIndiEngaged)
                && TryOfferSpell(context, geo.IndiSpell.Trim(), ResolveSelf(snapshot), "<me>",
                    context.Score, "indi upkeep", candidates))
            {
                return;
            }

            if (pl.MainJob != JobGeomancer)
            {
                if (geo.LuopanEnabled || geo.EnmityAssist)
                {
                    LogSkip("sub-geo-main-only", "Geo: Geocolure, luopan actions, and enmity assist require GEO main; sub-GEO is limited to Indicolure");
                }

                return;
            }

            // 4. Hate probes fail closed for placement and destructive repositioning only.
            if (geo.LuopanEnabled && context.IsOffensive && geo.EnmityAssist
                && !string.IsNullOrWhiteSpace(geo.EnmitySpell))
            {
                EntityInfo enemy = context.Engagement.EffectiveOffensiveTarget;
                if (enemy == null)
                {
                    context.BlockOffensivePlacement = true;
                    LogSkip("hate-target", "Geo: offensive placement held; hate player/target is unresolved or does not match the engaged target");
                }
                else
                {
                    bool blockingProbe = enemy.ServerId != _lastHateEnemyServerId
                        || (snapshot.Pet.Classification == LuopanState.NoPet && !_hateEstablishedForBubble);
                    bool periodicProbe = snapshot.Pet.Classification == LuopanState.VerifiedLuopan
                        && geo.EnmityRefreshSeconds > 0
                        && context.Now - _lastHateConfirmedAt >= TimeSpan.FromSeconds(geo.EnmityRefreshSeconds);
                    if (blockingProbe || periodicProbe)
                    {
                        EntityInfo hateTarget = geo.EnmityCastOnEnemy ? enemy : context.Engagement.HatePlayer;
                        bool offered = hateTarget != null && TryOfferSpell(context, geo.EnmitySpell.Trim(), hateTarget,
                            hateTarget.Name, context.Score, "enmity assist", candidates,
                            enemy.ServerId, enemy.Name);
                        if (offered)
                        {
                            return;
                        }

                        if (blockingProbe)
                        {
                            context.BlockOffensivePlacement = true;
                            LogSkip("hate-failed|" + enemy.ServerId, "Geo: offensive placement and Full Circle held until a hate probe can be offered");
                        }
                    }
                }
            }

            // 5. Placement and active luopan management.
            if (!geo.LuopanEnabled || string.IsNullOrWhiteSpace(geo.GeoSpell))
            {
                return;
            }

            if (snapshot.Pet.Classification == LuopanState.OtherPet
                || snapshot.Pet.Classification == LuopanState.Unknown || context.PetPendingRemoval)
            {
                LogSkip("pet-state|" + snapshot.Pet.Classification + "|" + context.PetPendingRemoval,
                    "Geo: luopan placement/management held for pet state " + snapshot.Pet.Classification
                    + (context.PetPendingRemoval ? " with removal pending" : string.Empty));
                return;
            }

            if (snapshot.Pet.Classification == LuopanState.VerifiedLuopan)
            {
                AddVerifiedLuopanCandidates(context, candidates);
                return;
            }

            if (snapshot.Pet.Classification != LuopanState.NoPet
                || (context.IsOffensive && context.BlockOffensivePlacement))
            {
                return;
            }

            if (context.PendingGeoSpawn || context.Now < _postGeoSpawnBackoffUntil)
            {
                string message = !context.PendingGeoSpawn
                    ? "Geo: luopan placement is in spawn-timeout retry backoff"
                    : context.Now < _postGeoSpawnGraceUntil
                        ? "Geo: duplicate placement suppressed during the post-result spawn grace"
                        : "Geo: waiting for the result-relative luopan spawn window to reconcile or expire";
                LogSkip("spawn-pending", message);
                return;
            }

            if (geo.LuopanOnlyWhenEngaged && !(context.IsOffensive
                ? context.Engagement.IsOffensiveEngaged : context.Engagement.IsIndiEngaged))
            {
                return;
            }

            if (context.GeoTarget == null)
            {
                LogSkip("geo-target", "Geo: skipping \"" + geo.GeoSpell + "\" — no valid, alive, in-range cast target");
                return;
            }

            if (geo.UseBlazeOfGlory)
            {
                if (context.BlazeState == BlazeState.PendingVerification)
                {
                    LogSkip("bog-pending", "Geo: waiting up to 4 seconds for Blaze of Glory to appear");
                    return;
                }

                if (context.BlazeState == BlazeState.Ready
                    && TryOfferJa(context, "Blaze of Glory", context.Score, candidates, StatusEffect.Blaze_of_Glory))
                {
                    return;
                }
            }

            double geoScore = context.BlazeState == BlazeState.Active ? context.Score + 10 : context.Score;
            string geoTargetName = context.GeoTarget.ServerId == pl.ServerId ? "<me>" : context.GeoTarget.Name;
            TryOfferSpell(context, geo.GeoSpell.Trim(), context.GeoTarget, geoTargetName,
                geoScore, "luopan", candidates,
                context.IsOffensive ? context.Engagement.EffectiveOffensiveTarget?.ServerId ?? 0 : 0,
                context.IsOffensive ? context.Engagement.EffectiveOffensiveTarget?.Name : null);
        }

        private void AddVerifiedLuopanCandidates(GeoTickContext context, List<ActionCandidate> candidates)
        {
            GeoSettings geo = context.Settings;
            PetSnapshot pet = context.Snapshot.Pet;
            PlayerState pl = context.Player;

            if (geo.UseFullCircle && !context.BlockOffensivePlacement
                && context.Now >= _postFullCircleCooldownUntil && _fullCircleOffPosition
                && TryOfferJa(context, "Full Circle", context.Score, candidates,
                    relatedServerId: pet.ServerId, relatedName: pet.Name))
            {
                return;
            }

            if (geo.UseLifeCycle && pet.HealthPercent >= 5 && pet.HealthPercent <= 30 && pl.HPP >= 90
                && TryOfferJa(context, "Life Cycle", context.Score + 5, candidates,
                    relatedServerId: pet.ServerId, relatedName: pet.Name))
            {
                return;
            }

            byte healthyHp = _currentLuopanSpawnedWithBoG ? (byte)45 : (byte)90;
            bool engaged = context.Engagement.IsOffensiveEngaged || context.Engagement.IsIndiEngaged;
            if (engaged && geo.UseDematerialize && pet.HealthPercent >= healthyHp
                && !pl.HasBuff(StatusEffect.Dematerialize)
                && TryOfferJa(context, "Dematerialize", context.Score, candidates,
                    relatedServerId: pet.ServerId, relatedName: pet.Name))
            {
                return;
            }

            if (engaged && geo.UseEclipticAttrition && pet.HealthPercent >= healthyHp
                && !pl.HasBuff(StatusEffect.Ecliptic_Attrition)
                && _eclipticConfirmedOnLuopanServerId != pet.ServerId)
            {
                TryOfferJa(context, "Ecliptic Attrition", context.Score, candidates,
                    relatedServerId: pet.ServerId, relatedName: pet.Name);
            }
        }

        private void ReconcileObservedState(GameSnapshot snapshot, GeoSettings geo)
        {
            DateTime now = Now;
            PlayerState pl = snapshot.Player;
            PetSnapshot pet = snapshot.Pet ?? PetSnapshot.Unreadable();
            _entrustBuffObserved = pl.HasBuff(StatusEffect.Entrust);
            _blazeBuffObserved = pl.HasBuff(StatusEffect.Blaze_of_Glory);

            if (_entrustBuffObserved)
            {
                if (_entrustIntent != null)
                {
                    _entrustIntent.IsProvisional = false;
                    _entrustPendingVerification = false;
                    _unknownEntrustIntent = false;
                }
                else if (now >= _entrustBuffClearGraceUntil)
                {
                    if (!_unknownEntrustIntent)
                    {
                        LogSkip("entrust-observed-unknown", "Geo: Entrust appeared without a tracked spell/recipient; its intent will not be guessed");
                    }

                    _unknownEntrustIntent = true;
                }
            }
            else
            {
                _unknownEntrustIntent = false;
                _entrustBuffClearGraceUntil = DateTime.MinValue;
                if (_entrustIntent != null && !_entrustPendingVerification)
                {
                    _entrustIntent = null;
                }

                if (_entrustPendingVerification && now >= _entrustVerifyUntil)
                {
                    _entrustPendingVerification = false;
                    _entrustIntent = null;
                    _entrustRetryUntil = _entrustVerifyUntil + PrepRetry;
                    LogSkip("entrust-timeout", "Geo: Entrust was not observed within 4 seconds of its result; intent cleared and retry backed off");
                }
            }

            if (_blazeBuffObserved)
            {
                _blazePendingVerification = false;
            }
            else if (_blazePendingVerification && now >= _blazeVerifyUntil)
            {
                _blazePendingVerification = false;
                _blazeRetryUntil = _blazeVerifyUntil + PrepRetry;
                LogSkip("bog-timeout", "Geo: Blaze of Glory was not observed within 4 seconds of its result; normal placement may proceed");
            }

            if (_pendingGeoSpawn != null && now >= _pendingGeoSpawn.ExpiresAt)
            {
                DateTime expiresAt = _pendingGeoSpawn.ExpiresAt;
                _pendingGeoSpawn = null;
                if (pet.Classification == LuopanState.NoPet)
                {
                    _postGeoSpawnBackoffUntil = expiresAt + UncertainRetry;
                    LogSkip("spawn-timeout", "Geo: no new luopan appeared within 6 seconds of the cast result; BoG metadata expired");
                }
            }

            if (pet.Classification == LuopanState.NoPet)
            {
                if (_lastLuopanServerId != 0)
                {
                    ResetPerLuopanState();
                }

                _lastLuopanServerId = 0;
                if (_petPendingRemovalUntil != DateTime.MinValue)
                {
                    _petPendingRemovalUntil = DateTime.MinValue;
                }
            }
            else if (pet.Classification == LuopanState.VerifiedLuopan)
            {
                bool newLuopan = pet.ServerId != _lastLuopanServerId;
                if (newLuopan)
                {
                    ResetPerLuopanState();
                    _lastLuopanServerId = pet.ServerId;
                    if (_pendingGeoSpawn != null)
                    {
                        _currentLuopanSpawnedWithBoG = _pendingGeoSpawn.UsedBlazeOfGlory;
                        _pendingGeoSpawn = null;
                    }
                }
            }

            if (_petPendingRemovalUntil != DateTime.MinValue && now >= _petPendingRemovalUntil)
            {
                _petPendingRemovalUntil = DateTime.MinValue;
                LogSkip("pet-removal-timeout", "Geo: luopan removal was not observed within 5 seconds; management and placement may resume");
            }

            ObserveFullCircleAnchor(snapshot, geo, now);
        }

        private GeoTickContext BuildGeoTickContext(GameSnapshot snapshot, CurePleaseSettings settings)
        {
            GeoSettings geo = settings.Geo;
            PlayerState pl = snapshot.Player;
            EliteAPI.ISpell geoSpell = string.IsNullOrWhiteSpace(geo.GeoSpell) ? null : _state.FindSpell(geo.GeoSpell.Trim());
            bool offensive = geoSpell != null && (geoSpell.ValidTargets & 32) != 0;
            EngagementContext engagement = ResolveEngagement(snapshot, geo, offensive);
            EntityInfo anchor = ResolveFullCircleAnchor(snapshot, engagement, out Vector3 anchorPosition);

            var context = new GeoTickContext
            {
                Snapshot = snapshot,
                Settings = geo,
                Player = pl,
                Now = Now,
                Score = settings.Priorities.GeoWeight,
                GeoSpell = geoSpell,
                IsOffensive = offensive,
                Engagement = engagement,
                FullCircleAnchor = anchor,
                FullCircleAnchorPosition = anchorPosition,
                FullCircleAnchorValid = anchor != null,
                SpellsLocked = HasAnyBuff(pl, StatusEffect.Silence, StatusEffect.Mute, StatusEffect.Omerta),
                AbilitiesLocked = HasAnyBuff(pl, StatusEffect.Amnesia, StatusEffect.Impairment),
                EntrustIntent = _entrustIntent,
                PetPendingRemoval = _petPendingRemovalUntil != DateTime.MinValue,
                PendingGeoSpawn = _pendingGeoSpawn != null,
            };
            context.EntrustState = GetEntrustState(context.Now);
            context.BlazeState = GetBlazeState(context.Now);
            context.EntrustTarget = ResolveConfiguredEntrustTarget(context);
            context.GeoTarget = ResolveGeoTarget(context);
            return context;
        }

        private EntrustState GetEntrustState(DateTime now)
        {
            if (_unknownEntrustIntent)
            {
                return EntrustState.UnknownEntrustIntent;
            }

            if (_entrustIntent != null)
            {
                return _entrustBuffObserved ? EntrustState.ActiveBound : EntrustState.PendingVerification;
            }

            if (_entrustPendingVerification)
            {
                return EntrustState.PendingVerification;
            }

            if (_entrustBuffObserved && now < _entrustBuffClearGraceUntil)
            {
                return EntrustState.AwaitingBuffClear;
            }

            return now < _entrustRetryUntil || _state.GetAbilityRecast("Entrust") != 0 || !_state.HasAbility("Entrust")
                ? EntrustState.Unavailable : EntrustState.Ready;
        }

        private BlazeState GetBlazeState(DateTime now)
        {
            if (_blazeBuffObserved)
            {
                return BlazeState.Active;
            }

            if (_blazePendingVerification)
            {
                return BlazeState.PendingVerification;
            }

            return now < _blazeRetryUntil || _state.GetAbilityRecast("Blaze of Glory") != 0
                || !_state.HasAbility("Blaze of Glory") ? BlazeState.Unavailable : BlazeState.Ready;
        }

        private EngagementContext ResolveEngagement(GameSnapshot snapshot, GeoSettings geo, bool offensive)
        {
            PlayerState pl = snapshot.Player;
            var result = new EngagementContext();
            List<string> names = EnemyNames(geo).ToList();
            if (names.Count > 0)
            {
                foreach (string name in names)
                {
                    EntityInfo enemy = FindEngagedHostile(name, pl);
                    if (enemy != null)
                    {
                        result.BaseOffensiveTarget = enemy;
                        break;
                    }
                }
            }
            else if (snapshot.MonitoredStatus == EntityStatus.Engaged
                && IsValidHostile(snapshot.MonitoredTarget, pl, true))
            {
                result.BaseOffensiveTarget = snapshot.MonitoredTarget;
            }
            else if (pl.EntityStatus == EntityStatus.Engaged)
            {
                EntityInfo local = snapshot.TargetId != 0 ? _state.FindEntityByServerId(snapshot.TargetId) : null;
                if (local == null && snapshot.TargetIndex != 0)
                {
                    local = _state.FindEntityByIndex((int)snapshot.TargetIndex);
                }

                if (IsValidHostile(local, pl, true))
                {
                    result.BaseOffensiveTarget = local;
                }
            }

            result.IsIndiEngaged = result.BaseOffensiveTarget != null;
            if (!offensive || !geo.EnmityAssist)
            {
                result.EffectiveOffensiveTarget = result.BaseOffensiveTarget;
                result.IsOffensiveEngaged = result.IsIndiEngaged;
                return result;
            }

            result.HatePlayer = string.IsNullOrWhiteSpace(geo.EnmityPlayerName)
                ? null : _state.FindEntityByName(geo.EnmityPlayerName.Trim());
            if (result.HatePlayer != null && result.HatePlayer.Status == (uint)EntityStatus.Engaged
                && result.HatePlayer.TargetIndex != 0)
            {
                EntityInfo hateTarget = _state.FindEntityByIndex(result.HatePlayer.TargetIndex);
                if (IsValidHostile(hateTarget, pl, true))
                {
                    result.HatePlayerTarget = hateTarget;
                }
            }

            if (names.Count == 0)
            {
                result.EffectiveOffensiveTarget = result.HatePlayerTarget;
                result.IsOffensiveEngaged = result.HatePlayerTarget != null;
            }
            else if (result.BaseOffensiveTarget != null && result.HatePlayerTarget != null
                && result.BaseOffensiveTarget.ServerId == result.HatePlayerTarget.ServerId)
            {
                result.EffectiveOffensiveTarget = result.BaseOffensiveTarget;
                result.IsOffensiveEngaged = true;
            }
            else
            {
                result.HateReconciliationFailed = true;
            }

            return result;
        }

        private EntityInfo FindEngagedHostile(string name, PlayerState pl)
        {
            IReadOnlyList<EntityInfo> entities = _state.FindEntitiesByName(name);
            if (entities != null)
            {
                EntityInfo match = entities.FirstOrDefault(e => IsValidHostile(e, pl, true));
                if (match != null)
                {
                    return match;
                }
            }

            EntityInfo fallback = _state.FindEntityByName(name);
            return IsValidHostile(fallback, pl, true) ? fallback : null;
        }

        private static IEnumerable<string> EnemyNames(GeoSettings geo)
        {
            foreach (string part in (geo.EngagedTargetName ?? string.Empty).Split(
                new[] { ';', ',', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string name = part.Trim();
                if (name.Length > 0)
                {
                    yield return name;
                }
            }
        }

        private static bool IsValidHostile(EntityInfo entity, PlayerState pl, bool requireEngaged)
        {
            return IsAlive(entity) && (entity.SpawnFlags & (int)EntitySpawnFlags.Monster) != 0
                && (!requireEngaged || entity.Status == (uint)EntityStatus.Engaged)
                && Distance3D(PlayerPosition(pl), EntityPosition(entity)) <= MaxGeoCastRangeYalms;
        }

        private EntityInfo ResolveConfiguredEntrustTarget(GeoTickContext context)
        {
            GeoSettings geo = context.Settings;
            if (!geo.UseEntrust || string.IsNullOrWhiteSpace(geo.EntrustSpell))
            {
                return null;
            }

            string name = !string.IsNullOrWhiteSpace(geo.EntrustTarget)
                ? geo.EntrustTarget.Trim() : context.Snapshot.MonitoredName;
            return ResolveOwnPartyTarget(context.Snapshot, name);
        }

        private EntityInfo ResolveOwnPartyTarget(GameSnapshot snapshot, string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }

            PlayerState pl = snapshot.Player;
            if (name == "<me>" || name.Equals(pl.Name, StringComparison.OrdinalIgnoreCase))
            {
                return ResolveSelf(snapshot);
            }

            if (snapshot.PartyFromMonitored)
            {
                return null;
            }

            PartyMemberState member = snapshot.PartyMembers.FirstOrDefault(m => m.Active
                && m.CurrentHP > 0 && m.Zone == pl.ZoneId && m.PartyIndex == 0
                && m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (member == null || !snapshot.PartyMemberSelections.IsEnabled(member.Name))
            {
                return null;
            }

            EntityInfo entity = member.ServerId != 0 ? _state.FindEntityByServerId(member.ServerId) : null;
            if (entity == null && member.TargetIndex != 0)
            {
                entity = _state.FindEntityByIndex((int)member.TargetIndex);
            }

            return entity ?? _state.FindEntityByName(member.Name);
        }

        private EntityInfo ResolveBoundEntrustTarget(GeoTickContext context, EntrustIntent intent)
        {
            if (intent == null || intent.TargetServerId == 0)
            {
                return null;
            }

            EntityInfo exact = _state.FindEntityByServerId(intent.TargetServerId);
            if (exact == null)
            {
                return null;
            }

            return ResolveOwnPartyTarget(context.Snapshot, intent.TargetName)?.ServerId == intent.TargetServerId
                ? exact : null;
        }

        private EntityInfo ResolveGeoTarget(GeoTickContext context)
        {
            if (context.GeoSpell == null)
            {
                return null;
            }

            if (context.IsOffensive)
            {
                return context.Engagement.EffectiveOffensiveTarget;
            }

            string name = !string.IsNullOrWhiteSpace(context.Settings.LuopanTarget)
                ? context.Settings.LuopanTarget.Trim() : context.Snapshot.MonitoredName;
            if (string.IsNullOrWhiteSpace(name) || name == "<me>"
                || name.Equals(context.Player.Name, StringComparison.OrdinalIgnoreCase))
            {
                return ResolveSelf(context.Snapshot);
            }

            return _state.FindEntityByName(name);
        }

        private EntityInfo ResolveSelf(GameSnapshot snapshot)
        {
            PlayerState pl = snapshot.Player;
            EntityInfo self = pl.ServerId != 0 ? _state.FindEntityByServerId(pl.ServerId) : null;
            if (self == null && !string.IsNullOrEmpty(pl.Name))
            {
                self = _state.FindEntityByName(pl.Name);
            }

            if (self != null)
            {
                return self;
            }

            return new EntityInfo
            {
                Name = pl.Name,
                ServerId = pl.ServerId,
                HealthPercent = (byte)Math.Min(100, pl.HPP),
                Type = (byte)EntityTypes.Player,
                SpawnFlags = (int)EntitySpawnFlags.Player,
                Status = (uint)pl.EntityStatus,
                X = pl.X,
                Y = pl.Y,
                Z = pl.Z,
            };
        }

        private EntityInfo ResolveFullCircleAnchor(GameSnapshot snapshot, EngagementContext engagement,
            out Vector3 position)
        {
            EntityInfo anchor = engagement.EffectiveOffensiveTarget ?? engagement.BaseOffensiveTarget;
            if (anchor == null && !string.IsNullOrEmpty(snapshot.MonitoredName))
            {
                EntityInfo monitored = _state.FindEntityByName(snapshot.MonitoredName);
                if (IsAlive(monitored))
                {
                    anchor = monitored;
                }
            }

            if (anchor == null)
            {
                anchor = ResolveSelf(snapshot);
            }

            position = anchor != null ? EntityPosition(anchor) : default;
            return anchor;
        }

        private void ObserveFullCircleAnchor(GameSnapshot snapshot, GeoSettings geo, DateTime now)
        {
            PetSnapshot pet = snapshot.Pet ?? PetSnapshot.Unreadable();
            if (!geo.UseFullCircle || pet.Classification == LuopanState.NoPet)
            {
                _fullCircleOffPosition = false;
                _fullCircleAnchorKey = null;
                return;
            }

            if (pet.Classification != LuopanState.VerifiedLuopan)
            {
                return;
            }

            EliteAPI.ISpell spell = string.IsNullOrWhiteSpace(geo.GeoSpell) ? null : _state.FindSpell(geo.GeoSpell.Trim());
            bool offensive = spell != null && (spell.ValidTargets & 32) != 0;
            EngagementContext engagement = ResolveEngagement(snapshot, geo, offensive);
            EntityInfo anchor = ResolveFullCircleAnchor(snapshot, engagement, out Vector3 position);
            if (anchor == null || !ValidPosition(position) || !ValidPosition(pet.Position))
            {
                _fullCircleOffPosition = false;
                return;
            }

            string key = anchor.ServerId != 0 ? "id:" + anchor.ServerId : "index:" + anchor.Index;
            if (key != _fullCircleAnchorKey)
            {
                _fullCircleAnchorKey = key;
                _fullCircleLastAnchorPosition = position;
                _fullCircleAnchorStationarySince = now;
                _fullCircleOffPosition = false;
                return;
            }

            if (Distance3D(position, _fullCircleLastAnchorPosition) > FullCircleAnchorMovementDelta)
            {
                _fullCircleAnchorStationarySince = now;
                _fullCircleOffPosition = false;
            }

            _fullCircleLastAnchorPosition = position;
            float distance = Distance3D(pet.Position, position);
            if (distance <= FullCircleResetDistance)
            {
                _fullCircleOffPosition = false;
            }
            else if (distance >= FullCircleTriggerDistance
                && now - _fullCircleAnchorStationarySince >= FullCircleStationaryWindow)
            {
                _fullCircleOffPosition = true;
            }
        }

        private bool CanOfferSpell(GeoTickContext context, string spellName, EntityInfo target, string what, out string reason)
        {
            reason = null;
            if (context.SpellsLocked)
            {
                reason = "spell use is incapacitated";
                return false;
            }

            EliteAPI.ISpell spell = _state.FindSpell(spellName);
            if (spell == null)
            {
                reason = "not in the resource database (check the spelling)";
                return false;
            }

            if (!_state.KnowsSpell(spell.Index) || !_state.MeetsSpellLevelRequirement(spell, context.Player))
            {
                reason = "not learned at this job level";
                return false;
            }

            if (context.Player.MP < spell.MPCost)
            {
                reason = "not enough MP";
                return false;
            }

            int recast = _state.GetSpellRecast(spell.Index);
            if (recast != 0)
            {
                reason = "on recast (" + recast + ")";
                return false;
            }

            if (!IsAlive(target))
            {
                reason = "target is not alive and active";
                return false;
            }

            float range = SpellRange(spell);
            float distance = Distance3D(PlayerPosition(context.Player), EntityPosition(target));
            if (float.IsNaN(distance) || float.IsInfinity(distance) || distance > range)
            {
                reason = "target is out of range";
                return false;
            }

            return true;
        }

        private bool TryOfferSpell(GeoTickContext context, string spellName, EntityInfo target, string targetName,
            double score, string what, List<ActionCandidate> candidates, uint relatedServerId = 0, string relatedName = null)
        {
            string key = spellName + "|" + targetName;
            if (OnBackoff(key, context.Now))
            {
                return false;
            }

            if (!CanOfferSpell(context, spellName, target, what, out string reason))
            {
                LogSkip("cast|" + key, "Geo: skipping \"" + spellName + "\" (" + what + ") — " + reason);
                return false;
            }

            EliteAPI.ISpell spell = _state.FindSpell(spellName);
            candidates.Add(new ActionCandidate
            {
                Category = ActionCategory.Geo,
                Score = score,
                ActionName = spellName,
                TargetName = string.IsNullOrEmpty(targetName) ? target.Name : targetName,
                Description = spellName + " -> " + (string.IsNullOrEmpty(targetName) ? target.Name : targetName) + " (" + what + ")",
                TargetServerId = target.ServerId,
                ExpectedZoneId = context.Player.ZoneId,
                MaxRangeYalms = SpellRange(spell),
                ValidTargetsMask = spell.ValidTargets,
                RelatedTargetServerId = relatedServerId,
                RelatedTargetName = relatedName,
            });
            return true;
        }

        private bool TryOfferJa(GeoTickContext context, string abilityName, double score,
            List<ActionCandidate> candidates, StatusEffect prepBuff = 0, string prepSpell = null,
            EntityInfo prepTarget = null, uint relatedServerId = 0, string relatedName = null,
            EntityInfo validationTarget = null, float validationRange = 0, int validTargets = 0)
        {
            string key = abilityName + "|<me>";
            if (context.AbilitiesLocked || OnBackoff(key, context.Now)
                || _state.GetAbilityRecast(abilityName) != 0 || !_state.HasAbility(abilityName))
            {
                return false;
            }

            var candidate = new ActionCandidate
            {
                Category = ActionCategory.JobAbility,
                Score = score,
                ActionName = abilityName,
                TargetName = "<me>",
                IsJobAbility = true,
                Description = abilityName + " (geo JA)",
                PrepBuff = prepBuff,
                PrepForSpell = prepSpell ?? string.Empty,
                RelatedTargetServerId = relatedServerId != 0 ? relatedServerId : prepTarget?.ServerId ?? 0,
                RelatedTargetName = relatedName ?? prepTarget?.Name,
            };
            if (validationTarget != null)
            {
                candidate.TargetServerId = validationTarget.ServerId;
                candidate.ExpectedZoneId = context.Player.ZoneId;
                candidate.MaxRangeYalms = validationRange;
                candidate.ValidTargetsMask = validTargets;
            }

            candidates.Add(candidate);
            return true;
        }

        private static float SpellRange(EliteAPI.ISpell spell)
        {
            return spell.Range > 0 ? spell.Range : MaxGeoCastRangeYalms;
        }

        private bool OnBackoff(string key, DateTime now)
        {
            return _retryUntil.TryGetValue(key, out DateTime retry) && now < retry;
        }

        public void OnActionDispatched(ActionCandidate candidate)
        {
            if (candidate == null || candidate.OwnerModule != Name || candidate.AttemptId == Guid.Empty)
            {
                return;
            }

            bool entrustedCast = _entrustIntent != null && _entrustBuffObserved
                && candidate.ActionName.Equals(_entrustIntent.SpellName, StringComparison.OrdinalIgnoreCase)
                && candidate.TargetServerId == _entrustIntent.TargetServerId;
            _activeAttempt = new DispatchedGeoAttempt
            {
                AttemptId = candidate.AttemptId,
                DispatchedAt = Now,
                ActionName = candidate.ActionName,
                IsJobAbility = candidate.IsJobAbility,
                TargetServerId = candidate.TargetServerId,
                TargetName = candidate.TargetName,
                OffensiveEnemyServerId = candidate.RelatedTargetServerId,
                LuopanServerId = candidate.RelatedTargetServerId,
                PreviousLuopanServerId = _lastLuopanServerId,
                UsedBlazeOfGlory = _blazeBuffObserved,
                BoundEntrustSpell = candidate.ActionName.Equals("Entrust", StringComparison.OrdinalIgnoreCase)
                    ? candidate.PrepForSpell : entrustedCast ? _entrustIntent.SpellName : null,
                BoundEntrustTargetServerId = candidate.ActionName.Equals("Entrust", StringComparison.OrdinalIgnoreCase)
                    ? candidate.RelatedTargetServerId : entrustedCast ? _entrustIntent.TargetServerId : 0,
                BoundEntrustTargetName = candidate.ActionName.Equals("Entrust", StringComparison.OrdinalIgnoreCase)
                    ? candidate.RelatedTargetName : entrustedCast ? _entrustIntent.TargetName : null,
            };
        }

        public void OnActionExecuted(ActionCandidate candidate, CastResult result)
        {
            if (candidate == null || result == null || candidate.OwnerModule != Name || _activeAttempt == null
                || candidate.AttemptId != _activeAttempt.AttemptId || result.AttemptId != _activeAttempt.AttemptId)
            {
                return;
            }

            DispatchedGeoAttempt attempt = _activeAttempt;
            _activeAttempt = null;
            DateTime resultAt = Now;
            string key = attempt.ActionName + "|" + attempt.TargetName;

            if (result.Outcome == CastOutcome.Interrupted || result.Outcome == CastOutcome.NotStarted
                || result.Outcome == CastOutcome.SendFailed || result.Outcome == CastOutcome.Cancelled)
            {
                _retryUntil[key] = resultAt + TransientRetry;
                return;
            }

            if (result.Outcome == CastOutcome.Timeout || result.Outcome == CastOutcome.Unknown)
            {
                _retryUntil[key] = resultAt + UncertainRetry;
                if (!attempt.IsJobAbility && attempt.ActionName.StartsWith("Geo-", StringComparison.OrdinalIgnoreCase))
                {
                    ReconcileGeoSpawnResult(attempt, resultAt);
                }
                else if (attempt.ActionName.Equals("Entrust", StringComparison.OrdinalIgnoreCase))
                {
                    CreateEntrustIntent(attempt, resultAt, true);
                }
                else if (attempt.ActionName.Equals("Blaze of Glory", StringComparison.OrdinalIgnoreCase))
                {
                    _blazePendingVerification = true;
                    _blazeVerifyUntil = resultAt + PrepVerifyWindow;
                }

                return;
            }

            if (!result.Succeeded)
            {
                _retryUntil[key] = resultAt + UncertainRetry;
                return;
            }

            _retryUntil.Remove(key);
            if (attempt.ActionName.Equals("Entrust", StringComparison.OrdinalIgnoreCase))
            {
                CreateEntrustIntent(attempt, resultAt, false);
                return;
            }

            if (attempt.ActionName.Equals("Blaze of Glory", StringComparison.OrdinalIgnoreCase))
            {
                _blazePendingVerification = true;
                _blazeVerifyUntil = resultAt + PrepVerifyWindow;
                return;
            }

            if (attempt.ActionName.Equals("Full Circle", StringComparison.OrdinalIgnoreCase)
                || attempt.ActionName.Equals("Radial Arcana", StringComparison.OrdinalIgnoreCase))
            {
                _petPendingRemovalUntil = resultAt + PetRemovalWindow;
                if (attempt.ActionName.Equals("Full Circle", StringComparison.OrdinalIgnoreCase))
                {
                    _postFullCircleCooldownUntil = resultAt + FullCircleCooldown;
                    _fullCircleOffPosition = false;
                }

                return;
            }

            if (attempt.ActionName.Equals("Ecliptic Attrition", StringComparison.OrdinalIgnoreCase))
            {
                _eclipticConfirmedOnLuopanServerId = attempt.LuopanServerId;
                return;
            }

            if (!attempt.IsJobAbility && attempt.ActionName.StartsWith("Geo-", StringComparison.OrdinalIgnoreCase))
            {
                ReconcileGeoSpawnResult(attempt, resultAt);
                return;
            }

            if (!attempt.IsJobAbility && attempt.ActionName.StartsWith("Indi-", StringComparison.OrdinalIgnoreCase)
                && attempt.BoundEntrustSpell != null
                && attempt.ActionName.Equals(attempt.BoundEntrustSpell, StringComparison.OrdinalIgnoreCase)
                && attempt.TargetServerId == attempt.BoundEntrustTargetServerId)
            {
                _entrustIntent = null;
                _entrustPendingVerification = false;
                _unknownEntrustIntent = false;
                _entrustBuffClearGraceUntil = resultAt + PrepVerifyWindow;
                return;
            }

            if (!attempt.IsJobAbility && attempt.OffensiveEnemyServerId != 0
                && (attempt.ActionName.Equals(candidate.ActionName, StringComparison.OrdinalIgnoreCase)))
            {
                // RelatedTargetServerId is populated on hate probes and offensive Geo casts.
                // Only a non-Geo spell confirms hate; Geo uses it solely for placement correlation.
                if (!attempt.ActionName.StartsWith("Geo-", StringComparison.OrdinalIgnoreCase)
                    && !attempt.ActionName.StartsWith("Indi-", StringComparison.OrdinalIgnoreCase))
                {
                    _lastHateEnemyServerId = attempt.OffensiveEnemyServerId;
                    _lastHateConfirmedAt = resultAt;
                    _hateEstablishedForBubble = true;
                }
            }
        }

        private void ReconcileGeoSpawnResult(DispatchedGeoAttempt attempt, DateTime resultAt)
        {
            if (_lastLuopanServerId != 0 && _lastLuopanServerId != attempt.PreviousLuopanServerId)
            {
                _currentLuopanSpawnedWithBoG = attempt.UsedBlazeOfGlory;
                _pendingGeoSpawn = null;
                return;
            }

            _pendingGeoSpawn = new PendingGeoSpawn
            {
                AttemptId = attempt.AttemptId,
                UsedBlazeOfGlory = attempt.UsedBlazeOfGlory,
                DispatchedAt = attempt.DispatchedAt,
                ResultAt = resultAt,
                ExpiresAt = resultAt + GeoSpawnWindow,
            };
            _postGeoSpawnGraceUntil = resultAt + GeoSpawnGrace;
        }

        private void CreateEntrustIntent(DispatchedGeoAttempt attempt, DateTime resultAt, bool provisional)
        {
            if (string.IsNullOrWhiteSpace(attempt.BoundEntrustSpell) || attempt.BoundEntrustTargetServerId == 0)
            {
                _entrustIntent = null;
                _entrustPendingVerification = false;
                _entrustRetryUntil = resultAt + PrepRetry;
                LogSkip("entrust-missing-intent", "Geo: Entrust result lacked its bound spell/recipient; no intent was guessed");
                return;
            }

            _entrustIntent = new EntrustIntent
            {
                SpellName = attempt.BoundEntrustSpell,
                TargetServerId = attempt.BoundEntrustTargetServerId,
                TargetName = attempt.BoundEntrustTargetName,
                IsProvisional = provisional,
                CreatedAt = resultAt,
                ExpiresAt = resultAt + PrepVerifyWindow,
            };
            _entrustPendingVerification = !_entrustBuffObserved;
            _entrustVerifyUntil = resultAt + PrepVerifyWindow;
            _unknownEntrustIntent = false;
            if (_entrustBuffObserved)
            {
                _entrustIntent.IsProvisional = false;
            }
        }

        private void ResetPerLuopanState()
        {
            _hateEstablishedForBubble = false;
            _eclipticConfirmedOnLuopanServerId = 0;
            _currentLuopanSpawnedWithBoG = false;
            _fullCircleOffPosition = false;
        }

        public void OnLifecycleReset(string reason)
        {
            _activeAttempt = null;
            if (reason == "Stop" || reason == "Pause")
            {
                return;
            }

            FullReset();
        }

        public void OnZoneChanged()
        {
            FullReset();
        }

        private void FullReset()
        {
            _activeAttempt = null;
            _retryUntil.Clear();
            _entrustIntent = null;
            _entrustPendingVerification = false;
            _unknownEntrustIntent = false;
            _entrustBuffObserved = false;
            _entrustVerifyUntil = DateTime.MinValue;
            _entrustRetryUntil = DateTime.MinValue;
            _entrustBuffClearGraceUntil = DateTime.MinValue;
            _blazeBuffObserved = false;
            _blazePendingVerification = false;
            _blazeVerifyUntil = DateTime.MinValue;
            _blazeRetryUntil = DateTime.MinValue;
            _pendingGeoSpawn = null;
            _postGeoSpawnGraceUntil = DateTime.MinValue;
            _postGeoSpawnBackoffUntil = DateTime.MinValue;
            _petPendingRemovalUntil = DateTime.MinValue;
            _lastLuopanServerId = 0;
            _lastHateEnemyServerId = 0;
            _hateEstablishedForBubble = false;
            _lastHateConfirmedAt = DateTime.MinValue;
            _postFullCircleCooldownUntil = DateTime.MinValue;
            _fullCircleAnchorKey = null;
            _fullCircleAnchorStationarySince = DateTime.MinValue;
            ResetPerLuopanState();
        }

        private static bool HasAnyBuff(PlayerState pl, params StatusEffect[] effects)
        {
            return effects.Any(pl.HasBuff);
        }

        private static bool IsAlive(EntityInfo entity)
        {
            return entity != null && entity.ServerId != 0 && entity.HealthPercent > 0
                && entity.Status != (uint)EntityStatus.Dead && entity.Status != (uint)EntityStatus.DeadEngaged;
        }

        private static Vector3 PlayerPosition(PlayerState pl)
        {
            return new Vector3(pl.X, pl.Y, pl.Z);
        }

        private static Vector3 EntityPosition(EntityInfo entity)
        {
            return entity == null ? default : new Vector3(entity.X, entity.Y, entity.Z);
        }

        private static bool ValidPosition(Vector3 position)
        {
            return !(float.IsNaN(position.X) || float.IsNaN(position.Y) || float.IsNaN(position.Z)
                || float.IsInfinity(position.X) || float.IsInfinity(position.Y) || float.IsInfinity(position.Z));
        }

        private static float Distance3D(Vector3 a, Vector3 b)
        {
            return ValidPosition(a) && ValidPosition(b) ? Vector3.Distance(a, b) : float.NaN;
        }
    }
}
