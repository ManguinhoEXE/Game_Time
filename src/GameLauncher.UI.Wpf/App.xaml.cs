using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace GameLauncher.UI.Wpf;

public partial class App : Application
{
    private static Mutex? _singleInstanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Una sola instancia: la segunda sale limpiamente (evita peleas por la BD)
        _singleInstanceMutex = new Mutex(initiallyOwned: true, @"Local\GameLauncher.SingleInstance", out var createdNew);
        if (!createdNew)
        {
            Common.Services.AppLogger.Warn("[App] Ya hay otra instancia en ejecución; saliendo");
            MessageBox.Show(
                "GameLauncher ya está en ejecución.",
                "GameLauncher",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        base.OnStartup(e);

        // Trazabilidad total: ningún crash silencioso. Todo queda en el log
        // diario y se avisa al usuario con un diálogo antes de morir.
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        // Infraestructura ANTES de cualquier ventana: síncrono, sin carreras
        try
        {
            Composition.AppServices.Initialize();
        }
        catch (Exception ex)
        {
            Common.Services.AppLogger.Error("[App] Infraestructura no disponible; saliendo", ex);
            MessageBox.Show(
                "No se pudo inicializar la base de datos.\n\n" +
                "Probablemente hay otra instancia del launcher abierta, o el archivo está bloqueado.\n\n" +
                $"{ex.GetType().Name}: {ex.Message}",
                "GameLauncher",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            Shutdown();
            return;
        }

        Common.Services.AppLogger.Info("[App] Iniciando GameLauncher");

        // Identidad del binario: evidencia definitiva de QUÉ versión corre el usuario
        var exePath = Environment.ProcessPath ?? "desconocido";
        Common.Services.AppLogger.Info(
            $"[App] Ejecutable: {exePath} | compilado: {System.IO.File.GetLastWriteTime(exePath):yyyy-MM-dd HH:mm:ss}");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
        }
        catch { }
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Common.Services.AppLogger.Error("[App] Excepción no manejada en hilo UI", e.Exception);
        ShowFatalDialog(e.Exception);
        e.Handled = true;
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            Common.Services.AppLogger.Error($"[App] Excepción fatal (terminating={e.IsTerminating})", ex);
            if (e.IsTerminating)
            {
                ShowFatalDialog(ex);
            }
        }
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Common.Services.AppLogger.Error("[App] Tarea sin observar", e.Exception);
        e.SetObserved();
    }

    private static void ShowFatalDialog(Exception ex)
    {
        try
        {
            MessageBox.Show(
                $"{ex.GetType().Name}: {ex.Message}\n\n{ex.StackTrace}\n\n" +
                $"Log: {System.IO.Path.Combine("AppData", "GameLauncher", "logs")}",
                "GameLauncher — Error fatal",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        catch
        {
            // si hasta el diálogo falla, el log ya tiene la traza
        }
    }
}
