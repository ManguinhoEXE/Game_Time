using System.Diagnostics;
using GameLauncher.Runtime.StateMachine;

namespace GameLauncher.Tests;

public class LauncherStateMachineTests
{
    private static Process CreateFakeProcess() => new Process();

    [Fact]
    public void EstadoInicial_EsIdle()
    {
        var sm = new LauncherStateMachine();
        Assert.Equal(LauncherState.Idle, sm.CurrentState);
    }

    [Fact]
    public void CicloCompleto_Idle_Launching_InGame_Returning_Idle()
    {
        var sm = new LauncherStateMachine();

        sm.TransitionToLaunching();
        Assert.Equal(LauncherState.Launching, sm.CurrentState);

        sm.TransitionToInGame(CreateFakeProcess(), isLauncherStore: false);
        Assert.Equal(LauncherState.InGame, sm.CurrentState);

        sm.TransitionToReturning();
        Assert.Equal(LauncherState.Returning, sm.CurrentState);

        sm.TransitionToIdle();
        Assert.Equal(LauncherState.Idle, sm.CurrentState);
    }

    [Fact]
    public void TransicionesDuplicadas_SonNoOp()
    {
        var sm = new LauncherStateMachine();
        var events = 0;
        sm.StateChanged += (_, _) => events++;

        sm.TransitionToIdle();       // ya está Idle
        sm.TransitionToIdle();
        Assert.Equal(0, events);

        sm.TransitionToLaunching();                          // evento 1
        sm.TransitionToLaunching();                          // duplicado: ignorado
        sm.TransitionToInGame(CreateFakeProcess(), false);   // evento 2
        sm.TransitionToInGame(CreateFakeProcess(), false);   // duplicado: ignorado

        Assert.Equal(2, events);
    }

    [Fact]
    public void EventoCambio_DeEstado_IncluyePrevioYNuevo()
    {
        var sm = new LauncherStateMachine();
        LauncherStateChangedEventArgs? args = null;
        sm.StateChanged += (_, e) => args = e;

        sm.TransitionToLaunching();

        Assert.NotNull(args);
        Assert.Equal(LauncherState.Idle, args!.PreviousState);
        Assert.Equal(LauncherState.Launching, args.NewState);
    }

    [Fact]
    public void Returning_DevuelveAIdle_YLuegoInGameDirectoEsPosible()
    {
        var sm = new LauncherStateMachine();

        // Relanzar desde Returning debe pasar por Idle o directo a Launching:
        // el contrato actual permite Launching desde Returning.
        sm.TransitionToLaunching();
        sm.TransitionToInGame(CreateFakeProcess(), false);
        sm.TransitionToReturning();
        sm.TransitionToLaunching();

        Assert.Equal(LauncherState.Launching, sm.CurrentState);
    }
}
