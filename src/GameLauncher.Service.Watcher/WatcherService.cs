namespace GameLauncher.Service.Watcher;

using GameLauncher.Common.Contracts;
using GameLauncher.Input.SDL.Implementations;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Servicio residente (tray/minimizado) que escucha HomeToggle y abre/trae el Launcher.
/// </summary>
public class WatcherService
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr FindWindow(string? lpClassName, string lpWindowName);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private const int SW_RESTORE = 9;
    private const int SW_MAXIMIZE = 3;

    private IGamepadInput? _gamepadInput;
    private const string LauncherWindowTitle = "Game Launcher";
    private const string LauncherExePath = "GameLauncher.UI.Wpf.exe";

    public async Task Start()
    {
        try
        {
            _gamepadInput = new KeyboardGamepadInput();
            _gamepadInput.HomeTogglePressed += OnHomeTogglePressed;
            _gamepadInput.Initialize();

            Console.WriteLine("[Watcher] Servicio iniciado. Escuchando HomeToggle...");

            await Task.Delay(Timeout.Infinite);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Watcher] Error: {ex.Message}");
        }
    }

    private void OnHomeTogglePressed(object? sender, EventArgs e)
    {
        Console.WriteLine("[Watcher] HomeToggle detectado");

        var launcherWindow = FindWindow(null, LauncherWindowTitle);

        if (launcherWindow != IntPtr.Zero)
        {
            ShowWindow(launcherWindow, SW_RESTORE);
            SetForegroundWindow(launcherWindow);
            Console.WriteLine("[Watcher] Launcher traído al frente");
        }
        else
        {
            try
            {
                var appDir = AppDomain.CurrentDomain.BaseDirectory;
                var exePath = Path.Combine(appDir, LauncherExePath);

                if (File.Exists(exePath))
                {
                    Process.Start(exePath);
                    Console.WriteLine("[Watcher] Launcher iniciado");
                }
                else
                {
                    Console.WriteLine($"[Watcher] No se encontró: {exePath}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Watcher] Error al iniciar Launcher: {ex.Message}");
            }
        }
    }

    public void Stop()
    {
        _gamepadInput?.Shutdown();
        _gamepadInput?.Dispose();
    }
}

public static class Program
{
    public static async Task Main(string[] args)
    {
        var service = new WatcherService();
        Console.CancelKeyPress += (s, e) =>
        {
            e.Cancel = true;
            service.Stop();
            Environment.Exit(0);
        };

        await service.Start();
    }
}
