namespace GameLauncher.Runtime.Services;

using GameLauncher.Common.Contracts;
using GameLauncher.Common.Models;
using GameLauncher.Common.Services;
using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Cliente nativo para el servidor Local IPC RPC de Discord (<c>discord-ipc-0..9</c>).
/// Implementa el protocolo binario (opcode + length + JSON UTF-8), OAuth2 con refresh,
/// consulta de participantes por canal (<c>GET_CHANNEL</c> → <c>voice_states</c>) y
/// suscripciones en tiempo real (<c>VOICE_CHANNEL_SELECT</c>, <c>VOICE_STATE_*</c>).
/// </summary>
public sealed class DiscordRpcService : IDiscordRpcService
{
    private const int OP_HANDSHAKE = 0;
    private const int OP_FRAME = 1;
    private const int OP_CLOSE = 2;
    private const int OP_PING = 3;
    private const int OP_PONG = 4;

    private const int MAX_PAYLOAD_BYTES = 4 * 1024 * 1024;
    private const string TOKEN_ENDPOINT = "https://discord.com/api/oauth2/token";

    private static readonly string[] VoiceStateEvents =
    {
        "VOICE_STATE_CREATE",
        "VOICE_STATE_UPDATE",
        "VOICE_STATE_DELETE"
    };

    private static readonly HttpClient SharedHttp = new()
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    private readonly IGameDatabase _database;
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SemaphoreSlim _watchLock = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _pendingRequests = new();
    private readonly ConcurrentDictionary<string, string> _guildNames = new();
    private readonly ConcurrentDictionary<string, (string Name, string? GuildId)> _channelCache = new();
    private readonly HashSet<string> _subscribedChannels = new(StringComparer.Ordinal);

    private string[] _viewedGuildChannelIds = Array.Empty<string>();
    private int _voiceEventDebounceRunning;

    private NamedPipeClientStream? _pipe;
    private CancellationTokenSource? _receiveCts;
    private Task? _receiveTask;
    private TaskCompletionSource<bool>? _readyTcs;
    private bool _disposed;

    public DiscordRpcService(IGameDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    public DiscordConnectionState State { get; private set; } = DiscordConnectionState.Disconnected;
    public string? CurrentUserId { get; private set; }
    public string? CurrentUsername { get; private set; }
    public string? LastError { get; private set; }
    public DiscordVoiceState CurrentVoice { get; private set; } = DiscordVoiceState.Empty;
    public bool IsSelfMuted { get; private set; }
    public bool IsSelfDeafened { get; private set; }
    public bool HasCredentials { get; private set; }

    public event EventHandler? StateChanged;
    public event EventHandler<DiscordVoiceState>? VoiceStateChanged;
    public event EventHandler? VoiceSettingsChanged;
    public event EventHandler? ChannelParticipantsChanged;

    public async Task<bool> EnsureConnectedAsync(bool interactiveAuthorize = false, CancellationToken ct = default)
    {
        if (_disposed)
            return false;

        await _connectLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var settings = await _database.GetSettings().ConfigureAwait(false);
            HasCredentials = !string.IsNullOrWhiteSpace(settings.DiscordClientId)
                             && !string.IsNullOrWhiteSpace(settings.DiscordClientSecret);

            if (!HasCredentials)
            {
                SetState(DiscordConnectionState.Disconnected, "Configura tu Client ID y Client Secret para vincular Discord.");
                return false;
            }

            if (State == DiscordConnectionState.Connected && _pipe is { IsConnected: true })
            {
                return true;
            }

            await TearDownPipeCoreAsync().ConfigureAwait(false);
            SetState(DiscordConnectionState.Connecting, null);

            if (!await OpenPipeAndHandshakeAsync(settings.DiscordClientId.Trim(), ct).ConfigureAwait(false))
            {
                return false;
            }

            // 1. Intentar autenticar con el token guardado (o refrescarlo silenciosamente)
            if (!string.IsNullOrWhiteSpace(settings.DiscordAccessToken))
            {
                if (await TryAuthenticateTokenAsync(settings.DiscordAccessToken, ct).ConfigureAwait(false))
                {
                    await OnAuthenticatedSuccessAsync(ct).ConfigureAwait(false);
                    return true;
                }

                if (!string.IsNullOrWhiteSpace(settings.DiscordRefreshToken))
                {
                    AppLogger.Info("[DiscordRPC] Access token expirado; intentando refresh_token...");
                    if (await TryRefreshAccessTokenAsync(settings, ct).ConfigureAwait(false) &&
                        await TryAuthenticateTokenAsync(settings.DiscordAccessToken, ct).ConfigureAwait(false))
                    {
                        await OnAuthenticatedSuccessAsync(ct).ConfigureAwait(false);
                        return true;
                    }
                }
            }

            if (!interactiveAuthorize)
            {
                await TearDownPipeCoreAsync().ConfigureAwait(false);
                SetState(DiscordConnectionState.Disconnected, "Pulsa 'Vincular con Discord' para autorizar el launcher.");
                return false;
            }

            // 2. Autorización interactiva en el cliente de Discord (primera vez)
            SetState(DiscordConnectionState.Authorizing, "Acepta la solicitud de autorización en tu ventana de Discord...");

            var code = await RequestInteractiveAuthorizationCodeAsync(settings.DiscordClientId.Trim(), ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(code))
            {
                await TearDownPipeCoreAsync().ConfigureAwait(false);
                return false;
            }

            if (!await ExchangeCodeForTokensAsync(settings, code, ct).ConfigureAwait(false))
            {
                await TearDownPipeCoreAsync().ConfigureAwait(false);
                return false;
            }

            if (!await TryAuthenticateTokenAsync(settings.DiscordAccessToken, ct).ConfigureAwait(false))
            {
                await TearDownPipeCoreAsync().ConfigureAwait(false);
                SetState(DiscordConnectionState.Error, LastError ?? "No se pudo autenticar la sesión con Discord.");
                return false;
            }

            await OnAuthenticatedSuccessAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            await TearDownPipeCoreAsync().ConfigureAwait(false);
            SetState(DiscordConnectionState.Disconnected, "Operación cancelada.");
            return false;
        }
        catch (Exception ex)
        {
            AppLogger.Error("[DiscordRPC] Error conectando con Discord", ex);
            await TearDownPipeCoreAsync().ConfigureAwait(false);
            SetState(DiscordConnectionState.Error, ex.Message);
            return false;
        }
        finally
        {
            _connectLock.Release();
        }
    }

