namespace GameLauncher.UI.Wpf.Services;

/// <summary>
/// Comandos semánticos de interfaz. El gamepad y el teclado se traducen a
/// estas intenciones (nunca a teclas simuladas), de modo que cada pantalla
/// decide cómo responder sin depender de handlers globales de teclado.
/// </summary>
public enum UiCommand
{
    Up,
    Down,
    Left,
    Right,
    Confirm,
    Cancel,
    Menu,
    PageLeft,
    PageRight,
    TriggerLeft,
    TriggerRight,
    Context,
    Refresh
}

/// <summary>
/// Página navegable con gamepad. Devuelve <c>true</c> cuando consumió el
/// comando; si devuelve <c>false</c>, <see cref="MainWindow"/> aplica el
/// comportamiento global (atrás, cambio de módulo, menú, etc.).
/// </summary>
public interface IGamepadPage
{
    bool HandleCommand(UiCommand command);

    /// <summary>Devuelve el foco visible al volver a esta página.</summary>
    void RestoreFocus();
}

/// <summary>
/// Diálogo modal que recibe los comandos del gamepad mientras está abierto.
/// </summary>
public interface IGamepadModal
{
    bool HandleCommand(UiCommand command);
}
