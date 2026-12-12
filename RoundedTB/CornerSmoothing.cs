using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;

namespace RoundedTB
{
    /// <summary>
    /// Anti-aliased rounded corners for the taskbar.
    ///
    /// Window regions are 1-bit: a pixel is either part of the taskbar or not, which is why the corners of a
    /// region look jagged. Here the region only keeps the pixels that are *fully* inside the rounded shape, and
    /// a click-through, per-pixel-alpha overlay window paints the partially covered edge pixels in the taskbar's
    /// colour with alpha = coverage. The result is smooth whatever is behind the taskbar.
    /// </summary>
    public static class CornerSmoothing
    {
        /// <summary>
        /// A rounded rectangle in taskbar-relative physical pixels: [X0, X1) x [Y0, Y1).
        /// </summary>
        public struct Shape
        {
            public int X0, Y0, X1, Y1;
            public double Radius;
            public int Width => X1 - X0;
            public int Height => Y1 - Y0;
        }

        private const int Supersample = 4;

        private class OverlaySet
        {
            public readonly List<IntPtr> Windows = new List<IntPtr>();
            public uint Colour; // 0x00RRGGBB the overlays are drawn with
            public int SampleX, SampleY; // Taskbar-relative pixel the colour is sampled from

            // What the overlays currently show, kept so a colour change can repaint them without redoing the shapes.
            // Null while they're hidden.
            public List<(int x, int y, Shape shape, byte[] coverage)> Edges;

            // With transparency effects the taskbar shows a blur of whatever is behind it, so single samples jump
            // around while a video or game plays there. Overlays follow a running average instead, which used to be
            // redrawn every 2 seconds for nothing.
            private double avgR = -1, avgG, avgB;
            private uint previous = uint.MaxValue;

            public uint AddSample(uint colour)
            {
                double r = (colour >> 16) & 0xFF, g = (colour >> 8) & 0xFF, b = colour & 0xFF;
                uint average = Average();
                bool consistentJump = previous != uint.MaxValue && ColourDistance(colour, previous) <= 12
                    && ColourDistance(colour, average) > 40 && ColourDistance(previous, average) > 40;
                if (avgR < 0 || consistentJump)
                {
                    // First sample, or a real switch (theme, wallpaper) seen twice in a row: follow it at once
                    avgR = r;
                    avgG = g;
                    avgB = b;
                }
                else
                {
                    avgR += (r - avgR) * 0.2;
                    avgG += (g - avgG) * 0.2;
                    avgB += (b - avgB) * 0.2;
                }
                previous = colour;
                return Average();
            }

            private uint Average()
            {
                if (avgR < 0)
                {
                    return 0;
                }
                return ((uint)Math.Round(avgR) << 16) | ((uint)Math.Round(avgG) << 8) | (uint)Math.Round(avgB);
            }
        }

        private static readonly Dictionary<IntPtr, OverlaySet> overlays = new Dictionary<IntPtr, OverlaySet>();
        private static readonly object sync = new object();
        private static readonly Lazy<Dispatcher> overlayThread = new Lazy<Dispatcher>(StartOverlayThread);

