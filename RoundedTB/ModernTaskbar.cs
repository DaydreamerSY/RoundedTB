using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Windows.Automation;
using Microsoft.Win32;

namespace RoundedTB
{
    /// <summary>
    /// Reads the layout of the XAML taskbar used by Windows 11 22H2 and later (including 24H2/25H2).
    ///
    /// On these builds the legacy Win32 children of Shell_TrayWnd (ReBarWindow32 > MSTaskSwWClass) still
    /// exist but their rects are stale and no longer follow the real app buttons, which is what broke
    /// dynamic mode. The real buttons are only exposed through UI Automation:
    ///
    ///   Shell_TrayWnd
    ///   └─ Windows.UI.Input.InputSite.WindowClass
    ///      ├─ Taskbar.TaskbarFrameAutomationPeer   (AutomationId = TaskbarFrame)
    ///      │  ├─ StartButton / SearchButton / TaskViewButton / WidgetsButton
    ///      │  └─ Taskbar.TaskListButtonAutomationPeer  (one per pinned/running app)
    ///      └─ SystemTray.*  (chevron, notify icons, network/volume, clock, show desktop)
    /// </summary>
    public static class ModernTaskbar
    {
        public const int FirstSupportedBuild = 22621; // Windows 11 22H2

        // Explorer can rebuild the frame (display or settings changes), and a stale element might keep answering with the
        // old buttons, freezing the dock at its old size. Finding the frame walks the taskbar's whole automation tree,
        // several milliseconds of CPU, so it isn't done on every read: again when the XAML island hosting it is replaced
        // (its InputSite window changes, a cheap Win32 check), and at least once a minute in any case.
        private static readonly ConcurrentDictionary<IntPtr, (AutomationElement frame, IntPtr site, DateTime found)> frameCache = new();
        private static readonly TimeSpan FrameLifetime = TimeSpan.FromSeconds(60);
        private static readonly Lazy<bool> isSupported = new(() =>
        {
            try
            {
                using RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
                return Convert.ToInt32(key?.GetValue("CurrentBuild")) >= FirstSupportedBuild;
            }
            catch (Exception)
            {
                return Environment.OSVersion.Version.Build >= FirstSupportedBuild;
            }
        });

        /// <summary>
        /// True on Windows 11 22H2 or newer, where the taskbar must be read through UI Automation.
        /// </summary>
        public static bool IsSupported => isSupported.Value;

        public class Layout
        {
            public LocalPInvoke.RECT AppList;  // Start + search + task view + app buttons (no widgets)
            public LocalPInvoke.RECT Tray;     // Every SystemTray.* element, empty if this taskbar has no tray
            public LocalPInvoke.RECT Widgets;  // The widgets button, empty if hidden/disabled
        }

