namespace GameLauncher.Input.SDL.Implementations;

using GameLauncher.Common.Contracts;
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

public class KeyboardGamepadInput : IGamepadInput
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int VK_F12 = 0x7B;

    private LowLevelKeyboardProc? _keyboardProc;
    private IntPtr _hookId = IntPtr.Zero;

    public event EventHandler? HomeTogglePressed;
    public event EventHandler? HomeHoldPressed;
    public event EventHandler<GamepadInputEventArgs>? GamepadConnected;
    public event EventHandler<GamepadInputEventArgs>? GamepadDisconnected;
    public event EventHandler<GamepadButtonEventArgs>? ButtonPressed;
    public event EventHandler<GamepadNavigationEventArgs>? NavigationRequested;

    public void Initialize()
    {
        _keyboardProc = HookCallback;
        _hookId = SetHook(_keyboardProc);
        GamepadConnected?.Invoke(this, new GamepadInputEventArgs { GamepadIndex = 0 });
    }

    public void Shutdown()
    {
        if (_hookId != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookId);
            _hookId = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        Shutdown();
    }

    public void Vibrate(int controllerIndex, ushort leftMotor, ushort rightMotor)
    {
        // Keyboard input no tiene vibración, no hacer nada
    }

    public void StopPolling()
    {
        // Keyboard input no requiere polling, no hacer nada
    }

    public void StartPolling()
    {
        // Keyboard input no requiere polling, no hacer nada
    }

    /// <summary>
    /// Sin efecto en teclado: F12 siempre llega (es la única función).
    /// </summary>
    public bool SuppressNavigation { get; set; }

    public ControllerType DetectedType => ControllerType.Generic;
    public string ControllerName => "Keyboard";

    private IntPtr SetHook(LowLevelKeyboardProc proc)
    {
        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        return SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(curModule?.ModuleName), 0);
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && wParam == (IntPtr)WM_KEYDOWN)
        {
            var vkCode = Marshal.ReadInt32(lParam);
            if (vkCode == VK_F12)
            {
                HomeTogglePressed?.Invoke(this, EventArgs.Empty);
            }
        }

        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);
}