        /// <summary>
        /// Overlay windows live on their own thread with a message loop, so they never depend on the settings UI.
        /// </summary>
        private static Dispatcher StartOverlayThread()
        {
            Dispatcher dispatcher = null;
            using ManualResetEventSlim ready = new ManualResetEventSlim();
            Thread thread = new Thread(() =>
            {
                dispatcher = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            })
            {
                IsBackground = true,
                Name = "RoundedTB corner overlays"
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait();
            return dispatcher;
        }

        /// <summary>
        /// Applies the shapes to the taskbar: sets the (fully covered) region and updates the anti-aliasing overlays.
        /// </summary>
        public static void Apply(Types.Taskbar taskbar, List<Shape> shapes, bool smooth)
        {
            IntPtr region = LocalPInvoke.CreateRectRgn(0, 0, 0, 0);
            List<(Shape shape, byte[] coverage)> edges = new List<(Shape, byte[])>();

            foreach (Shape raw in shapes)
            {
                Shape shape = raw;
                if (shape.Width <= 0 || shape.Height <= 0)
                {
                    continue;
                }
                shape.Radius = Math.Max(0, Math.Min(shape.Radius, Math.Min(shape.Width, shape.Height) / 2.0));

                byte[] coverage = ComputeCoverage(shape);
                AddFullyCoveredRows(region, shape, coverage);
                if (smooth && shape.Radius >= 1)
                {
                    edges.Add((shape, coverage));
                }
            }

            ApplyRegionIfChanged(taskbar.TaskbarHwnd, region);

            if (edges.Count == 0 || taskbar.TaskbarHidden || taskbar.FullscreenCovered)
            {
                Hide(taskbar.TaskbarHwnd);
                return;
            }

            List<(int x, int y, Shape shape, byte[] coverage)> placed = new List<(int, int, Shape, byte[])>();
            foreach ((Shape shape, byte[] coverage) in edges)
            {
                placed.Add((taskbar.TaskbarRect.Left + shape.X0, taskbar.TaskbarRect.Top + shape.Y0, shape, coverage));
            }

            uint sampled = SampleTaskbarColour(taskbar, edges[0].shape);
            OverlaySet set;
            uint colour;
            lock (sync)
            {
                if (!overlays.TryGetValue(taskbar.TaskbarHwnd, out set))
                {
                    set = new OverlaySet();
                    overlays[taskbar.TaskbarHwnd] = set;
                }
                colour = set.AddSample(sampled);
            }

            List<(int x, int y, int w, int h, uint[] pixels)> bitmaps = BuildBitmaps(placed, colour);
            lock (sync)
            {
                set.Colour = colour;
                set.Edges = placed;
                Show(taskbar.TaskbarHwnd, bitmaps);
            }
        }

        private static List<(int x, int y, int w, int h, uint[] pixels)> BuildBitmaps(List<(int x, int y, Shape shape, byte[] coverage)> edges, uint colour)
        {
            List<(int x, int y, int w, int h, uint[] pixels)> bitmaps = new List<(int, int, int, int, uint[])>();
            foreach ((int x, int y, Shape shape, byte[] coverage) in edges)
            {
                bitmaps.Add((x, y, shape.Width, shape.Height, BuildEdgePixels(shape, coverage, colour)));
            }
            return bitmaps;
        }

        /// <summary>
        /// Hands the bitmaps to the overlay thread (none hides the overlays). Only called under the lock, so the overlay
        /// thread gets shows and hides in the order they were decided on whichever thread.
        /// </summary>
        private static void Show(IntPtr taskbarHwnd, List<(int x, int y, int w, int h, uint[] pixels)> bitmaps)
        {
            overlayThread.Value.BeginInvoke(new Action(() => ShowOverlays(taskbarHwnd, bitmaps)));
        }

        /// <summary>
        /// The taskbar colour last sampled for this taskbar, if any.
        /// </summary>
        public static uint? GetColour(IntPtr taskbarHwnd)
        {
            lock (sync)
            {
                return overlays.TryGetValue(taskbarHwnd, out OverlaySet set) && set.Colour != 0 ? set.Colour : (uint?)null;
            }
        }

        /// <summary>
        /// Hides the overlays of one taskbar (e.g. when it's restored for a maximised window or auto-hidden).
        /// </summary>
        public static void Hide(IntPtr taskbarHwnd)
        {
            lock (sync)
            {
                if (!overlays.TryGetValue(taskbarHwnd, out OverlaySet set))
                {
                    return;
                }
                set.Edges = null; // Nothing to repaint until the shapes are applied again
                Show(taskbarHwnd, new List<(int, int, int, int, uint[])>());
            }
        }

        /// <summary>
        /// Destroys every overlay (on exit).
        /// </summary>
        public static void HideAll()
        {
            if (!overlayThread.IsValueCreated)
            {
                return;
            }
            overlayThread.Value.Invoke(new Action(() =>
            {
                lock (sync)
                {
                    foreach (OverlaySet set in overlays.Values)
                    {
                        foreach (IntPtr hwnd in set.Windows)
                        {
                            DestroyWindow(hwnd);
                        }
                        set.Windows.Clear();
                    }
                    overlays.Clear();
                }
            }));
        }

        /// <summary>
        /// Samples the taskbar colour and, when it has drifted from the one the overlays were drawn with (theme change,
        /// different wallpaper under the acrylic...), repaints the overlays and the Control Center in the new colour.
        /// The shapes and the taskbar region stay as they are.
        /// </summary>
        public static bool RecolourIfChanged(Types.Taskbar taskbar)
        {
            OverlaySet set;
            int sampleX, sampleY;
            lock (sync)
            {
                if (!overlays.TryGetValue(taskbar.TaskbarHwnd, out set) || set.Edges == null)
                {
                    return false;
                }
                sampleX = set.SampleX;
                sampleY = set.SampleY;
            }
            uint now = SamplePixel(taskbar.TaskbarRect.Left + sampleX, taskbar.TaskbarRect.Top + sampleY);

            List<(int x, int y, Shape shape, byte[] coverage)> edges;
            uint average;
            lock (sync)
            {
                average = set.AddSample(now);
                edges = set.Edges;
                if (edges == null || ColourDistance(average, set.Colour) <= 10)
                {
                    return false;
                }
            }

            List<(int x, int y, int w, int h, uint[] pixels)> bitmaps = BuildBitmaps(edges, average);
            lock (sync)
            {
                if (set.Edges != edges)
                {
                    return false; // Reshaped or hidden in the meantime, which painted the right thing already
                }
                set.Colour = average;
                Show(taskbar.TaskbarHwnd, bitmaps);
            }
            ControlCenter.ControlCenterManager.Recolour(taskbar.TaskbarHwnd, average);
            return true;
        }

        // ---------------------------------------------------------------- geometry

        /// <summary>
        /// Per-pixel coverage (0-255) of the rounded rectangle, computed with 4x4 supersampling in the corners.
        /// </summary>
        private static byte[] ComputeCoverage(Shape shape)
        {
            int w = shape.Width, h = shape.Height;
            double r = shape.Radius;
            byte[] coverage = new byte[w * h];
            int cornerSize = (int)Math.Ceiling(r);

            for (int y = 0; y < h; y++)
            {
                bool cornerRow = y < cornerSize || y >= h - cornerSize;
                for (int x = 0; x < w; x++)
                {
                    bool cornerColumn = x < cornerSize || x >= w - cornerSize;
                    if (!(cornerRow && cornerColumn))
                    {
                        coverage[y * w + x] = 255;
                        continue;
                    }

                    // Centre of the corner circle this pixel belongs to
                    double cx = x < cornerSize ? r : w - r;
                    double cy = y < cornerSize ? r : h - r;
                    int inside = 0;
                    for (int sy = 0; sy < Supersample; sy++)
                    {
                        double py = y + (sy + 0.5) / Supersample;
                        for (int sx = 0; sx < Supersample; sx++)
                        {
                            double px = x + (sx + 0.5) / Supersample;
                            bool inCornerZone = (px < r || px > w - r) && (py < r || py > h - r);
                            if (!inCornerZone || (px - cx) * (px - cx) + (py - cy) * (py - cy) <= r * r)
                            {
                                inside++;
                            }
                        }
                    }
                    coverage[y * w + x] = (byte)(inside * 255 / (Supersample * Supersample));
                }
            }
            return coverage;
        }

        /// <summary>
        /// Adds the fully covered pixels of each row to the region (the shape is convex, so it's one span per row).
        /// </summary>
        private static void AddFullyCoveredRows(IntPtr region, Shape shape, byte[] coverage)
        {
            int w = shape.Width, h = shape.Height;
            int cornerSize = (int)Math.Ceiling(shape.Radius);

            // The middle rows are complete, add them as one rectangle
            int fullTop = Math.Min(cornerSize, h), fullBottom = Math.Max(h - cornerSize, fullTop);
            if (fullBottom > fullTop)
            {
                CombineInto(region, LocalPInvoke.CreateRectRgn(shape.X0, shape.Y0 + fullTop, shape.X1, shape.Y0 + fullBottom));
            }

            for (int y = 0; y < h; y++)
            {
                if (y >= fullTop && y < fullBottom)
                {
                    continue;
                }
                int start = -1, end = -1;
                for (int x = 0; x < w; x++)
                {
                    if (coverage[y * w + x] == 255)
                    {
                        if (start < 0)
                        {
                            start = x;
                        }
                        end = x + 1;
                    }
                }
                if (start >= 0)
                {
                    CombineInto(region, LocalPInvoke.CreateRectRgn(shape.X0 + start, shape.Y0 + y, shape.X0 + end, shape.Y0 + y + 1));
                }
            }
        }

        private static void CombineInto(IntPtr region, IntPtr part)
        {
            LocalPInvoke.CombineRgn(region, region, part, LocalPInvoke.RGN_OR);
            LocalPInvoke.DeleteObject(part);
        }

        /// <summary>
        /// Sets the region only if it differs from the current one; redundant SetWindowRgn calls make explorer
        /// repaint the whole taskbar, which shows up as a flicker.
        /// </summary>
        public static void ApplyRegionIfChanged(IntPtr hwnd, IntPtr region)
        {
            IntPtr current = LocalPInvoke.CreateRectRgn(0, 0, 0, 0);
            try
            {
                if (GetWindowRgn(hwnd, current) != 0 && EqualRgn(current, region))
                {
                    LocalPInvoke.DeleteObject(region);
                    return;
                }
            }
            finally
            {
                LocalPInvoke.DeleteObject(current);
            }
            // The window takes ownership of the region
            LocalPInvoke.SetWindowRgn(hwnd, region, true);
        }

        // ---------------------------------------------------------------- colour

        private static uint SampleTaskbarColour(Types.Taskbar taskbar, Shape shape)
        {
            // Two pixels in from the left edge, half way down: always plain taskbar background (the buttons start
            // further in) and never under a corner overlay.
            int sx = shape.X0 + 2, sy = shape.Y0 + shape.Height / 2;
            lock (sync)
            {
                if (overlays.TryGetValue(taskbar.TaskbarHwnd, out OverlaySet set))
                {
                    set.SampleX = sx;
                    set.SampleY = sy;
                }
                else
                {
                    overlays[taskbar.TaskbarHwnd] = new OverlaySet { SampleX = sx, SampleY = sy };
                }
            }
            return SamplePixel(taskbar.TaskbarRect.Left + sx, taskbar.TaskbarRect.Top + sy);
        }

        private static uint SamplePixel(int x, int y)
        {
            IntPtr dc = GetDC(IntPtr.Zero);
            try
            {
                uint colorRef = GetPixel(dc, x, y); // 0x00BBGGRR
                if (colorRef == 0xFFFFFFFF)
                {
                    return 0x202020;
                }
                uint r = colorRef & 0xFF, g = (colorRef >> 8) & 0xFF, b = (colorRef >> 16) & 0xFF;
                return (r << 16) | (g << 8) | b;
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, dc);
            }
        }

