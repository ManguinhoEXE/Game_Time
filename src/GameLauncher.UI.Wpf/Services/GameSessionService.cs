namespace GameLauncher.UI.Wpf.Services;

using GameLauncher.Common.Contracts;
using GameLauncher.Common.Models;
using GameLauncher.Common.Services;
using GameLauncher.Runtime.StateMachine;
using System;
using System.Threading.Tasks;

/// <summary>
/// Sesión de juego: posee el proceso en ejecución, el ciclo de estados
/// (Launching/InGame/Returning/Idle) y la lógica de cierre/vuelta.
/// No toca el árbol visual; la UI se suscribe a sus eventos.
/// </summary>
public sealed class GameSessionService
{
    private readonly ILauncherStateMachine _stateMachine;
    private readonly IGameLauncher _launcher;
    private readonly IGameDatabase _database;

    /// <summary>Proceso activo, compartido para el modo Boost del Settings.</summary>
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
    public DateTime LastLaunchTimeUtc { get; private set; }
    public bool HasRunningProcess => RunningProcess != null || RunningGame != null;

    public event EventHandler<LauncherStateChangedEventArgs>? StateChanged;

    /// <summary>
    /// Lanza el juego y transiciona a InGame. Devuelve false si falló
    /// (en ese caso ya volvió a Idle). La vibración/sonido es cosa de la UI.
    /// </summary>
    public async Task<bool> TryLaunchAsync(GameMetadata game)
    {
        if (IsProcessRunning())
            return true; // ya hay una partida viva: no relanzar

        _stateMachine.TransitionToLaunching();
        LastLaunchTimeUtc = DateTime.UtcNow;

        try
        {
            await _database.UpdateRecentGame(game.Id);

            RunningGame = game;
            RunningProcess = await _launcher.LaunchGame(game);
            ActiveGameProcess = RunningProcess;

            var usesOwnLauncher = IsLauncherSource(game);
            if (RunningProcess != null && !usesOwnLauncher)
            {
                RunningProcess.EnableRaisingEvents = true;
                RunningProcess.Exited += RunningProcess_Exited;
            }

            AppLogger.Info($"[Session] Juego lanzado: {game.Title} ({game.Id})");
            _stateMachine.TransitionToInGame(RunningProcess!, usesOwnLauncher);
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error("[Session] Error al iniciar juego", ex);
            ClearSession();
            _stateMachine.TransitionToIdle();
            LaunchFailed?.Invoke(this, ex);
            return false;
        }
    }

    /// <summary>Fallo de lanzamiento para que la UI muestre toast/sonido.</summary>
    public event EventHandler<Exception>? LaunchFailed;

    /// <summary>Steam/Epic vuelven al launcher sin matar nada.</summary>
    public static bool IsLauncherSource(GameMetadata game) =>
        game.Source == GameSource.Steam || game.Source == GameSource.Epic;

    private bool IsProcessRunning()
    {
        try
        {
            return RunningProcess is { HasExited: false };
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Condición de vuelta automática cuando la ventana recupera el foco:
    /// fuentes con launcher propio, o proceso directo ya terminado.
    /// </summary>
    public bool ShouldReturnOnWindowActivated()
    {
        if (CurrentState != LauncherState.InGame || RunningGame == null)
            return false;

        if ((DateTime.UtcNow - LastLaunchTimeUtc).TotalMilliseconds < 1200)
            return false;

        var processEndedOrUnavailable = RunningProcess == null;
        try
        {
            processEndedOrUnavailable = RunningProcess == null || RunningProcess.HasExited;
        }
        catch
        {
            // acceso a HasExited puede fallar si el proceso ya fue recolectado
        }

        return IsLauncherSource(RunningGame) || processEndedOrUnavailable;
    }

    /// <summary>Vuelve al launcher sin tocar el proceso (Steam/Epic).</summary>
    public void ReturnToLauncher() => _stateMachine.TransitionToReturning();

    /// <summary>Cierra forzadamente el juego (exe directo) y vuelve.</summary>
    public async Task CloseRunningGameAsync()
    {
        if (RunningProcess != null)
        {
            try
            {
                if (!RunningProcess.HasExited)
                {
                    RunningProcess.Kill();
                    await Task.Run(() => RunningProcess.WaitForExit(2000));
                }
            }
            catch
            {
                // el proceso pudo haber muerto justo antes del Kill
            }
        }

        ClearSession();
        _stateMachine.TransitionToReturning();
        await Task.CompletedTask;
    }

    /// <summary>El proceso directo terminó por sí solo; la UI decide el retorno.</summary>
    public event EventHandler? ProcessExited;

    private void RunningProcess_Exited(object? sender, EventArgs e) =>
        ProcessExited?.Invoke(this, EventArgs.Empty);

    /// <summary>Limpia referencias de sesión tras volver del juego.</summary>
    public void EndSession()
    {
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
    }

    private void ClearSession()
    {
        RunningGame = null;
        RunningProcess = null;
        ActiveGameProcess = null;
    }
}