        /// <summary>
        /// Attempts to read the current layout of the given taskbar window.
        /// </summary>
        public static bool TryGetLayout(IntPtr taskbarHwnd, out Layout layout)
        {
            layout = null;
            if (!IsSupported || taskbarHwnd == IntPtr.Zero)
            {
                return false;
            }

            // A cached frame can go stale when explorer restarts or the taskbar is rebuilt, so retry once.
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    AutomationElement frame = GetFrame(taskbarHwnd, attempt > 0);
                    if (frame == null)
                    {
                        return false;
                    }

                    layout = ReadLayout(frame);
                    return layout != null;
                }
                catch (Exception ex) when (ex is ElementNotAvailableException || ex is InvalidOperationException || ex is System.Runtime.InteropServices.COMException)
                {
                    frameCache.TryRemove(taskbarHwnd, out _);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"ModernTaskbar: {ex.Message}");
                    frameCache.TryRemove(taskbarHwnd, out _);
                    return false;
                }
            }
            return false;
        }

        /// <summary>
        /// Drops any cached automation elements (e.g. after explorer restarts).
        /// </summary>
        public static void Invalidate()
        {
            frameCache.Clear();
        }

        private static AutomationElement GetFrame(IntPtr taskbarHwnd, bool forceRefresh)
        {
            IntPtr site = GetInputSite(taskbarHwnd);
            if (!forceRefresh && frameCache.TryGetValue(taskbarHwnd, out var cached) && cached.site == site && DateTime.UtcNow - cached.found < FrameLifetime)
            {
                return cached.frame;
            }

            AutomationElement root = AutomationElement.FromHandle(taskbarHwnd);
            AutomationElement frame = root.FindFirst(
                TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "TaskbarFrame"));

            if (frame != null)
            {
                frameCache[taskbarHwnd] = (frame, site, DateTime.UtcNow);
            }
            return frame;
        }

        /// <summary>
        /// The window of the XAML island that hosts the taskbar's content (Shell_TrayWnd > DesktopWindowContentBridge > InputSite).
        /// </summary>
        private static IntPtr GetInputSite(IntPtr taskbarHwnd)
        {
            IntPtr bridge = LocalPInvoke.FindWindowExA(taskbarHwnd, IntPtr.Zero, "Windows.UI.Composition.DesktopWindowContentBridge", null);
            return bridge == IntPtr.Zero ? IntPtr.Zero : LocalPInvoke.FindWindowExA(bridge, IntPtr.Zero, "Windows.UI.Input.InputSite.WindowClass", null);
        }

        private static CacheRequest NewCacheRequest()
        {
            CacheRequest cacheRequest = new CacheRequest
            {
                AutomationElementMode = AutomationElementMode.None,
                TreeFilter = Automation.RawViewCondition
            };
            cacheRequest.Add(AutomationElement.BoundingRectangleProperty);
            cacheRequest.Add(AutomationElement.AutomationIdProperty);
            cacheRequest.Add(AutomationElement.ClassNameProperty);
            return cacheRequest;
        }

        private static Layout ReadLayout(AutomationElement frame)
        {
            Layout layout = new Layout();
            CacheRequest cacheRequest = NewCacheRequest();

            AutomationElementCollection frameChildren;
            AutomationElementCollection siteChildren = null;
            using (cacheRequest.Activate())
            {
                frameChildren = frame.FindAll(TreeScope.Children, Condition.TrueCondition);
            }

            // The tray buttons are siblings of the frame (children of the XAML island root)
            AutomationElement site = TreeWalker.RawViewWalker.GetParent(frame);
            if (site != null)
            {
                using (cacheRequest.Activate())
                {
                    siteChildren = site.FindAll(TreeScope.Children, Condition.TrueCondition);
                }
            }

            foreach (AutomationElement element in frameChildren)
            {
                if (!TryGetRect(element, out LocalPInvoke.RECT rect))
                {
                    continue;
                }

                string automationId = element.Cached.AutomationId ?? string.Empty;
                if (automationId == "WidgetsButton")
                {
                    layout.Widgets = Union(layout.Widgets, rect);
                }
                else
                {
                    layout.AppList = Union(layout.AppList, rect);
                }
            }

            if (siteChildren != null)
            {
                foreach (AutomationElement element in siteChildren)
                {
                    string className = element.Cached.ClassName ?? string.Empty;
                    if (className.StartsWith("SystemTray.", StringComparison.Ordinal) && TryGetRect(element, out LocalPInvoke.RECT rect))
                    {
                        layout.Tray = Union(layout.Tray, rect);
                    }
                }
            }

            return IsEmpty(layout.AppList) ? null : layout;
        }

        private static bool TryGetRect(AutomationElement element, out LocalPInvoke.RECT rect)
        {
            rect = default;
            System.Windows.Rect bounds = element.Cached.BoundingRectangle;
            if (bounds.IsEmpty || bounds.Width < 1 || bounds.Height < 1)
            {
                return false;
            }
            rect = new LocalPInvoke.RECT
            {
                Left = (int)Math.Round(bounds.Left),
                Top = (int)Math.Round(bounds.Top),
                Right = (int)Math.Round(bounds.Right),
                Bottom = (int)Math.Round(bounds.Bottom)
            };
            return true;
        }

        public static bool IsEmpty(LocalPInvoke.RECT rect)
        {
            return rect.Right <= rect.Left || rect.Bottom <= rect.Top;
        }

        private static LocalPInvoke.RECT Union(LocalPInvoke.RECT a, LocalPInvoke.RECT b)
        {
            if (IsEmpty(a))
            {
                return b;
            }
            if (IsEmpty(b))
            {
                return a;
            }
            return new LocalPInvoke.RECT
            {
                Left = Math.Min(a.Left, b.Left),
                Top = Math.Min(a.Top, b.Top),
                Right = Math.Max(a.Right, b.Right),
                Bottom = Math.Max(a.Bottom, b.Bottom)
            };
        }
    }
}