        private static int ColourDistance(uint a, uint b)
        {
            int dr = Math.Abs((int)((a >> 16) & 0xFF) - (int)((b >> 16) & 0xFF));
            int dg = Math.Abs((int)((a >> 8) & 0xFF) - (int)((b >> 8) & 0xFF));
            int db = Math.Abs((int)(a & 0xFF) - (int)(b & 0xFF));
            return Math.Max(dr, Math.Max(dg, db));
        }

        /// <summary>
        /// Premultiplied BGRA pixels: the taskbar colour at coverage alpha on partially covered pixels, transparent elsewhere.
        /// </summary>
        private static uint[] BuildEdgePixels(Shape shape, byte[] coverage, uint colour)
        {
            uint r = (colour >> 16) & 0xFF, g = (colour >> 8) & 0xFF, b = colour & 0xFF;
            uint[] pixels = new uint[coverage.Length];
            for (int i = 0; i < coverage.Length; i++)
            {
                uint a = coverage[i];
                if (a == 0 || a == 255)
                {
                    continue; // outside, or drawn by the taskbar itself
                }
                pixels[i] = (a << 24) | ((r * a / 255) << 16) | ((g * a / 255) << 8) | (b * a / 255);
            }
            return pixels;
        }

        // ---------------------------------------------------------------- overlay windows (overlay thread only)

