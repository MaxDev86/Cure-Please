using System;
using System.Collections.Generic;
using CurePlease.Settings;
using FFXI.Memory;

namespace CurePlease.Core.Modules
{
    /// <summary>
    /// Red mage job abilities: Composure upkeep and Convert.
    ///  - Composure is presence-based off the player's own buffs and MAIN JOB ONLY
    ///    in-game (a RDM sub job never has it);
    ///  - Convert (swap HP and MP) fires when MPP drops to the configured percent,
    ///    works from a sub job, and never fires while weakened. Current MP becomes
    ///    current HP, so a swap landing in emergency HP is allowed only from healthy
    ///    HP, with the configured minimum left, and with a self-cure ready to follow.
    /// Verified like the other JA modules (see SchModule).
    /// </summary>
    public sealed class RdmModule : IDecisionModule
    {
        private const byte JobRedMage = 5;

        /// <summary>How long after execution before a JA may be offered again.</summary>
        private static readonly TimeSpan JaVerifyWindow = TimeSpan.FromSeconds(10);

        private readonly GameStateService _state;

        /// <summary>JA name -> last execution time.</summary>
        private readonly Dictionary<string, DateTime> _jaAttempted = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        /// <summary>How long before the same reason for holding Convert is logged again.</summary>
        private static readonly TimeSpan HeldLogInterval = TimeSpan.FromMinutes(1);

        private readonly Dictionary<string, DateTime> _heldLogged = new Dictionary<string, DateTime>();
        private string _heldReason;

        public event Action<string> Log;

        public RdmModule(GameStateService state)
        {
            _state = state;
        }

        public string Name => "Red Mage";

        /// <summary>Zone hygiene: the JA verify window (seconds) never survives a zone anyway.</summary>
        public void OnZoneChanged()
        {
            _jaAttempted.Clear();
        }

        public void AddCandidates(GameSnapshot snapshot, CurePleaseSettings settings, List<ActionCandidate> candidates)
        {
            RdmSettings rdm = settings.Rdm;
            PlayerState pl = snapshot.Player;

            if (!rdm.Enabled || (pl.MainJob != JobRedMage && pl.SubJob != JobRedMage))
            {
                return;
            }

            if (pl.EntityStatus == EntityStatus.Healing)
            {
                return;
            }

            if (pl.MPP <= rdm.ConvertMpBelowPercent
                && ConvertAvailable(_state, snapshot, settings)
                && Ready("Convert")
                && ConvertIsSafe(snapshot, settings, out bool needsSelfCure))
            {
                candidates.Add(new ActionCandidate
                {
                    Category = ActionCategory.JobAbility,
                    Score = settings.Priorities.RdmWeight + 2,
                    ActionName = "Convert",
                    TargetName = "<me>",
                    IsJobAbility = true,
                    IsMpRecovery = true,
                    // Drops Convert while that cure cannot be sent (silence, suspension, quarantine).
                    PrepForTarget = needsSelfCure ? pl.Name : null,
                    Description = "Convert (rdm JA, " + pl.MPP + "% MP)",
                });
                _heldReason = null;
            }
            else
            {
                LogConvertHeld(snapshot, settings);
            }

            // Composure is main-job only in-game, sub job RDM never has it.
            if (rdm.UseComposure && pl.MainJob == JobRedMage
                && !pl.HasBuff(StatusEffect.Composure) && Ready("Composure"))
            {
                candidates.Add(new ActionCandidate
                {
                    Category = ActionCategory.JobAbility,
                    Score = settings.Priorities.RdmWeight,
                    ActionName = "Composure",
                    TargetName = "<me>",
                    IsJobAbility = true,
                    Description = "Composure (rdm JA)",
                });
            }
        }

        /// <summary>
        /// True when Convert is enabled, off recast, and nothing on the PL blocks it.
        /// Ignores current HP/MP; the MP reserve uses this to let buffs spend toward Convert.
        /// </summary>
        internal static bool ConvertAvailable(GameStateService state, GameSnapshot snapshot, CurePleaseSettings settings)
        {
            PlayerState pl = snapshot.Player;
            return settings.Rdm.Enabled && settings.Rdm.UseConvert
                && (pl.MainJob == JobRedMage || pl.SubJob == JobRedMage)
                && CureModule.TryGetSelfCureThreshold(snapshot, settings, out _)
                && pl.EntityStatus != EntityStatus.Healing
                && !pl.HasBuff(StatusEffect.Weakness)
                && !pl.HasBuff(StatusEffect.Amnesia)
                && !pl.HasBuff(StatusEffect.Impairment)
                && state.HasAbility("Convert")
                && state.GetAbilityRecast("Convert") == 0;
        }

