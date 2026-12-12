using System;
using System.Windows;
using System.Windows.Threading;

namespace RoundedTB.ControlCenter
{
    /// <summary>
    /// Keeps the Control Center pill glued to the right of the dock on the main taskbar and opens its flyouts.
    /// Safe to call from any thread; the windows themselves live on the UI thread.
    /// </summary>
    public static class ControlCenterManager
    {
        // Two 40 DIP buttons + 4 DIP padding on each side
        private const double PillWidth = 88;
        private const double GapToDock = 6;

        private static ControlCenterPill pill;
        private static ControlCenterFlyout flyout;
        private static DispatcherTimer glyphTimer;
        private static double currentScale = 1;
        private static uint? currentColour;

        // Pressing the pill activates it, which deactivates an open flyout just before the press reaches the pill.
        // What was open at that moment decides whether the click closes the flyout or switches it.
        private static DateTime flyoutHiddenAt = DateTime.MinValue;
        private static FlyoutMode hiddenMode;
        private static FlyoutMode? openOnPress;

        private static Dispatcher UiDispatcher => Application.Current?.Dispatcher;

        /// <summary>
        /// Called after the dock region of a taskbar was applied. Only the main taskbar gets a Control Center.
        /// </summary>
        public static void Update(Types.Taskbar taskbar, CornerSmoothing.Shape dock, Types.Settings settings)
        {
            if (!IsMainTaskbar(taskbar.TaskbarHwnd))
            {
                return;
            }
            if (!settings.ShowControlCenter || taskbar.TaskbarHidden || taskbar.FullscreenCovered)
            {
                Hide(taskbar.TaskbarHwnd);
                return;
            }

            double scale = taskbar.ScaleFactor;
            Rect pixels = new Rect(
                taskbar.TaskbarRect.Left + dock.X1 + Math.Round(GapToDock * scale),
                taskbar.TaskbarRect.Top + dock.Y0,
                Math.Round(PillWidth * scale),
                dock.Height);
            double radius = Math.Min(dock.Radius, dock.Height / 2.0);
            uint? colour = CornerSmoothing.GetColour(taskbar.TaskbarHwnd);

            UiDispatcher?.BeginInvoke(new Action(() =>
            {
                currentScale = scale;
                currentColour = colour;
                EnsurePill();
                pill.Place(pixels, radius, scale, Theme.Current(colour));
                RefreshGlyph();
            }));
        }

        /// <summary>
        /// The taskbar under the dock changed colour: repaint the pill to match, without moving it.
        /// </summary>
        public static void Recolour(IntPtr taskbarHwnd, uint colour)
        {
            if (!IsMainTaskbar(taskbarHwnd))
            {
                return;
            }
            UiDispatcher?.BeginInvoke(new Action(() =>
            {
                currentColour = colour;
                if (pill != null && pill.IsVisible)
                {
                    Theme.Current(colour).ApplyTo(pill.Resources);
                }
            }));
        }

        /// <summary>
        /// Hides the pill (and any flyout) if the given taskbar is the main one.
        /// </summary>
        public static void Hide(IntPtr taskbarHwnd)
        {
            if (!IsMainTaskbar(taskbarHwnd))
            {
                return;
            }
            HideAll();
        }

        public static void HideAll()
        {
            UiDispatcher?.BeginInvoke(new Action(() =>
            {
                flyout?.HideFlyout();
                pill?.HidePill();
            }));
        }

        /// <summary>
        /// Closes the windows for good (on exit). Must be called on the UI thread.
        /// </summary>
        public static void Shutdown()
        {
            glyphTimer?.Stop();
            ControlCenterFlyout closingFlyout = flyout;
            ControlCenterPill closingPill = pill;
            flyout = null;
            pill = null;
            closingFlyout?.Close();
            closingPill?.Close();
        }

        private static bool IsMainTaskbar(IntPtr hwnd)
        {
            return hwnd != IntPtr.Zero && hwnd == LocalPInvoke.FindWindowExA(IntPtr.Zero, IntPtr.Zero, "Shell_TrayWnd", null);
        }

        private static void EnsurePill()
        {
            if (pill != null)
            {
                return;
            }
            ControlCenterPill created = new ControlCenterPill();
            created.FlyoutRequested += OpenFlyout;
            created.Pressed += () =>
            {
                if (flyout != null && flyout.IsVisible)
                {
                    openOnPress = flyout.Mode; // Deactivated by this press, about to hide
                }
                else
                {
                    openOnPress = (DateTime.UtcNow - flyoutHiddenAt).TotalMilliseconds < 300 ? hiddenMode : (FlyoutMode?)null;
                }
            };
            created.Closed += (s, e) =>
            {
                if (pill == created)
                {
                    pill = null; // Something closed it (e.g. on exit); the next dock update makes a new one
                }
            };
            pill = created;

            if (glyphTimer == null)
            {
                // Keep the speaker glyph in step with volume keys and other apps
                glyphTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                glyphTimer.Tick += (s, e) =>
                {
                    if (pill != null && pill.IsVisible)
                    {
                        RefreshGlyph();
                    }
                };
            }
            glyphTimer.Start();
        }

        private static void EnsureFlyout()
        {
            if (flyout != null)
            {
                return;
            }
            ControlCenterFlyout created = new ControlCenterFlyout();
            created.VolumeStateChanged += RefreshGlyph;
            created.Log += message => (Application.Current?.MainWindow as MainWindow)?.interaction?.AddLog(message);
            created.Hidden += mode =>
            {
                flyoutHiddenAt = DateTime.UtcNow;
                hiddenMode = mode;
            };
            created.Closed += (s, e) =>
            {
                if (flyout == created)
                {
                    flyout = null;
                }
            };
            flyout = created;
        }

        private static void RefreshGlyph()
        {
            try
            {
                pill?.SetMuted(CoreAudio.GetMute(), CoreAudio.GetVolume());
            }
            catch (Exception) { }
        }

        private static void OpenFlyout(FlyoutMode mode, Rect anchor)
        {
            FlyoutMode? wasOpen = openOnPress;
            openOnPress = null;
            EnsureFlyout();

            // A second click on the same button closes it (no press recorded: invoked by keyboard or UI Automation)
            if (wasOpen == mode || (wasOpen == null && flyout.IsVisible && flyout.Mode == mode))
            {
                flyout.HideFlyout();
                return;
            }

            // Opens it, or switches it to the other page
            flyout.ShowMode(mode, anchor, currentScale, Theme.Current(currentColour));
        }
    }
}