        private static void ShowOverlays(IntPtr taskbarHwnd, List<(int x, int y, int w, int h, uint[] pixels)> bitmaps)
        {
            OverlaySet set;
            lock (sync)
            {
                if (!overlays.TryGetValue(taskbarHwnd, out set))
                {
                    return;
                }
            }

            while (set.Windows.Count < bitmaps.Count)
            {
                set.Windows.Add(CreateOverlayWindow());
            }
            while (set.Windows.Count > bitmaps.Count)
            {
                DestroyWindow(set.Windows[set.Windows.Count - 1]);
                set.Windows.RemoveAt(set.Windows.Count - 1);
            }

            for (int i = 0; i < bitmaps.Count; i++)
            {
                (int x, int y, int w, int h, uint[] pixels) = bitmaps[i];
                UpdateOverlay(set.Windows[i], x, y, w, h, pixels);
            }
        }

        private static IntPtr CreateOverlayWindow()
        {
            IntPtr hwnd = CreateWindowEx(
                WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST,
                "Static", "RoundedTB corner smoothing", WS_POPUP,
                0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            int doNotRound = 1; // DWMWCP_DONOTROUND
            DwmSetWindowAttribute(hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref doNotRound, sizeof(int));
            return hwnd;
        }

        private static void UpdateOverlay(IntPtr hwnd, int x, int y, int w, int h, uint[] pixels)
        {
            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memDc = CreateCompatibleDC(screenDc);
            BITMAPINFO info = new BITMAPINFO
            {
                biSize = Marshal.SizeOf<BITMAPINFO>(),
                biWidth = w,
                biHeight = -h, // top-down
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0
            };
            IntPtr dib = CreateDIBSection(screenDc, ref info, 0, out IntPtr bits, IntPtr.Zero, 0);
            IntPtr oldBitmap = SelectObject(memDc, dib);
            try
            {
                int[] signed = new int[pixels.Length];
                Buffer.BlockCopy(pixels, 0, signed, 0, pixels.Length * 4);
                Marshal.Copy(signed, 0, bits, signed.Length);

                POINT dst = new POINT { x = x, y = y };
                SIZE size = new SIZE { cx = w, cy = h };
                POINT src = new POINT { x = 0, y = 0 };
                BLENDFUNCTION blend = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
                UpdateLayeredWindow(hwnd, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, ULW_ALPHA);
                SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
            }
            finally
            {
                SelectObject(memDc, oldBitmap);
                LocalPInvoke.DeleteObject(dib);
                DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        // ---------------------------------------------------------------- interop

        private const int WS_POPUP = unchecked((int)0x80000000);
        private const int WS_EX_LAYERED = 0x00080000, WS_EX_TRANSPARENT = 0x00000020, WS_EX_TOOLWINDOW = 0x00000080,
            WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOPMOST = 0x00000008;
        private const int ULW_ALPHA = 2;
        private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int x, y; }
        [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }
        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFO
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
            public uint bmiColors;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(int exStyle, string className, string windowName, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pprSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("user32.dll")] private static extern int GetWindowRgn(IntPtr hwnd, IntPtr region);
        [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr dc, int x, int y);
        [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EqualRgn(IntPtr a, IntPtr b);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFO info, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    }
}
