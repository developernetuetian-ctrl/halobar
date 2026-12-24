using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace Halobar;

/// <summary>
/// Windows draws no live thumbnail for a minimized window, so Halobar keeps the last picture it took of each window
/// while it was on screen and shows that instead.
/// </summary>
internal static class WindowSnapshots
{
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    private static readonly Dictionary<IntPtr, (BitmapSource Image, DateTime At)> Cache = new();

    public static BitmapSource? Get(IntPtr hwnd) => Cache.TryGetValue(hwnd, out var s) ? s.Image : null;

    /// <summary>Takes a reduced-size picture of a visible (not minimized) window.</summary>
    private static readonly TimeSpan MinGap = TimeSpan.FromSeconds(6);

    public static void Capture(IntPtr hwnd)
    {
        try
        {
            // A fresh picture of the same window every second is wasted work (PrintWindow + resize): once every few seconds is enough.
            if (Cache.TryGetValue(hwnd, out var prev) && DateTime.Now - prev.At < MinGap) return;
            if (hwnd == IntPtr.Zero || Native.IsIconic(hwnd) || !Native.IsWindowVisible(hwnd) || !Native.GetWindowRect(hwnd, out var r)) return;
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            if (w < 80 || h < 60 || w > 8000 || h > 8000) return;

            using var full = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(full))
            {
                IntPtr hdc = g.GetHdc();
                try { if (!PrintWindow(hwnd, hdc, 2)) return; }                 // 2 = render the full content, also GPU-drawn windows
                finally { g.ReleaseHdc(hdc); }
            }

            int tw = Math.Min(w, 480), th = Math.Max(1, (int)Math.Round(h * (tw / (double)w)));
            using var small = new Bitmap(tw, th, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                g.DrawImage(full, 0, 0, tw, th);
            }

            IntPtr hbm = small.GetHbitmap(Color.Black);
            try
            {
                var src = Imaging.CreateBitmapSourceFromHBitmap(hbm, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                Cache[hwnd] = (src, DateTime.Now);
            }
            finally { Native.DeleteObject(hbm); }

            if (Cache.Count > 40)                                                // forget the oldest pictures
            {
                IntPtr oldest = IntPtr.Zero; DateTime t = DateTime.MaxValue;
                foreach (var kv in Cache) if (kv.Value.At < t) { t = kv.Value.At; oldest = kv.Key; }
                Cache.Remove(oldest);
            }
        }
        catch { }
    }
}
