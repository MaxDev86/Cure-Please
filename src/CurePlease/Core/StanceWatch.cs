using System;
using System.Collections.Generic;
using CurePlease.Settings;
using FFXI.Memory;

namespace CurePlease.Core
{
    /// <summary>
    /// Says why a long-lasting stance the user selected (Afflatus, Arts, Addendum, Composure)
    /// stays down instead of being used again. It only reports: the modules decide what is cast.
    /// Each reason is given once until that stance is up again. Loop thread only.
    /// </summary>
    public sealed class StanceWatch
    {
        private const byte JobWhiteMage = 3;
        private const byte JobRedMage = 5;
        private const byte JobScholar = 20;

        /// <summary>Renewing takes a moment, and short recasts and busy fights sort themselves out.</summary>
        private static readonly TimeSpan MissingBeforeReport = TimeSpan.FromSeconds(30);

        /// <summary>How long the last attempt is still the best explanation.</summary>
        private static readonly TimeSpan AttemptIsRecent = TimeSpan.FromSeconds(60);

        private sealed class Attempt
        {
            public DateTime At;
            public CastOutcome Outcome;
        }

        private readonly GameStateService _state;
        private readonly Func<DateTime> _utcNow;
        private readonly Dictionary<string, DateTime> _missingSince = new Dictionary<string, DateTime>();
        private readonly Dictionary<string, HashSet<string>> _reported = new Dictionary<string, HashSet<string>>();
        private readonly Dictionary<string, Attempt> _attempts = new Dictionary<string, Attempt>();

        public StanceWatch(GameStateService state, Func<DateTime> utcNow = null)
        {
            _state = state;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
        }

        public event Action<string> Log;

        /// <summary>Forgets everything, for a new engine run.</summary>
        public void Reset()
        {
            _missingSince.Clear();
            _reported.Clear();
            _attempts.Clear();
        }

        /// <summary>Starts the wait again, because buffs can be unreadable around a zone change or a death.</summary>
        public void RestartWait()
        {
            _missingSince.Clear();
        }

        public void OnActionExecuted(ActionCandidate candidate, CastResult result)
        {
            if (candidate.IsJobAbility)
            {
                _attempts[candidate.ActionName] = new Attempt { At = _utcNow(), Outcome = result.Outcome };
            }
        }

        /// <param name="heldReason">Why the engine is not acting at all, or null when it is.</param>
        public void Update(GameSnapshot snapshot, CurePleaseSettings settings, string heldReason)
        {
            PlayerState pl = snapshot.Player;
            if (pl.HP == 0)
            {
                RestartWait();
                return;
            }

            bool whm = pl.MainJob == JobWhiteMage;
            bool solace = pl.HasBuff(StatusEffect.Afflatus_Solace);
            bool misery = pl.HasBuff(StatusEffect.Afflatus_Misery);

            // With both selected, either one is fine; Solace is offered first.
            bool wantSolace = whm && settings.Whm.UseAfflatusSolace;
            bool wantMisery = whm && settings.Whm.UseAfflatusMisery;
            Check("Afflatus Solace", wantSolace && !solace && !(misery && wantMisery),
                misery ? "Afflatus Misery" : null, settings.Whm.Enabled, "White Mage", pl, heldReason);
            Check("Afflatus Misery", wantMisery && !wantSolace && !misery,
                solace ? "Afflatus Solace" : null, settings.Whm.Enabled, "White Mage", pl, heldReason);

            bool sch = pl.MainJob == JobScholar || pl.SubJob == JobScholar;
            bool addendumWhite = pl.HasBuff(StatusEffect.Addendum_White);
            bool addendumBlack = pl.HasBuff(StatusEffect.Addendum_Black);
            bool light = pl.HasBuff(StatusEffect.Light_Arts) || addendumWhite;
            bool dark = pl.HasBuff(StatusEffect.Dark_Arts) || addendumBlack;
            bool wantLight = sch && settings.Sch.LightArts;
            bool wantDark = sch && settings.Sch.DarkArts;
            Check("Light Arts", wantLight && !light && !(dark && wantDark),
                dark ? "Dark Arts" : null, settings.Sch.Enabled, "Scholar", pl, heldReason);
            Check("Dark Arts", wantDark && !wantLight && !dark,
                light ? "Light Arts" : null, settings.Sch.Enabled, "Scholar", pl, heldReason);

            // An addendum needs its Arts first; while those are down, they are what is reported.
            Check("Addendum: White", sch && settings.Sch.AddendumWhite && light && !addendumWhite,
                null, settings.Sch.Enabled, "Scholar", pl, heldReason);
            Check("Addendum: Black", sch && settings.Sch.AddendumBlack && dark && !addendumBlack,
                null, settings.Sch.Enabled, "Scholar", pl, heldReason);

            Check("Composure", pl.MainJob == JobRedMage && settings.Rdm.UseComposure
                && !pl.HasBuff(StatusEffect.Composure),
                null, settings.Rdm.Enabled, "Red Mage", pl, heldReason);
        }

