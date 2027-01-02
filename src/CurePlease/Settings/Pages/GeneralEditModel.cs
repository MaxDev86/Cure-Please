using System;
using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using CurePlease.Core;

namespace CurePlease.Settings.Pages
{
    /// <summary>Edit model for global engine/addon settings and cast-delay validation.</summary>
    public sealed class GeneralEditModel : INotifyPropertyChanged
    {
        private const string InvalidGracePeriod = "Enter a number from 0 to 60 with up to two decimal places.";
        private static readonly Regex GracePeriodPattern =
            new Regex(@"^[0-9]+(?:\.[0-9]{1,2})?$", RegexOptions.CultureInvariant);

        private string _gracePeriodText;
        private string _gracePeriodError;
        private readonly Func<int> _portInUseByApp;
        private readonly int _originalPort;

        /// <param name="settings">The settings being edited.</param>
        /// <param name="portInUseByApp">The port this app is listening on, which is never a conflict; 0 when none.</param>
        public GeneralEditModel(CurePleaseSettings settings, Func<int> portInUseByApp = null)
        {
            Settings = settings;
            _portInUseByApp = portInUseByApp;
            _originalPort = settings.Addon.Port;
            CheckPort();
            _gracePeriodText = settings.General.CastGracePeriodSeconds.ToString("0.##", CultureInfo.InvariantCulture);
        }

        public CurePleaseSettings Settings { get; }
        public GeneralSettings General => Settings.General;
        public AddonSettings Addon => Settings.Addon;

        public event PropertyChangedEventHandler PropertyChanged;

        public string GracePeriodText
        {
            get => _gracePeriodText;
            set
            {
                _gracePeriodText = value;
                ValidateGracePeriod();
                Notify(nameof(GracePeriodText));
            }
        }

        public string GracePeriodError
        {
            get => _gracePeriodError;
            private set
            {
                _gracePeriodError = value;
                Notify(nameof(GracePeriodError));
            }
        }

        public int AddonPort
        {
            get => Settings.Addon.Port;
            set
            {
                Settings.Addon.Port = value;
                CheckPort();
                Notify(nameof(AddonPort));
            }
        }

        /// <summary>Why the port cannot be used; null when it can.</summary>
        public string PortError { get; private set; }

        /// <summary>Confirms that a different port is free; null otherwise.</summary>
        public string PortHint { get; private set; }

        /// <summary>
        /// Checks the port again. False only for a port that was changed to an unusable one: a
        /// conflict on the saved port is shown, but must not stop other settings from being saved.
        /// </summary>
        public bool ValidatePort()
        {
            CheckPort();
            return PortError == null || AddonPort == _originalPort;
        }

        private void CheckPort()
        {
            int port = AddonPort;
            bool ours = port == (_portInUseByApp?.Invoke() ?? 0);
            PortError = ours ? null
                : port == AddonListener.ChatPort
                    ? "Port " + port + " is reserved for the addon's chat messages. Choose a different one."
                : AddonListener.IsPortFree(port) ? null
                : "Port " + port + " is not available. Another program, or another copy of Cure Please, is probably using it."
                    + SuggestPort(port);
            PortHint = ours || PortError != null ? null : "Port " + port + " is free. It is used as soon as you save.";
            Notify(nameof(PortError));
            Notify(nameof(PortHint));
        }

        private static string SuggestPort(int taken)
        {
            for (int port = taken + 1; port <= Math.Min(taken + 20, 65535); port++)
            {
                if (port != AddonListener.ChatPort && AddonListener.IsPortFree(port))
                {
                    return " Port " + port + " is free.";
                }
            }

            return string.Empty;
        }

        public bool ValidateGracePeriod()
        {
            bool valid = TryParseGracePeriod(_gracePeriodText, out double seconds);
            if (valid)
            {
                Settings.General.CastGracePeriodSeconds = seconds;
            }

            GracePeriodError = valid ? null : InvalidGracePeriod;
            return valid;
        }

        public static bool TryParseGracePeriod(string text, out double seconds)
        {
            seconds = 0;
            string trimmed = text?.Trim();
            return !string.IsNullOrEmpty(trimmed)
                && GracePeriodPattern.IsMatch(trimmed)
                && double.TryParse(trimmed, NumberStyles.Number, CultureInfo.InvariantCulture, out seconds)
                && !double.IsNaN(seconds)
                && !double.IsInfinity(seconds)
                && seconds >= 0
                && seconds <= 60;
        }

        private void Notify(string name)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}
