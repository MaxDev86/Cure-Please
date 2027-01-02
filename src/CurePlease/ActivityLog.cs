using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CurePlease.Core;

namespace CurePlease
{
    /// <summary>The views of the activity log on the main window.</summary>
    public enum ActivityFilter
    {
        /// <summary>What the healer did, one line each.</summary>
        Actions,

        /// <summary>What went wrong or needs the user.</summary>
        Problems,

        /// <summary>Every message in its original wording.</summary>
        Everything,
    }

    /// <summary>One line in the activity log.</summary>
    public sealed class ActivityLine
    {
        public ActivityLine(string time, string message, bool isProblem, int count = 1)
        {
            Time = time;
            Message = message;
            IsProblem = isProblem;
            Count = count;
        }

        public string Time { get; }
        public string Message { get; }
        public bool IsProblem { get; }

        /// <summary>How often the message was repeated in a row.</summary>
        public int Count { get; }

        public string Text => Count > 1 ? Message + "  (" + Count + " times)" : Message;

        public override string ToString()
        {
            return Time + "  " + Text;
        }
    }

    /// <summary>
    /// The activity log of one tab. Each view keeps its own newest lines, so a flood of detail cannot
    /// push out the actions. Every message appears under Everything; the rules below add a plain
    /// version to the other views. A message no rule knows stays under Everything only, so when
    /// the wording of an important message changes, update its rule here. The log file does not
    /// depend on any of this. UI thread only.
    /// </summary>
    public sealed class ActivityLog
    {
        private const ActivityFilter Actions = ActivityFilter.Actions;
        private const ActivityFilter Problems = ActivityFilter.Problems;

        private sealed class Rule
        {
            public Regex Pattern;
            public string Summary;
            public ActivityFilter[] Views;
        }

        // First match wins. "$1" and so on insert the matching part of the message.
        private static readonly Rule[] Rules =
        {
            // What the healer is doing
            On("^Engine started", "Healing started", Actions),
            On("^Engine stopped", "Healing stopped", Actions),
            On("^All actions paused", "Paused", Actions),
            On("^All actions resumed", "Resumed", Actions),
            On("^(Attached to .+)", "$1", Actions),
            On("^Detached$", "Detached", Actions),
            On("^Monitored character detached", "Stopped watching", Actions),
            On("^Switched monitored character to (.+)", "Watching $1", Actions),
            On("^Monitored attach failed: (.+)", "Could not attach to the watched character: $1", Actions, Problems),
            On("^Monitored (.+)", "Watching $1", Actions),
            On("^Follow: following (.+)", "Following $1", Actions),
            On("^(Profile active: .+)", "$1", Actions),
            On("^PROFILE AUTO-SWITCH OFF: staying on (.+)", "Automatic profile switching is off: staying on $1", Actions),

            // Answers to something the user just did
            On("^((Settings saved to|Imported|High priority|Follow target|Geo spell target:|Entrust target:"
                + "|Devotion target:|Addon port is now|Saved to) ?.*)", "$1", Actions),
            On("^Select the PL character first", "Choose your healer first", Actions, Problems),
            On("^Attach the PL character first", "Attach your healer first", Actions, Problems),
            On("^Select a monitored character first", "Choose the character to watch first", Actions, Problems),
            On("^Attach both PL", "Attach your healer and the character to watch before starting", Actions, Problems),
            On("^That process is already attached", "That character is already the healer in another tab", Actions, Problems),

            // The healer cannot act
            On("^Paused \\(zoned\\)", "Paused after zoning. Press Resume to continue.", Actions, Problems),
            On("^PL died", "Your healer died. Press Resume after being raised.", Actions, Problems),
            On("^Actions held by PL incapacitation: ([^;]+)", "Your healer cannot act: $1", Actions, Problems),
            On("^PL needs a cure but none is eligible: HP=\\S+ \\((\\d+%)\\)",
                "Your healer is at $1 HP, but no cure can be cast. Everything shows why.", Problems),
            On("^(.+ is missing and not being renewed: .+)", "$1", Problems),
            On("^Player data temporarily unreadable", "Your healer's data cannot be read; waiting", Problems),
            On("^Player data readable again", "Your healer's data can be read again", Problems),
            On("^Capability audit: (\\d+ enabled actions?) (is|are) unavailable",
                "$1 cannot be used on this job or level. Everything lists them.", Problems),

            // Something is not getting through
            On("^Addon command acknowledgments are not arriving",
                "The addon is not reporting your healer's commands. Check that CurePlease3 is loaded.", Problems),
            On("^Addon command acknowledgments recovered", "The addon is reporting commands again", Problems),
            On("^Addon listener: (.+)", "Addon connection: $1", Problems),
            On("^Spell dispatch suspended for (\\d+s)", "No spells for $1: commands are not reaching the game", Actions, Problems),
            On("^Command delivery recovered", "Commands are reaching the game again", Actions, Problems),
            On("^Target quarantined for (\\d+s): (.+?) has \\d+ spell failures",
                "No spells on $2 for $1: several got no response", Problems),
            On("^Coverage repair paused for (\\d+s): (.+?) -> (.+?) remains missing",
                "$2 is still missing on $3 after two casts; waiting $1", Problems),
            On("^Debuffs: (.+?) suppressed for (\\d+s) on (.+?) \\((.+?)\\)",
                "$1 on $3 stopped for $2: $4 keeps coming back", Problems),
            On("^Debuffs: (.+?) suppressed party-wide for (\\d+s) \\((.+?)\\)",
                "$1 stopped for $2: $3 keeps coming back across the party", Problems),
            On("^Bard: (.+ is disabled after repeated failures.*)", "$1", Problems),
            On("^Bard plan rejected: (.+)", "The song plan cannot be used: $1", Problems),

            // Following
            On("^Follow: not moving", "Your healer may be stuck while following", Problems),
            On("^Follow: (.+ yalms away) — too far to follow", "$1, too far to follow", Problems),
            On("^Follow: could not write", "Following is not working: the game did not accept the target", Problems),

            // Errors
            On("^Tick error: (.+)", "Something went wrong: $1", Problems),
            // A module's name, which can be two words, then the step that failed.
            On("^([A-Z][\\w ]* (module|dispatch|feedback|zone-reset|lifecycle-reset) error: .+)", "$1", Problems),
            On("^WARNING: (.+)", "$1", Actions, Problems),
            On("^((Attach|Import|Settings window|Profile load) failed\\b.*)", "$1", Actions, Problems),
        };