        private void Check(
            string stance, bool missing, string otherStance, bool pageEnabled, string page, PlayerState pl, string heldReason)
        {
            if (!missing)
            {
                _missingSince.Remove(stance);
                _reported.Remove(stance);
                return;
            }

            DateTime now = _utcNow();
            if (!_missingSince.TryGetValue(stance, out DateTime since))
            {
                _missingSince[stance] = since = now;
            }

            if (now - since < MissingBeforeReport)
            {
                return;
            }

            string key = Reason(stance, otherStance, pageEnabled, page, pl, heldReason, now, out string detail);
            if (!_reported.TryGetValue(stance, out HashSet<string> reported))
            {
                _reported[stance] = reported = new HashSet<string>();
            }

            if (reported.Add(key))
            {
                Log?.Invoke(stance + " is missing and not being renewed: " + (detail ?? key));
            }
        }

        /// <summary>The reason, without changing numbers so that it is given once; those go in the detail.</summary>
        private string Reason(
            string stance, string otherStance, bool pageEnabled, string page, PlayerState pl, string heldReason,
            DateTime now, out string detail)
        {
            detail = null;
            if (!pageEnabled)
            {
                return "job abilities are turned off on the " + page + " page in Settings";
            }

            if (heldReason != null)
            {
                return heldReason;
            }

            if (otherStance != null)
            {
                return otherStance + " is active, and the app does not replace it";
            }

            if (pl.EntityStatus == EntityStatus.Healing)
            {
                return "your healer is resting";
            }

            if (pl.HasBuff(StatusEffect.Amnesia) || pl.HasBuff(StatusEffect.Impairment))
            {
                return "your healer cannot use job abilities (Amnesia or Impairment)";
            }

            if (!_state.HasAbility(stance))
            {
                return "the game does not list it as available";
            }

            bool addendum = stance.StartsWith("Addendum", StringComparison.Ordinal);
            int recast = addendum
                ? _state.GetAbilityRecastByTimerId(Stratagems.TimerId)
                : _state.GetAbilityRecast(stance);
            if (recast < 0)
            {
                return "its recast cannot be read";
            }

            if (addendum ? Stratagems.AvailableCharges(_state, pl) <= 0 : recast != 0)
            {
                string key = addendum ? "no stratagem charge is left" : "it is on recast";
                detail = key + " (" + recast + "s)";
                return key;
            }

            if (_attempts.TryGetValue(stance, out Attempt attempt) && now - attempt.At < AttemptIsRecent)
            {
                return attempt.Outcome == CastOutcome.Success
                    ? "it was used, but the buff did not appear"
                    : "the last try did not work (" + attempt.Outcome + ")";
            }

            return "it is ready, but other actions are going first";
        }
    }
}
