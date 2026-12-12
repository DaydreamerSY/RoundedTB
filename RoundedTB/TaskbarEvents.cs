using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace RoundedTB
{
    /// <summary>
    /// Tells the background loop when the taskbar is likely to change, so it only reads the taskbar layout often
    /// right after something happened. Windows reports it as WinEvents: a window that can have a taskbar button
    /// was shown, hidden, cloaked or uncloaked (apps opening and closing, UWP apps, virtual desktops).
    /// </summary>
    public static class TaskbarEvents
    {
        private static long lastEventTicks;
        private static Thread thread;
        private static WinEventDelegate callback; // Must stay referenced for as long as the hooks exist

        /// <summary>
        /// When the last relevant event arrived (UTC ticks); 0 if none yet.
        /// </summary>
        public static long LastEventTicks => Interlocked.Read(ref lastEventTicks);

        /// <summary>
        /// Starts listening (once). The hooks live on their own thread, which only pumps their messages.
        /// </summary>
        public static void Start()
        {
            if (thread != null)
            {
                return;
            }
            thread = new Thread(Run)
            {
                IsBackground = true,
                Name = "RoundedTB taskbar events"
            };
            thread.Start();
        }

        /// <summary>
        /// Counts as an event: for changes RoundedTB makes itself, such as new settings.
        /// </summary>
        public static void Poke()
        {
            Interlocked.Exchange(ref lastEventTicks, DateTime.UtcNow.Ticks);
        }

        private static void Run()
        {
            callback = OnEvent;
            const uint flags = WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS;
            IntPtr[] hooks =
            {
                SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_HIDE, IntPtr.Zero, callback, 0, 0, flags),
                SetWinEventHook(EVENT_OBJECT_CLOAKED, EVENT_OBJECT_UNCLOAKED, IntPtr.Zero, callback, 0, 0, flags)
            };

            // Out-of-context events are delivered while this thread waits for messages
            while (GetMessage(out MSG msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }

            foreach (IntPtr hook in hooks)
            {
                if (hook != IntPtr.Zero)
                {
                    UnhookWinEvent(hook);
                }
            }
        }

        private static void OnEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint eventThread, uint eventTime)
        {
            // Whole windows only (not their controls, carets, cursors...), and only the kind that gets a taskbar button
            if (hwnd == IntPtr.Zero || idObject != OBJID_WINDOW || idChild != CHILDID_SELF || !MightHaveTaskbarButton(hwnd))
            {
                return;
            }
            Poke();
        }

        /// <summary>
        /// The taskbar's own rules: a top-level window gets a button unless it's owned, a tool window or a no-activate
        /// window, and WS_EX_APPWINDOW always gets one. Tooltips, menus and popups are filtered out this way.
        /// </summary>
        private static bool MightHaveTaskbarButton(IntPtr hwnd)
        {
            if (GetAncestor(hwnd, GA_ROOT) != hwnd)
            {
                return false;
            }
            int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
            if ((exStyle & WS_EX_APPWINDOW) != 0)
            {
                return true;
            }
            if ((exStyle & (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)) != 0)
            {
                return false;
            }
            return GetWindow(hwnd, GW_OWNER) == IntPtr.Zero;
        }

        // ---------------------------------------------------------------- interop

        private delegate void WinEventDelegate(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint eventThread, uint eventTime);

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int ptX;
            public int ptY;
        }

        private const uint EVENT_OBJECT_SHOW = 0x8002;
        private const uint EVENT_OBJECT_HIDE = 0x8003;
        private const uint EVENT_OBJECT_CLOAKED = 0x8017;
        private const uint EVENT_OBJECT_UNCLOAKED = 0x8018;
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
        private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;
        private const int OBJID_WINDOW = 0;
        private const int CHILDID_SELF = 0;
        private const uint GA_ROOT = 2;
        private const uint GW_OWNER = 4;
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_APPWINDOW = 0x00040000;
        private const int WS_EX_NOACTIVATE = 0x08000000;

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate callback, uint idProcess, uint idThread, uint flags);

        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hook);

        [DllImport("user32.dll")]
        private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint filterMin, uint filterMax);

        [DllImport("user32.dll")]
        private static extern bool TranslateMessage(ref MSG msg);

        [DllImport("user32.dll")]
        private static extern IntPtr DispatchMessage(ref MSG msg);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hwnd, uint command);

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);
    }
}
