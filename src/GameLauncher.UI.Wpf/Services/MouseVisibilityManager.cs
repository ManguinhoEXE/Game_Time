using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace GameLauncher.UI.Wpf.Services;

public class MouseVisibilityManager
{
    private DispatcherTimer? _hideMouseTimer;
    private bool _mouseVisible = true;
    private readonly Window _window;
    private const int HIDE_DELAY_MS = 3000; // Ocultar después de 3 segundos sin movimiento

    public MouseVisibilityManager(Window window)
    {
        _window = window;
        
        // Suscribirse a eventos de mouse
        _window.MouseMove += OnMouseMove;
        _window.MouseEnter += OnMouseEnter;
        
        // Timer para ocultar mouse después de inactividad
        _hideMouseTimer = new DispatcherTimer();
        _hideMouseTimer.Interval = TimeSpan.FromMilliseconds(HIDE_DELAY_MS);
        _hideMouseTimer.Tick += OnHideMouseTimeout;
        
        Console.WriteLine("[MouseManager] 🖱️ Inicializado");
    }

    public void OnGamepadActivity()
    {
        Console.WriteLine("[MouseManager] 🎮 Actividad de gamepad detectada → Ocultando mouse");
        HideMouse();
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        // Mostrar mouse cuando se mueve
        ShowMouse();
        
        // Resetear timer
        _hideMouseTimer?.Stop();
        _hideMouseTimer?.Start();
    }

    private void OnMouseEnter(object sender, MouseEventArgs e)
    {
        ShowMouse();
        _hideMouseTimer?.Stop();
        _hideMouseTimer?.Start();
    }

    private void OnHideMouseTimeout(object? sender, EventArgs e)
    {
        _hideMouseTimer?.Stop();
        HideMouse();
    }

    private void ShowMouse()
    {
        if (!_mouseVisible)
        {
            Mouse.OverrideCursor = null;
            _mouseVisible = true;
            Console.WriteLine("[MouseManager] 🖱️ Mouse visible");
        }
    }

    private void HideMouse()
    {
        if (_mouseVisible)
        {
            Mouse.OverrideCursor = Cursors.None;
            _mouseVisible = false;
            Console.WriteLine("[MouseManager] 🖱️ Mouse oculto");
        }
    }

    public void Shutdown()
    {
        _hideMouseTimer?.Stop();
        ShowMouse(); // Mostrar mouse al salir
        Console.WriteLine("[MouseManager] ✅ Detenido");
    }
}
