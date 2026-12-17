using Microsoft.Win32;
using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace RoundedTB
{
    /// <summary>
    /// Helpers for RoundedTB's tray icon. The icon itself belongs to WPF-UI (the settings window's title bar).
    /// </summary>
    internal static class TrayIcon
    {
        // WPF-UI adds the icon with id 1 each time it creates it (ResetIcon makes a new one), so the shell keeps a single
        // settings entry for it per exe path
        private const int Uid = 1;

        public enum Promotion { NotFound, AlreadyDecided, Promoted }

        public static bool TaskbarIsLight()
        {
            try
            {
                using RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return key?.GetValue("SystemUsesLightTheme") is int value && value == 1;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// The size the taskbar draws tray icons at, in pixels: 16 at 100% scaling, 24 at 150%... 0 while there's no taskbar.
        /// </summary>
        public static int Size()
        {
            IntPtr taskbar = LocalPInvoke.FindWindow("Shell_TrayWnd", null);
            if (taskbar == IntPtr.Zero)
            {
                return 0;
            }
            int dpi = LocalPInvoke.GetDpiForWindow(taskbar);
            return GetSystemMetricsForDpi(SM_CXSMICON, dpi > 0 ? (uint)dpi : 96);
        }

        /// <summary>
        /// The image to give WPF-UI for the tray icon. WPF-UI only turns a BitmapFrame that came out of a decoder into an
        /// icon, and it takes that decoder's first frame. Any other image (a BitmapImage, for one) gives an empty icon. So the
        /// .ico frame that suits the tray is put in a PNG of its own.
        /// </summary>
        public static BitmapFrame Image(bool light, int size)
        {
            Uri uri = new(light ? "pack://application:,,,/res/traylight.ico" : "pack://application:,,,/res/traydark.ico");
            using Stream stream = System.Windows.Application.GetResourceStream(uri).Stream;
            IconBitmapDecoder ico = new(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);

            // The smallest frame at least as big as the tray draws it: shrinking looks better than enlarging
            BitmapFrame frame = ico.Frames.Where(f => f.PixelWidth >= size).OrderBy(f => f.PixelWidth).FirstOrDefault()
                ?? ico.Frames.OrderByDescending(f => f.PixelWidth).First();

            PngBitmapEncoder encoder = new();
            encoder.Frames.Add(BitmapFrame.Create((BitmapSource)frame));
            MemoryStream png = new();
            encoder.Save(png);
            png.Position = 0;
            return BitmapFrame.Create(png, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        }

        /// <summary>
        /// Windows 11 puts new tray icons behind the ^ button, where RoundedTB's was easy to miss. Shows it on the taskbar,
        /// unless the user has chosen either way in Settings > Personalisation > Taskbar > Other system tray icons.
        /// </summary>
        public static Promotion Promote()
        {
            try
            {
                string exe = Environment.ProcessPath;
                using RegistryKey icons = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
                if (icons == null || exe == null)
                {
                    return Promotion.NotFound;
                }
                foreach (string name in icons.GetSubKeyNames())
                {
                    using RegistryKey icon = icons.OpenSubKey(name, true);
                    if (icon == null
                        || !string.Equals(icon.GetValue("ExecutablePath") as string, exe, StringComparison.OrdinalIgnoreCase)
                        || !(icon.GetValue("UID") is int uid && uid == Uid))
                    {
                        continue;
                    }
                    if (icon.GetValue("IsPromoted") != null)
                    {
                        return Promotion.AlreadyDecided;
                    }
                    icon.SetValue("IsPromoted", 1, RegistryValueKind.DWord);
                    return Promotion.Promoted;
                }
            }
            catch (Exception)
            {
            }
            return Promotion.NotFound;
        }

        /// <summary>
        /// Explorer broadcasts this message when it starts again (after a crash or a restart), and every tray icon has to be
        /// added again. Returns the message's id.
        /// </summary>
        public static int ListenForTaskbarCreated(IntPtr hwnd)
        {
            int message = LocalPInvoke.RegisterWindowMessage("TaskbarCreated");
            if (message != 0)
            {
                ChangeWindowMessageFilterEx(hwnd, (uint)message, MSGFLT_ALLOW, IntPtr.Zero); // Gets through if RoundedTB runs as admin
            }
            return message;
        }

        private const int SM_CXSMICON = 49;
        private const uint MSGFLT_ALLOW = 1;

        [DllImport("user32.dll")]
        private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, uint message, uint action, IntPtr pChangeFilterStruct);
    }
}
