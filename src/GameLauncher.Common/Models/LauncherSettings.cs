namespace GameLauncher.Common.Models;

public class LauncherSettings
{
    public const string DefaultAccentColor = "#3D8BFF";

    public string GamepadHomeButtonKey { get; set; } = "F12";
    public bool StartWithWindows { get; set; }
    public int LauncherMonitorIndex { get; set; } = 0;

    /// <summary>
    /// Mueve la ventana del juego al mismo monitor donde está el launcher.
    /// Activado por defecto; desactivable si algún juego no responde bien.
    /// </summary>
    public bool LaunchGamesOnLauncherMonitor { get; set; } = true;
    public bool DisableSteamGuideCapture { get; set; }
    public float GamepadStickSensitivity { get; set; } = 1.0f;
    public bool UiSoundsEnabled { get; set; } = true;
    public string AccentColor { get; set; } = DefaultAccentColor;
}
