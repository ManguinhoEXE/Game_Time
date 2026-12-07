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

    // Integración Discord Local RPC (OAuth2 + IPC)
    public string DiscordClientId { get; set; } = string.Empty;
    public string DiscordClientSecret { get; set; } = string.Empty;
    public string DiscordRedirectUri { get; set; } = "http://127.0.0.1";
    public string DiscordAccessToken { get; set; } = string.Empty;
    public string DiscordRefreshToken { get; set; } = string.Empty;

    // Prioridad y orden personalizado de canales y servidores de Discord
    public string DiscordChannelOrderJson { get; set; } = "{}";
    public string DiscordPinnedChannelsJson { get; set; } = "[]";
    public string DiscordGuildOrderJson { get; set; } = "[]";
    public string DiscordPinnedGuildsJson { get; set; } = "[]";
}