        private readonly int _limit;
        private readonly Func<DateTime> _now;
        private readonly Dictionary<ActivityFilter, ObservableCollection<ActivityLine>> _lines =
            new Dictionary<ActivityFilter, ObservableCollection<ActivityLine>>();
        private ActivityFilter _filter;

        public ActivityLog(int limit = 500, Func<DateTime> now = null)
        {
            _limit = limit;
            _now = now ?? (() => DateTime.Now);
            foreach (ActivityFilter filter in Enum.GetValues(typeof(ActivityFilter)))
            {
                _lines[filter] = new ObservableCollection<ActivityLine>();
            }
        }

        /// <summary>Raised when <see cref="NewProblems"/> changes.</summary>
        public event Action NewProblemsChanged;

        /// <summary>Problems added since the Problems view was last open.</summary>
        public int NewProblems { get; private set; }

        /// <summary>The view being shown; Problems counts as read while it is open.</summary>
        public ActivityFilter Filter
        {
            get => _filter;
            set
            {
                _filter = value;
                if (value == ActivityFilter.Problems)
                {
                    SetNewProblems(0);
                }
            }
        }

        /// <summary>The lines of one view, oldest first. Updated as messages arrive.</summary>
        public IReadOnlyList<ActivityLine> Lines(ActivityFilter filter)
        {
            return _lines[filter];
        }

        /// <summary>Adds a log message.</summary>
        public void Add(string message)
        {
            message = message ?? string.Empty;
            foreach (Rule rule in Rules)
            {
                Match match = rule.Pattern.Match(message);
                if (!match.Success)
                {
                    continue;
                }

                string summary = match.Result(rule.Summary);
                summary = char.ToUpperInvariant(summary[0]) + summary.Substring(1);
                bool isProblem = Array.IndexOf(rule.Views, Problems) >= 0;
                Append(ActivityFilter.Everything, message, isProblem);
                foreach (ActivityFilter view in rule.Views)
                {
                    Append(view, summary, isProblem);
                }

                return;
            }

            Append(ActivityFilter.Everything, message, isProblem: false);
        }

        /// <summary>
        /// Adds a finished action. Not added to Everything, where the engine's own message
        /// already reports it with more detail.
        /// </summary>
        public void AddAction(CastResult result, string reason)
        {
            bool isProblem = result.Outcome != CastOutcome.Success && result.Outcome != CastOutcome.Cancelled;
            string text = ActionText.Finished(result)
                + (string.IsNullOrEmpty(reason) ? string.Empty : "  (" + reason + ")")
                + (result.Outcome == CastOutcome.Success ? string.Empty : ": " + ActionText.Outcome(result));
            Append(ActivityFilter.Actions, text, isProblem);
            if (isProblem)
            {
                Append(ActivityFilter.Problems, text, isProblem: true);
            }
        }

        private void Append(ActivityFilter view, string message, bool isProblem)
        {
            ObservableCollection<ActivityLine> lines = _lines[view];
            string time = _now().ToString("HH:mm:ss");
            ActivityLine last = lines.Count > 0 ? lines[lines.Count - 1] : null;

            // A lasting problem is reported again and again; one line says it all.
            bool repeated = isProblem && view != ActivityFilter.Everything && last != null && last.Message == message;
            if (repeated)
            {
                lines[lines.Count - 1] = new ActivityLine(time, message, isProblem, last.Count + 1);
            }
            else
            {
                lines.Add(new ActivityLine(time, message, isProblem));
                if (lines.Count > _limit)
                {
                    lines.RemoveAt(0);
                }
            }

            if (view == ActivityFilter.Problems && _filter != ActivityFilter.Problems && (!repeated || NewProblems == 0))
            {
                SetNewProblems(NewProblems + 1);
            }
        }

        private void SetNewProblems(int count)
        {
            if (NewProblems != count)
            {
                NewProblems = count;
                NewProblemsChanged?.Invoke();
            }
        }

        private static Rule On(string pattern, string summary, params ActivityFilter[] views)
        {
            return new Rule
            {
                Pattern = new Regex(pattern, RegexOptions.CultureInvariant | RegexOptions.Singleline),
                Summary = summary,
                Views = views,
            };
        }
    }
}
