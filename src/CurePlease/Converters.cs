using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace CurePlease
{
    /// <summary>
    /// Maps a 0..100 percent value to a bar brush. ConverterParameter "hp" (the
    /// default) uses the legacy Cure Please HP thresholds (&gt;=75 green, &gt;50
    /// yellow, &gt;25 orange, otherwise red); "mp" is a flat blue.
    /// </summary>
    public sealed class PercentBarBrushConverter : IValueConverter
    {
        // Muted so the white numbers on top stay readable.
        private static readonly Brush HpHigh = Freeze(0x59, 0x88, 0x75);
        private static readonly Brush HpMid = Freeze(0x93, 0x82, 0x5E);
        private static readonly Brush HpLow = Freeze(0x98, 0x6E, 0x4F);
        private static readonly Brush HpCritical = Freeze(0xA0, 0x5A, 0x5E);
        private static readonly Brush Mp = Freeze(0x51, 0x72, 0x9A);

        private static Brush Freeze(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        /// <summary>Converts a 0..100 percent to the matching bar brush.</summary>
        /// <param name="value">The percent value (any numeric type).</param>
        /// <param name="targetType">Ignored.</param>
        /// <param name="parameter">"hp" (default) or "mp".</param>
        /// <param name="culture">Culture for numeric conversion.</param>
        /// <returns>The brush for the bar fill.</returns>
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (parameter is string kind && kind.Equals("mp", StringComparison.OrdinalIgnoreCase))
            {
                return Mp;
            }

            double pct = 0;
            try { pct = System.Convert.ToDouble(value, culture); }
            catch (FormatException) { return Binding.DoNothing; }
            catch (InvalidCastException) { return Binding.DoNothing; }
            catch (OverflowException) { return Binding.DoNothing; }

            if (pct >= 75)
            {
                return HpHigh;
            }
            if (pct > 50)
            {
                return HpMid;
            }
            if (pct > 25)
            {
                return HpLow;
            }
            return HpCritical;
        }

        /// <summary>Not supported (one-way converter).</summary>
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
