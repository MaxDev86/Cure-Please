using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace CurePlease.Settings.Pages
{
    /// <summary>
    /// Slider from 0 to 100 that edits the number in a text box. The text box stays bound to the
    /// setting and keeps its validation; text that is not a whole percentage leaves the slider alone.
    /// </summary>
    public sealed class PercentSlider : Slider
    {
        public static readonly DependencyProperty InputProperty = DependencyProperty.Register(
            nameof(Input), typeof(TextBox), typeof(PercentSlider), new PropertyMetadata(null, OnInputChanged));

        private bool _syncing;

        public PercentSlider()
        {
            SetResourceReference(StyleProperty, typeof(Slider));
            Minimum = 0;
            Maximum = 100;
            SmallChange = 1;
            LargeChange = 5;
            TickFrequency = 1;
            IsSnapToTickEnabled = true;
            IsMoveToPointEnabled = true;
            Width = 200;
            VerticalAlignment = VerticalAlignment.Center;
        }

        public TextBox Input
        {
            get => (TextBox)GetValue(InputProperty);
            set => SetValue(InputProperty, value);
        }

        protected override void OnValueChanged(double oldValue, double newValue)
        {
            base.OnValueChanged(oldValue, newValue);
            if (_syncing || Input == null)
            {
                return;
            }

            _syncing = true;
            try
            {
                // Keeps the text box's binding, which a plain assignment could replace.
                Input.SetCurrentValue(TextBox.TextProperty,
                    Math.Round(newValue).ToString(CultureInfo.InvariantCulture));
            }
            finally
            {
                _syncing = false;
            }
        }

        private static void OnInputChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var slider = (PercentSlider)d;
            if (e.OldValue is TextBox old)
            {
                old.TextChanged -= slider.InputTextChanged;
            }

            if (e.NewValue is TextBox input)
            {
                input.TextChanged += slider.InputTextChanged;
                slider.ReadInput();
            }
        }

        private void InputTextChanged(object sender, TextChangedEventArgs e)
        {
            ReadInput();
        }

        private void ReadInput()
        {
            if (_syncing || !int.TryParse(Input.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int percent)
                || percent < Minimum || percent > Maximum)
            {
                return;
            }

            _syncing = true;
            try
            {
                Value = percent;
            }
            finally
            {
                _syncing = false;
            }
        }
    }
}
