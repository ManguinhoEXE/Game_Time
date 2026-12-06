using System;
using System.Diagnostics;

namespace GameLauncher.Runtime.StateMachine;

public interface ILauncherStateMachine
{
    LauncherState CurrentState { get; }
    event EventHandler<LauncherStateChangedEventArgs> StateChanged;

    /// <summary>Cambia al estado Launching y suspende el polling preventivamente.</summary>
    void TransitionToLaunching();

    /// <summary>Se confirma el proceso, el launcher está formalmente en segundo plano.</summary>
    void TransitionToInGame(Process process, bool isLauncherStore);

    /// <summary>Avisa que el juego/launcher terminó, inicia restauración a Idle.</summary>
    void TransitionToReturning();

    /// <summary>Estado normal, esperando inputs del usuario.</summary>
    void TransitionToIdle();
}