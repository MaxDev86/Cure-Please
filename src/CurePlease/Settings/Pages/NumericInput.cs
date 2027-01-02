using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace CurePlease.Settings.Pages
{
    /// <summary>Raw-text range validation for numeric settings bindings.</summary>
    public sealed class NumericValidationRule : ValidationRule
    {
        public double Minimum { get; set; }
        public double Maximum { get; set; }
        public bool WholeNumber { get; set; }

        public string RangeDescription => (WholeNumber ? "Whole number" : "Number")
            + " from " + Format(Minimum) + " to " + Format(Maximum) + ".";

        public NumericValidationRule()
        {
            ValidationStep = ValidationStep.RawProposedValue;
        }

        public override ValidationResult Validate(object value, CultureInfo cultureInfo)
        {
            string text = Convert.ToString(value, cultureInfo)?.Trim();
            if (string.IsNullOrEmpty(text)
                || !TryParseDecimal(text, cultureInfo, out decimal number))
            {
                return new ValidationResult(false, "Enter " + RangeDescription.ToLowerInvariant());
            }

            if (WholeNumber && decimal.Truncate(number) != number
                || number < (decimal)Minimum || number > (decimal)Maximum)
            {
                return new ValidationResult(false, "Enter " + RangeDescription.ToLowerInvariant());
            }

            return ValidationResult.ValidResult;
        }

        private static bool TryParseDecimal(string text, CultureInfo culture, out decimal number)
        {
            const NumberStyles Styles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
            return decimal.TryParse(text, Styles, culture ?? CultureInfo.CurrentCulture, out number)
                || decimal.TryParse(text, Styles, CultureInfo.InvariantCulture, out number);
        }

        private static string Format(double value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Applies the settings migration ranges to numeric controls before values reach the profile.</summary>
    public static class NumericInput
    {
        private sealed class NumericRange
        {
            public double Minimum;
            public double Maximum;
            public bool WholeNumber;

            public NumericRange(double minimum, double maximum, bool wholeNumber = true)
            {
                Minimum = minimum;
                Maximum = maximum;
                WholeNumber = wholeNumber;
            }
        }

        private static readonly IReadOnlyDictionary<string, NumericRange> Ranges =
            new Dictionary<string, NumericRange>(StringComparer.Ordinal)
            {
                ["General.TickIntervalMs"] = new NumericRange(50, 10000),
                ["AddonPort"] = new NumericRange(1024, 65535),
                ["General.FollowDistance"] = new NumericRange(1, 50, false),
                ["Settings.Debuffs.GroupRemovalMinCount"] = new NumericRange(0, 6),
                ["ConvertMpBelowPercent"] = new NumericRange(0, 100),
                ["ConvertMinimumHp"] = new NumericRange(0, 9999),
                ["Settings.Buffs.MpReservePercent"] = new NumericRange(0, 100),
                ["Settings.Cures.SeriousHpPercent"] = new NumericRange(0, 100),
                ["SublimationMpDeficit"] = new NumericRange(0, 99999),
                ["RaptureCureHpBelowPercent"] = new NumericRange(0, 100),
                ["RaptureMinimumHpLoss"] = new NumericRange(0, 999999),
                ["RaptureReserveCharges"] = new NumericRange(0, 5),
                ["DevotionMpBelow"] = new NumericRange(0, 99999),
                ["Settings.BaseDurationSeconds"] = new NumericRange(1, 3600, false),
                ["Settings.RefreshMarginSeconds"] = new NumericRange(0, 3600, false),
                ["Settings.SongRangeYalms"] = new NumericRange(0, 21, false),
                ["EnmityRefreshSeconds"] = new NumericRange(0, 3600),
                ["RadialArcanaMpBelow"] = new NumericRange(0, 99999),
                ["Settings.Cures.CurePercentage"] = new NumericRange(0, 100),
                ["Settings.Cures.PriorityCurePercentage"] = new NumericRange(0, 100),
                ["Settings.Cures.MonitoredCurePercentage"] = new NumericRange(0, 100),
                ["Settings.Cures.DivineSealHpBelowPercent"] = new NumericRange(0, 100),
                ["Settings.Cures.IntentEmergencyHpPercent"] = new NumericRange(0, 100),
                ["Settings.Cures.PlSafetyHpPercent"] = new NumericRange(0, 100),
                ["Settings.Curaga.CurePercentage"] = new NumericRange(0, 100),
                ["Settings.Curaga.RequiredMembers"] = new NumericRange(1, 6),
                ["Settings.MonitoredWeight"] = new NumericRange(0, 10000, false),
                ["Settings.HighPriorityWeight"] = new NumericRange(0, 10000, false),
                ["MinimumHpLoss"] = new NumericRange(0, 999999),
                ["Score"] = new NumericRange(0, 10000, false),
                ["DurationMinutes"] = new NumericRange(0.1, 1440, false),
            };

        public static void Apply(DependencyObject root)
        {
            if (root == null)
            {
                return;
            }

            if (root is TextBox textBox)
            {
                Binding original = BindingOperations.GetBinding(textBox, TextBox.TextProperty);
                Binding binding = PrepareBinding(original, out NumericValidationRule rule);
                if (binding != null)
                {
                    BindingOperations.SetBinding(textBox, TextBox.TextProperty, binding);
                    if (textBox.ToolTip == null || textBox.ToolTip is string)
                    {
                        string existing = textBox.ToolTip as string;
                        textBox.ToolTip = (string.IsNullOrEmpty(existing) ? string.Empty : existing + Environment.NewLine)
                            + "Allowed range: " + rule.RangeDescription;
                    }
                }
            }

            if (root is DataGrid grid)
            {
                foreach (DataGridColumn column in grid.Columns)
                {
                    if (column is DataGridTextColumn textColumn && textColumn.Binding is Binding original)
                    {
                        Binding binding = PrepareBinding(original, out NumericValidationRule rule);
                        if (binding != null)
                        {
                            textColumn.Binding = binding;
                            ToolTipService.SetToolTip(column, "Allowed range: " + rule.RangeDescription);
                        }
                    }
                }
            }

            foreach (DependencyObject child in Children(root))
            {
                Apply(child);
            }
        }

        /// <summary>
        /// The controls directly below this one, including those in a closed Advanced section or on
        /// a page that is not laid out yet, which the visual tree alone leaves out.
        /// </summary>
        internal static IEnumerable<DependencyObject> Children(DependencyObject root)
        {
            int count = root is Expander ? 0 : VisualTreeHelper.GetChildrenCount(root);
            if (count == 0 && root is ContentControl { Content: Visual content })
            {
                yield return content;
            }

            for (int i = 0; i < count; i++)
            {
                yield return VisualTreeHelper.GetChild(root, i);
            }
        }

        /// <summary>The first control below (or at) <paramref name="root"/> that matches; null when none does.</summary>
        public static DependencyObject Find(DependencyObject root, Predicate<DependencyObject> match)
        {
            if (root == null || match(root))
            {
                return root;
            }

            foreach (DependencyObject child in Children(root))
            {
                DependencyObject found = Find(child, match);
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        private static Binding PrepareBinding(Binding original, out NumericValidationRule rule)
        {
            rule = null;
            string path = original?.Path?.Path;
            if (path == null || !Ranges.TryGetValue(path, out NumericRange range)
                || original.ValidationRules.OfType<NumericValidationRule>().Any())
            {
                return null;
            }

            // Active WPF bindings are sealed. Copy the binding and add validation
            // before replacing it; mutating Binding.ValidationRules after use throws.
            var binding = new Binding(path)
            {
                Mode = original.Mode,
                UpdateSourceTrigger = original.UpdateSourceTrigger,
                Converter = original.Converter,
                ConverterParameter = original.ConverterParameter,
                ConverterCulture = original.ConverterCulture,
                StringFormat = original.StringFormat,
                FallbackValue = original.FallbackValue,
                TargetNullValue = original.TargetNullValue,
                Delay = original.Delay,
                IsAsync = original.IsAsync,
                BindsDirectlyToSource = original.BindsDirectlyToSource,
                NotifyOnSourceUpdated = original.NotifyOnSourceUpdated,
                NotifyOnTargetUpdated = original.NotifyOnTargetUpdated,
                ValidatesOnDataErrors = original.ValidatesOnDataErrors,
                ValidatesOnNotifyDataErrors = original.ValidatesOnNotifyDataErrors,
                UpdateSourceExceptionFilter = original.UpdateSourceExceptionFilter,
                ValidatesOnExceptions = true,
                NotifyOnValidationError = true,
            };
            if (original.Source != null)
            {
                binding.Source = original.Source;
            }
            if (original.RelativeSource != null)
            {
                binding.RelativeSource = original.RelativeSource;
            }
            if (!string.IsNullOrEmpty(original.ElementName))
            {
                binding.ElementName = original.ElementName;
            }
            foreach (ValidationRule existing in original.ValidationRules)
            {
                binding.ValidationRules.Add(existing);
            }

            rule = new NumericValidationRule
            {
                Minimum = range.Minimum,
                Maximum = range.Maximum,
                WholeNumber = range.WholeNumber,
            };
            binding.ValidationRules.Add(rule);
            return binding;
        }
    }
}
