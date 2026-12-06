namespace GameLauncher.UI.Wpf.Services;

using GameLauncher.Common.Models;
using GameLauncher.Common.Services;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Reubica la ventana del juego lanzado en el mismo monitor donde está el
/// launcher. Funciona con juegos de ejecución directa y con los lanzados por
/// Steam/Epic (en ese caso el proceso devuelto es el handler del launcher y
/// hay que localizar el proceso real del juego).
///
/// Nunca lanza: un fallo de reubicación no debe impedir jugar.
/// </summary>
public static class GameWindowPlacementService
{
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const int SW_RESTORE = 9;
    private const int SW_MAXIMIZE = 3;

    private static readonly TimeSpan DirectWindowTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan LauncherGameTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan TitleFallbackTimeout = TimeSpan.FromSeconds(20);

    // Reintentos: algunos juegos recentran su ventana al entrar en modo
    // ventana/pantalla completa después de crearla.
    private static readonly int[] RetryDelaysMs = { 0, 1200, 2500 };

    /// <summary>
    /// Mueve y maximiza la ventana del juego en <paramref name="target"/>.
    /// Se ejecuta en segundo plano y no bloquea el lanzamiento.
    /// </summary>
    public static async Task PlaceOnMonitorAsync(
        Process? launchedProcess,
        GameMetadata game,
        MonitorInfo? target,
        CancellationToken cancellationToken = default)
    {
        if (game == null || target == null)
        {
            return;
        }

        try
        {
            var hwnd = await ResolveGameWindowAsync(launchedProcess, game, cancellationToken)
                .ConfigureAwait(false);

            if (hwnd == IntPtr.Zero)
            {
                AppLogger.Info($"[WindowPlacement] No se encontró la ventana de '{game.Title}'.");
                return;
            }

            foreach (var delay in RetryDelaysMs)
            {
                if (delay > 0)
                {
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }

                if (!IsWindow(hwnd))
                {
                    hwnd = await ResolveGameWindowAsync(launchedProcess, game, cancellationToken)
                        .ConfigureAwait(false);
                    if (hwnd == IntPtr.Zero)
                    {
                        break;
                    }
                }

                if (IsOnTargetMonitor(hwnd, target))
                {
                    continue;
                }

                MoveAndMaximize(hwnd, target);
                AppLogger.Info(
                    $"[WindowPlacement] '{game.Title}' movida a {target.DisplayName} " +
                    $"({target.Width}×{target.Height}).");
            }
        }
        catch (OperationCanceledException)
        {
            // El launcher se cerró o la sesión terminó: nada que hacer.
        }
        catch (Exception ex)
        {
            AppLogger.Error($"[WindowPlacement] Error reubicando '{game.Title}'", ex);
        }
    }

    private static async Task<IntPtr> ResolveGameWindowAsync(
        Process? launchedProcess,
        GameMetadata game,
        CancellationToken cancellationToken)
    {
        if (game.Source == GameSource.Steam || game.Source == GameSource.Epic)
        {
            // El proceso devuelto por Process.Start es el handler del launcher:
            // el juego real es otro proceso y tarda en aparecer.
            var byPath = await WaitForWindowByPathAsync(game, cancellationToken).ConfigureAwait(false);
            if (byPath != IntPtr.Zero)
            {
                return byPath;
            }

            // Fallback heurístico si MainModule no es accesible (anti-cheat).
            return await WaitForWindowByTitleAsync(game.Title, cancellationToken).ConfigureAwait(false);
        }

        return launchedProcess == null
            ? IntPtr.Zero
            : await WaitForMainWindowAsync(launchedProcess, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IntPtr> WaitForMainWindowAsync(Process process, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + DirectWindowTimeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                process.Refresh();
                var hwnd = process.MainWindowHandle;
                if (hwnd != IntPtr.Zero && IsWindowVisible(hwnd) && HasUsableSize(hwnd))
                {
                    return hwnd;
                }
            }
            catch (InvalidOperationException)
            {
                return IntPtr.Zero;
            }

            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }

        return IntPtr.Zero;
    }

