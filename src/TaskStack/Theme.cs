using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace TaskStack
{
    /// <summary>Colours that follow the user's Windows theme and accent colour.</summary>
    internal static class Theme
    {
        private const string Personalize = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        public static bool AppsLight => (Registry.GetValue(Personalize, "AppsUseLightTheme", 1) as int? ?? 1) != 0;
        /// <summary>The taskbar can be dark while apps are light, and the flyout belongs to the taskbar.</summary>
        public static bool TaskbarLight => (Registry.GetValue(Personalize, "SystemUsesLightTheme", 0) as int? ?? 0) != 0;

        private static Color Accent()
        {
            if (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM", "AccentColor", null) is int v)
                return Color.FromRgb((byte)v, (byte)(v >> 8), (byte)(v >> 16)); // stored as ABGR
            return Color.FromRgb(0x00, 0x78, 0xD7);
        }

        public static void Apply(FrameworkElement root, bool light)
        {
            var r = root.Resources;
            void Set(string key, Color c) { var b = new SolidColorBrush(c); b.Freeze(); r[key] = b; }
            Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);

            var window = C(light ? "#FFFFFF" : "#202020");
            Set("Bg", window);
            Set("Side", C(light ? "#F1F1F1" : "#181818"));
            Set("Surface", C(light ? "#F1F1F1" : "#2C2C2C"));
            Set("Hover", C(light ? "#E4E4E4" : "#383838"));
            Set("Press", C(light ? "#D6D6D6" : "#454545"));
            Set("Line", C(light ? "#D4D4D4" : "#404040"));
            Set("Edge", C(light ? "#767676" : "#9A9A9A"));
            Set("Text", C(light ? "#1B1B1B" : "#F3F3F3"));
            Set("Muted", C(light ? "#5C5C5C" : "#ABABAB"));
            Set("Strip", C(light ? "#E6E6E6" : "#101010"));

            var accent = Accent();
            Set("Accent", accent);
            Set("OnAccent", Contrast(accent, Colors.White) >= 4.5 ? Colors.White : Colors.Black);
            // Thin marks need to stand out from the background whatever accent the user picked.
            var mark = accent;
            var toward = light ? Colors.Black : Colors.White;
            for (int i = 0; i < 10 && Contrast(mark, window) < 3.5; i++) mark = Mix(mark, toward, 0.15);
            Set("Mark", mark);
        }

        private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
            (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

        internal static double Contrast(Color a, Color b)
        {
            double L(Color c)
            {
                double f(byte v) { var s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
                return 0.2126 * f(c.R) + 0.7152 * f(c.G) + 0.0722 * f(c.B);
            }
            double x = L(a), y = L(b);
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }

        /// <summary>Themes an ordinary window, title bar included, and keeps up when the user switches theme.</summary>
        public static void Follow(Window w)
        {
            void Paint()
            {
                Apply(w, AppsLight);
                var h = new WindowInteropHelper(w).Handle;
                if (h == IntPtr.Zero) return;
                int dark = AppsLight ? 0 : 1;
                // 20 on current Windows 10; 19 before version 2004.
                if (Native.DwmSetWindowAttribute(h, 20, ref dark, 4) != 0) Native.DwmSetWindowAttribute(h, 19, ref dark, 4);
            }
            UserPreferenceChangedEventHandler changed = (s, e) => w.Dispatcher.BeginInvoke((Action)Paint);
            Paint();
            w.SourceInitialized += (s, e) => Paint();
            SystemEvents.UserPreferenceChanged += changed;
            w.Closed += (s, e) => SystemEvents.UserPreferenceChanged -= changed;
        }
    }
}