    public async Task DisconnectRpcAsync()
    {
        await _connectLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await TearDownPipeCoreAsync().ConfigureAwait(false);
            CurrentUserId = null;
            CurrentUsername = null;
            IsSelfMuted = false;
            IsSelfDeafened = false;
            UpdateVoiceState(DiscordVoiceState.Empty);
            SetState(DiscordConnectionState.Disconnected, null);
        }
        finally
        {
            _connectLock.Release();
        }
    }

    public async Task<IReadOnlyList<DiscordGuild>> GetGuildsAsync(CancellationToken ct = default)
    {
        if (!await EnsureConnectedAsync(interactiveAuthorize: false, ct).ConfigureAwait(false))
            return Array.Empty<DiscordGuild>();

        return await FetchGuildsInternalAsync(ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<DiscordGuild>> FetchGuildsInternalAsync(CancellationToken ct)
    {
        var response = await SendCommandAsync("GET_GUILDS", new { }, null, TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
        var list = new List<DiscordGuild>();

        if (response.TryGetProperty("data", out var data) &&
            data.TryGetProperty("guilds", out var guildsEl) &&
            guildsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var g in guildsEl.EnumerateArray())
            {
                var id = GetString(g, "id");
                var name = GetString(g, "name");
                var iconUrl = GetString(g, "icon_url")?.Replace(".webp", ".png", StringComparison.OrdinalIgnoreCase);

                if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(name))
                {
                    _guildNames[id] = name;
                    list.Add(new DiscordGuild(id, name, iconUrl));
                }
            }
        }

        return list;
    }

    public async Task<IReadOnlyList<DiscordVoiceChannel>> GetVoiceChannelsAsync(string guildId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(guildId))
            return Array.Empty<DiscordVoiceChannel>();

        if (!await EnsureConnectedAsync(interactiveAuthorize: false, ct).ConfigureAwait(false))
            return Array.Empty<DiscordVoiceChannel>();

        var response = await SendCommandAsync(
            "GET_CHANNELS",
            new { guild_id = guildId },
            null,
            TimeSpan.FromSeconds(8),
            ct).ConfigureAwait(false);

        var rawChannels = new List<(string Id, string Name, int Position, bool IsStage)>();

        if (response.TryGetProperty("data", out var data) &&
            data.TryGetProperty("channels", out var channelsEl) &&
            channelsEl.ValueKind == JsonValueKind.Array)
        {
            int order = 0;
            foreach (var ch in channelsEl.EnumerateArray())
            {
                var type = ch.TryGetProperty("type", out var tEl) && tEl.TryGetInt32(out var t) ? t : -1;
                // 2 = GUILD_VOICE, 13 = GUILD_STAGE_VOICE
                if (type != 2 && type != 13)
                    continue;

                var id = GetString(ch, "id");
                var name = GetString(ch, "name");
                var pos = ch.TryGetProperty("position", out var pEl) && pEl.TryGetInt32(out var p) ? p : order++;

                if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(name))
                {
                    _channelCache[id] = (name, guildId);
                    rawChannels.Add((id, name, pos, type == 13));
                }
            }
        }

        var ordered = rawChannels.OrderBy(c => c.Position).ToList();

        // Consultar participantes actuales (voice_states) de cada canal de voz antes de unirse
        using var throttle = new SemaphoreSlim(6, 6);
        var detailTasks = ordered.Select(async ch =>
        {
            await throttle.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var participants = await FetchChannelParticipantsInternalAsync(ch.Id, ct).ConfigureAwait(false);
                return new DiscordVoiceChannel(ch.Id, guildId, ch.Name, ch.Position, ch.IsStage, participants);
            }
            finally
            {
                throttle.Release();
            }
        });

        var result = await Task.WhenAll(detailTasks).ConfigureAwait(false);

        // Suscribir estos canales para recibir en vivo entradas/salidas de usuarios
        _viewedGuildChannelIds = ordered.Select(c => c.Id).ToArray();
        _ = Task.Run(() => SyncWatchedVoiceChannelsAsync(CancellationToken.None));

        return result;
    }

    private async Task<IReadOnlyList<DiscordVoiceParticipant>> FetchChannelParticipantsInternalAsync(
        string channelId,
        CancellationToken ct)
    {
        try
        {
            var response = await SendCommandAsync(
                "GET_CHANNEL",
                new { channel_id = channelId },
                null,
                TimeSpan.FromSeconds(5),
                ct).ConfigureAwait(false);

            if (response.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
            {
                return ParseVoiceParticipants(data);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"[DiscordRPC] No se pudieron leer participantes de {channelId}: {ex.Message}");
        }

        return Array.Empty<DiscordVoiceParticipant>();
    }

    public async Task<bool> JoinVoiceChannelAsync(string channelId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(channelId))
            return false;

        if (!await EnsureConnectedAsync(interactiveAuthorize: false, ct).ConfigureAwait(false))
            return false;

        try
        {
            var response = await SendCommandAsync(
                "SELECT_VOICE_CHANNEL",
                new { channel_id = channelId, force = true, timeout = 10 },
                null,
                TimeSpan.FromSeconds(12),
                ct).ConfigureAwait(false);

            if (response.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
            {
                ParseAndPublishVoiceChannel(data);
            }
            else if (_channelCache.TryGetValue(channelId, out var cached))
            {
                var gName = cached.GuildId != null && _guildNames.TryGetValue(cached.GuildId, out var gn) ? gn : null;
                var users = await FetchChannelParticipantsInternalAsync(channelId, ct).ConfigureAwait(false);
                UpdateVoiceState(new DiscordVoiceState(channelId, cached.Name, cached.GuildId, gName, users));
            }

            _ = Task.Run(() => SyncWatchedVoiceChannelsAsync(CancellationToken.None));
            AppLogger.Info($"[DiscordRPC] Unido al canal de voz: {channelId}");
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            AppLogger.Warn($"[DiscordRPC] No se pudo unir al canal {channelId}: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> LeaveVoiceChannelAsync(CancellationToken ct = default)
    {
        if (!await EnsureConnectedAsync(interactiveAuthorize: false, ct).ConfigureAwait(false))
            return false;

        try
        {
            await SendCommandAsync(
                "SELECT_VOICE_CHANNEL",
                new { channel_id = (string?)null, force = true },
                null,
                TimeSpan.FromSeconds(8),
                ct).ConfigureAwait(false);

            UpdateVoiceState(DiscordVoiceState.Empty);
            _ = Task.Run(() => SyncWatchedVoiceChannelsAsync(CancellationToken.None));
            AppLogger.Info("[DiscordRPC] Desconectado del canal de voz");
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            AppLogger.Warn($"[DiscordRPC] Error al desconectar de voz: {ex.Message}");
            return false;
        }
    }

    public async Task RefreshSelectedVoiceChannelAsync(CancellationToken ct = default)
    {
        if (State != DiscordConnectionState.Connected || _pipe is not { IsConnected: true })
            return;

        try
        {
            var response = await SendCommandAsync(
                "GET_SELECTED_VOICE_CHANNEL",
                new { },
                null,
                TimeSpan.FromSeconds(6),
                ct).ConfigureAwait(false);

            if (response.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
            {
                ParseAndPublishVoiceChannel(data);
            }
            else
            {
                UpdateVoiceState(DiscordVoiceState.Empty);
            }

            _ = Task.Run(() => SyncWatchedVoiceChannelsAsync(CancellationToken.None));
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"[DiscordRPC] No se pudo consultar canal de voz activo: {ex.Message}");
        }
    }

    public async Task RefreshVoiceSettingsAsync(CancellationToken ct = default)
    {
        if (!await EnsureConnectedAsync(interactiveAuthorize: false, ct).ConfigureAwait(false))
            return;

        await RefreshVoiceSettingsInternalAsync(ct).ConfigureAwait(false);
    }

    private async Task RefreshVoiceSettingsInternalAsync(CancellationToken ct)
    {
        try
        {
            var response = await SendCommandAsync(
                "GET_VOICE_SETTINGS",
                new { },
                null,
                TimeSpan.FromSeconds(5),
                ct).ConfigureAwait(false);

            if (response.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
            {
                ApplyVoiceSettingsPayload(data);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"[DiscordRPC] No se pudo consultar GET_VOICE_SETTINGS: {ex.Message}");
        }
    }

    public async Task<bool> SetSelfMuteAsync(bool mute, CancellationToken ct = default)
    {
        if (!await EnsureConnectedAsync(interactiveAuthorize: false, ct).ConfigureAwait(false))
            return false;

        try
        {
            var response = await SendCommandAsync(
                "SET_VOICE_SETTINGS",
                new { mute },
                null,
                TimeSpan.FromSeconds(6),
                ct).ConfigureAwait(false);

            if (response.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
            {
                ApplyVoiceSettingsPayload(data);
            }
            else
            {
                IsSelfMuted = mute;
                VoiceSettingsChanged?.Invoke(this, EventArgs.Empty);
            }

            if (CurrentVoice.IsInVoice)
            {
                _ = Task.Run(() => RefreshSelectedVoiceChannelAsync(CancellationToken.None));
            }

            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            AppLogger.Warn($"[DiscordRPC] No se pudo cambiar self-mute: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> SetUserVoiceSettingsAsync(string userId, int? volume = null, bool? mute = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
            return false;

        if (!await EnsureConnectedAsync(interactiveAuthorize: false, ct).ConfigureAwait(false))
            return false;

        try
        {
            // No enviar propiedades null en args: Joi de Discord rechaza volume:null o mute:null (4000)
            var args = new Dictionary<string, object>
            {
                ["user_id"] = userId
            };

            int? clampedVolume = volume.HasValue ? Math.Clamp(volume.Value, 0, 200) : null;
            if (clampedVolume.HasValue)
            {
                args["volume"] = clampedVolume.Value;
            }

            if (mute.HasValue)
            {
                args["mute"] = mute.Value;
            }

            await SendCommandAsync(
                "SET_USER_VOICE_SETTINGS",
                args,
                null,
                TimeSpan.FromSeconds(6),
                ct).ConfigureAwait(false);

            // Actualización optimista inmediata en la sala activa
            if (CurrentVoice.IsInVoice && CurrentVoice.Users.Count > 0)
            {
                var updatedUsers = CurrentVoice.Users.Select(u =>
                {
                    if (!string.Equals(u.UserId, userId, StringComparison.Ordinal))
                        return u;

                    var newLocalMute = mute ?? u.IsLocalMuted;
                    var newVolume = clampedVolume ?? u.Volume;
                    return u with
                    {
                        IsLocalMuted = newLocalMute,
                        IsMuted = u.IsMuted || newLocalMute,
                        Volume = newVolume
                    };
                }).ToList();

                UpdateVoiceState(CurrentVoice with { Participants = updatedUsers });
            }

            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            AppLogger.Warn($"[DiscordRPC] Error en SET_USER_VOICE_SETTINGS para {userId}: {ex.Message}");
            return false;
        }
    }

    private void ApplyVoiceSettingsPayload(JsonElement data)
    {
        var mute = GetBool(data, "mute");
        var deaf = GetBool(data, "deaf");
        var changed = IsSelfMuted != mute || IsSelfDeafened != deaf;

        IsSelfMuted = mute;
        IsSelfDeafened = deaf;

        if (changed)
        {
            VoiceSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    // ── Suscripciones en vivo de participantes ─────────────────────

    private async Task SyncWatchedVoiceChannelsAsync(CancellationToken ct)
    {
        if (State != DiscordConnectionState.Connected || _pipe is not { IsConnected: true })
            return;

        await _watchLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var desired = new HashSet<string>(_viewedGuildChannelIds, StringComparer.Ordinal);
            if (!string.IsNullOrWhiteSpace(CurrentVoice.ChannelId))
            {
                desired.Add(CurrentVoice.ChannelId!);
            }

            var toUnsubscribe = _subscribedChannels.Except(desired).ToList();
            var toSubscribe = desired.Except(_subscribedChannels).ToList();

            foreach (var chId in toUnsubscribe)
            {
                foreach (var evt in VoiceStateEvents)
                {
                    try
                    {
                        await SendCommandAsync("UNSUBSCRIBE", new { channel_id = chId }, evt, TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
                    }
                    catch { }
                }
                _subscribedChannels.Remove(chId);
            }

            foreach (var chId in toSubscribe)
            {
                bool ok = true;
                foreach (var evt in VoiceStateEvents)
                {
                    try
                    {
                        await SendCommandAsync("SUBSCRIBE", new { channel_id = chId }, evt, TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
                    }
                    catch
                    {
                        ok = false;
                    }
                }
                if (ok)
                {
                    _subscribedChannels.Add(chId);
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"[DiscordRPC] Error sincronizando suscripciones de voz: {ex.Message}");
        }
        finally
        {
            _watchLock.Release();
        }
    }

    private void ScheduleVoiceParticipantsRefresh()
    {
        if (Interlocked.Exchange(ref _voiceEventDebounceRunning, 1) == 1)
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(180).ConfigureAwait(false);
                if (CurrentVoice.IsInVoice)
                {
                    await RefreshSelectedVoiceChannelAsync(CancellationToken.None).ConfigureAwait(false);
                }
                ChannelParticipantsChanged?.Invoke(this, EventArgs.Empty);
            }
            catch { }
            finally
            {
                Interlocked.Exchange(ref _voiceEventDebounceRunning, 0);
            }
        });
    }

    // ── Handshake, OAuth2 & Suscripciones ──────────────────────────

    private async Task<bool> OpenPipeAndHandshakeAsync(string clientId, CancellationToken ct)
    {
        NamedPipeClientStream? connectedPipe = null;

        for (int i = 0; i <= 9; i++)
        {
            var candidate = new NamedPipeClientStream(".", $"discord-ipc-{i}", PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await candidate.ConnectAsync(400, ct).ConfigureAwait(false);
                connectedPipe = candidate;
                AppLogger.Info($"[DiscordRPC] Conectado a tubería discord-ipc-{i}");
                break;
            }
            catch
            {
                candidate.Dispose();
            }
        }

        if (connectedPipe == null)
        {
            SetState(DiscordConnectionState.Error, "Discord no está en ejecución. Abre la app de Discord en tu PC e inténtalo de nuevo.");
            return false;
        }

        _pipe = connectedPipe;
        _readyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _receiveCts = new CancellationTokenSource();
        _receiveTask = Task.Run(() => ReceiveLoopAsync(_receiveCts.Token));

        await SendRawFrameAsync(OP_HANDSHAKE, new { v = 1, client_id = clientId }, ct).ConfigureAwait(false);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(6));
        using var reg = timeoutCts.Token.Register(() =>
            _readyTcs.TrySetException(new TimeoutException("Tiempo de espera agotado esperando respuesta READY de Discord.")));

        try
        {
            await _readyTcs.Task.ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            SetState(DiscordConnectionState.Error, ex.Message);
            await TearDownPipeCoreAsync().ConfigureAwait(false);
            return false;
        }
    }

    private async Task<bool> TryAuthenticateTokenAsync(string accessToken, CancellationToken ct)
    {
        try
        {
            var response = await SendCommandAsync(
                "AUTHENTICATE",
                new { access_token = accessToken },
                null,
                TimeSpan.FromSeconds(8),
                ct).ConfigureAwait(false);

            if (response.TryGetProperty("data", out var data) &&
                data.TryGetProperty("user", out var user))
            {
                CurrentUserId = GetString(user, "id");
                CurrentUsername = GetString(user, "global_name") ?? GetString(user, "username") ?? "Usuario";
            }

            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            AppLogger.Warn($"[DiscordRPC] AUTHENTICATE rechazado: {ex.Message}");
            return false;
        }
    }

    private async Task<string?> RequestInteractiveAuthorizationCodeAsync(string clientId, CancellationToken ct)
    {
        try
        {
            var response = await SendCommandAsync(
                "AUTHORIZE",
                new
                {
                    client_id = clientId,
                    scopes = new[] { "identify", "rpc" }
                },
                null,
                TimeSpan.FromSeconds(90),
                ct).ConfigureAwait(false);

            if (response.TryGetProperty("data", out var data))
            {
                var code = GetString(data, "code");
                if (!string.IsNullOrWhiteSpace(code))
                    return code;
            }

            SetState(DiscordConnectionState.Error, "Discord no devolvió un código de autorización.");
            return null;
        }
        catch (Exception ex)
        {
            SetState(DiscordConnectionState.Error, $"Autorización no completada: {ex.Message}");
            return null;
        }
    }

    private async Task<bool> ExchangeCodeForTokensAsync(LauncherSettings settings, string code, CancellationToken ct)
    {
        var redirectUri = string.IsNullOrWhiteSpace(settings.DiscordRedirectUri)
            ? "http://127.0.0.1"
            : settings.DiscordRedirectUri.Trim();

        var form = new Dictionary<string, string>
        {
            ["client_id"] = settings.DiscordClientId.Trim(),
            ["client_secret"] = settings.DiscordClientSecret.Trim(),
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = redirectUri
        };

        using var response = await SharedHttp.PostAsync(TOKEN_ENDPOINT, new FormUrlEncodedContent(form), ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            AppLogger.Warn($"[DiscordRPC] Error en oauth2/token ({(int)response.StatusCode}): {body}");
            SetState(
                DiscordConnectionState.Error,
                $"Discord rechazó el canje OAuth2 ({(int)response.StatusCode}). Verifica Client Secret y que '{redirectUri}' esté en OAuth2 -> Redirects del Developer Portal.");
            return false;
        }

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var accessToken = GetString(root, "access_token");
        var refreshToken = GetString(root, "refresh_token");

        if (string.IsNullOrWhiteSpace(accessToken))
        {
            SetState(DiscordConnectionState.Error, "Respuesta OAuth2 sin access_token.");
            return false;
        }

        settings.DiscordAccessToken = accessToken;
        if (!string.IsNullOrWhiteSpace(refreshToken))
        {
            settings.DiscordRefreshToken = refreshToken;
        }

        await _database.SaveSettings(settings).ConfigureAwait(false);
        return true;
    }

    private async Task<bool> TryRefreshAccessTokenAsync(LauncherSettings settings, CancellationToken ct)
    {
        try
        {
            var form = new Dictionary<string, string>
            {
                ["client_id"] = settings.DiscordClientId.Trim(),
                ["client_secret"] = settings.DiscordClientSecret.Trim(),
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = settings.DiscordRefreshToken.Trim()
            };

            using var response = await SharedHttp.PostAsync(TOKEN_ENDPOINT, new FormUrlEncodedContent(form), ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return false;

            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var accessToken = GetString(root, "access_token");
            var refreshToken = GetString(root, "refresh_token");

            if (string.IsNullOrWhiteSpace(accessToken))
                return false;

            settings.DiscordAccessToken = accessToken;
            if (!string.IsNullOrWhiteSpace(refreshToken))
            {
                settings.DiscordRefreshToken = refreshToken;
            }

            await _database.SaveSettings(settings).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"[DiscordRPC] Falló refresh_token: {ex.Message}");
            return false;
        }
    }

    private async Task OnAuthenticatedSuccessAsync(CancellationToken ct)
    {
        SetState(DiscordConnectionState.Connected, null);
        AppLogger.Info($"[DiscordRPC] Autenticado como @{CurrentUsername}");

        try
        {
            await SendCommandAsync("SUBSCRIBE", new { }, "VOICE_CHANNEL_SELECT", TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"[DiscordRPC] No se pudo suscribir a VOICE_CHANNEL_SELECT: {ex.Message}");
        }

        try
        {
            await SendCommandAsync("SUBSCRIBE", new { }, "VOICE_SETTINGS_UPDATE", TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"[DiscordRPC] No se pudo suscribir a VOICE_SETTINGS_UPDATE: {ex.Message}");
        }

        // Precargar nombres de servidores sin reentrar en _connectLock
        try
        {
            _ = await FetchGuildsInternalAsync(ct).ConfigureAwait(false);
        }
        catch { }

        await RefreshVoiceSettingsInternalAsync(ct).ConfigureAwait(false);
        await RefreshSelectedVoiceChannelAsync(ct).ConfigureAwait(false);
    }

    // ── Transporte binario IPC ─────────────────────────────────────

    private async Task<JsonElement> SendCommandAsync(
        string cmd,
        object args,
        string? evt,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var nonce = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingRequests[nonce] = tcs;

        try
        {
            object payload = evt != null
                ? new { cmd, args, evt, nonce }
                : new { cmd, args, nonce };

            await SendRawFrameAsync(OP_FRAME, payload, ct).ConfigureAwait(false);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);
            using var reg = timeoutCts.Token.Register(() =>
                tcs.TrySetException(new TimeoutException($"Tiempo agotado esperando '{cmd}' de Discord.")));

            return await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            _pendingRequests.TryRemove(nonce, out _);
        }
    }

    private async Task SendRawFrameAsync(int opcode, object payload, CancellationToken ct)
    {
        var pipe = _pipe;
        if (pipe == null || !pipe.IsConnected)
            throw new IOException("La conexión IPC con Discord está cerrada.");

        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        var frame = new byte[8 + jsonBytes.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(0, 4), opcode);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4, 4), jsonBytes.Length);
        Buffer.BlockCopy(jsonBytes, 0, frame, 8, jsonBytes.Length);

        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await pipe.WriteAsync(frame, ct).ConfigureAwait(false);
            await pipe.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        var header = new byte[8];

        try
        {
            while (!ct.IsCancellationRequested && _pipe is { IsConnected: true } pipe)
            {
                if (!await ReadExactAsync(pipe, header, ct).ConfigureAwait(false))
                    break;

                var opcode = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(0, 4));
                var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4, 4));

                if (length < 0 || length > MAX_PAYLOAD_BYTES)
                    break;

                var body = new byte[length];
                if (length > 0 && !await ReadExactAsync(pipe, body, ct).ConfigureAwait(false))
                    break;

                if (opcode == OP_PING)
                {
                    try
                    {
                        using var pingDoc = JsonDocument.Parse(body);
                        await SendRawFrameAsync(OP_PONG, pingDoc.RootElement.Clone(), ct).ConfigureAwait(false);
                    }
                    catch { }
                    continue;
                }

                if (opcode == OP_CLOSE)
                {
                    var closeMsg = ExtractCloseMessage(body);
                    _readyTcs?.TrySetException(new InvalidOperationException(closeMsg));
                    FailAllPending(new IOException(closeMsg));
                    if (!ct.IsCancellationRequested)
                    {
                        UpdateVoiceState(DiscordVoiceState.Empty);
                        SetState(DiscordConnectionState.Disconnected, closeMsg);
                    }
                    return;
                }

                if (opcode == OP_FRAME && length > 0)
                {
                    HandleIncomingFrame(body);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Cierre controlado
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"[DiscordRPC] Bucle de lectura terminado: {ex.Message}");
        }

        FailAllPending(new IOException("Se perdió la conexión con el cliente de Discord."));
        _readyTcs?.TrySetException(new IOException("Se cerró la conexión con Discord antes de completar READY."));

        if (!ct.IsCancellationRequested && State == DiscordConnectionState.Connected)
        {
            UpdateVoiceState(DiscordVoiceState.Empty);
            SetState(DiscordConnectionState.Disconnected, "Discord se cerró o se desconectó.");
        }
    }

    private void HandleIncomingFrame(byte[] body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement.Clone();

            var cmd = GetString(root, "cmd");
            var evt = GetString(root, "evt");
            var nonce = GetString(root, "nonce");

            if (!string.IsNullOrWhiteSpace(nonce) && _pendingRequests.TryGetValue(nonce, out var tcs))
            {
                if (string.Equals(evt, "ERROR", StringComparison.OrdinalIgnoreCase))
                {
                    var errMsg = "Error RPC de Discord";
                    if (root.TryGetProperty("data", out var errData))
                    {
                        var msg = GetString(errData, "message");
                        var code = errData.TryGetProperty("code", out var cEl) && cEl.TryGetInt32(out var c) ? c : 0;
                        errMsg = code != 0 ? $"{msg} (código {code})" : (msg ?? errMsg);
                    }
                    tcs.TrySetException(new InvalidOperationException(errMsg));
                }
                else
                {
                    tcs.TrySetResult(root);
                }
                return;
            }

            if (string.Equals(cmd, "DISPATCH", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(evt, "READY", StringComparison.OrdinalIgnoreCase))
                {
                    _readyTcs?.TrySetResult(true);
                }
                else if (string.Equals(evt, "VOICE_CHANNEL_SELECT", StringComparison.OrdinalIgnoreCase))
                {
                    if (root.TryGetProperty("data", out var data))
                    {
                        var channelId = GetString(data, "channel_id");
                        if (string.IsNullOrWhiteSpace(channelId))
                        {
                            UpdateVoiceState(DiscordVoiceState.Empty);
                            ScheduleVoiceParticipantsRefresh();
                        }
                        else
                        {
                            _ = Task.Run(async () =>
                            {
                                await RefreshSelectedVoiceChannelAsync(CancellationToken.None).ConfigureAwait(false);
                                ChannelParticipantsChanged?.Invoke(this, EventArgs.Empty);
                            });
                        }
                    }
                }
                else if (string.Equals(evt, "VOICE_STATE_CREATE", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(evt, "VOICE_STATE_UPDATE", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(evt, "VOICE_STATE_DELETE", StringComparison.OrdinalIgnoreCase))
                {
                    ScheduleVoiceParticipantsRefresh();
                }
                else if (string.Equals(evt, "VOICE_SETTINGS_UPDATE", StringComparison.OrdinalIgnoreCase))
                {
                    if (root.TryGetProperty("data", out var vsData) && vsData.ValueKind == JsonValueKind.Object)
                    {
                        ApplyVoiceSettingsPayload(vsData);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"[DiscordRPC] Error procesando trama IPC: {ex.Message}");
        }
    }

    private void ParseAndPublishVoiceChannel(JsonElement channelObj)
    {
        var id = GetString(channelObj, "id");
        if (string.IsNullOrWhiteSpace(id))
        {
            UpdateVoiceState(DiscordVoiceState.Empty);
            return;
        }

        var name = GetString(channelObj, "name");
        var guildId = GetString(channelObj, "guild_id");

        if (!string.IsNullOrWhiteSpace(name))
        {
            _channelCache[id] = (name, guildId);
        }
        else if (_channelCache.TryGetValue(id, out var cached))
        {
            name = cached.Name;
            guildId ??= cached.GuildId;
        }

        string? guildName = null;
        if (!string.IsNullOrWhiteSpace(guildId))
        {
            _guildNames.TryGetValue(guildId, out guildName);
        }

        var participants = ParseVoiceParticipants(channelObj);
        UpdateVoiceState(new DiscordVoiceState(id, name ?? "Canal de voz", guildId, guildName, participants));
    }

    private IReadOnlyList<DiscordVoiceParticipant> ParseVoiceParticipants(JsonElement channelObj)
    {
        if (!channelObj.TryGetProperty("voice_states", out var vsArray) ||
            vsArray.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<DiscordVoiceParticipant>();
        }

        var list = new List<DiscordVoiceParticipant>();
        foreach (var item in vsArray.EnumerateArray())
        {
            var nick = GetString(item, "nick");
            var localMute = GetBool(item, "mute");

            var volume = 100;
            if (item.TryGetProperty("volume", out var volEl))
            {
                if (volEl.ValueKind == JsonValueKind.Number && volEl.TryGetDouble(out var volD))
                {
                    volume = Math.Clamp((int)Math.Round(volD), 0, 200);
                }
            }

            string userId = string.Empty;
            string? username = null;
            string? globalName = null;
            string? avatarHash = null;
            bool isBot = false;

            if (item.TryGetProperty("user", out var userEl) && userEl.ValueKind == JsonValueKind.Object)
            {
                userId = GetString(userEl, "id") ?? string.Empty;
                username = GetString(userEl, "username");
                globalName = GetString(userEl, "global_name");
                avatarHash = GetString(userEl, "avatar");
                isBot = GetBool(userEl, "bot");
            }

            bool isMuted = localMute;
            bool isDeafened = false;

            if (item.TryGetProperty("voice_state", out var innerVs) && innerVs.ValueKind == JsonValueKind.Object)
            {
                isMuted = isMuted || GetBool(innerVs, "mute") || GetBool(innerVs, "self_mute") || GetBool(innerVs, "suppress");
                isDeafened = GetBool(innerVs, "deaf") || GetBool(innerVs, "self_deaf");
            }

            var displayName = !string.IsNullOrWhiteSpace(nick)
                ? nick
                : (!string.IsNullOrWhiteSpace(globalName) ? globalName : (username ?? "Usuario"));

            string? avatarUrl;
            if (!string.IsNullOrWhiteSpace(userId) && !string.IsNullOrWhiteSpace(avatarHash))
            {
                avatarUrl = $"https://cdn.discordapp.com/avatars/{userId}/{avatarHash}.png?size=128";
            }
            else
            {
                // Avatar por defecto de Discord (índice derivado del id, como hace el cliente)
                var defaultIndex = ulong.TryParse(userId, out var idValue) ? (int)((idValue >> 22) % 6) : 0;
                avatarUrl = $"https://cdn.discordapp.com/embed/avatars/{defaultIndex}.png";
            }

            var isCurrentUser = !string.IsNullOrEmpty(CurrentUserId) &&
                                string.Equals(userId, CurrentUserId, StringComparison.Ordinal);

            list.Add(new DiscordVoiceParticipant(
                userId,
                displayName,
                avatarUrl,
                isMuted,
                isDeafened,
                isBot,
                localMute,
                volume,
                isCurrentUser));
        }

        return list
            .OrderByDescending(p => p.IsCurrentUser)
            .ThenBy(p => p.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
            if (read == 0)
                return false;
            offset += read;
        }
        return true;
    }

    private static string ExtractCloseMessage(byte[] body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var msg = GetString(doc.RootElement, "message");
            if (!string.IsNullOrWhiteSpace(msg))
                return $"Discord rechazó la conexión: {msg}";
        }
        catch { }

        return "Discord cerró la conexión IPC.";
    }

    private static string? GetString(JsonElement el, string propName)
    {
        if (el.ValueKind == JsonValueKind.Object &&
            el.TryGetProperty(propName, out var val) &&
            val.ValueKind == JsonValueKind.String)
        {
            return val.GetString();
        }
        return null;
    }

    private static bool GetBool(JsonElement el, string propName)
    {
        if (el.ValueKind == JsonValueKind.Object &&
            el.TryGetProperty(propName, out var val) &&
            (val.ValueKind == JsonValueKind.True || val.ValueKind == JsonValueKind.False))
        {
            return val.GetBoolean();
        }
        return false;
    }

    private void FailAllPending(Exception ex)
    {
        foreach (var kv in _pendingRequests)
        {
            if (_pendingRequests.TryRemove(kv.Key, out var tcs))
            {
                tcs.TrySetException(ex);
            }
        }
    }

    private async Task TearDownPipeCoreAsync()
    {
        try
        {
            _receiveCts?.Cancel();
        }
        catch { }

        _subscribedChannels.Clear();

        if (_pipe != null)
        {
            try { _pipe.Dispose(); } catch { }
            _pipe = null;
        }

        if (_receiveTask != null)
        {
            try { await _receiveTask.ConfigureAwait(false); } catch { }
            _receiveTask = null;
        }

        _receiveCts?.Dispose();
        _receiveCts = null;
    }

    private void SetState(DiscordConnectionState newState, string? error)
    {
        State = newState;
        LastError = error;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateVoiceState(DiscordVoiceState newVoice)
    {
        CurrentVoice = newVoice;
        VoiceStateChanged?.Invoke(this, newVoice);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _receiveCts?.Cancel(); } catch { }
        try { _pipe?.Dispose(); } catch { }
        _connectLock.Dispose();
        _writeLock.Dispose();
        _watchLock.Dispose();
    }
}
