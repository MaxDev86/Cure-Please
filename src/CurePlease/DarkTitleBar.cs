using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace CurePlease
{
    /// <summary>Asks Windows to draw the title bar of every app window dark, to match the theme.</summary>
    internal static class DarkTitleBar
    {
        private const int UseImmersiveDarkMode = 20; // DWMWA_USE_IMMERSIVE_DARK_MODE

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        /// <summary>Call once at startup; applies to every window opened afterwards.</summary>
        public static void ApplyToAllWindows()
        {
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                new RoutedEventHandler((sender, e) => Apply((Window)sender)));
        }

        private static void Apply(Window window)
        {
            int enabled = 1;

            // Older Windows versions return an error and keep the light title bar.
            DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, UseImmersiveDarkMode, ref enabled, sizeof(int));
        }
    }
}
