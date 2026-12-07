namespace GameLauncher.Common.Contracts;

using GameLauncher.Common.Models;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Cliente RPC local de Discord sobre Named Pipes (<c>discord-ipc-0..9</c>).
/// Permite listar servidores, canales de voz con sus participantes en tiempo real
/// y unirse/desconectarse desde el launcher.
/// </summary>
public interface IDiscordRpcService : IDisposable
{
    DiscordConnectionState State { get; }
    string? CurrentUserId { get; }
    string? CurrentUsername { get; }
    string? LastError { get; }
    DiscordVoiceState CurrentVoice { get; }
    bool IsSelfMuted { get; }
    bool IsSelfDeafened { get; }
    bool HasCredentials { get; }

    event EventHandler? StateChanged;
    event EventHandler<DiscordVoiceState>? VoiceStateChanged;
    event EventHandler? VoiceSettingsChanged;

    /// <summary>
    /// Se dispara cuando entra, sale o cambia el estado de micrófono de un usuario
    /// en alguno de los canales de voz observados.
    /// </summary>
    event EventHandler? ChannelParticipantsChanged;

    Task<bool> EnsureConnectedAsync(bool interactiveAuthorize = false, CancellationToken ct = default);

    Task DisconnectRpcAsync();

    Task<IReadOnlyList<DiscordGuild>> GetGuildsAsync(CancellationToken ct = default);

    Task<IReadOnlyList<DiscordVoiceChannel>> GetVoiceChannelsAsync(string guildId, CancellationToken ct = default);

    Task<bool> JoinVoiceChannelAsync(string channelId, CancellationToken ct = default);

    Task<bool> LeaveVoiceChannelAsync(CancellationToken ct = default);

    Task RefreshSelectedVoiceChannelAsync(CancellationToken ct = default);

    Task<bool> SetSelfMuteAsync(bool mute, CancellationToken ct = default);

    Task<bool> SetUserVoiceSettingsAsync(string userId, int? volume = null, bool? mute = null, CancellationToken ct = default);

    Task RefreshVoiceSettingsAsync(CancellationToken ct = default);
}
