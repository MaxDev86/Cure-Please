using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;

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

        public GeneralEditModel(CurePleaseSettings settings)
        {
            Settings = settings;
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