    private static async Task<IntPtr> WaitForWindowByPathAsync(GameMetadata game, CancellationToken cancellationToken)
    {
        var targetPath = NormalizePath(game.ExecutablePath ?? string.Empty);
        if (targetPath.Length == 0)
        {
            return IntPtr.Zero;
        }

        // Epic guarda la carpeta de instalación; Steam, el .exe exacto.
        var folderMode = game.Source == GameSource.Epic ||
                         !targetPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

        var deadline = DateTime.UtcNow + LauncherGameTimeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            foreach (var candidate in Process.GetProcesses())
            {
                using (candidate)
                {
                    if (candidate.Id == Environment.ProcessId)
                    {
                        continue;
                    }

                    string? modulePath;
                    try
                    {
                        modulePath = candidate.MainModule?.FileName;
                    }
                    catch
                    {
                        // Proceso protegido/elevado: no podemos leer su ruta.
                        continue;
                    }

                    if (string.IsNullOrEmpty(modulePath) ||
                        !PathMatches(NormalizePath(modulePath), targetPath, folderMode))
                    {
                        continue;
                    }

                    try
                    {
                        var hwnd = candidate.MainWindowHandle;
                        if (hwnd != IntPtr.Zero && IsWindowVisible(hwnd) && HasUsableSize(hwnd))
                        {
                            return hwnd;
                        }
                    }
                    catch (InvalidOperationException)
                    {
                        // El proceso terminó entre la enumeración y la lectura.
                    }
                }
            }

            await Task.Delay(700, cancellationToken).ConfigureAwait(false);
        }

        return IntPtr.Zero;
    }

    private static async Task<IntPtr> WaitForWindowByTitleAsync(string gameTitle, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + TitleFallbackTimeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var hwnd = FindWindowByTitle(gameTitle);
            if (hwnd != IntPtr.Zero)
            {
                return hwnd;
            }

            await Task.Delay(700, cancellationToken).ConfigureAwait(false);
        }

        return IntPtr.Zero;
    }

    private static IntPtr FindWindowByTitle(string gameTitle)
    {
        var found = IntPtr.Zero;
        var launcherPid = (uint)Environment.ProcessId;

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || !HasUsableSize(hwnd))
            {
                return true;
            }

            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == launcherPid)
            {
                return true;
            }

            var length = GetWindowTextLength(hwnd);
            if (length <= 0)
            {
                return true;
            }

            var buffer = new StringBuilder(length + 1);
            if (GetWindowText(hwnd, buffer, buffer.Capacity) <= 0)
            {
                return true;
            }

            if (!GameWindowPlacementPolicy.TitleMatches(buffer.ToString(), gameTitle))
            {
                return true;
            }

            found = hwnd;
            return false;
        }, IntPtr.Zero);

        return found;
    }

    private static bool IsOnTargetMonitor(IntPtr hwnd, MonitorInfo target)
    {
        if (!GetWindowRect(hwnd, out var rect))
        {
            return false;
        }

        var window = new GameWindowPlacementPolicy.Bounds(rect.Left, rect.Top, rect.Right, rect.Bottom);
        if (window.Width <= 0 || window.Height <= 0)
        {
            return false;
        }

        var monitor = new GameWindowPlacementPolicy.Bounds(
            (int)target.Bounds.Left,
            (int)target.Bounds.Top,
            (int)target.Bounds.Right,
            (int)target.Bounds.Bottom);

        return GameWindowPlacementPolicy.IsCenterInside(window, monitor);
    }

    private static void MoveAndMaximize(IntPtr hwnd, MonitorInfo target)
    {
        if (IsIconic(hwnd))
        {
            ShowWindow(hwnd, SW_RESTORE);
        }

        var moved = SetWindowPos(
            hwnd,
            IntPtr.Zero,
            (int)target.Bounds.Left,
            (int)target.Bounds.Top,
            target.Width,
            target.Height,
            SWP_NOZORDER | SWP_SHOWWINDOW);

        if (moved)
        {
            ShowWindow(hwnd, SW_MAXIMIZE);
        }
    }

    private static bool HasUsableSize(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out var rect))
        {
            return false;
        }

        return rect.Right - rect.Left >= 160 && rect.Bottom - rect.Top >= 120;
    }

    private static string NormalizePath(string path)
    {
        var trimmed = path.Trim().Trim('"');
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        try
        {
            return Path.GetFullPath(Environment.ExpandEnvironmentVariables(trimmed))
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return trimmed.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }

    private static bool PathMatches(string candidate, string target, bool folderMode)
    {
        if (candidate.Length == 0)
        {
            return false;
        }

        if (!folderMode)
        {
            return candidate.Equals(target, StringComparison.OrdinalIgnoreCase);
        }

        return candidate.StartsWith(
            target + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int X,
        int Y,
        int cx,
        int cy,
        uint uFlags);
}
