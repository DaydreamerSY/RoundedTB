using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace RoundedTB.ControlCenter
{
    /// <summary>
    /// The small pill next to the dock with the sound and Bluetooth buttons.
    /// </summary>
    /// <remarks>
    /// The pill is activated by clicks on purpose: Windows only lets a process bring a window (the flyout) to the
    /// foreground when it received the click, and clicks on WS_EX_NOACTIVATE windows don't count.
    /// </remarks>
    public partial class ControlCenterPill : Window
    {
        public event Action<FlyoutMode, Rect> FlyoutRequested;
        public event Action Pressed;

        private Rect lastPixels = Rect.Empty;

        public ControlCenterPill()
        {
            InitializeComponent();
            SourceInitialized += (s, e) =>
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_TOOLWINDOW);
            };
            PreviewMouseLeftButtonDown += (s, e) => Pressed?.Invoke();
        }

        /// <summary>
        /// Moves/resizes the pill in physical pixels and matches the dock's colour and roundness.
        /// </summary>
        public void Place(Rect pixels, double cornerRadiusPixels, double scale, Theme theme)
        {
            theme.ApplyTo(Resources);
            PillBorder.CornerRadius = new CornerRadius(cornerRadiusPixels / scale);

            if (!IsVisible)
            {
                Show();
            }

            lastPixels = pixels;
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            // Compare with where the window really is: on a DPI change Windows resizes it by itself
            bool placed = GetWindowRect(hwnd, out RECT r)
                && r.Left == (int)pixels.X && r.Top == (int)pixels.Y
                && r.Right - r.Left == (int)pixels.Width && r.Bottom - r.Top == (int)pixels.Height;
            // Also re-asserts topmost: something else topmost (e.g. the taskbar being clicked) may have been raised above us
            SetWindowPos(hwnd, HWND_TOPMOST, (int)pixels.X, (int)pixels.Y, (int)pixels.Width, (int)pixels.Height,
                SWP_NOACTIVATE | (placed ? SWP_NOMOVE | SWP_NOSIZE : 0));
        }

        public void HidePill()
        {
            lastPixels = Rect.Empty;
            Hide();
        }

        public void SetMuted(bool muted, float volume)
        {
            // Speaker glyphs: muted, 0-33 %, 34-66 %, 67-100 %
            SoundGlyph.Text = muted || volume <= 0.001f ? "\uE74F" : volume < 0.34f ? "\uE993" : volume < 0.67f ? "\uE994" : "\uE995";
        }

        private void SoundButton_Click(object sender, RoutedEventArgs e)
        {
            FlyoutRequested?.Invoke(FlyoutMode.Sound, lastPixels);
        }

        private void BluetoothButton_Click(object sender, RoutedEventArgs e)
        {
            FlyoutRequested?.Invoke(FlyoutMode.Bluetooth, lastPixels);
        }

        private const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x00000080;
        private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    }
}
