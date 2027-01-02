using System;
using System.Text.RegularExpressions;
using CurePlease.Core;

namespace CurePlease
{
    /// <summary>Describes the engine's current or last action in plain words for the status bar.</summary>
    public static class ActionText
    {
        private static readonly Regex HpReason = new Regex(@"\((\d+% HP)", RegexOptions.CultureInvariant);

        /// <summary>"Casting Cure V → Name", or "Using …" for abilities and items.</summary>
        public static string Started(ActionCandidate action)
        {
            bool isSpell = !action.IsJobAbility && action.Category != ActionCategory.Item;
            return (isSpell ? "Casting " : "Using ") + WithTarget(action.ActionName, action.TargetName);
        }

        /// <summary>Why the action was chosen; empty when there is nothing useful to add.</summary>
        public static string Reason(ActionCandidate action)
        {
            Match hp = HpReason.Match(action.Description ?? string.Empty);
            string reason = hp.Success ? hp.Groups[1].Value
                : !string.IsNullOrEmpty(action.PrepForSpell) ? "before " + action.PrepForSpell
                : string.Empty;
            if (!action.IsEmergency)
            {
                return reason;
            }

            return reason.Length > 0 ? reason + ", emergency" : "emergency";
        }

        public static string Finished(CastResult result)
        {
            return WithTarget(result.SpellName, result.TargetName);
        }

        public static string Outcome(CastResult result)
        {
            switch (result.Outcome)
            {
                case CastOutcome.Success: return "done";
                case CastOutcome.Interrupted: return "interrupted";
                case CastOutcome.NotStarted: return "the game refused it";
                case CastOutcome.SendFailed: return "could not be sent to the game";
                case CastOutcome.Cancelled: return "cancelled";
                default: return "no confirmation from the game";
            }
        }

        private static string WithTarget(string action, string target)
        {
            // Placeholders such as <me> and <t> say nothing to the user.
            return string.IsNullOrEmpty(target) || target.StartsWith("<", StringComparison.Ordinal)
                ? action
                : action + " → " + target;
        }
    }
}
