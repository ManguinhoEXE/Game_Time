namespace GameLauncher.UI.Wpf.Services;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

/// <summary>Monitor físico detectado por el sistema (resolución y DPI reales).</summary>
public sealed record MonitorInfo(int Index, string DeviceName, Rect Bounds, bool IsPrimary, uint Dpi)
{
    public int Width => (int)Bounds.Width;
    public int Height => (int)Bounds.Height;

    public double Scale => Dpi / 96.0;
    public int DpiPercent => (int)Math.Round(Scale * 100);

    public string DisplayName =>
        IsPrimary ? $"Pantalla {Index + 1} · Principal" : $"Pantalla {Index + 1}";

    public string Resolution => $"{Width} × {Height}";
}

/// <summary>
/// Enumera los monitores conectados (Win32) y mueve la ventana del launcher
/// al monitor elegido en Ajustes. Sin dependencias de WinForms.
/// </summary>
public static class MonitorService
{
    private const uint MONITORINFOF_PRIMARY = 0x1;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const int MDT_EFFECTIVE_DPI = 0;
    private const uint MONITOR_DEFAULTTONEAREST = 2;

    public static IReadOnlyList<MonitorInfo> GetMonitors()
    {
        var raw = new List<MonitorInfo>();

        try
        {
            var handle = GCHandle.Alloc(raw);
            try
            {
                EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, EnumCallback, GCHandle.ToIntPtr(handle));
            }
            finally
            {
                handle.Free();
            }
        }
        catch
        {
            return Array.Empty<MonitorInfo>();
        }

        // Principal primero y luego de izquierda a derecha: índices estables
        // para el valor persistido en settings.
        return raw
            .OrderByDescending(m => m.IsPrimary)
            .ThenBy(m => m.Bounds.Left)
            .ThenBy(m => m.Bounds.Top)
            .Select((m, i) => m with { Index = i })
            .ToList();
    }

    public static MonitorInfo? GetMonitor(int index)
    {
        var monitors = GetMonitors();
        return monitors.FirstOrDefault(m => m.Index == index) ?? monitors.FirstOrDefault();
    }

    /// <summary>Monitor físico donde está la ventana (resolución y DPI reales).</summary>
    public static MonitorInfo? GetMonitorForWindow(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
            return null;

        var handle = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (handle == IntPtr.Zero)
            return null;

        var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
        if (!GetMonitorInfo(handle, ref info))
            return null;

        var width = info.rcMonitor.Right - info.rcMonitor.Left;
        var height = info.rcMonitor.Bottom - info.rcMonitor.Top;
        var bounds = new Rect(info.rcMonitor.Left, info.rcMonitor.Top, width, height);
        var device = (info.szDevice ?? "").TrimStart('\\', '.');

        uint dpi = 96;
        if (GetDpiForMonitor(handle, MDT_EFFECTIVE_DPI, out var dpiX, out _) == 0 && dpiX > 0)
            dpi = dpiX;

        var known = GetMonitors().FirstOrDefault(m => m.Bounds == bounds);
        return new MonitorInfo(known?.Index ?? 0, device, bounds, known?.IsPrimary ?? false, dpi);
    }

    /// <summary>Mueve y maximiza la ventana en el monitor indicado.</summary>
    public static bool ApplyToWindow(Window window, int index)
    {
        var monitors = GetMonitors();
        if (monitors.Count == 0)
            return false;

        var monitor = monitors.FirstOrDefault(m => m.Index == index) ?? monitors[0];
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
            return false;

        window.WindowState = WindowState.Normal;

        SetWindowPos(
            hwnd,
            IntPtr.Zero,
            (int)monitor.Bounds.Left,
            (int)monitor.Bounds.Top,
            monitor.Width,
            monitor.Height,
            SWP_NOZORDER | SWP_NOACTIVATE);

        window.WindowState = WindowState.Maximized;
        return true;
    }

    private static bool EnumCallback(IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data)
    {
        try
        {
            var monitors = (List<MonitorInfo>)GCHandle.FromIntPtr(data).Target!;
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };

            if (GetMonitorInfo(hMonitor, ref info))
            {
                var width = info.rcMonitor.Right - info.rcMonitor.Left;
                var height = info.rcMonitor.Bottom - info.rcMonitor.Top;
                var device = (info.szDevice ?? "").TrimStart('\\', '.');

                // DPI efectivo del monitor (para PerMonitorV2). Si falla, 96.
                uint dpi = 96;
                if (GetDpiForMonitor(hMonitor, MDT_EFFECTIVE_DPI, out var dpiX, out _) == 0 && dpiX > 0)
                    dpi = dpiX;

                monitors.Add(new MonitorInfo(
                    monitors.Count,
                    device,
                    new Rect(info.rcMonitor.Left, info.rcMonitor.Top, width, height),
                    (info.dwFlags & MONITORINFOF_PRIMARY) != 0,
                    dpi));
            }
        }
        catch
        {
            // Ignorar monitores que no se puedan leer
        }

        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);
}
