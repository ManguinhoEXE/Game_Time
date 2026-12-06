using System;

namespace GameLauncher.Runtime.StateMachine;

public enum LauncherState
{
    /// <summary>El launcher está en foco, esperando acciones del usuario.</summary>
    Idle,
    
    /// <summary>Se está preparando el lanzamiento de un juego (suspender inputs).</summary>
    Launching,
    
    /// <summary>El juego se está ejecutando (launcher en 2do plano sin polling).</summary>
    InGame,
    
    /// <summary>El juego ha terminado, proceso de restaurar estado y ventana.</summary>
    Returning
}

public class LauncherStateChangedEventArgs : EventArgs
{
    public LauncherState PreviousState { get; }
    public LauncherState NewState { get; }

    public LauncherStateChangedEventArgs(LauncherState previous, LauncherState current)
    {
        PreviousState = previous;
        NewState = current;
    }
}