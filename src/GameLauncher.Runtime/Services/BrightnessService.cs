namespace GameLauncher.Runtime.Services;

using System;
using System.Runtime.InteropServices;
using System.Management;

/// <summary>
/// Control de brillo del sistema.
/// - Laptops: usa WMI (WmiMonitorBrightness / WmiMonitorBrightnessMethods).
/// - Monitores externos con DDC/CI: usa dxva2.dll (SetMonitorBrightness).
/// Devuelve false si no hay forma de controlar el brillo (monitor sin DDC/CI).
/// </summary>
public static class BrightnessService
{
    public static bool IsSupported()
    {
        return TryGetBrightness(out _);
    }

    public static bool TryGetBrightness(out int brightness)
    {
        brightness = -1;

        if (TryGetWmiBrightness(out brightness))
            return true;

        if (TryGetMonitorBrightnessDxva(out brightness))
            return true;

        return false;
    }

    public static bool TrySetBrightness(int brightness)
    {
        var clamped = Math.Clamp(brightness, 0, 100);

        if (TrySetWmiBrightness(clamped))
            return true;

        if (TrySetMonitorBrightnessDxva(clamped))
            return true;

        return false;
    }

    private static bool TryGetWmiBrightness(out int brightness)
    {
        brightness = -1;
        try
        {
            var scope = new ManagementScope(@"\\.\root\wmi");
            var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT CurrentBrightness FROM WmiMonitorBrightness"));
            foreach (ManagementObject obj in searcher.Get())
            {
                using (obj)
                {
                    brightness = Convert.ToInt32(obj["CurrentBrightness"]);
                    return true;
                }
            }
        }
        catch
        {
        }

        return false;
    }

    private static bool TrySetWmiBrightness(int brightness)
    {
        try
        {
            var scope = new ManagementScope(@"\\.\root\wmi");
            var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM WmiMonitorBrightnessMethods"));
            foreach (ManagementObject obj in searcher.Get())
            {
                using (obj)
                {
                    var args = new object[] { 1, (byte)brightness };
                    obj.InvokeMethod("WmiSetBrightness", args);
                    return true;
                }
            }
        }
        catch
        {
        }

        return false;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR
    {
        public IntPtr hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szPhysicalMonitorDescription;
    }

    [DllImport("dxva2.dll")]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint pdwNumberOfPhysicalMonitors);

    [DllImport("dxva2.dll")]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint dwPhysicalMonitorArraySize, [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll")]
    private static extern bool DestroyPhysicalMonitors(uint dwPhysicalMonitorArraySize, [In] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll")]
    private static extern bool GetMonitorBrightness(IntPtr hMonitor, out uint pdwMinimumBrightness, out uint pdwCurrentBrightness, out uint pdwMaximumBrightness);

    [DllImport("dxva2.dll")]
    private static extern bool SetMonitorBrightness(IntPtr hMonitor, uint dwNewBrightness);

    private static bool TryGetMonitorBrightnessDxva(out int brightness)
    {
        brightness = -1;
        try
        {
            var hwnd = System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle;
            if (hwnd == IntPtr.Zero)
                hwnd = FindWindow(null, "Game Launcher");
            var hMonitor = MonitorFromWindow(hwnd, 1);

            if (hMonitor == IntPtr.Zero)
                return false;

            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0)
                return false;

            var monitors = new PHYSICAL_MONITOR[count];
            if (!GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
                return false;

            try
            {
                if (!GetMonitorBrightness(monitors[0].hPhysicalMonitor, out uint min, out uint current, out uint max))
                    return false;

                if (max <= min)
                    return false;

                brightness = (int)((current - min) * 100.0 / (max - min));
                return true;
            }
            finally
            {
                DestroyPhysicalMonitors(count, monitors);
            }
        }
        catch
        {
            return false;
        }
    }

    private static bool TrySetMonitorBrightnessDxva(int brightness)
    {
        try
        {
            var hwnd = System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle;
            if (hwnd == IntPtr.Zero)
                hwnd = FindWindow(null, "Game Launcher");
            var hMonitor = MonitorFromWindow(hwnd, 1);

            if (hMonitor == IntPtr.Zero)
                return false;

            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0)
                return false;

            var monitors = new PHYSICAL_MONITOR[count];
            if (!GetPhysicalMonitorsFromHMONITOR(hMonitor, count, monitors))
                return false;

            try
            {
                if (!GetMonitorBrightness(monitors[0].hPhysicalMonitor, out uint min, out uint current, out uint max))
                    return false;

                if (max <= min)
                    return false;

                var target = (uint)(min + (max - min) * brightness / 100.0);
                return SetMonitorBrightness(monitors[0].hPhysicalMonitor, target);
            }
            finally
            {
                DestroyPhysicalMonitors(count, monitors);
            }
        }
        catch
        {
            return false;
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? className, string windowName);
}