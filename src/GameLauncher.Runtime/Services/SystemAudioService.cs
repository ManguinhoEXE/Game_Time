namespace GameLauncher.Runtime.Services;

using System;
using System.Runtime.InteropServices;

/// <summary>
/// Control del volumen maestro del sistema mediante la API Core Audio (MMDevice).
/// No requiere paquetes adicionales: usa COM interop directo con IAudioEndpointVolume.
/// </summary>
public static class SystemAudioService
{
    private static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IID_IAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");

    private const int ERender = 0;
    private const int EConsole = 0;
    private const int CLSCTX_ALL = 23;

    public static float GetMasterVolume()
    {
        try
        {
            var enumerator = CreateEnumerator();
            try
            {
                enumerator.GetDefaultAudioEndpoint(ERender, EConsole, out var device);
                try
                {
                var iid = IID_IAudioEndpointVolume;
                    device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var volume);
                    try
                    {
                        volume.GetMasterVolumeLevelScalar(out var level);
                        return level;
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(volume);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(device);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(enumerator);
            }
        }
        catch
        {
            return 0f;
        }
    }

    public static void SetMasterVolume(float level)
    {
        try
        {
            var clamped = Math.Clamp(level, 0f, 1f);
            var enumerator = CreateEnumerator();
            try
            {
                enumerator.GetDefaultAudioEndpoint(ERender, EConsole, out var device);
                try
                {
                var iid = IID_IAudioEndpointVolume;
                    device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var volume);
                    try
                    {
                        volume.SetMasterVolumeLevelScalar(clamped, Guid.Empty);
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(volume);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(device);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(enumerator);
            }
        }
        catch
        {
            // Si falla el volumen del dispositivo de audio, no romper la UI
        }
    }

    public static bool TryGetMute(out bool isMuted)
    {
        isMuted = false;
        try
        {
            var enumerator = CreateEnumerator();
            try
            {
                enumerator.GetDefaultAudioEndpoint(ERender, EConsole, out var device);
                try
                {
                var iid = IID_IAudioEndpointVolume;
                    device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var volume);
                    try
                    {
                        volume.GetMute(out isMuted);
                        return true;
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(volume);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(device);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(enumerator);
            }
        }
        catch
        {
            return false;
        }
    }

    public static void SetMute(bool mute)
    {
        try
        {
            var enumerator = CreateEnumerator();
            try
            {
                enumerator.GetDefaultAudioEndpoint(ERender, EConsole, out var device);
                try
                {
                var iid = IID_IAudioEndpointVolume;
                    device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var volume);
                    try
                    {
                        volume.SetMute(mute, Guid.Empty);
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(volume);
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(device);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(enumerator);
            }
        }
        catch
        {
        }
    }

    private static IMMDeviceEnumerator CreateEnumerator()
    {
        var type = Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator)
            ?? throw new InvalidOperationException("No se pudo crear MMDeviceEnumerator");
        return (IMMDeviceEnumerator)Activator.CreateInstance(type)!;
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig]
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        [PreserveSig]
        int GetDevice(string id, out IMMDevice device);
        [PreserveSig]
        int RegisterEndpointNotificationCallback(IntPtr client);
        [PreserveSig]
        int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948807E363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.Interface)] out IAudioEndpointVolume volume);
        [PreserveSig]
        int OpenPropertyStore(int access, out IntPtr properties);
        [PreserveSig]
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig]
        int GetState(out int state);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig]
        int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig]
        int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig]
        int GetChannelCount(out uint count);
        [PreserveSig]
        int SetMasterVolumeLevel(float level, Guid eventContext);
        [PreserveSig]
        int SetMasterVolumeLevelScalar(float level, Guid eventContext);
        [PreserveSig]
        int GetMasterVolumeLevel(out float level);
        [PreserveSig]
        int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig]
        int SetChannelVolumeLevel(uint channel, float level, Guid eventContext);
        [PreserveSig]
        int SetChannelVolumeLevelScalar(uint channel, float level, Guid eventContext);
        [PreserveSig]
        int GetChannelVolumeLevel(uint channel, out float level);
        [PreserveSig]
        int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig]
        int SetMute(bool mute, Guid eventContext);
        [PreserveSig]
        int GetMute(out bool mute);
    }
}