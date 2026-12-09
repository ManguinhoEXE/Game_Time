namespace GameLauncher.UI.Wpf.Services;

using GameLauncher.Common.Contracts;
using GameLauncher.Common.Models;
using GameLauncher.Common.Services;
using GameLauncher.Runtime.StateMachine;
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

/// <summary>
/// Sesión de juego: posee el proceso en ejecución, el ciclo de estados
/// (Launching/InGame/Returning/Idle), la suspensión temporal al volver al
/// launcher/overlay de Discord y la reanudación de la ventana del juego.
/// No toca el árbol visual de controles; la UI se suscribe a sus eventos.
/// </summary>
public sealed class GameSessionService
{
    private readonly ILauncherStateMachine _stateMachine;
    private readonly IGameLauncher _launcher;
    private readonly IGameDatabase _database;
    private CancellationTokenSource? _watchdogCts;
    private bool _hasObservedRealGameProcess;

    /// <summary>Proceso activo, compartido para servicios de runtime.</summary>
    public static System.Diagnostics.Process? ActiveGameProcess { get; private set; }

    public GameSessionService(ILauncherStateMachine stateMachine, IGameLauncher launcher, IGameDatabase database)
    {
        _stateMachine = stateMachine ?? throw new ArgumentNullException(nameof(stateMachine));
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _database = database ?? throw new ArgumentNullException(nameof(database));

        _stateMachine.StateChanged += (_, args) =>
            StateChanged?.Invoke(this, args);
    }

    public LauncherState CurrentState => _stateMachine.CurrentState;
    public GameMetadata? RunningGame { get; private set; }
    public System.Diagnostics.Process? RunningProcess { get; private set; }
    public IntPtr LastKnownGameHwnd { get; private set; }
    public DateTime LastLaunchTimeUtc { get; private set; }
    public DateTime LastResumeTimeUtc { get; private set; }
    public bool HasRunningProcess => RunningGame != null;

    /// <summary>
    /// True cuando el jugador está dentro del juego (mando suprimido en el launcher);
    /// False cuando pausó hacia el Home o abrió Discord superpuesto.
    /// </summary>
    public bool IsGameInForeground { get; private set; }

    public event EventHandler<LauncherStateChangedEventArgs>? StateChanged;
    public event EventHandler? SessionActivityChanged;

    public bool IsRunningGame(string? gameId) =>
        RunningGame != null &&
        !string.IsNullOrEmpty(gameId) &&
        string.Equals(RunningGame.Id, gameId, StringComparison.Ordinal);

    /// <summary>
    /// Lanza el juego y transiciona a InGame. Devuelve false si falló
    /// (en ese caso ya volvió a Idle). La vibración/sonido es cosa de la UI.
    /// </summary>
    public async Task<bool> TryLaunchAsync(GameMetadata game)
    {
        if (RunningGame != null)
            return true; // ya hay una partida viva: se reanuda o cierra explícitamente

        StopWatchdog();
        _stateMachine.TransitionToLaunching();
        LastLaunchTimeUtc = DateTime.UtcNow;
        LastKnownGameHwnd = IntPtr.Zero;
        _hasObservedRealGameProcess = false;

        try
        {
            await _database.UpdateRecentGame(game.Id);

            RunningGame = game;
            RunningProcess = await _launcher.LaunchGame(game);
            ActiveGameProcess = RunningProcess;
            IsGameInForeground = true;

            var usesOwnLauncher = IsLauncherSource(game);
            if (RunningProcess != null && !usesOwnLauncher)
            {
                _hasObservedRealGameProcess = true;
                RunningProcess.EnableRaisingEvents = true;
                RunningProcess.Exited += RunningProcess_Exited;
            }

            AppLogger.Info($"[Session] Juego lanzado: {game.Title} ({game.Id})");
            _stateMachine.TransitionToInGame(RunningProcess!, usesOwnLauncher);
            StartWatchdog();
            SessionActivityChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error("[Session] Error al iniciar juego", ex);
            ClearSession();
            _stateMachine.TransitionToIdle();
            SessionActivityChanged?.Invoke(this, EventArgs.Empty);
            LaunchFailed?.Invoke(this, ex);
            return false;
        }
    }

    /// <summary>Fallo de lanzamiento para que la UI muestre toast/sonido.</summary>
    public event EventHandler<Exception>? LaunchFailed;

    /// <summary>Steam/Epic lanzan su proceso real como hijo independiente.</summary>
    public static bool IsLauncherSource(GameMetadata game) =>
        game.Source == GameSource.Steam || game.Source == GameSource.Epic;

