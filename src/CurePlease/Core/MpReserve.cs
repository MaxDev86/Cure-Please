using System;
using CurePlease.Core.Modules;
using CurePlease.Settings;
using FFXI.Memory;

namespace CurePlease.Core
{
    /// <summary>
    /// Keeps routine buffs from spending the MP that cures and removals need. While
    /// Convert is ready only its own minimum is kept back, so upkeep can still bring
    /// MP down to the Convert threshold instead of stalling above it.
    /// </summary>
    public static class MpReserve
    {
        /// <summary>MP a routine buff may spend right now without dipping into the reserve.</summary>
        public static uint SpendableForBuffs(GameStateService state, GameSnapshot snapshot, CurePleaseSettings settings)
        {
            PlayerState pl = snapshot.Player;
            uint reserve = (uint)((ulong)pl.MPMax * settings.Buffs.MpReservePercent / 100);
            // Keep the full reserve whenever Convert would be blocked once MP is low enough: at
            // emergency HP, with a cure threshold below it, or with no self-cure to follow. The MP
            // threshold itself is not checked, or buffs would stall above it and never reach Convert.
            if (reserve > settings.Rdm.ConvertMinimumHp
                && pl.HPP > settings.Cures.IntentEmergencyHpPercent
                && CureModule.TryGetSelfCureThreshold(snapshot, settings, out byte threshold)
                && threshold >= settings.Cures.IntentEmergencyHpPercent
                && RdmModule.ConvertAvailable(state, snapshot, settings)
                && CureModule.WouldCureSelfAt(state, snapshot, settings, hp: settings.Rdm.ConvertMinimumHp, mp: pl.HP))
            {
                reserve = settings.Rdm.ConvertMinimumHp;
            }

            return pl.MP > reserve ? pl.MP - reserve : 0;
        }

        /// <summary>Refresh on the PL earns its MP back, so the reserve must not block it.</summary>
        public static bool RestoresPlMp(string spellName)
        {
            return spellName.StartsWith("Refresh", StringComparison.OrdinalIgnoreCase);
        }
    }
}
