namespace GameLauncher.Common.Models;

using System;

public class GameMetadata
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? ThumbnailPath { get; set; }
    public string ExecutablePath { get; set; } = string.Empty;
    public string LaunchUri { get; set; } = string.Empty;
    public string? ThemeColor { get; set; }
    public string? ArtAssetPath { get; set; }
    public GameSource Source { get; set; }
    public DateTime? LastPlayed { get; set; }
    public int PlayTimeMinutes { get; set; }
}

public enum GameSource
{
    Steam = 0,
    Epic = 1,
    Ubisoft = 2,
    EA = 3,
    GOG = 4,
    XboxMsStore = 5
}
