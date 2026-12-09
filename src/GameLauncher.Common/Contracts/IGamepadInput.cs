namespace GameLauncher.Common.Contracts;

using System;

public interface IGamepadInput : IDisposable
{
    event EventHandler? HomeTogglePressed;
    event EventHandler? HomeHoldPressed;
    event EventHandler<GamepadInputEventArgs>? GamepadConnected;
    event EventHandler<GamepadInputEventArgs>? GamepadDisconnected;

    event EventHandler<GamepadButtonEventArgs>? ButtonPressed;
    event EventHandler<GamepadNavigationEventArgs>? NavigationRequested;

    void Initialize();
    void Shutdown();
    void Vibrate(int controllerIndex, ushort leftMotor, ushort rightMotor);

    void StopPolling();
    void StartPolling();

    bool SuppressNavigation { get; set; }

    /// <summary>
    /// Tipo de mando detectado (Xbox, PlayStation, Nintendo, etc.).
    /// Se actualiza al conectar/desconectar mandos.
    /// </summary>
    ControllerType DetectedType { get; }

    /// <summary>
    /// Nombre del mando reportado por SDL (ej: "Xbox One Controller", "PS4 Controller").
    /// Cadena vacía si no se pudo determinar.
    /// </summary>
    string ControllerName { get; }
}

public class GamepadInputEventArgs : EventArgs
{
    public int GamepadIndex { get; set; }
}

public class GamepadButtonEventArgs : EventArgs
{
    public GamepadButton Button { get; set; }
    public int GamepadIndex { get; set; }
}

public class GamepadNavigationEventArgs : EventArgs
{
    public NavigationDirection Direction { get; set; }
    public int GamepadIndex { get; set; }
}

public enum GamepadButton
{
    A,          // Xbox: A, PS: Cruz (X)
    B,          // Xbox: B, PS: Círculo (O)
    X,          // Xbox: X, PS: Cuadrado (□)
    Y,          // Xbox: Y, PS: Triángulo (△)
    LeftShoulder,   // LB / L1
    RightShoulder,  // RB / R1
    LeftTrigger,    // LT / L2
    RightTrigger,   // RT / R2
    Back,       // Xbox: Back/View, PS: Share
    Start       // Xbox: Start/Menu, PS: Options
}

public enum NavigationDirection
{
    Up,
    Down,
    Left,
    Right
}

/// <summary>
/// Tipo de mando detectado automáticamente.
/// </summary>
public enum ControllerType
{
    Unknown,
    Xbox,
    PlayStation,
    Nintendo,
    Generic
}

/// <summary>
/// Etiquetas de botones adaptativas según el tipo de mando.
/// </summary>
public static class ButtonLabels
{
    public static string GetFaceButton(GamepadButton button, ControllerType type) => (button, type) switch
    {
        (GamepadButton.A, ControllerType.Xbox) => "A",
        (GamepadButton.A, ControllerType.PlayStation) => "\u2716",   // ✖ Cruz
        (GamepadButton.A, ControllerType.Nintendo) => "B",
        (GamepadButton.A, _) => "A",

        (GamepadButton.B, ControllerType.Xbox) => "B",
        (GamepadButton.B, ControllerType.PlayStation) => "\u25CB",   // ○ Círculo
        (GamepadButton.B, ControllerType.Nintendo) => "A",
        (GamepadButton.B, _) => "B",

        (GamepadButton.X, ControllerType.Xbox) => "X",
        (GamepadButton.X, ControllerType.PlayStation) => "\u25A1",   // □ Cuadrado
        (GamepadButton.X, ControllerType.Nintendo) => "Y",
        (GamepadButton.X, _) => "X",

        (GamepadButton.Y, ControllerType.Xbox) => "Y",
        (GamepadButton.Y, ControllerType.PlayStation) => "\u25B3",   // △ Triángulo
        (GamepadButton.Y, ControllerType.Nintendo) => "X",
        (GamepadButton.Y, _) => "Y",

        _ => button.ToString()
    };

    public static string GetShoulder(GamepadButton button, ControllerType type) => (button, type) switch
    {
        (GamepadButton.LeftShoulder, ControllerType.PlayStation) => "L1",
        (GamepadButton.LeftShoulder, _) => "LB",
        (GamepadButton.RightShoulder, ControllerType.PlayStation) => "R1",
        (GamepadButton.RightShoulder, _) => "RB",
        (GamepadButton.LeftTrigger, ControllerType.PlayStation) => "L2",
        (GamepadButton.LeftTrigger, _) => "LT",
        (GamepadButton.RightTrigger, ControllerType.PlayStation) => "R2",
        (GamepadButton.RightTrigger, _) => "RT",
        _ => button.ToString()
    };

    public static string GetSystemButton(GamepadButton button, ControllerType type) => (button, type) switch
    {
        (GamepadButton.Back, ControllerType.PlayStation) => "Share",
        (GamepadButton.Back, ControllerType.Nintendo) => "Capture",
        (GamepadButton.Back, _) => "View",

        (GamepadButton.Start, ControllerType.PlayStation) => "Options",
        (GamepadButton.Start, ControllerType.Nintendo) => "+",
        (GamepadButton.Start, _) => "Menu",

        _ => button.ToString()
    };

    /// <summary>
    /// Nombre visual del botón guía / central según el tipo de mando.
    /// </summary>
    public static string GetGuideButton(ControllerType type) => type switch
    {
        ControllerType.Xbox => "Guide",
        ControllerType.PlayStation => "PS",
        ControllerType.Nintendo => "Home",
        _ => "Guide"
    };

    /// <summary>
    /// Emoji/icono del tipo de mando para UI.
    /// </summary>
    public static string GetControllerIcon(ControllerType type) => type switch
    {
        ControllerType.Xbox => "🟢",
        ControllerType.PlayStation => "🔵",
        ControllerType.Nintendo => "🔴",
        _ => "🎮"
    };
}
