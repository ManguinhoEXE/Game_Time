namespace GameLauncher.UI.Wpf.Services;

using GameLauncher.Common.Models;
using GameLauncher.Common.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;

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
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const int SW_SHOW = 5;
    private const int SW_RESTORE = 9;
    private const int SW_MAXIMIZE = 3;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private static readonly IntPtr HWND_NOTOPMOST = new(-2);
    private static readonly IntPtr HWND_BOTTOM = new(1);

    private static readonly string[] IgnoredHelperProcessNames =
    {
        "crashpad_handler",
        "unitycrashhandler",
        "crashreportclient",
        "crs-handler",
        "ueprereqsetup",
        "easyanticheat",
        "eosbootstrapper"
    };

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

    /// <summary>
    /// Busca de forma inmediata (sin esperas largas) la ventana principal y si el proceso
    /// de un juego en sesión sigue vivo, funcionando incluso con juegos lanzados vía
    /// Steam/Epic o protegidos por EasyAntiCheat/BattlEye (QueryFullProcessImageName).
    /// </summary>
    public static (IntPtr Hwnd, bool ProcessAlive) FindRunningGameWindow(
        Process? launchedProcess,
        GameMetadata? game,
        IntPtr cachedHwnd = default)
    {
        if (game == null)
            return (IntPtr.Zero, false);

        var launcherPid = (uint)Environment.ProcessId;

        // 1. Validar handle cacheado si sigue existiendo (incluso si está minimizado/iconic)
        if (cachedHwnd != IntPtr.Zero && IsWindow(cachedHwnd))
        {
            GetWindowThreadProcessId(cachedHwnd, out var cachedPid);
            if (cachedPid != 0 && cachedPid != launcherPid && (IsWindowVisible(cachedHwnd) || IsIconic(cachedHwnd)))
            {
                return (cachedHwnd, true);
            }
        }

        bool processAlive = false;
        var matchingPids = new HashSet<uint>();

        // 2. Proceso directo (ejecutables propios / Ubisoft)
        if (launchedProcess != null && !IsLauncherHandlerSource(game))
        {
            try
            {
                if (!launchedProcess.HasExited)
                {
                    processAlive = true;
                    matchingPids.Add((uint)launchedProcess.Id);
                    launchedProcess.Refresh();
                    var mainHwnd = launchedProcess.MainWindowHandle;
                    if (mainHwnd != IntPtr.Zero && (IsWindowVisible(mainHwnd) || IsIconic(mainHwnd)))
                    {
                        return (mainHwnd, true);
                    }
                }
            }
            catch
            {
                // El handle pudo cerrarse
            }
        }

        // 3. Escanear procesos dentro de la carpeta raíz de instalación del juego
        var installRoot = GetGameInstallDirectory(game);
        var exactExe = NormalizePath(game.ExecutablePath ?? string.Empty);

        if (installRoot.Length > 0 || exactExe.Length > 0)
        {
            foreach (var proc in Process.GetProcesses())
            {
                using (proc)
                {
                    if (proc.Id <= 4 || proc.Id == Environment.ProcessId)
                        continue;

                    var imagePath = TryGetProcessImagePath(proc.Id);
                    if (string.IsNullOrEmpty(imagePath))
                        continue;

                    var normalizedImg = NormalizePath(imagePath);
                    var fileStem = Path.GetFileNameWithoutExtension(normalizedImg);
                    if (IgnoredHelperProcessNames.Any(h => fileStem.Contains(h, StringComparison.OrdinalIgnoreCase)))
                        continue;

                    bool matches = (exactExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                                    normalizedImg.Equals(exactExe, StringComparison.OrdinalIgnoreCase)) ||
                                   (installRoot.Length > 0 &&
                                    normalizedImg.StartsWith(installRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

                    if (matches)
                    {
                        processAlive = true;
                        matchingPids.Add((uint)proc.Id);
                    }
                }
            }
        }

        if (matchingPids.Count > 0)
        {
            var hwndByPid = FindWindowForPids(matchingPids);
            if (hwndByPid != IntPtr.Zero)
                return (hwndByPid, true);
        }

        // 4. Respaldo heurístico por título de ventana (también acepta minimizadas)
        var hwndByTitle = FindWindowByTitleAllowIconic(game.Title);
        if (hwndByTitle != IntPtr.Zero)
            return (hwndByTitle, true);

        return (IntPtr.Zero, processAlive);
    }

    public static bool IsForegroundWindowOfGame(Process? launchedProcess, GameMetadata? game, IntPtr cachedHwnd = default)
    {
        if (game == null)
            return false;

        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero)
            return false;

        if (cachedHwnd != IntPtr.Zero && fg == cachedHwnd)
            return true;

        GetWindowThreadProcessId(fg, out var fgPid);
        if (fgPid == 0 || fgPid == (uint)Environment.ProcessId)
            return false;

        if (launchedProcess != null && !IsLauncherHandlerSource(game))
        {
            try
            {
                if (!launchedProcess.HasExited && (uint)launchedProcess.Id == fgPid)
                    return true;
            }
            catch { }
        }

        var img = TryGetProcessImagePath((int)fgPid);
        if (!string.IsNullOrEmpty(img))
        {
            var normalizedImg = NormalizePath(img);
            var installRoot = GetGameInstallDirectory(game);
            var exactExe = NormalizePath(game.ExecutablePath ?? string.Empty);

            if (exactExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                normalizedImg.Equals(exactExe, StringComparison.OrdinalIgnoreCase))
                return true;

            if (installRoot.Length > 0 &&
                normalizedImg.StartsWith(installRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        var len = GetWindowTextLength(fg);
        if (len > 0)
        {
            var sb = new StringBuilder(len + 1);
            if (GetWindowText(fg, sb, sb.Capacity) > 0 &&
                GameWindowPlacementPolicy.TitleMatches(sb.ToString(), game.Title))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Trae la ventana del launcher al frente por encima de juegos fullscreen/borderless.
    /// Si <paramref name="keepTopmost"/> es true (modo Discord superpuesto), mantiene Topmost activo.
    /// </summary>
    public static void BringLauncherToFront(Window? launcherWindow, bool keepTopmost)
    {
        if (launcherWindow == null)
            return;

        try
        {
            if (launcherWindow.WindowState == WindowState.Minimized)
            {
                launcherWindow.WindowState = WindowState.Maximized;
            }

            var hwnd = new WindowInteropHelper(launcherWindow).Handle;
            if (hwnd == IntPtr.Zero)
            {
                launcherWindow.Topmost = keepTopmost;
                launcherWindow.Activate();
                launcherWindow.Focus();
                return;
            }

            if (IsIconic(hwnd))
            {
                ShowWindow(hwnd, SW_RESTORE);
            }

            // Pulso Topmost para superar juegos borderless fullscreen
            launcherWindow.Topmost = true;
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
            ForceForegroundWindow(hwnd);

            launcherWindow.Activate();
            launcherWindow.Focus();

            if (!keepTopmost)
            {
                launcherWindow.Topmost = false;
                SetWindowPos(hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("[WindowPlacement] Error trayendo launcher al frente", ex);
        }
    }

    /// <summary>
    /// Devuelve el foco y primer plano a la ventana del juego en ejecución y retira Topmost del launcher.
    /// </summary>
    public static bool BringGameWindowToFront(IntPtr gameHwnd, Window? launcherWindow)
    {
        if (gameHwnd == IntPtr.Zero || !IsWindow(gameHwnd))
            return false;

        try
        {
            IntPtr launcherHwnd = IntPtr.Zero;
            if (launcherWindow != null)
            {
                launcherWindow.Topmost = false;
                launcherHwnd = new WindowInteropHelper(launcherWindow).Handle;
                if (launcherHwnd != IntPtr.Zero)
                {
                    SetWindowPos(launcherHwnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
                }
            }

            if (IsIconic(gameHwnd))
            {
                ShowWindow(gameHwnd, SW_RESTORE);
            }
            else
            {
                ShowWindow(gameHwnd, SW_SHOW);
            }

            ForceForegroundWindow(gameHwnd);

            if (launcherHwnd != IntPtr.Zero)
            {
                SetWindowPos(launcherHwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }

            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error("[WindowPlacement] Error devolviendo foco al juego", ex);
            return false;
        }
    }

    /// <summary>
    /// Termina los procesos activos pertenecientes al juego en sesión (incluyendo juegos de Steam/Epic).
    /// </summary>
    public static async Task KillGameProcessesAsync(Process? launchedProcess, GameMetadata? game)
    {
        if (game == null)
            return;

        await Task.Run(() =>
        {
            if (launchedProcess != null && !IsLauncherHandlerSource(game))
            {
                try
                {
                    if (!launchedProcess.HasExited)
                    {
                        launchedProcess.Kill(entireProcessTree: true);
                        launchedProcess.WaitForExit(2000);
                    }
                }
                catch { }
            }

            var installRoot = GetGameInstallDirectory(game);
            var exactExe = NormalizePath(game.ExecutablePath ?? string.Empty);
            if (installRoot.Length == 0 && exactExe.Length == 0)
                return;

            foreach (var proc in Process.GetProcesses())
            {
                using (proc)
                {
                    if (proc.Id <= 4 || proc.Id == Environment.ProcessId)
                        continue;

                    var img = TryGetProcessImagePath(proc.Id);
                    if (string.IsNullOrEmpty(img))
                        continue;

                    var normalizedImg = NormalizePath(img);
                    bool matches = (exactExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                                    normalizedImg.Equals(exactExe, StringComparison.OrdinalIgnoreCase)) ||
                                   (installRoot.Length > 0 &&
                                    normalizedImg.StartsWith(installRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

                    if (!matches)
                        continue;

                    try
                    {
                        proc.Kill(entireProcessTree: true);
                        proc.WaitForExit(1500);
                    }
                    catch { }
                }
            }
        }).ConfigureAwait(false);
    }

    private static bool IsLauncherHandlerSource(GameMetadata game) =>
        game.Source == GameSource.Steam || game.Source == GameSource.Epic;

    private static string GetGameInstallDirectory(GameMetadata game)
    {
        var normalized = NormalizePath(game.ExecutablePath ?? string.Empty);
        if (normalized.Length == 0)
            return string.Empty;

        if (game.Source == GameSource.Epic || !normalized.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return normalized;

        if (game.Source == GameSource.Steam)
        {
            const string marker = @"\steamapps\common\";
            var idx = normalized.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                var afterCommon = idx + marker.Length;
                var nextSep = normalized.IndexOf(Path.DirectorySeparatorChar, afterCommon);
                return nextSep > afterCommon ? normalized.Substring(0, nextSep) : normalized;
            }
        }

        return Path.GetDirectoryName(normalized) ?? string.Empty;
    }

    private static string? TryGetProcessImagePath(int processId)
    {
        IntPtr hProcess = IntPtr.Zero;
        try
        {
            hProcess = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
            if (hProcess == IntPtr.Zero)
                return null;

            var buffer = new StringBuilder(1024);
            int size = buffer.Capacity;
            return QueryFullProcessImageName(hProcess, 0, buffer, ref size)
                ? buffer.ToString(0, size)
                : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hProcess != IntPtr.Zero)
                CloseHandle(hProcess);
        }
    }

    private static IntPtr FindWindowForPids(HashSet<uint> pids)
    {
        IntPtr best = IntPtr.Zero;
        int bestArea = -1;

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) && !IsIconic(hwnd))
                return true;

            GetWindowThreadProcessId(hwnd, out var pid);
            if (!pids.Contains(pid))
                return true;

            if (IsIconic(hwnd))
            {
                best = hwnd;
                return false;
            }

            if (!GetWindowRect(hwnd, out var rect))
                return true;

            int w = rect.Right - rect.Left;
            int h = rect.Bottom - rect.Top;
            if (w < 160 || h < 120)
                return true;

            int area = w * h;
            if (area > bestArea)
            {
                bestArea = area;
                best = hwnd;
            }

            return true;
        }, IntPtr.Zero);

        return best;
    }

    private static IntPtr FindWindowByTitleAllowIconic(string gameTitle)
    {
        if (string.IsNullOrWhiteSpace(gameTitle))
            return IntPtr.Zero;

        var found = IntPtr.Zero;
        var launcherPid = (uint)Environment.ProcessId;

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) && !IsIconic(hwnd))
                return true;

            if (!IsIconic(hwnd) && !HasUsableSize(hwnd))
                return true;

            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == launcherPid)
                return true;

            var length = GetWindowTextLength(hwnd);
            if (length <= 0)
                return true;

            var buffer = new StringBuilder(length + 1);
            if (GetWindowText(hwnd, buffer, buffer.Capacity) <= 0)
                return true;

            if (!GameWindowPlacementPolicy.TitleMatches(buffer.ToString(), gameTitle))
                return true;

            found = hwnd;
            return false;
        }, IntPtr.Zero);

        return found;
    }

    private static void ForceForegroundWindow(IntPtr targetHwnd)
    {
        var fgHwnd = GetForegroundWindow();
        if (fgHwnd == targetHwnd)
            return;

        uint fgThread = fgHwnd != IntPtr.Zero ? GetWindowThreadProcessId(fgHwnd, out _) : 0;
        uint currentThread = GetCurrentThreadId();
        bool attached = false;

        try
        {
            if (fgThread != 0 && fgThread != currentThread)
            {
                attached = AttachThreadInput(fgThread, currentThread, true);
            }

            BringWindowToTop(targetHwnd);
            SetForegroundWindow(targetHwnd);
        }
        finally
        {
            if (attached)
            {
                AttachThreadInput(fgThread, currentThread, false);
            }
        }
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

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint processAccess, bool bInheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(
        IntPtr hProcess,
        int dwFlags,
        StringBuilder lpExeName,
        ref int lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
