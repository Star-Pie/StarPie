using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;

namespace WinPieGestures;

internal readonly record struct SettingsWindowBounds(
    double Left,
    double Top,
    double Width,
    double Height,
    bool IsMaximized);

internal static class SettingsWindowBoundsStore
{
    private const string FileName = "settings_window_bounds.json";
    private const int MonitorDefaultToNearest = 2;
    private const int MdtEffectiveDpi = 0;

    internal static string DefaultFilePath => Path.Combine(ApplicationDataPaths.Root, FileName);

    internal static SettingsWindowBounds? TryLoad(string? filePath = null)
    {
        string path = filePath ?? DefaultFilePath;
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }
            var info = new FileInfo(path);
            if (info.Length <= 0 || info.Length > 64 * 1024)
            {
                return null;
            }
            byte[] bytes = File.ReadAllBytes(path);
            using var doc = JsonDocument.Parse(bytes);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            if (!TryGetFiniteDouble(root, "Left", out double left) ||
                !TryGetFiniteDouble(root, "Top", out double top) ||
                !TryGetFiniteDouble(root, "Width", out double width) ||
                !TryGetFiniteDouble(root, "Height", out double height))
            {
                return null;
            }
            if (width <= 0 || height <= 0)
            {
                return null;
            }
            bool isMaximized = root.TryGetProperty("IsMaximized", out var maxEl) && maxEl.ValueKind == JsonValueKind.True;
            return new SettingsWindowBounds(left, top, width, height, isMaximized);
        }
        catch
        {
            return null;
        }
    }

    internal static bool TrySave(SettingsWindowBounds bounds, string? filePath = null)
    {
        if (!double.IsFinite(bounds.Left) || !double.IsFinite(bounds.Top) ||
            !double.IsFinite(bounds.Width) || !double.IsFinite(bounds.Height) ||
            bounds.Width <= 0 || bounds.Height <= 0)
        {
            return false;
        }

        bool isDefaultTarget = filePath == null;
        string targetPath = filePath ?? DefaultFilePath;
        string tempPath = targetPath + ".tmp";
        try
        {
            string? dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            if (isDefaultTarget)
            {
                ApplicationDataPaths.CheckPortableFile(targetPath);
                ApplicationDataPaths.CheckPortableFile(tempPath);
            }
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(new
            {
                bounds.Left,
                bounds.Top,
                bounds.Width,
                bounds.Height,
                bounds.IsMaximized
            }, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllBytes(tempPath, json);
            File.Move(tempPath, targetPath, overwrite: true);
            return true;
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch
            {
            }
            return false;
        }
    }

    internal static Rect ClampToWorkAreas(
        Rect savedDip,
        IReadOnlyList<Rect> workAreasDip,
        double minWidth,
        double minHeight)
    {
        if (workAreasDip == null || workAreasDip.Count == 0)
        {
            return savedDip;
        }

        Rect bestWorkArea = workAreasDip[0];
        double bestOverlap = -1;
        double bestDistSq = double.PositiveInfinity;
        Point savedCenter = new(savedDip.Left + savedDip.Width * 0.5, savedDip.Top + savedDip.Height * 0.5);

        foreach (Rect wa in workAreasDip)
        {
            if (wa.IsEmpty || wa.Width <= 0 || wa.Height <= 0) continue;
            Rect inter = Rect.Intersect(savedDip, wa);
            double overlap = inter.IsEmpty ? 0 : inter.Width * inter.Height;
            if (overlap > bestOverlap)
            {
                bestOverlap = overlap;
                bestWorkArea = wa;
            }
            else if (overlap == 0 && bestOverlap <= 0)
            {
                double cx = wa.Left + wa.Width * 0.5;
                double cy = wa.Top + wa.Height * 0.5;
                double dx = savedCenter.X - cx;
                double dy = savedCenter.Y - cy;
                double distSq = dx * dx + dy * dy;
                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    bestWorkArea = wa;
                }
            }
        }

        double effectiveMinW = double.IsFinite(minWidth) && minWidth > 0 ? Math.Min(minWidth, bestWorkArea.Width) : 100;
        double effectiveMinH = double.IsFinite(minHeight) && minHeight > 0 ? Math.Min(minHeight, bestWorkArea.Height) : 100;
        double width = Math.Clamp(savedDip.Width, effectiveMinW, bestWorkArea.Width);
        double height = Math.Clamp(savedDip.Height, effectiveMinH, bestWorkArea.Height);
        double left = Math.Clamp(savedDip.Left, bestWorkArea.Left, Math.Max(bestWorkArea.Left, bestWorkArea.Right - width));
        double top = Math.Clamp(savedDip.Top, bestWorkArea.Top, Math.Max(bestWorkArea.Top, bestWorkArea.Bottom - height));
        return new Rect(left, top, width, height);
    }

    internal static IReadOnlyList<Rect> GetMonitorWorkAreasDip()
    {
        var areas = new List<Rect>();
        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (nint hMonitor, nint _, ref RECT _, nint _) =>
            {
                var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(hMonitor, ref info))
                {
                    uint dpiX = 96;
                    uint dpiY = 96;
                    try
                    {
                        if (GetDpiForMonitor(hMonitor, MdtEffectiveDpi, out uint dx, out uint dy) == 0 && dx > 0 && dy > 0)
                        {
                            dpiX = dx;
                            dpiY = dy;
                        }
                    }
                    catch
                    {
                    }
                    double scaleX = 96.0 / dpiX;
                    double scaleY = 96.0 / dpiY;
                    double left = info.rcWork.Left * scaleX;
                    double top = info.rcWork.Top * scaleY;
                    double width = (info.rcWork.Right - info.rcWork.Left) * scaleX;
                    double height = (info.rcWork.Bottom - info.rcWork.Top) * scaleY;
                    if (width > 0 && height > 0)
                    {
                        areas.Add(new Rect(left, top, width, height));
                    }
                }
                return true;
            }, IntPtr.Zero);
        }
        catch
        {
        }

        if (areas.Count == 0)
        {
            Rect wa = SystemParameters.WorkArea;
            if (!wa.IsEmpty && wa.Width > 0 && wa.Height > 0)
            {
                areas.Add(wa);
            }
        }
        return areas;
    }

    private static bool TryGetFiniteDouble(JsonElement obj, string name, out double value)
    {
        value = 0;
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Number)
        {
            return false;
        }
        if (!el.TryGetDouble(out double d) || !double.IsFinite(d))
        {
            return false;
        }
        value = d;
        return true;
    }

    private delegate bool MonitorEnumProc(nint hMonitor, nint hdcMonitor, ref RECT lprcMonitor, nint dwData);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(nint hdc, nint lprcClip, MonitorEnumProc lpfnEnum, nint dwData);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint hMonitor, ref MONITORINFO lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint hMonitor, int dpiType, out uint dpiX, out uint dpiY);
}
