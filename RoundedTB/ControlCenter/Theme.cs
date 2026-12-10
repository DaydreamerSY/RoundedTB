using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace RoundedTB.ControlCenter
{
    public enum FlyoutMode
    {
        Sound,
        Bluetooth
    }

    /// <summary>
    /// Colours for the Control Center, following the taskbar's (system) theme and accent colour.
    /// </summary>
    public class Theme
    {
        public bool IsLight;
        public Color Pill;
        public Color Accent;

        public static Theme Current(uint? taskbarColour)
        {
            bool light = ReadDword(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) == 1;
            Color pill = taskbarColour.HasValue
                ? Color.FromRgb((byte)(taskbarColour.Value >> 16), (byte)(taskbarColour.Value >> 8), (byte)taskbarColour.Value)
                : light ? Color.FromRgb(0xEE, 0xEE, 0xEE) : Color.FromRgb(0x1C, 0x1C, 0x1C);

            // DWM stores the accent as 0xAABBGGRR
            uint abgr = (uint)ReadDword(@"Software\Microsoft\Windows\DWM", "AccentColor", unchecked((int)0xFFC06700));
            Color accent = Color.FromRgb((byte)abgr, (byte)(abgr >> 8), (byte)(abgr >> 16));

            return new Theme { IsLight = light, Pill = pill, Accent = accent };
        }

        public void ApplyTo(ResourceDictionary resources)
        {
            Color foreground = IsLight ? Color.FromRgb(0x1A, 0x1A, 0x1A) : Colors.White;
            resources["CcForeground"] = Frozen(foreground);
            resources["CcSecondary"] = Frozen(Color.FromArgb(0x99, foreground.R, foreground.G, foreground.B));
            resources["CcPill"] = Frozen(Pill);
            resources["CcHover"] = Frozen(IsLight ? Color.FromArgb(0x14, 0, 0, 0) : Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
            resources["CcPressed"] = Frozen(IsLight ? Color.FromArgb(0x24, 0, 0, 0) : Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
            resources["CcFlyout"] = Frozen(IsLight ? Color.FromRgb(0xF3, 0xF3, 0xF3) : Color.FromRgb(0x2B, 0x2B, 0x2B));
            resources["CcBorder"] = Frozen(IsLight ? Color.FromArgb(0x24, 0, 0, 0) : Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
            resources["CcAccent"] = Frozen(Accent);
            resources["CcOnAccent"] = Frozen(Luminance(Accent) > 0.55 ? Colors.Black : Colors.White);
        }

        private static double Luminance(Color c)
        {
            return (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;
        }

        private static SolidColorBrush Frozen(Color colour)
        {
            SolidColorBrush brush = new SolidColorBrush(colour);
            brush.Freeze();
            return brush;
        }

        private static int ReadDword(string path, string name, int fallback)
        {
            try
            {
                using RegistryKey key = Registry.CurrentUser.OpenSubKey(path);
                return key?.GetValue(name) is int value ? value : fallback;
            }
            catch (Exception)
            {
                return fallback;
            }
        }
    }
}