        /// <summary>Says once why Convert does not fire although MP is at or below the threshold.</summary>
        private void LogConvertHeld(GameSnapshot snapshot, CurePleaseSettings settings)
        {
            PlayerState pl = snapshot.Player;
            if (!settings.Rdm.UseConvert || pl.HP == 0 || pl.HPMax == 0 || pl.MPP > settings.Rdm.ConvertMpBelowPercent)
            {
                _heldReason = null;
                return;
            }

            string reason = ConvertHeldReason(snapshot, settings, out string detail);
            if (reason == null || reason == _heldReason)
            {
                return;
            }

            _heldReason = reason;
            DateTime now = DateTime.UtcNow;
            if (_heldLogged.TryGetValue(reason, out DateTime logged) && now - logged < HeldLogInterval)
            {
                return;
            }

            _heldLogged[reason] = now;
            Log?.Invoke("Convert held at " + pl.MPP + "% MP: " + (detail ?? reason) + ".");
        }

        /// <summary>Mirrors the conditions in <see cref="ConvertAvailable"/> and <see cref="ConvertIsSafe"/>.</summary>
        private string ConvertHeldReason(GameSnapshot snapshot, CurePleaseSettings settings, out string detail)
        {
            PlayerState pl = snapshot.Player;
            detail = null;
            if (!_state.HasAbility("Convert"))
            {
                return null; // The capability audit reports this.
            }

            if (pl.HasBuff(StatusEffect.Weakness) || pl.HasBuff(StatusEffect.Amnesia) || pl.HasBuff(StatusEffect.Impairment))
            {
                return "the PL is weakened or cannot use job abilities";
            }

            if (_state.GetAbilityRecast("Convert") != 0)
            {
                return "it is on recast";
            }

            if (!CureModule.TryGetSelfCureThreshold(snapshot, settings, out _))
            {
                return "self-cures are off for the PL";
            }

            if (pl.MP < settings.Rdm.ConvertMinimumHp)
            {
                detail = "it would leave " + pl.MP + " HP, below the minimum of " + settings.Rdm.ConvertMinimumHp;
                return "minimum HP";
            }

            if (ConvertIsSafe(snapshot, settings, out _))
            {
                return null; // Just used; waiting for the recast to show.
            }

            if (pl.HPP <= settings.Cures.IntentEmergencyHpPercent)
            {
                return "the PL is at emergency HP";
            }

            return pl.IsMoving
                ? "it would leave emergency HP and the PL is moving"
                : "it would leave emergency HP and no self-cure is ready";
        }

        /// <summary>Convert swaps the pools: current MP becomes HP and current HP becomes MP.</summary>
        private bool ConvertIsSafe(GameSnapshot snapshot, CurePleaseSettings settings, out bool needsSelfCure)
        {
            PlayerState pl = snapshot.Player;
            needsSelfCure = false;
            if (pl.HP == 0 || pl.HPMax == 0 || pl.MP == 0 || pl.MP < settings.Rdm.ConvertMinimumHp)
            {
                return false;
            }

            if ((ulong)pl.MP * 100 > (ulong)pl.HPMax * settings.Cures.IntentEmergencyHpPercent)
            {
                return true;
            }

            needsSelfCure = true;
            if (pl.HPP <= settings.Cures.IntentEmergencyHpPercent || pl.IsMoving)
            {
                return false;
            }

            return CureModule.WouldCureSelfAt(_state, snapshot, settings, hp: pl.MP, mp: pl.HP);
        }

        public void OnActionExecuted(ActionCandidate candidate, CastResult result)
        {
            if (candidate.IsJobAbility)
            {
                _jaAttempted[candidate.ActionName] = DateTime.UtcNow;
            }
        }

        private bool Ready(string abilityName)
        {
            if (_state.GetAbilityRecast(abilityName) != 0 || !_state.HasAbility(abilityName))
            {
                return false;
            }

            return !_jaAttempted.TryGetValue(abilityName, out DateTime attempted)
                || DateTime.UtcNow - attempted >= JaVerifyWindow;
        }
    }
}
