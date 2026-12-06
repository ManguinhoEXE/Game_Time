using System;
using System.Diagnostics;
using GameLauncher.Common.Contracts;

namespace GameLauncher.Runtime.StateMachine;

public class LauncherStateMachine : ILauncherStateMachine
{
    private LauncherState _currentState = LauncherState.Idle;
    
    // OPCIONAL: Acoplar el IGamepadInput para que la máquina maneje su ciclo de vida
    // Pero idealmente solo emite eventos y otros consumen
    public LauncherState CurrentState => _currentState;

    public event EventHandler<LauncherStateChangedEventArgs>? StateChanged;

    public void TransitionToIdle()
    {
        if (_currentState == LauncherState.Idle) return;
        ChangeState(LauncherState.Idle);
    }

    public void TransitionToLaunching()
    {
        if (_currentState == LauncherState.Launching || _currentState == LauncherState.InGame) return;
        ChangeState(LauncherState.Launching);
    }

    public void TransitionToInGame(Process process, bool isLauncherStore)
    {
        if (_currentState == LauncherState.InGame) return;
        ChangeState(LauncherState.InGame);
    }

    public void TransitionToReturning()
    {
        if (_currentState == LauncherState.Returning || _currentState == LauncherState.Idle) return;
        ChangeState(LauncherState.Returning);
    }

    private void ChangeState(LauncherState newState)
    {
        var prev = _currentState;
        _currentState = newState;
        Console.WriteLine($"[StateMachine] Transición: {prev} -> {newState}");
        StateChanged?.Invoke(this, new LauncherStateChangedEventArgs(prev, newState));
    }
}