using System;
using System.Windows.Media;
using Microsoft.Win32;

namespace OpenTaskbar.Core
{
    public enum ThemeMode { Auto, Dark, Light }

    /// <summary>
    /// Light / dark appearance for the menu bar, dock and Spotlight. "Auto" follows the Windows
    /// setting used by the taskbar (Settings › Personalization › Colors › Windows mode).
    /// </summary>
    public static class Appearance
    {
        private static bool _light;
        public static bool Light => _light;
        public static event Action Changed;

        /// <summary>Primary text / glyph colour for the current appearance.</summary>
        public static Color Fg => _light ? Color.FromRgb(0x1C, 0x1C, 0x1E) : Colors.White;
        public static SolidColorBrush FgBrush => new(Fg);
        /// <summary>Translucent overlay for hover / pressed highlights.</summary>
        public static SolidColorBrush Overlay(byte alpha) => new(_light ? Color.FromArgb(alpha, 0, 0, 0) : Color.FromArgb(alpha, 255, 255, 255));
        public static Color Secondary => _light ? Color.FromArgb(0x99, 0, 0, 0) : Color.FromArgb(0x99, 255, 255, 255);

        public static void Refresh()
        {
            bool light = AppSettings.Current.Theme switch
            {
                ThemeMode.Light => true,
                ThemeMode.Dark => false,
                _ => SystemLight()
            };
            if (light == _light) return;
            _light = light;
            Changed?.Invoke();
        }

        private static bool SystemLight()
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return k?.GetValue("SystemUsesLightTheme") is int v && v == 1;
            }
            catch { return false; }
        }
    }
}
