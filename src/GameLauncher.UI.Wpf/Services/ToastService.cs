using System.Windows;

namespace GameLauncher.UI.Wpf.Services;

public enum ToastType
{
    Info,
    Success,
    Warning,
    Error
}

/// <summary>
/// Fachada estática para mostrar notificaciones estilo consola
/// (tostadas en la esquina inferior derecha de la ventana principal).
/// Reemplaza los MessageBox modales que rompen la fluidez.
/// </summary>
public static class ToastService
{
    public static void Show(string message, ToastType type = ToastType.Info)
    {
        var window = Application.Current?.MainWindow;
        if (window is MainWindow mainWindow)
        {
            mainWindow.Dispatcher.Invoke(() => mainWindow.ShowToast(message, type));
        }
    }
}
