namespace GameLauncher.Common.Models;

using System;
using System.Collections.Generic;

public enum DiscordConnectionState
{
    Disconnected,
    Connecting,
    Authorizing,
    Connected,
    Error
}

public sealed record DiscordVoiceParticipant(
    string UserId,
    string DisplayName,
    string? AvatarUrl,
    bool IsMuted,
    bool IsDeafened,
    bool IsBot = false,
    bool IsLocalMuted = false,
    int Volume = 100,
    bool IsCurrentUser = false)
{
    public string Initials
    {
        get
        {
            if (string.IsNullOrWhiteSpace(DisplayName))
                return "?";

            var parts = DisplayName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 1)
                return parts[0].Length >= 2 ? parts[0][..2].ToUpperInvariant() : parts[0].ToUpperInvariant();

            return string.Concat(char.ToUpperInvariant(parts[0][0]), char.ToUpperInvariant(parts[1][0]));
        }
    }

    public string StatusGlyph => IsDeafened ? "🔕" : ((IsMuted || IsLocalMuted) ? "🔇" : "🎙");

    /// <summary>True si conviene mostrar la insignia de micrófono (silenciado o ensordecido).</summary>
    public bool HasStatusBadge => IsMuted || IsLocalMuted || IsDeafened;
}

public sealed record DiscordGuild(
    string Id,
    string Name,
    string? IconUrl)
{
    public string Initials
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Name))
                return "?";

            var parts = Name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 1)
                return parts[0].Length >= 2 ? parts[0][..2].ToUpperInvariant() : parts[0].ToUpperInvariant();

            return string.Concat(char.ToUpperInvariant(parts[0][0]), char.ToUpperInvariant(parts[1][0]));
        }
    }
}

public sealed record DiscordVoiceChannel(
    string Id,
    string GuildId,
    string Name,
    int Position,
    bool IsStage = false,
    IReadOnlyList<DiscordVoiceParticipant>? Participants = null)
{
    public IReadOnlyList<DiscordVoiceParticipant> Users =>
        Participants ?? Array.Empty<DiscordVoiceParticipant>();
}

public sealed record DiscordVoiceState(
    string? ChannelId,
    string? ChannelName,
    string? GuildId,
    string? GuildName,
    IReadOnlyList<DiscordVoiceParticipant>? Participants = null)
{
    public static readonly DiscordVoiceState Empty = new(null, null, null, null, Array.Empty<DiscordVoiceParticipant>());

    public bool IsInVoice => !string.IsNullOrWhiteSpace(ChannelId);

    public IReadOnlyList<DiscordVoiceParticipant> Users =>
        Participants ?? Array.Empty<DiscordVoiceParticipant>();
}
