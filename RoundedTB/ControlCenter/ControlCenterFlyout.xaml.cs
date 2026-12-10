using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace RoundedTB.ControlCenter
{
    /// <summary>
    /// The card that opens above the Control Center pill: sound output + volume, or paired Bluetooth devices.
    /// One window is reused: it is hidden rather than closed, so focus never has to be handed to another window
    /// while switching between the two.
    /// </summary>
    public partial class ControlCenterFlyout : Window
    {
        public FlyoutMode Mode { get; private set; }
        public event Action VolumeStateChanged;
        public event Action<string> Log;
        public event Action<FlyoutMode> Hidden;

        private Rect anchor;
        private double scale = 1;
        private bool loading;
        private int bluetoothGeneration;

        public ControlCenterFlyout()
        {
            InitializeComponent();
            SourceInitialized += (s, e) =>
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_TOOLWINDOW);
            };
            SizeChanged += (s, e) =>
            {
                if (IsVisible)
                {
                    Reposition();
                }
            };
        }

        /// <summary>
        /// Fills the card for the given mode, then shows it centred above the pill (in physical pixels, clamped to
        /// the monitor) and gives it focus, so a click anywhere else hides it again.
        /// </summary>
        public void ShowMode(FlyoutMode mode, Rect anchorPixels, double scale, Theme theme)
        {
            Mode = mode;
            anchor = anchorPixels;
            this.scale = scale;
            theme.ApplyTo(Resources);
            SoundPanel.Visibility = mode == FlyoutMode.Sound ? Visibility.Visible : Visibility.Collapsed;
            BluetoothPanel.Visibility = mode == FlyoutMode.Bluetooth ? Visibility.Visible : Visibility.Collapsed;

            if (mode == FlyoutMode.Sound)
            {
                LoadSound();
            }
            else
            {
                _ = LoadBluetoothAsync();
            }

            if (new WindowInteropHelper(this).Handle != IntPtr.Zero)
            {
                Reposition(); // Already created: move it before it reappears, not after
            }
            Show();
            Reposition();
            Activate();
        }

        public void HideFlyout()
        {
            if (!IsVisible)
            {
                return;
            }
            Hide();
            Hidden?.Invoke(Mode);
        }

        private void Reposition()
        {
            UpdateLayout();
            int width = (int)Math.Round(ActualWidth * scale);
            int height = (int)Math.Round(ActualHeight * scale);
            System.Drawing.Rectangle monitor = System.Windows.Forms.Screen.FromRectangle(
                new System.Drawing.Rectangle((int)anchor.X, (int)anchor.Y, Math.Max(1, (int)anchor.Width), Math.Max(1, (int)anchor.Height))).Bounds;

            int x = (int)Math.Round(anchor.X + anchor.Width / 2 - width / 2.0);
            x = Math.Max(monitor.Left, Math.Min(x, monitor.Right - width));
            // The window has a 12 DIP transparent margin for the shadow; keep an 8 DIP gap above the pill
            int y = (int)Math.Round(anchor.Y - height + (12 - 8) * scale);
            y = Math.Max(monitor.Top, y);

            // Only move it: showing and activating is left to Show()/Activate(), so WPF's idea of the window stays right
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            SetWindowPos(hwnd, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
        }

        private void Window_Deactivated(object sender, EventArgs e)
        {
            // Hide once the activation change is over. Hiding the active window in the middle of it makes Windows
            // pick yet another window to activate, which then steals focus from the flyout if it reopens right away.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!IsActive)
                {
                    HideFlyout();
                }
            }));
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                HideFlyout();
            }
        }

        private static void OpenSettingsPage(string uri)
        {
            try
            {
                Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
            }
            catch (Exception) { }
        }

        // ------------------------------------------------------------------ sound

        private void LoadSound()
        {
            loading = true;
            try
            {
                float volume = CoreAudio.GetVolume();
                bool muted = CoreAudio.GetMute();
                VolumeSlider.Value = Math.Round(volume * 100);
                UpdateVolumeVisuals(volume, muted);

                OutputList.Children.Clear();
                foreach (AudioOutput output in CoreAudio.GetOutputs())
                {
                    OutputList.Children.Add(CreateOutputRow(output));
                }
            }
            catch (Exception ex)
            {
                Log?.Invoke($"Control Center: couldn't read sound devices: {ex.Message}");
            }
            finally
            {
                loading = false;
            }
        }

        private Button CreateOutputRow(AudioOutput output)
        {
            Grid grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            grid.Children.Add(Glyph(OutputGlyph(output.Name), 0));
            TextBlock name = Text(output.Name, 1);
            name.Margin = new Thickness(12, 0, 8, 0);
            if (output.IsDefault)
            {
                name.FontWeight = FontWeights.SemiBold;
            }
            grid.Children.Add(name);
            if (output.IsDefault)
            {
                TextBlock check = Glyph("\uE73E", 2);
                check.Foreground = (Brush)Resources["CcAccent"];
                grid.Children.Add(check);
            }

            Button row = new Button { Style = (Style)Resources["RowButton"], Content = grid, ToolTip = output.Name };
            row.Click += (s, e) =>
            {
                try
                {
                    CoreAudio.SetDefaultOutput(output.Id);
                }
                catch (Exception ex)
                {
                    Log?.Invoke($"Control Center: couldn't switch output to {output.Name}: {ex.Message}");
                }
                LoadSound();
                VolumeStateChanged?.Invoke();
            };
            return row;
        }

        private static string OutputGlyph(string name)
        {
            string lower = name.ToLowerInvariant();
            if (lower.Contains("headphone") || lower.Contains("headset") || lower.Contains("earbud") || lower.Contains("airpods"))
            {
                return "\uE7F6";
            }
            if (lower.Contains("digital") || lower.Contains("hdmi") || lower.Contains("display") || lower.Contains("nvidia") || lower.Contains("monitor"))
            {
                return "\uE7F4"; // TV / monitor
            }
            return "\uE7F5";
        }

        private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (loading)
            {
                return;
            }
            float volume = (float)(VolumeSlider.Value / 100.0);
            try
            {
                CoreAudio.SetVolume(volume);
                if (volume > 0 && CoreAudio.GetMute())
                {
                    CoreAudio.SetMute(false);
                }
                UpdateVolumeVisuals(volume, CoreAudio.GetMute());
            }
            catch (Exception) { }
            VolumeStateChanged?.Invoke();
        }

        private void MuteButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                bool muted = !CoreAudio.GetMute();
                CoreAudio.SetMute(muted);
                UpdateVolumeVisuals(CoreAudio.GetVolume(), muted);
            }
            catch (Exception) { }
            VolumeStateChanged?.Invoke();
        }

        private void UpdateVolumeVisuals(float volume, bool muted)
        {
            VolumeText.Text = Math.Round(volume * 100).ToString();
            MuteGlyph.Text = muted || volume <= 0.001f ? "\uE74F" : volume < 0.34f ? "\uE993" : volume < 0.67f ? "\uE994" : "\uE995";
            MuteButton.ToolTip = muted ? "Unmute" : "Mute";
        }

        private void SoundSettings_Click(object sender, RoutedEventArgs e)
        {
            HideFlyout();
            OpenSettingsPage("ms-settings:sound");
        }

        // ------------------------------------------------------------------ Bluetooth

        private async Task LoadBluetoothAsync(string status = null)
        {
            // Only the newest load may fill the list (the flyout can be reopened while an older one is still running)
            int generation = ++bluetoothGeneration;
            BluetoothStatus.Text = status ?? "Loading…";
            BluetoothStatus.Visibility = Visibility.Visible;

            Windows.Devices.Radios.Radio radio = await BluetoothService.GetRadioAsync();
            if (generation != bluetoothGeneration)
            {
                return;
            }
            RadioToggle.Visibility = radio == null ? Visibility.Collapsed : Visibility.Visible;
            bool radioOn = radio == null || radio.State == Windows.Devices.Radios.RadioState.On;
            RadioToggle.IsChecked = radioOn;

            if (!radioOn)
            {
                DeviceList.Children.Clear();
                BluetoothStatus.Text = "Bluetooth is off.";
                return;
            }

            List<PairedBluetoothDevice> devices = await BluetoothService.GetPairedDevicesAsync();
            if (generation != bluetoothGeneration)
            {
                return;
            }
            DeviceList.Children.Clear();
            foreach (PairedBluetoothDevice device in devices)
            {
                DeviceList.Children.Add(CreateDeviceRow(device));
            }

            if (status != null)
            {
                BluetoothStatus.Text = status;
            }
            else if (devices.Count == 0)
            {
                BluetoothStatus.Text = "No paired devices.";
            }
            else
            {
                BluetoothStatus.Visibility = Visibility.Collapsed;
            }
        }

        private FrameworkElement CreateDeviceRow(PairedBluetoothDevice device)
        {
            Grid grid = new Grid { Margin = new Thickness(8, 6, 8, 6) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock icon = Glyph(device.Glyph, 0);
            if (device.IsConnected)
            {
                icon.Foreground = (Brush)Resources["CcAccent"];
            }
            grid.Children.Add(icon);

            StackPanel texts = new StackPanel { Margin = new Thickness(12, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(texts, 1);
            TextBlock name = Text(device.Name, -1);
            name.ToolTip = device.Name;
            texts.Children.Add(name);
            TextBlock state = Text(device.IsConnected ? "Connected" : "Not connected", -1);
            state.FontSize = 11;
            state.Foreground = (Brush)Resources["CcSecondary"];
            texts.Children.Add(state);
            grid.Children.Add(texts);

            if (device.CanToggleAudio)
            {
                Button action = new Button
                {
                    Style = (Style)Resources["ActionButton"],
                    Content = device.IsConnected ? "Disconnect" : "Connect",
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(action, 2);
                action.Click += async (s, e) => await ToggleAudioAsync(device, action, state);
                grid.Children.Add(action);
            }
            return grid;
        }

        private async Task ToggleAudioAsync(PairedBluetoothDevice device, Button action, TextBlock state)
        {
            bool connect = !device.IsConnected;
            action.IsEnabled = false;
            state.Text = connect ? "Connecting…" : "Disconnecting…";

            bool accepted;
            try
            {
                accepted = await Task.Run(() => CoreAudio.SetBluetoothAudioConnected(device.Address, device.Name, connect));
            }
            catch (Exception ex)
            {
                lock (CoreAudio.Diagnostics)
                {
                    CoreAudio.Diagnostics.Add($"{device.Name}: {ex.GetType().Name} {ex.Message}");
                }
                accepted = false;
            }
            if (!accepted)
            {
                string details;
                lock (CoreAudio.Diagnostics)
                {
                    details = string.Join("\n", CoreAudio.Diagnostics.TakeLast(10));
                }
                Log?.Invoke($"Control Center: {(connect ? "connect" : "disconnect")} {device.Name} failed:\n{details}");
                await LoadBluetoothAsync($"Couldn't {(connect ? "connect" : "disconnect")} {device.Name}. Make sure it's on and in range.");
                return;
            }

            // Bluetooth takes a few seconds to (dis)connect; poll until the state flips
            for (int attempt = 0; attempt < 10; attempt++)
            {
                await Task.Delay(1000);
                if (!IsVisible || Mode != FlyoutMode.Bluetooth)
                {
                    return;
                }
                List<PairedBluetoothDevice> devices = await BluetoothService.GetPairedDevicesAsync();
                PairedBluetoothDevice now = devices.FirstOrDefault(d => d.Id == device.Id);
                if (now != null && now.IsConnected == connect)
                {
                    break;
                }
            }
            if (IsVisible && Mode == FlyoutMode.Bluetooth)
            {
                await LoadBluetoothAsync();
            }
        }

        private async void RadioToggle_Click(object sender, RoutedEventArgs e)
        {
            bool on = RadioToggle.IsChecked == true;
            RadioToggle.IsEnabled = false;
            bool ok = await BluetoothService.SetRadioAsync(on);
            RadioToggle.IsEnabled = true;
            await LoadBluetoothAsync(ok ? null : "Windows didn't allow RoundedTB to change the Bluetooth radio. Use Bluetooth settings instead.");
        }

        private void BluetoothSettings_Click(object sender, RoutedEventArgs e)
        {
            HideFlyout();
            OpenSettingsPage("ms-settings:bluetooth");
        }

        // ------------------------------------------------------------------ helpers

        private TextBlock Glyph(string glyph, int column)
        {
            TextBlock block = new TextBlock { Text = glyph, Style = (Style)Resources["Glyph"] };
            if (column >= 0)
            {
                Grid.SetColumn(block, column);
            }
            return block;
        }

        private TextBlock Text(string text, int column)
        {
            TextBlock block = new TextBlock { Text = text, Style = (Style)Resources["Text"] };
            if (column >= 0)
            {
                Grid.SetColumn(block, column);
            }
            return block;
        }

        private const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x00000080;
        private const uint SWP_NOSIZE = 0x1, SWP_NOACTIVATE = 0x10;
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    }
}
