using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace RoundedTB
{
    public class Background
    {
        // Just have a reference point for the Dispatcher
        public MainWindow mw;
        bool redrawOverride = false;
        int infrequentCount = 0;
        int colourCheckCount = 0;

        // How long a new tray size has to stay the same before the region follows it. Pressing the "^" (hidden
        // icons) button plays a short grow animation on it, which used to rebuild the region twice and make the
        // right-hand side of the taskbar jump.
        const int TraySettleMilliseconds = 350;

        // Watched by MainWindow: if the loop stops ticking, the log says which step it got stuck in
        static long heartbeatTicks = DateTime.UtcNow.Ticks;
        static volatile string step = "starting";
        public static string Step => step;
        public static double SecondsSinceHeartbeat => (DateTime.UtcNow.Ticks - System.Threading.Interlocked.Read(ref heartbeatTicks)) / (double)TimeSpan.TicksPerSecond;

        static void Beat(string currentStep)
        {
            step = currentStep;
            System.Threading.Interlocked.Exchange(ref heartbeatTicks, DateTime.UtcNow.Ticks);
        }

        string lastError;
        DateTime lastErrorLogged = DateTime.MinValue;

        void LogLoopError(Exception ex)
        {
            // The same error on every pass would flood the log; repeat it at most once a minute
            string key = ex.GetType().FullName + ex.Message;
            if (key == lastError && (DateTime.UtcNow - lastErrorLogged).TotalSeconds < 60)
            {
                return;
            }
            lastError = key;
            lastErrorLogged = DateTime.UtcNow;
            mw.interaction.AddLog($"Background loop error while {step}; carrying on:\n{ex}");
        }

        static bool SameRect(LocalPInvoke.RECT a, LocalPInvoke.RECT b)
        {
            return a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;
        }

        public Background()
        {
            mw = (MainWindow)Application.Current.MainWindow;
        }


        // Main method for the BackgroundWorker - runs indefinitely
        public void DoWork(object sender, DoWorkEventArgs e)
        {
            mw.interaction.AddLog("in bw");
            BackgroundWorker worker = sender as BackgroundWorker;
            while (true)
            {
                try
                {
                    if (worker.CancellationPending == true)
                    {
                        mw.interaction.AddLog("cancelling");
                        e.Cancel = true;
                        break;
                    }

                    // Primary loop for the running process
                    else
                    {
                        // Section for running less important things without requiring an additional thread
                        Beat("checking for a settings request");
                        infrequentCount++;
                        if (infrequentCount == 10)
                        {
                            // Check to see if settings need to be shown
                            List<IntPtr> windowList = Interaction.GetTopLevelWindows();
                            foreach (IntPtr hwnd in windowList)
                            {
                                StringBuilder windowClass = new StringBuilder(1024);
                                StringBuilder windowTitle = new StringBuilder(1024);
                                try
                                {
                                    LocalPInvoke.GetClassName(hwnd, windowClass, 1024);
                                    LocalPInvoke.InternalGetWindowText(hwnd, windowTitle, 1024);

                                    if (windowClass.ToString().Contains("HwndWrapper[RoundedTB.exe") && windowTitle.ToString() == "RoundedTB_SettingsRequest")
                                    {
                                        mw.Dispatcher.BeginInvoke(() =>
                                        {
                                            if (mw.Visibility != Visibility.Visible)
                                            {
                                                mw.ShowMenuItem_Click(null, null);
                                            }
                                        });
                                        LocalPInvoke.SetWindowText(hwnd, "RoundedTB");
                                    }
                                }
                                catch (Exception) { }
                            }

                            // Update tray icon (without waiting for the UI thread)
                            mw.Dispatcher.BeginInvoke(() =>
                            {
                                try
                                {
                                    mw.TrayIconCheck();

                                }
                                catch (Exception)
                                {

                                }
                            });

                            infrequentCount = 0;
                        }

                        // Every ~2 seconds, check whether the taskbar colour under the anti-aliased corners has changed
                        bool checkColours = ++colourCheckCount >= 20;
                        if (checkColours)
                        {
                            colourCheckCount = 0;
                        }

                        // Check if the taskbar is centred, and if it is, directly update the settings; using an interim bool to avoid delaying because I'm lazy
                        Beat("reading the taskbar alignment");
                        bool isCentred = Taskbar.CheckIfCentred();
                        mw.activeSettings.IsCentred = isCentred;

                        // Work with static values to avoid some null reference exceptions
                        List<Types.Taskbar> taskbars = mw.taskbarDetails;
                        Types.Settings settings = mw.activeSettings;

                        // If the number of taskbars has changed, regenerate taskbar information
                        Beat("looking for taskbars");
                        if (taskbars == null || taskbars.Count == 0 || Taskbar.TaskbarCountOrHandleChanged(taskbars.Count, taskbars[0].TaskbarHwnd))
                        {
                            // Forcefully reset taskbars if the taskbar count or main taskbar handle has changed
                            taskbars = Taskbar.GenerateTaskbarInfo();
                            Debug.WriteLine("Regenerating taskbar info");
                        }

                        for (int current = 0; current < taskbars.Count; current++)
                        {
                            // On Windows 11 22H2+ secondary taskbars may have no Win32 app list at all; UIA provides the rects instead
                            if (taskbars[current].TaskbarHwnd == IntPtr.Zero || (taskbars[current].AppListHwnd == IntPtr.Zero && !taskbars[current].UsesModernLayout))
                            {
                                taskbars = Taskbar.GenerateTaskbarInfo();
                                Debug.WriteLine("Regenerating taskbar info due to a missing handle");
                                break;
                            }
                            // Get the latest quick details of this taskbar
                            Beat($"reading the layout of taskbar {current} (UI Automation)");
                            Types.Taskbar newTaskbar = Taskbar.GetQuickTaskbarRects(taskbars[current].TaskbarHwnd, taskbars[current].TrayHwnd, taskbars[current].AppListHwnd);

                            // Only follow tray size changes once they've settled (see TraySettleMilliseconds)
                            if (!SameRect(newTaskbar.TrayRect, taskbars[current].TrayRect) && !ModernTaskbar.IsEmpty(taskbars[current].TrayRect))
                            {
                                if (!SameRect(newTaskbar.TrayRect, taskbars[current].PendingTrayRect))
                                {
                                    taskbars[current].PendingTrayRect = newTaskbar.TrayRect;
                                    taskbars[current].PendingTraySince = DateTime.UtcNow;
                                }
                                if ((DateTime.UtcNow - taskbars[current].PendingTraySince).TotalMilliseconds < TraySettleMilliseconds)
                                {
                                    newTaskbar.TrayRect = taskbars[current].TrayRect;
                                }
                            }

                            // Our corner overlays and the Control Center are topmost windows: hide them while a fullscreen
                            // app (game, video, presentation) covers this monitor, and bring them back afterwards
                            Beat("checking for fullscreen apps");
                            bool fullscreen = Interaction.IsFullscreenAppOnMonitor(taskbars[current].TaskbarHwnd);
                            if (fullscreen != taskbars[current].FullscreenCovered)
                            {
                                taskbars[current].FullscreenCovered = fullscreen;
                                if (fullscreen)
                                {
                                    CornerSmoothing.Hide(taskbars[current].TaskbarHwnd);
                                    ControlCenter.ControlCenterManager.Hide(taskbars[current].TaskbarHwnd);
                                }
                                else
                                {
                                    taskbars[current].Ignored = true;
                                }
                            }

                            Beat($"sampling the colour of taskbar {current}");
                            if (checkColours && !taskbars[current].TaskbarHidden && CornerSmoothing.ColourChanged(taskbars[current]))
                            {
                                taskbars[current].Ignored = true;
                            }


                            // If the taskbar's monitor has a maximised window, reset it so it's "filled"
                            if (Taskbar.TaskbarShouldBeFilled(taskbars[current].TaskbarHwnd, settings))
                            {
                                if (taskbars[current].Ignored == false)
                                {
                                    Taskbar.ResetTaskbar(taskbars[current], settings);
                                    taskbars[current].Ignored = true;
                                }
                                continue;
                            }

                            // Show/hide the tray and widgets segments on hover. The state is kept per taskbar (with several
                            // monitors a shared flag flip-flopped every pass) and the region is only rebuilt when it changes.
                            if (settings.ShowSegmentsOnHover)
                            {
                                LocalPInvoke.RECT currentTrayRect = taskbars[current].TrayRect;
                                LocalPInvoke.RECT currentWidgetsRect = taskbars[current].TaskbarRect;
                                currentWidgetsRect.Right = Convert.ToInt32(currentWidgetsRect.Left + (168 * taskbars[current].ScaleFactor));
                                if (taskbars[current].UsesModernLayout)
                                {
                                    currentWidgetsRect = taskbars[current].WidgetsRect;
                                }

                                LocalPInvoke.GetCursorPos(out LocalPInvoke.POINT msPt);
                                bool isHoveringOverTray = !ModernTaskbar.IsEmpty(currentTrayRect) && LocalPInvoke.PtInRect(ref currentTrayRect, msPt);
                                bool isHoveringOverWidgets = !ModernTaskbar.IsEmpty(currentWidgetsRect) && LocalPInvoke.PtInRect(ref currentWidgetsRect, msPt);

                                if (isHoveringOverTray != taskbars[current].TrayHovered || isHoveringOverWidgets != taskbars[current].WidgetsHovered)
                                {
                                    taskbars[current].TrayHovered = isHoveringOverTray;
                                    taskbars[current].WidgetsHovered = isHoveringOverWidgets;
                                    taskbars[current].Ignored = true;
                                }
                            }

                            if (settings.AutoHide > 0)
                            {
                                LocalPInvoke.RECT currentTaskbarRect = taskbars[current].TaskbarRect;
                                LocalPInvoke.GetCursorPos(out LocalPInvoke.POINT msPt);
                                bool isHoveringOverTaskbar;
                                if (taskbars[current].TaskbarHidden)
                                {
                                    currentTaskbarRect.Top = currentTaskbarRect.Bottom - 2;
                                    isHoveringOverTaskbar = LocalPInvoke.PtInRect(ref currentTaskbarRect, msPt);

                                }
                                else
                                {
                                    isHoveringOverTaskbar = LocalPInvoke.PtInRect(ref currentTaskbarRect, msPt);
                                }
                                if (isHoveringOverTaskbar)
                                {
                                    Debug.WriteLine("___");
                                }
                                int animSpeed = 15;
                                byte taskbarOpacity = 0;
                                LocalPInvoke.GetLayeredWindowAttributes(taskbars[current].TaskbarHwnd, out _, out taskbarOpacity, out _);
                                //Debug.WriteLine($"Taskbar opacity:  {taskbarOpacity}");
                                if (isHoveringOverTaskbar && taskbarOpacity == 1)
                                {
                                    int style = LocalPInvoke.GetWindowLong(taskbars[current].TaskbarHwnd, LocalPInvoke.GWL_EXSTYLE).ToInt32();
                                    if ((style & LocalPInvoke.WS_EX_TRANSPARENT) == LocalPInvoke.WS_EX_TRANSPARENT)
                                    {
                                        LocalPInvoke.SetWindowLong(taskbars[current].TaskbarHwnd, LocalPInvoke.GWL_EXSTYLE, LocalPInvoke.GetWindowLong(taskbars[current].TaskbarHwnd, LocalPInvoke.GWL_EXSTYLE).ToInt32() ^ LocalPInvoke.WS_EX_TRANSPARENT);
                                    }
                                    LocalPInvoke.SetLayeredWindowAttributes(taskbars[current].TaskbarHwnd, 0, 63, LocalPInvoke.LWA_ALPHA);
                                    System.Threading.Thread.Sleep(animSpeed);
                                    LocalPInvoke.SetLayeredWindowAttributes(taskbars[current].TaskbarHwnd, 0, 127, LocalPInvoke.LWA_ALPHA);
                                    System.Threading.Thread.Sleep(animSpeed);
                                    LocalPInvoke.SetLayeredWindowAttributes(taskbars[current].TaskbarHwnd, 0, 191, LocalPInvoke.LWA_ALPHA);
                                    System.Threading.Thread.Sleep(animSpeed);
                                    LocalPInvoke.SetLayeredWindowAttributes(taskbars[current].TaskbarHwnd, 0, 255, LocalPInvoke.LWA_ALPHA);
                                    taskbars[current].Ignored = true;
                                    taskbars[current].TaskbarHidden = false;
                                    Debug.WriteLine("MouseOver TB");
                                }
                                else if (!isHoveringOverTaskbar && taskbarOpacity == 255)
                                {
                                    LocalPInvoke.SetLayeredWindowAttributes(taskbars[current].TaskbarHwnd, 0, 191, LocalPInvoke.LWA_ALPHA);
                                    System.Threading.Thread.Sleep(animSpeed);
                                    LocalPInvoke.SetLayeredWindowAttributes(taskbars[current].TaskbarHwnd, 0, 127, LocalPInvoke.LWA_ALPHA);
                                    System.Threading.Thread.Sleep(animSpeed);
                                    LocalPInvoke.SetLayeredWindowAttributes(taskbars[current].TaskbarHwnd, 0, 63, LocalPInvoke.LWA_ALPHA);
                                    System.Threading.Thread.Sleep(animSpeed);
                                    LocalPInvoke.SetLayeredWindowAttributes(taskbars[current].TaskbarHwnd, 0, 1, LocalPInvoke.LWA_ALPHA);
                                    int style = LocalPInvoke.GetWindowLong(taskbars[current].TaskbarHwnd, LocalPInvoke.GWL_EXSTYLE).ToInt32();
                                    if ((style & LocalPInvoke.WS_EX_TRANSPARENT) != LocalPInvoke.WS_EX_TRANSPARENT)
                                    {
                                        LocalPInvoke.SetWindowLong(taskbars[current].TaskbarHwnd, LocalPInvoke.GWL_EXSTYLE, LocalPInvoke.GetWindowLong(taskbars[current].TaskbarHwnd, LocalPInvoke.GWL_EXSTYLE).ToInt32() ^ LocalPInvoke.WS_EX_TRANSPARENT);
                                    }
                                    taskbars[current].Ignored = true;
                                    taskbars[current].TaskbarHidden = true;
                                    CornerSmoothing.Hide(taskbars[current].TaskbarHwnd); // Don't leave the smoothed edges floating on their own
                                    ControlCenter.ControlCenterManager.Hide(taskbars[current].TaskbarHwnd);
                                    Debug.WriteLine("MouseOff TB");
                                }
                            }
                            else
                            {
                                int animSpeed = 15;
                                byte taskbarOpacity = 0;
                                LocalPInvoke.GetLayeredWindowAttributes(taskbars[current].TaskbarHwnd, out _, out taskbarOpacity, out _);
                                if (taskbarOpacity < 255)
                                {
                                    int style = LocalPInvoke.GetWindowLong(taskbars[current].TaskbarHwnd, LocalPInvoke.GWL_EXSTYLE).ToInt32();
                                    if ((style & LocalPInvoke.WS_EX_TRANSPARENT) == LocalPInvoke.WS_EX_TRANSPARENT)
                                    {
                                        LocalPInvoke.SetWindowLong(taskbars[current].TaskbarHwnd, LocalPInvoke.GWL_EXSTYLE, LocalPInvoke.GetWindowLong(taskbars[current].TaskbarHwnd, LocalPInvoke.GWL_EXSTYLE).ToInt32() ^ LocalPInvoke.WS_EX_TRANSPARENT);
                                    }
                                    LocalPInvoke.SetLayeredWindowAttributes(taskbars[current].TaskbarHwnd, 0, 63, LocalPInvoke.LWA_ALPHA);
                                    System.Threading.Thread.Sleep(animSpeed);
                                    LocalPInvoke.SetLayeredWindowAttributes(taskbars[current].TaskbarHwnd, 0, 127, LocalPInvoke.LWA_ALPHA);
                                    System.Threading.Thread.Sleep(animSpeed);
                                    LocalPInvoke.SetLayeredWindowAttributes(taskbars[current].TaskbarHwnd, 0, 191, LocalPInvoke.LWA_ALPHA);
                                    System.Threading.Thread.Sleep(animSpeed);
                                    LocalPInvoke.SetLayeredWindowAttributes(taskbars[current].TaskbarHwnd, 0, 255, LocalPInvoke.LWA_ALPHA);
                                    taskbars[current].Ignored = true;
                                    taskbars[current].TaskbarHidden = false;
                                }
                            }


                            // If the taskbar's overall rect has changed, update it. If it's simple, just update. If it's dynamic, check it's a valid change, then update it.
                            // Newer explorer builds occasionally drop the window region (e.g. after a theme/DPI change), so re-apply it when it's gone
                            if (Taskbar.TaskbarRefreshRequired(taskbars[current], newTaskbar, settings.IsDynamic) || taskbars[current].Ignored || redrawOverride || Taskbar.RegionMissing(taskbars[current].TaskbarHwnd))
                            {
                                Debug.WriteLine($"Refresh required on taskbar {current}");
                                Beat($"applying the region to taskbar {current}");
                                taskbars[current].Ignored = false;
                                int isFullTest = newTaskbar.TrayRect.Left - newTaskbar.AppListRect.Right;
                                mw.interaction.AddLog($"Taskbar: {current} - AppList ends: {newTaskbar.AppListRect.Right} - Tray starts: {newTaskbar.TrayRect.Left} - Total gap: {isFullTest}");
                                if (!settings.IsDynamic || (isFullTest <= taskbars[current].ScaleFactor * 25 && isFullTest > 0 && newTaskbar.TrayRect.Left != 0))
                                {
                                    // Add the rect changes to the temporary list of taskbars
                                    taskbars[current].TaskbarRect = newTaskbar.TaskbarRect;
                                    taskbars[current].AppListRect = newTaskbar.AppListRect;
                                    taskbars[current].TrayRect = newTaskbar.TrayRect;
                                    taskbars[current].WidgetsRect = newTaskbar.WidgetsRect;
                                    taskbars[current].UsesModernLayout = newTaskbar.UsesModernLayout;
                                    Taskbar.UpdateSimpleTaskbar(taskbars[current], settings);
                                    mw.interaction.AddLog($"Updated taskbar {current} simply");
                                }
                                else
                                {
                                    if (Taskbar.CheckDynamicUpdateIsValid(taskbars[current], newTaskbar))
                                    {
                                        // Add the rect changes to the temporary list of taskbars
                                        taskbars[current].TaskbarRect = newTaskbar.TaskbarRect;
                                        taskbars[current].AppListRect = newTaskbar.AppListRect;
                                        taskbars[current].TrayRect = newTaskbar.TrayRect;
                                        taskbars[current].WidgetsRect = newTaskbar.WidgetsRect;
                                        taskbars[current].UsesModernLayout = newTaskbar.UsesModernLayout;
                                        Taskbar.UpdateDynamicTaskbar(taskbars[current], settings);
                                        mw.interaction.AddLog($"Updated taskbar {current} dynamically");
                                    }
                                }
                            }
                        }
                        mw.taskbarDetails = taskbars;


                    Beat("idle");
                    System.Threading.Thread.Sleep(100);
                    }
                }
                catch (TypeInitializationException ex)
                {
                    mw.interaction.AddLog(ex.Message);
                    mw.interaction.AddLog(ex.InnerException.Message);
                    throw ex;
                }
                catch (Exception ex)
                {
                    // One bad pass must not end the loop: it used to stop silently (BackgroundWorker keeps the
                    // exception to itself), which froze the dock at its last size until RoundedTB was restarted
                    LogLoopError(ex);
                    Beat("recovering from an error");
                    System.Threading.Thread.Sleep(500);
                }
            }
        }
    }
}