    /// <summary>
    /// Suspende temporalmente el modo juego (sin cerrarlo ni borrar la sesión)
    /// para navegar por el Home o por Discord superpuesto con el mando.
    /// </summary>
    public void SuspendToLauncher()
    {
        if (RunningGame == null)
            return;

        if (!IsGameInForeground)
            return;

        IsGameInForeground = false;
        AppLogger.Info($"[Session] Partida en segundo plano para usar launcher: {RunningGame.Title}");
        SessionActivityChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Si el usuario volvió al juego por el SO (clic o Alt+Tab), reactiva el bloqueo del mando.
    /// </summary>
    public bool TryMarkReturnedToGameByOs()
    {
        if (RunningGame == null || IsGameInForeground)
            return false;

        if (!GameWindowPlacementService.IsForegroundWindowOfGame(RunningProcess, RunningGame, LastKnownGameHwnd))
            return false;

        IsGameInForeground = true;
        AppLogger.Info($"[Session] Foco devuelto al juego detectado: {RunningGame.Title}");
        SessionActivityChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// Reanuda el juego activo trayendo su ventana al frente y reactivando el modo en partida.
    /// Devuelve false si el juego ya había sido cerrado externamente.
    /// </summary>
    public bool TryResumeInForeground(Window? launcherWindow)
    {
        if (RunningGame == null)
            return false;

        var (hwnd, alive) = GameWindowPlacementService.FindRunningGameWindow(
            RunningProcess, RunningGame, LastKnownGameHwnd);

        if (hwnd != IntPtr.Zero)
        {
            LastKnownGameHwnd = hwnd;
            LastResumeTimeUtc = DateTime.UtcNow;
            _hasObservedRealGameProcess = true;
            IsGameInForeground = true;
            GameWindowPlacementService.BringGameWindowToFront(hwnd, launcherWindow);
            AppLogger.Info($"[Session] Juego reanudado en primer plano: {RunningGame.Title}");
            SessionActivityChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }

        var secondsSinceLaunch = (DateTime.UtcNow - LastLaunchTimeUtc).TotalSeconds;
        if (!alive && (_hasObservedRealGameProcess || secondsSinceLaunch > 15))
        {
            AppLogger.Info($"[Session] '{RunningGame.Title}' ya no está en ejecución; limpiando sesión.");
            EndSession();
            return false;
        }

        // El juego sigue arrancando su ventana principal: bloquear mando y quitar Topmost
        LastResumeTimeUtc = DateTime.UtcNow;
        IsGameInForeground = true;
        if (launcherWindow != null)
            launcherWindow.Topmost = false;

        SessionActivityChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// Verifica cuando el launcher recibe foco por el SO: si el juego ya terminó,
    /// devuelve true para cerrar la sesión; si sigue vivo, pasa a modo suspendido en launcher.
    /// </summary>
    public bool CheckGameExitedOnLauncherActivated()
    {
        if (RunningGame == null)
            return false;

        if ((DateTime.UtcNow - LastLaunchTimeUtc).TotalMilliseconds < 2500)
            return false;

        var (hwnd, alive) = GameWindowPlacementService.FindRunningGameWindow(
            RunningProcess, RunningGame, LastKnownGameHwnd);

        if (hwnd != IntPtr.Zero)
        {
            LastKnownGameHwnd = hwnd;
            _hasObservedRealGameProcess = true;
        }
        else if (alive)
        {
            _hasObservedRealGameProcess = true;
        }

        if (!alive && hwnd == IntPtr.Zero &&
            (_hasObservedRealGameProcess || (DateTime.UtcNow - LastLaunchTimeUtc).TotalSeconds > 25))
        {
            return true;
        }

        return false;
    }

    /// <summary>Transiciona a Returning cuando el juego finaliza.</summary>
    public void ReturnToLauncher() => _stateMachine.TransitionToReturning();

    /// <summary>Cierra forzadamente el juego activo (directo o Steam/Epic) y limpia la sesión.</summary>
    public async Task CloseRunningGameAsync()
    {
        StopWatchdog();
        var game = RunningGame;
        var proc = RunningProcess;

        await GameWindowPlacementService.KillGameProcessesAsync(proc, game);

        ClearSession();
        _stateMachine.TransitionToReturning();
        SessionActivityChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>El proceso del juego terminó por sí solo; la UI restaura el launcher.</summary>
    public event EventHandler? ProcessExited;

    private void RunningProcess_Exited(object? sender, EventArgs e) =>
        ProcessExited?.Invoke(this, EventArgs.Empty);

    private void StartWatchdog()
    {
        StopWatchdog();
        var cts = new CancellationTokenSource();
        _watchdogCts = cts;
        var token = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                while (!token.IsCancellationRequested && RunningGame != null)
                {
                    await Task.Delay(1800, token).ConfigureAwait(false);
                    if (token.IsCancellationRequested || RunningGame == null)
                        break;

                    var (hwnd, alive) = GameWindowPlacementService.FindRunningGameWindow(
                        RunningProcess, RunningGame, LastKnownGameHwnd);

                    if (hwnd != IntPtr.Zero)
                    {
                        LastKnownGameHwnd = hwnd;
                        _hasObservedRealGameProcess = true;
                        continue;
                    }

                    if (alive)
                    {
                        _hasObservedRealGameProcess = true;
                        continue;
                    }

                    var elapsedSec = (DateTime.UtcNow - LastLaunchTimeUtc).TotalSeconds;
                    if (_hasObservedRealGameProcess || elapsedSec >= 45)
                    {
                        AppLogger.Info($"[Session] Cierre detectado del juego '{RunningGame?.Title}'.");
                        ProcessExited?.Invoke(this, EventArgs.Empty);
                        break;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Watchdog cancelado normalmente
            }
            catch (Exception ex)
            {
                AppLogger.Error("[Session] Error en watchdog de partida", ex);
            }
        }, token);
    }

    private void StopWatchdog()
    {
        try
        {
            _watchdogCts?.Cancel();
            _watchdogCts?.Dispose();
        }
        catch { }
        finally
        {
            _watchdogCts = null;
        }
    }

    /// <summary>Limpia referencias de sesión tras finalizar el juego.</summary>
    public void EndSession()
    {
        StopWatchdog();

        if (RunningProcess != null)
        {
            try
            {
                RunningProcess.Exited -= RunningProcess_Exited;
            }
            catch
            {
                // el handle puede estar ya cerrado
            }
        }

        ClearSession();
        _stateMachine.TransitionToIdle();
        SessionActivityChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ClearSession()
    {
        RunningGame = null;
        RunningProcess = null;
        ActiveGameProcess = null;
        LastKnownGameHwnd = IntPtr.Zero;
        IsGameInForeground = false;
        _hasObservedRealGameProcess = false;
    }
}
