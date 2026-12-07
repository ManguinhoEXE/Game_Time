namespace GameLauncher.UI.Wpf.Views;

using GameLauncher.Common.Contracts;
using GameLauncher.Common.Models;
using GameLauncher.Common.Services;
using GameLauncher.UI.Wpf.Composition;
using GameLauncher.UI.Wpf.Services;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

public partial class DiscordPage : Page, IGamepadPage
{
    private const string DefaultPortalUrl = "https://discord.com/developers/applications";
    private const string DefaultRedirectUri = "http://127.0.0.1";

    private readonly IDiscordRpcService _discord = AppServices.Discord;
    private readonly IGameDatabase _database = AppServices.Database;

    private IReadOnlyList<DiscordGuild> _rawGuilds = Array.Empty<DiscordGuild>();
    private IReadOnlyList<DiscordVoiceChannel> _rawChannels = Array.Empty<DiscordVoiceChannel>();
    private Dictionary<string, List<string>> _channelOrders = new(StringComparer.Ordinal);
    private HashSet<string> _pinnedChannels = new(StringComparer.Ordinal);
    private List<string> _guildOrder = new();
    private HashSet<string> _pinnedGuilds = new(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, CancellationTokenSource> _volumeDebounceCts = new();

    private string? _selectedGuildId;
    private int _channelLoadToken;
    private bool _showingManualSetup;
    private bool _isReorderingChannels;
    private bool _isRebindingChannels;
    private string? _grabbedChannelId;
    private bool _isReorderingGuilds;
    private bool _isRebindingGuilds;
    private string? _grabbedGuildId;
    private bool _isBusyJoining;
    private bool _isUpdatingParticipantUi;
    private DateTime _lastVoiceActionUtc = DateTime.MinValue;
    private UIElement? _lastFocused;

    public sealed record GuildItemVm(
        string Id,
        string Name,
        string? IconUrl,
        string Initials,
        bool IsActiveGuild,
        bool IsPinned,
        bool IsGrabbed,
        bool ShowReorderControls,
        string ActiveLabel);

    public sealed record ChannelItemVm(
        string Id,
        string GuildId,
        string Name,
        string IconGlyph,
        string Subtitle,
        bool IsConnectedHere,
        bool IsPinned,
        bool ShowGrabbedHint,
        bool ShowPickHint,
        bool HasParticipants,
        string OccupancyBadge,
        IReadOnlyList<DiscordVoiceParticipant> Participants);

    public sealed record ParticipantMixerVm(
        string UserId,
        string DisplayName,
        string? AvatarUrl,
        string Initials,
        bool IsCurrentUser,
        bool IsLocalMuted,
        bool IsMuted,
        bool IsDeafened,
        bool HasStatusBadge,
        string StatusGlyph,
        int Volume,
        string VolumeText,
        string MuteGlyph,
        string StatusText);

    public DiscordPage()
    {
        InitializeComponent();

        Loaded += DiscordPage_Loaded;
        Unloaded += DiscordPage_Unloaded;
        AddHandler(UIElement.GotFocusEvent, new RoutedEventHandler(OnElementGotFocus), true);

        ConfigureStaticHints();
    }

    private void ConfigureStaticHints()
    {
        GamepadHints.SetAction(SelfMuteButton, "Silenciar / activar micrófono");
        GamepadHints.SetAction(DisconnectVoiceButton, "Desconectar de voz");
        GamepadHints.SetAction(ReorderGuildsButton, "Organizar prioridad de servidores");
        GamepadHints.SetAction(ReorderModeButton, "Organizar prioridad de canales");
        GamepadHints.SetAction(RefreshDiscordButton, "Actualizar servidores");
        GamepadHints.SetAction(ToggleSetupButton, "Configurar credenciales");
        GamepadHints.SetAction(OpenPortalButton, "Abrir navegador");
        GamepadHints.SetAction(CopyRedirectButton, "Copiar Redirect URI");
        GamepadHints.SetAction(PasteClientIdButton, "Pegar Client ID");
        GamepadHints.SetAction(PasteClientSecretButton, "Pegar Client Secret");
        GamepadHints.SetAction(ConnectDiscordButton, "Vincular Discord");
        GamepadHints.SetAction(CancelSetupButton, "Volver a canales");
    }

    private async void DiscordPage_Loaded(object sender, RoutedEventArgs e)
    {
        _discord.StateChanged -= OnDiscordStateChanged;
        _discord.StateChanged += OnDiscordStateChanged;
        _discord.VoiceStateChanged -= OnDiscordVoiceChanged;
        _discord.VoiceStateChanged += OnDiscordVoiceChanged;
        _discord.VoiceSettingsChanged -= OnDiscordVoiceSettingsChanged;
        _discord.VoiceSettingsChanged += OnDiscordVoiceSettingsChanged;
        _discord.ChannelParticipantsChanged -= OnChannelParticipantsChanged;
        _discord.ChannelParticipantsChanged += OnChannelParticipantsChanged;

        await LoadSavedPreferencesAndInputsAsync();
        SyncHeaderVisuals();

        var settings = await _database.GetSettings();
        var hasCreds = !string.IsNullOrWhiteSpace(settings.DiscordClientId)
                       && !string.IsNullOrWhiteSpace(settings.DiscordClientSecret);

        if (!hasCreds)
        {
            ShowSetupView(canCancel: false);
            return;
        }

        if (_discord.State != DiscordConnectionState.Connected)
        {
            ShowBrowserView();
            EmptyGuildsText.Text = "Conectando con Discord...";
            EmptyGuildsText.Visibility = Visibility.Visible;

            var hasSavedToken = !string.IsNullOrWhiteSpace(settings.DiscordAccessToken);
            var ok = await _discord.EnsureConnectedAsync(interactiveAuthorize: !hasSavedToken);
            if (!ok)
            {
                ShowSetupView(canCancel: false, statusMessage: _discord.LastError, isError: true);
                return;
            }
        }

        ShowBrowserView();
        await _discord.RefreshVoiceSettingsAsync();
        await ReloadGuildsAsync();
    }

    private void DiscordPage_Unloaded(object sender, RoutedEventArgs e)
    {
        _discord.StateChanged -= OnDiscordStateChanged;
        _discord.VoiceStateChanged -= OnDiscordVoiceChanged;
        _discord.VoiceSettingsChanged -= OnDiscordVoiceSettingsChanged;
        _discord.ChannelParticipantsChanged -= OnChannelParticipantsChanged;
    }

    private void OnDiscordStateChanged(object? sender, EventArgs e)
    {
        Dispatcher.InvokeAsync(SyncHeaderVisuals);
    }

    private void OnDiscordVoiceChanged(object? sender, DiscordVoiceState e)
    {
        Dispatcher.InvokeAsync(() =>
        {
            SyncHeaderVisuals();
            RebindGuildItems(preserveFocus: true);
            RebindChannelItems(preserveFocus: true);
        });
    }

    private void OnDiscordVoiceSettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.InvokeAsync(() =>
        {
            SyncHeaderVisuals();
            if (!string.IsNullOrWhiteSpace(_selectedGuildId))
            {
                RebindChannelItems(preserveFocus: true);
            }
        });
    }

    private void OnChannelParticipantsChanged(object? sender, EventArgs e)
    {
        Dispatcher.InvokeAsync(async () =>
        {
            SyncHeaderVisuals();
            if (!_showingManualSetup && !string.IsNullOrWhiteSpace(_selectedGuildId))
            {
                await RefreshCurrentGuildChannelsQuietlyAsync(_selectedGuildId);
            }
        });
    }

    private void OnElementGotFocus(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is UIElement el && !ReferenceEquals(el, this))
        {
            _lastFocused = el;
        }

        if (e.OriginalSource is ListBoxItem item)
        {
            if (item.DataContext is GuildItemVm g)
            {
                GamepadHints.SetAction(
                    item,
                    _isReorderingGuilds
                        ? (g.IsGrabbed ? "◀▶ Mover · A soltar · X fijar ★" : "◀▶ Elegir · A mover · X fijar ★")
                        : $"Ver {g.Name}");
            }
            else if (item.DataContext is ChannelItemVm ch)
            {
                GamepadHints.SetAction(
                    item,
                    _isReorderingChannels
                        ? (ch.ShowGrabbedHint ? "▲▼ Mover · A soltar · X fijar ★" : "▲▼ Elegir · A mover · X fijar ★")
                        : (ch.IsConnectedHere ? $"Salir de #{ch.Name}" : $"Unirse a #{ch.Name}"));
            }
            else if (item.DataContext is ParticipantMixerVm p)
            {
                GamepadHints.SetAction(
                    item,
                    p.IsCurrentUser
                        ? "Silenciar / activar tu micrófono"
                        : (p.IsLocalMuted ? $"Reactivar a {p.DisplayName} · ◀▶ Vol" : $"Silenciar a {p.DisplayName} · ◀▶ Vol"));
            }
        }
    }

    // ── Sincronización visual ──────────────────────────────────────

    private void SyncHeaderVisuals()
    {
        switch (_discord.State)
        {
            case DiscordConnectionState.Connected:
                ConnectionDot.Fill = new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
                ConnectionBadgeText.Text = !string.IsNullOrWhiteSpace(_discord.CurrentUsername)
                    ? $"@{_discord.CurrentUsername}"
                    : "Conectado";
                break;

            case DiscordConnectionState.Connecting:
            case DiscordConnectionState.Authorizing:
                ConnectionDot.Fill = new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B));
                ConnectionBadgeText.Text = _discord.State == DiscordConnectionState.Authorizing
                    ? "Esperando autorización en Discord..."
                    : "Conectando...";
                break;

            case DiscordConnectionState.Error:
                ConnectionDot.Fill = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
                ConnectionBadgeText.Text = "Desconectado";
                break;

            default:
                ConnectionDot.Fill = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80));
                ConnectionBadgeText.Text = "Sin vincular";
                break;
        }

        UpdateSelfMuteButtonVisual();

        var voice = _discord.CurrentVoice;
        if (voice.IsInVoice)
        {
            ActiveVoiceStatusDot.Fill = new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
            var count = voice.Users.Count;
            ActiveVoiceCountText.Text = count switch
            {
                0 => "EN LLAMADA",
                1 => "EN LLAMADA · 1 EN SALA",
                _ => $"EN LLAMADA · {count} EN SALA"
            };
            ActiveVoiceCountText.Foreground = new SolidColorBrush(Color.FromRgb(0x4A, 0xDE, 0x80));
            EmojiText.SetText(ActiveVoiceChannelText, $"#{voice.ChannelName ?? "Canal de voz"}");
            ActiveVoiceGuildText.Text = voice.GuildName ?? "Conectado al canal de voz";
            DisconnectVoiceButton.Visibility = Visibility.Visible;

            NoActiveCallPanel.Visibility = Visibility.Collapsed;
            ParticipantsListBox.Visibility = Visibility.Visible;
            RebindParticipantsList(voice.Users);
        }
        else
        {
            ActiveVoiceStatusDot.Fill = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80));
            ActiveVoiceCountText.Text = "SIN LLAMADA ACTIVA";
            ActiveVoiceCountText.Foreground = FindResource("Brush.TextSecondary") as Brush ?? Brushes.Gray;
            ActiveVoiceChannelText.Inlines.Clear();
            ActiveVoiceChannelText.Text = "Ningún canal conectado";
            ActiveVoiceGuildText.Text = "Puedes silenciar tu micrófono o unirte desde la izquierda";
            DisconnectVoiceButton.Visibility = Visibility.Collapsed;

            ParticipantsListBox.Visibility = Visibility.Collapsed;
            NoActiveCallPanel.Visibility = Visibility.Visible;
            _isUpdatingParticipantUi = true;
            ParticipantsListBox.ItemsSource = null;
            _isUpdatingParticipantUi = false;
        }
    }

    private void UpdateSelfMuteButtonVisual()
    {
        var isConnected = _discord.State == DiscordConnectionState.Connected;
        SelfMuteButton.IsEnabled = isConnected;

        if (_discord.IsSelfMuted)
        {
            SelfMuteButton.Content = "🔇  Silenciado";
            SelfMuteButton.Background = FindResource("Brush.Danger") as Brush ?? Brushes.Crimson;
            SelfMuteButton.BorderBrush = FindResource("Brush.Danger") as Brush ?? Brushes.Crimson;
            SelfMuteButton.Foreground = Brushes.White;
            GamepadHints.SetAction(SelfMuteButton, "Activar tu micrófono");
        }
        else
        {
            SelfMuteButton.Content = "🎙  Silenciarme";
            SelfMuteButton.Background = FindResource("Brush.SurfaceAlt") as Brush ?? Brushes.DimGray;
            SelfMuteButton.BorderBrush = FindResource("Brush.Border") as Brush ?? Brushes.Gray;
            SelfMuteButton.Foreground = FindResource("Brush.TextPrimary") as Brush ?? Brushes.White;
            GamepadHints.SetAction(SelfMuteButton, "Silenciar tu micrófono");
        }
    }

    private void RebindParticipantsList(IReadOnlyList<DiscordVoiceParticipant> users)
    {
        var focusedInParticipants = Keyboard.FocusedElement is DependencyObject d && IsDescendantOf(d, ParticipantsListBox);
        var prevSelectedId = (ParticipantsListBox.SelectedItem as ParticipantMixerVm)?.UserId;

        var vms = users.Select(u =>
        {
            string status;
            if (u.IsCurrentUser)
            {
                status = (_discord.IsSelfDeafened || u.IsDeafened)
                    ? "Ensordecido"
                    : ((_discord.IsSelfMuted || u.IsMuted) ? "Micrófono silenciado" : "Micrófono activo");
            }
            else if (u.IsLocalMuted)
            {
                status = $"Silenciado por ti · {u.Volume}%";
            }
            else if (u.IsDeafened)
            {
                status = $"Ensordecido · {u.Volume}%";
            }
            else if (u.IsMuted)
            {
                status = $"Silenciado · {u.Volume}%";
            }
            else
            {
                status = $"Volumen {u.Volume}%";
            }

            var effectiveMuted = u.IsCurrentUser ? (_discord.IsSelfMuted || u.IsMuted) : u.IsMuted;
            var effectiveDeafened = u.IsCurrentUser ? (_discord.IsSelfDeafened || u.IsDeafened) : u.IsDeafened;
            var effectiveBadge = effectiveMuted || u.IsLocalMuted || effectiveDeafened;
            var glyph = effectiveDeafened ? "🔕" : ((effectiveMuted || u.IsLocalMuted) ? "🔇" : "🎙");

            return new ParticipantMixerVm(
                u.UserId,
                u.DisplayName,
                u.AvatarUrl,
                u.Initials,
                u.IsCurrentUser,
                u.IsLocalMuted,
                effectiveMuted,
                effectiveDeafened,
                effectiveBadge,
                glyph,
                u.Volume,
                $"{u.Volume}%",
                u.IsLocalMuted ? "🔇" : "🔊",
                status);
        }).ToList();

        _isUpdatingParticipantUi = true;
        try
        {
            ParticipantsListBox.ItemsSource = vms;
            if (vms.Count > 0)
            {
                var idx = prevSelectedId != null ? vms.FindIndex(x => x.UserId == prevSelectedId) : 0;
                if (idx < 0) idx = 0;
                ParticipantsListBox.SelectedIndex = idx;

                if (focusedInParticipants)
                {
                    _ = Dispatcher.InvokeAsync(() => FocusListBoxIndex(ParticipantsListBox, idx), DispatcherPriority.Loaded);
                }
            }
        }
        finally
        {
            _isUpdatingParticipantUi = false;
        }
    }

    private void ShowSetupView(bool canCancel, string? statusMessage = null, bool isError = false)
    {
        _showingManualSetup = true;
        VoiceBrowserGrid.Visibility = Visibility.Collapsed;
        SetupPanel.Visibility = Visibility.Visible;
        CancelSetupButton.Visibility = canCancel ? Visibility.Visible : Visibility.Collapsed;

        if (!string.IsNullOrWhiteSpace(statusMessage))
        {
            SetSetupStatus(statusMessage, isError);
        }
        else
        {
            SetupStatusBorder.Visibility = Visibility.Collapsed;
        }

        Dispatcher.InvokeAsync(() => ConnectDiscordButton.Focus(), DispatcherPriority.Loaded);
    }

    private void ShowBrowserView()
    {
        _showingManualSetup = false;
        SetupPanel.Visibility = Visibility.Collapsed;
        VoiceBrowserGrid.Visibility = Visibility.Visible;
    }

    private void SetSetupStatus(string message, bool isError)
    {
        SetupStatusText.Text = message;
        SetupStatusBorder.Background = new SolidColorBrush(
            isError ? Color.FromArgb(0x28, 0xEF, 0x44, 0x44) : Color.FromArgb(0x24, 0x3D, 0x8B, 0xFF));
        SetupStatusBorder.Visibility = Visibility.Visible;
    }

    // ── Carga de servidores, canales y prioridad persistida ────────

    private async Task LoadSavedPreferencesAndInputsAsync()
    {
        var settings = await _database.GetSettings();
        ClientIdTextBox.Text = settings.DiscordClientId ?? string.Empty;
        ClientSecretBox.Password = settings.DiscordClientSecret ?? string.Empty;

        try
        {
            var parsedOrders = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(settings.DiscordChannelOrderJson);
            _channelOrders = parsedOrders != null
                ? new Dictionary<string, List<string>>(parsedOrders, StringComparer.Ordinal)
                : new Dictionary<string, List<string>>(StringComparer.Ordinal);
        }
        catch
        {
            _channelOrders = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        }

        try
        {
            var parsedPins = JsonSerializer.Deserialize<List<string>>(settings.DiscordPinnedChannelsJson);
            _pinnedChannels = parsedPins != null
                ? new HashSet<string>(parsedPins, StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);
        }
        catch
        {
            _pinnedChannels = new HashSet<string>(StringComparer.Ordinal);
        }

        try
        {
            _guildOrder = JsonSerializer.Deserialize<List<string>>(settings.DiscordGuildOrderJson) ?? new List<string>();
        }
        catch
        {
            _guildOrder = new List<string>();
        }

        try
        {
            var parsedGuildPins = JsonSerializer.Deserialize<List<string>>(settings.DiscordPinnedGuildsJson);
            _pinnedGuilds = parsedGuildPins != null
                ? new HashSet<string>(parsedGuildPins, StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);
        }
        catch
        {
            _pinnedGuilds = new HashSet<string>(StringComparer.Ordinal);
        }
    }

    private async Task SavePrioritiesAsync()
    {
        try
        {
            var settings = await _database.GetSettings();
            settings.DiscordChannelOrderJson = JsonSerializer.Serialize(_channelOrders);
            settings.DiscordPinnedChannelsJson = JsonSerializer.Serialize(_pinnedChannels.ToList());
            settings.DiscordGuildOrderJson = JsonSerializer.Serialize(_guildOrder);
            settings.DiscordPinnedGuildsJson = JsonSerializer.Serialize(_pinnedGuilds.ToList());
            await _database.SaveSettings(settings);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"[DiscordPage] No se pudo guardar la prioridad: {ex.Message}");
        }
    }

    private IReadOnlyList<DiscordGuild> SortGuildsByPriority(IReadOnlyList<DiscordGuild> guilds)
    {
        var orderLookup = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < _guildOrder.Count; i++)
        {
            orderLookup[_guildOrder[i]] = i;
        }

        return guilds
            .OrderByDescending(g => _pinnedGuilds.Contains(g.Id))
            .ThenBy(g => orderLookup.TryGetValue(g.Id, out var idx) ? idx : int.MaxValue)
            .ToList();
    }

    private IReadOnlyList<DiscordVoiceChannel> SortChannelsByPriority(
        string guildId,
        IReadOnlyList<DiscordVoiceChannel> channels)
    {
        _channelOrders.TryGetValue(guildId, out var savedOrder);
        var orderLookup = new Dictionary<string, int>(StringComparer.Ordinal);
        if (savedOrder != null)
        {
            for (int i = 0; i < savedOrder.Count; i++)
            {
                orderLookup[savedOrder[i]] = i;
            }
        }

        return channels
            .OrderByDescending(c => _pinnedChannels.Contains(c.Id))
            .ThenBy(c => orderLookup.TryGetValue(c.Id, out var idx) ? idx : int.MaxValue)
            .ThenBy(c => c.Position)
            .ToList();
    }

    private async Task ReloadGuildsAsync()
    {
        EmptyGuildsText.Text = "Cargando servidores...";
        EmptyGuildsText.Visibility = Visibility.Visible;

        var guilds = SortGuildsByPriority(await _discord.GetGuildsAsync());
        _rawGuilds = guilds;
        GuildCountText.Text = guilds.Count.ToString();

        if (guilds.Count == 0)
        {
            GuildsListBox.ItemsSource = null;
            ChannelsListBox.ItemsSource = null;
            EmptyGuildsText.Text = _discord.LastError ?? "No se encontraron servidores en tu cuenta.";
            EmptyGuildsText.Visibility = Visibility.Visible;
            return;
        }

        EmptyGuildsText.Visibility = Visibility.Collapsed;
        RebindGuildItems(preserveFocus: false);

        var preferredId = _selectedGuildId
                          ?? _discord.CurrentVoice.GuildId
                          ?? guilds[0].Id;

        var idx = guilds.ToList().FindIndex(g => g.Id == preferredId);
        if (idx < 0) idx = 0;

        GuildsListBox.SelectedIndex = idx;
        DecodedSource.SetPath(GuildHeroImage, guilds[idx].IconUrl ?? string.Empty);
        await LoadGuildChannelsAsync(guilds[idx].Id, guilds[idx].Name, preserveFocus: false);
        _ = Dispatcher.InvokeAsync(() => FocusListBoxIndex(GuildsListBox, idx), DispatcherPriority.Loaded);
    }

    private void RebindGuildItems(bool preserveFocus, string? preferredSelectedId = null)
    {
        var focusedGuildList = Keyboard.FocusedElement is DependencyObject d && IsDescendantOf(d, GuildsListBox);
        var prevSelected = preferredSelectedId ?? (GuildsListBox.SelectedItem as GuildItemVm)?.Id ?? _selectedGuildId;
        var activeGuildId = _discord.CurrentVoice.GuildId;

        var vms = _rawGuilds.Select(g => new GuildItemVm(
            g.Id,
            g.Name,
            g.IconUrl,
            g.Initials,
            !string.IsNullOrWhiteSpace(activeGuildId) && g.Id == activeGuildId,
            _pinnedGuilds.Contains(g.Id),
            _isReorderingGuilds && string.Equals(g.Id, _grabbedGuildId, StringComparison.Ordinal),
            _isReorderingGuilds,
            "● En voz aquí")).ToList();

        _isRebindingGuilds = true;
        try
        {
            GuildsListBox.ItemsSource = vms;

            if (prevSelected != null)
            {
                var idx = vms.FindIndex(x => x.Id == prevSelected);
                if (idx >= 0)
                {
                    GuildsListBox.SelectedIndex = idx;
                    if (preserveFocus && focusedGuildList)
                    {
                        FocusListBoxIndex(GuildsListBox, idx);
                    }
                }
            }
        }
        finally
        {
            _isRebindingGuilds = false;
        }
    }

    private async void GuildsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isRebindingGuilds)
            return;

        if (GuildsListBox.SelectedItem is not GuildItemVm guild)
            return;

        DecodedSource.SetPath(GuildHeroImage, guild.IconUrl ?? string.Empty);

        if (_selectedGuildId == guild.Id && _rawChannels.Count > 0)
            return;

        SetReorderMode(false);
        await LoadGuildChannelsAsync(guild.Id, guild.Name, preserveFocus: false);
    }

    private void ChannelsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isRebindingChannels)
            return;

        if (_isReorderingChannels)
        {
            RebindChannelItems(preserveFocus: true);
        }
    }

    private async Task LoadGuildChannelsAsync(string guildId, string guildName, bool preserveFocus)
    {
        _selectedGuildId = guildId;
        EmojiText.SetText(SelectedGuildTitle, guildName);
        SelectedGuildSubtitle.Text = "Consultando canales y usuarios conectados...";

        var token = ++_channelLoadToken;
        var channels = await _discord.GetVoiceChannelsAsync(guildId);
        if (token != _channelLoadToken)
            return;

        _rawChannels = SortChannelsByPriority(guildId, channels);
        UpdateSelectedGuildSubtitle(_rawChannels);

        EmptyChannelsText.Visibility = _rawChannels.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RebindChannelItems(preserveFocus);
    }

    private async Task RefreshCurrentGuildChannelsQuietlyAsync(string guildId)
    {
        var token = ++_channelLoadToken;
        var channels = await _discord.GetVoiceChannelsAsync(guildId);
        if (token != _channelLoadToken || _selectedGuildId != guildId)
            return;

        _rawChannels = SortChannelsByPriority(guildId, channels);
        UpdateSelectedGuildSubtitle(_rawChannels);
        RebindChannelItems(preserveFocus: true);
    }

    private void UpdateSelectedGuildSubtitle(IReadOnlyList<DiscordVoiceChannel> channels)
    {
        if (_isReorderingChannels)
        {
            SelectedGuildSubtitle.Text = _grabbedChannelId != null
                ? "MOVIENDO CANAL · ▲▼ sube/baja · A soltar · X fijar ★"
                : "MODO ORDENAR · ▲▼ elige canal · A agarrar para mover · Pulsa Listo al terminar";
            return;
        }

        var totalUsers = channels.Sum(c => c.Users.Count);
        var channelLabel = channels.Count == 1 ? "1 canal" : $"{channels.Count} canales";
        var usersLabel = totalUsers == 0
            ? "nadie en voz"
            : (totalUsers == 1 ? "1 en voz" : $"{totalUsers} en voz");

        SelectedGuildSubtitle.Text = $"{channelLabel} · {usersLabel} · A unirte · ▶ participantes";
    }

    private void RebindChannelItems(bool preserveFocus, string? preferredSelectedId = null)
    {
        var focusedChannelList = Keyboard.FocusedElement is DependencyObject d && IsDescendantOf(d, ChannelsListBox);
        var prevSelectedId = preferredSelectedId ?? (ChannelsListBox.SelectedItem as ChannelItemVm)?.Id;
        var activeChannelId = _discord.CurrentVoice.ChannelId;

        var vms = _rawChannels.Select(c =>
        {
            var connectedHere = !string.IsNullOrWhiteSpace(activeChannelId) && c.Id == activeChannelId;
            var participants = connectedHere && _discord.CurrentVoice.Users.Count > 0
                ? _discord.CurrentVoice.Users
                : c.Users;

            var count = participants.Count;
            var isPinned = _pinnedChannels.Contains(c.Id);
            var isSelected = string.Equals(c.Id, prevSelectedId, StringComparison.Ordinal);
            var isGrabbed = _isReorderingChannels && string.Equals(c.Id, _grabbedChannelId, StringComparison.Ordinal);
            var showPick = _isReorderingChannels && !isGrabbed && isSelected && _grabbedChannelId == null;

            string subtitle;
            if (connectedHere)
            {
                subtitle = count <= 1
                    ? "Conectado (solo tú) · A o X para salir"
                    : $"Conectado con {count - 1} más · A o X para salir";
            }
            else if (count > 0)
            {
                subtitle = count == 1
                    ? "1 persona dentro · A para unirte"
                    : $"{count} personas dentro · A para unirte";
            }
            else
            {
                subtitle = c.IsStage ? "Escenario vacío · A para entrar" : "Vacío · A para unirte";
            }

            return new ChannelItemVm(
                c.Id,
                c.GuildId,
                c.Name,
                c.IsStage ? "🎙" : "🔊",
                subtitle,
                connectedHere,
                isPinned,
                isGrabbed,
                showPick,
                count > 0,
                $"👥 {count}",
                participants);
        }).ToList();

        _isRebindingChannels = true;
        try
        {
            ChannelsListBox.ItemsSource = vms;

            if (vms.Count > 0)
            {
                var targetIdx = prevSelectedId != null
                    ? vms.FindIndex(x => x.Id == prevSelectedId)
                    : vms.FindIndex(x => x.IsConnectedHere);

                if (targetIdx < 0) targetIdx = 0;
                ChannelsListBox.SelectedIndex = targetIdx;

                if (preserveFocus && focusedChannelList)
                {
                    FocusListBoxIndex(ChannelsListBox, targetIdx);
                }
            }
        }
        finally
        {
            _isRebindingChannels = false;
        }
    }

    // ── Prioridad y orden de canales (flujo en 2 pasos) ───────────

    private void SetReorderMode(bool enabled)
    {
        if (_isReorderingChannels == enabled && _grabbedChannelId == null)
            return;

        if (enabled && _isReorderingGuilds)
        {
            SetGuildReorderMode(false);
        }

        _isReorderingChannels = enabled;
        _grabbedChannelId = null;

        ReorderModeButton.Content = enabled ? "✓  Listo" : "↕  Ordenar";
        ReorderModeButton.Background = enabled
            ? (FindResource("Brush.Accent") as Brush ?? Brushes.DodgerBlue)
            : (FindResource("Brush.SurfaceAlt") as Brush ?? Brushes.DimGray);
        ReorderModeButton.Foreground = enabled
            ? Brushes.White
            : (FindResource("Brush.TextPrimary") as Brush ?? Brushes.White);

        UpdateSelectedGuildSubtitle(_rawChannels);
        RebindChannelItems(preserveFocus: true);
    }

    private void ReorderModeButton_Click(object sender, RoutedEventArgs e)
    {
        SetReorderMode(!_isReorderingChannels);
        UISoundService.Play(UiSound.Select);

        if (_isReorderingChannels && ChannelsListBox.Items.Count > 0)
        {
            FocusSelectedChannel();
        }
    }

    private async Task TogglePinChannelAsync(string channelId)
    {
        if (string.IsNullOrWhiteSpace(_selectedGuildId) || string.IsNullOrWhiteSpace(channelId))
            return;

        if (!_pinnedChannels.Add(channelId))
        {
            _pinnedChannels.Remove(channelId);
            UISoundService.Play(UiSound.Back);
        }
        else
        {
            UISoundService.Play(UiSound.Select);
        }

        _rawChannels = SortChannelsByPriority(_selectedGuildId, _rawChannels);
        RebindChannelItems(preserveFocus: true, preferredSelectedId: channelId);
        await SavePrioritiesAsync();
    }

    private async Task MoveChannelPriorityAsync(string channelId, int delta)
    {
        if (string.IsNullOrWhiteSpace(_selectedGuildId) || _rawChannels.Count < 2)
            return;

        var list = _rawChannels.ToList();
        var index = list.FindIndex(c => c.Id == channelId);
        if (index < 0)
            return;

        var targetIndex = Math.Clamp(index + delta, 0, list.Count - 1);
        if (targetIndex == index)
            return;

        var item = list[index];
        var displaced = list[targetIndex];
        list.RemoveAt(index);
        list.Insert(targetIndex, item);

        // Mantener coherencia con SortChannelsByPriority al cruzar la frontera de fijados (★)
        if (delta < 0 && _pinnedChannels.Contains(displaced.Id) && !_pinnedChannels.Contains(item.Id))
        {
            _pinnedChannels.Add(item.Id);
        }
        else if (delta > 0 && _pinnedChannels.Contains(item.Id) && !_pinnedChannels.Contains(displaced.Id))
        {
            _pinnedChannels.Remove(item.Id);
        }

        _channelOrders[_selectedGuildId] = list.Select(c => c.Id).ToList();
        _rawChannels = list;

        UISoundService.Play(UiSound.Move);
        RebindChannelItems(preserveFocus: true, preferredSelectedId: channelId);
        await SavePrioritiesAsync();
    }

    private async void PinChannelButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string channelId })
        {
            e.Handled = true;
            await TogglePinChannelAsync(channelId);
        }
    }

    private async void MoveChannelUpButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string channelId })
        {
            e.Handled = true;
            await MoveChannelPriorityAsync(channelId, -1);
        }
    }

    private async void MoveChannelDownButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string channelId })
        {
            e.Handled = true;
            await MoveChannelPriorityAsync(channelId, 1);
        }
    }

    // ── Prioridad y orden de servidores (flujo en 2 pasos) ────────

    private void SetGuildReorderMode(bool enabled)
    {
        if (_isReorderingGuilds == enabled && _grabbedGuildId == null)
            return;

        if (enabled && _isReorderingChannels)
        {
            SetReorderMode(false);
        }

        _isReorderingGuilds = enabled;
        _grabbedGuildId = null;

        ReorderGuildsButton.Content = enabled ? "✓  Listo" : "↕  Ordenar servidores";
        ReorderGuildsButton.Background = enabled
            ? (FindResource("Brush.Accent") as Brush ?? Brushes.DodgerBlue)
            : (FindResource("Brush.SurfaceAlt") as Brush ?? Brushes.DimGray);
        ReorderGuildsButton.Foreground = enabled
            ? Brushes.White
            : (FindResource("Brush.TextPrimary") as Brush ?? Brushes.White);

        UpdateGuildReorderHint();
        RebindGuildItems(preserveFocus: true);
    }

    private void UpdateGuildReorderHint()
    {
        if (!_isReorderingGuilds)
        {
            GuildReorderHintText.Visibility = Visibility.Collapsed;
            return;
        }

        GuildReorderHintText.Text = _grabbedGuildId != null
            ? "MOVIENDO · ◀▶ mover · A soltar · X fijar ★"
            : "◀▶ elige servidor · A agarrar · X fijar ★ · Listo al terminar";
        GuildReorderHintText.Visibility = Visibility.Visible;
    }

    private void ReorderGuildsButton_Click(object sender, RoutedEventArgs e)
    {
        SetGuildReorderMode(!_isReorderingGuilds);
        UISoundService.Play(UiSound.Select);

        if (_isReorderingGuilds && GuildsListBox.Items.Count > 0)
        {
            FocusSelectedGuild();
        }
    }

    private async Task TogglePinGuildAsync(string guildId)
    {
        if (string.IsNullOrWhiteSpace(guildId))
            return;

        if (!_pinnedGuilds.Add(guildId))
        {
            _pinnedGuilds.Remove(guildId);
            UISoundService.Play(UiSound.Back);
        }
        else
        {
            UISoundService.Play(UiSound.Select);
        }

        _rawGuilds = SortGuildsByPriority(_rawGuilds);
        RebindGuildItems(preserveFocus: true, preferredSelectedId: guildId);
        await SavePrioritiesAsync();
    }

    private async Task MoveGuildPriorityAsync(string guildId, int delta)
    {
        if (_rawGuilds.Count < 2)
            return;

        var list = _rawGuilds.ToList();
        var index = list.FindIndex(g => g.Id == guildId);
        if (index < 0)
            return;

        var targetIndex = Math.Clamp(index + delta, 0, list.Count - 1);
        if (targetIndex == index)
            return;

        var item = list[index];
        var displaced = list[targetIndex];
        list.RemoveAt(index);
        list.Insert(targetIndex, item);

        if (delta < 0 && _pinnedGuilds.Contains(displaced.Id) && !_pinnedGuilds.Contains(item.Id))
        {
            _pinnedGuilds.Add(item.Id);
        }
        else if (delta > 0 && _pinnedGuilds.Contains(item.Id) && !_pinnedGuilds.Contains(displaced.Id))
        {
            _pinnedGuilds.Remove(item.Id);
        }

        _guildOrder = list.Select(g => g.Id).ToList();
        _rawGuilds = list;

        UISoundService.Play(UiSound.Move);
        RebindGuildItems(preserveFocus: true, preferredSelectedId: guildId);
        await SavePrioritiesAsync();
    }

    private async void PinGuildButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string guildId })
        {
            e.Handled = true;
            await TogglePinGuildAsync(guildId);
        }
    }

    private async void MoveGuildLeftButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string guildId })
        {
            e.Handled = true;
            await MoveGuildPriorityAsync(guildId, -1);
        }
    }

    private async void MoveGuildRightButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string guildId })
        {
            e.Handled = true;
            await MoveGuildPriorityAsync(guildId, 1);
        }
    }

    // ── Mezclador: Silenciarme, Silenciar usuario y Volumen 0-200% ─

    private async void SelfMuteButton_Click(object sender, RoutedEventArgs e)
    {
        await ToggleSelfMuteAsync();
    }

    private async Task ToggleSelfMuteAsync()
    {
        if (_discord.State != DiscordConnectionState.Connected)
            return;

        var targetMute = !_discord.IsSelfMuted;
        var ok = await _discord.SetSelfMuteAsync(targetMute);
        if (ok)
        {
            UISoundService.Play(targetMute ? UiSound.Back : UiSound.Select);
            ToastService.Show(targetMute ? "Micrófono silenciado" : "Micrófono activado", ToastType.Info);
            SyncHeaderVisuals();
        }
        else
        {
            UISoundService.Play(UiSound.Error);
            ToastService.Show(_discord.LastError ?? "No se pudo cambiar el estado del micrófono.", ToastType.Error);
        }
    }

    private async Task ToggleUserMuteAsync(string userId)
    {
        var participant = _discord.CurrentVoice.Users.FirstOrDefault(u => u.UserId == userId);
        if (participant == null || participant.IsCurrentUser)
            return;

        var targetMute = !participant.IsLocalMuted;
        var ok = await _discord.SetUserVoiceSettingsAsync(userId, mute: targetMute);
        if (ok)
        {
            UISoundService.Play(targetMute ? UiSound.Back : UiSound.Select);
            ToastService.Show(
                targetMute ? $"{participant.DisplayName} silenciado para ti" : $"{participant.DisplayName} reactivado",
                ToastType.Info);
        }
        else
        {
            UISoundService.Play(UiSound.Error);
            ToastService.Show(_discord.LastError ?? "No se pudo silenciar al participante.", ToastType.Error);
        }
    }

    private async Task AdjustUserVolumeAsync(string userId, int delta)
    {
        var participant = _discord.CurrentVoice.Users.FirstOrDefault(u => u.UserId == userId);
        if (participant == null || participant.IsCurrentUser)
            return;

        var targetVolume = Math.Clamp(participant.Volume + delta, 0, 200);
        if (targetVolume == participant.Volume)
            return;

        UISoundService.Play(UiSound.Move);
        var ok = await _discord.SetUserVoiceSettingsAsync(userId, volume: targetVolume);
        if (!ok)
        {
            ToastService.Show(_discord.LastError ?? "No se pudo ajustar el volumen.", ToastType.Error);
        }
    }

    private void ScheduleDebouncedVolumeUpdate(string userId, int volume)
    {
        var clamped = Math.Clamp(volume, 0, 200);
        var newCts = new CancellationTokenSource();

        if (_volumeDebounceCts.TryGetValue(userId, out var oldCts))
        {
            try { oldCts.Cancel(); } catch { }
            oldCts.Dispose();
        }

        _volumeDebounceCts[userId] = newCts;
        var token = newCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(80, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested)
                {
                    await _discord.SetUserVoiceSettingsAsync(userId, volume: clamped, ct: token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    private async void ToggleUserMuteButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string userId })
        {
            await ToggleUserMuteAsync(userId);
        }
    }

    private async void UserVolumeDownButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string userId })
        {
            await AdjustUserVolumeAsync(userId, -10);
        }
    }

    private async void UserVolumeUpButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string userId })
        {
            await AdjustUserVolumeAsync(userId, 10);
        }
    }

    private void UserVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isUpdatingParticipantUi)
            return;

        if (sender is Slider { Tag: string userId })
        {
            ScheduleDebouncedVolumeUpdate(userId, (int)Math.Round(e.NewValue));
        }
    }

    // ── Acciones de Voz y Configuración ────────────────────────────

    private async Task ActivateSelectedChannelAsync()
    {
        if (_isBusyJoining || ChannelsListBox.SelectedItem is not ChannelItemVm ch)
            return;

        if ((DateTime.UtcNow - _lastVoiceActionUtc).TotalMilliseconds < 350)
            return;

        _lastVoiceActionUtc = DateTime.UtcNow;
        _isBusyJoining = true;
        try
        {
            if (ch.IsConnectedHere)
            {
                await DisconnectFromVoiceWithFeedbackAsync();
                return;
            }

            UISoundService.Play(UiSound.Select);
            var ok = await _discord.JoinVoiceChannelAsync(ch.Id);
            if (ok)
            {
                VibrateShort();
                ToastService.Show($"Conectado a #{ch.Name}", ToastType.Success);
                SyncHeaderVisuals();
                RebindGuildItems(preserveFocus: false);
                if (!string.IsNullOrWhiteSpace(_selectedGuildId))
                {
                    await RefreshCurrentGuildChannelsQuietlyAsync(_selectedGuildId);
                }
            }
            else
            {
                UISoundService.Play(UiSound.Error);
                ToastService.Show(_discord.LastError ?? "No se pudo entrar al canal de voz.", ToastType.Error);
            }
        }
        finally
        {
            _isBusyJoining = false;
        }
    }

    private async Task DisconnectFromVoiceWithFeedbackAsync()
    {
        if (!_discord.CurrentVoice.IsInVoice)
            return;

        var prevName = _discord.CurrentVoice.ChannelName;
        var ok = await _discord.LeaveVoiceChannelAsync();
        if (ok)
        {
            UISoundService.Play(UiSound.Back);
            ToastService.Show($"Desconectado de #{prevName ?? "voz"}", ToastType.Info);
            SyncHeaderVisuals();
            RebindGuildItems(preserveFocus: true);
            if (!string.IsNullOrWhiteSpace(_selectedGuildId))
            {
                await RefreshCurrentGuildChannelsQuietlyAsync(_selectedGuildId);
            }
        }
        else
        {
            UISoundService.Play(UiSound.Error);
            ToastService.Show(_discord.LastError ?? "Error al desconectar del canal de voz.", ToastType.Error);
        }
    }

    private async void DisconnectVoiceButton_Click(object sender, RoutedEventArgs e)
    {
        await DisconnectFromVoiceWithFeedbackAsync();
    }

    private async void RefreshDiscordButton_Click(object sender, RoutedEventArgs e)
    {
        UISoundService.Play(UiSound.Select);
        await _discord.RefreshVoiceSettingsAsync();
        await _discord.RefreshSelectedVoiceChannelAsync();
        await ReloadGuildsAsync();
        ToastService.Show("Lista de Discord actualizada.", ToastType.Info);
    }

    private async void ToggleSetupButton_Click(object sender, RoutedEventArgs e)
    {
        UISoundService.Play(UiSound.Select);
        if (_showingManualSetup && _discord.State == DiscordConnectionState.Connected)
        {
            ShowBrowserView();
            RestoreFocus();
            return;
        }

        await LoadSavedPreferencesAndInputsAsync();
        ShowSetupView(canCancel: _discord.State == DiscordConnectionState.Connected);
    }

    private void CancelSetupButton_Click(object sender, RoutedEventArgs e)
    {
        UISoundService.Play(UiSound.Back);
        ShowBrowserView();
        RestoreFocus();
    }

    private void OpenPortalButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = DefaultPortalUrl,
                UseShellExecute = true
            });
            UISoundService.Play(UiSound.Select);
        }
        catch (Exception ex)
        {
            ToastService.Show($"No se pudo abrir el navegador: {ex.Message}", ToastType.Error);
        }
    }

    private void CopyRedirectButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(DefaultRedirectUri);
            UISoundService.Play(UiSound.Select);
            ToastService.Show("Copiado: http://127.0.0.1", ToastType.Success);
        }
        catch (Exception ex)
        {
            ToastService.Show($"No se pudo copiar: {ex.Message}", ToastType.Error);
        }
    }

    private void PasteClientIdButton_Click(object sender, RoutedEventArgs e)
    {
        if (Clipboard.ContainsText())
        {
            ClientIdTextBox.Text = Clipboard.GetText().Trim();
            UISoundService.Play(UiSound.Select);
            ToastService.Show("Client ID pegado desde el portapapeles.", ToastType.Info);
        }
    }

    private void PasteClientSecretButton_Click(object sender, RoutedEventArgs e)
    {
        if (Clipboard.ContainsText())
        {
            var secret = Clipboard.GetText().Trim();
            ClientSecretBox.Password = secret;
            UISoundService.Play(UiSound.Select);
            ToastService.Show($"Client Secret pegado ({secret.Length} caracteres).", ToastType.Info);
        }
    }

    private async void ConnectDiscordButton_Click(object sender, RoutedEventArgs e)
    {
        var clientId = ClientIdTextBox.Text.Trim();
        var clientSecret = ClientSecretBox.Password.Trim();

        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
        {
            UISoundService.Play(UiSound.Error);
            SetSetupStatus("Introduce tanto el Client ID como el Client Secret de tu aplicación de Discord.", isError: true);
            return;
        }

        ConnectDiscordButton.IsEnabled = false;
        SetSetupStatus("Conectando con Discord... Revisa la ventana de Discord si te pide Autorizar.", isError: false);

        try
        {
            var settings = await _database.GetSettings();
            var credentialsChanged = !string.Equals(settings.DiscordClientId, clientId, StringComparison.Ordinal)
                                     || !string.Equals(settings.DiscordClientSecret, clientSecret, StringComparison.Ordinal);

            settings.DiscordClientId = clientId;
            settings.DiscordClientSecret = clientSecret;
            if (string.IsNullOrWhiteSpace(settings.DiscordRedirectUri))
            {
                settings.DiscordRedirectUri = DefaultRedirectUri;
            }

            if (credentialsChanged)
            {
                settings.DiscordAccessToken = string.Empty;
                settings.DiscordRefreshToken = string.Empty;
                await _discord.DisconnectRpcAsync();
            }

            await _database.SaveSettings(settings);

            var connected = await _discord.EnsureConnectedAsync(interactiveAuthorize: true);
            if (!connected)
            {
                UISoundService.Play(UiSound.Error);
                SetSetupStatus(_discord.LastError ?? "No se pudo conectar con Discord.", isError: true);
                return;
            }

            UISoundService.Play(UiSound.Launch);
            ToastService.Show($"Discord vinculado (@{_discord.CurrentUsername})", ToastType.Success);
            ShowBrowserView();
            _selectedGuildId = null;
            await _discord.RefreshVoiceSettingsAsync();
            await ReloadGuildsAsync();
        }
        finally
        {
            ConnectDiscordButton.IsEnabled = true;
        }
    }

    private void GuildsListBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var sv = FindVisualChild<ScrollViewer>(GuildsListBox);
        if (sv != null)
        {
            sv.ScrollToHorizontalOffset(sv.HorizontalOffset - e.Delta);
            e.Handled = true;
        }
    }

    private void GuildsListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        FocusSelectedChannel();
    }

    private async void ChannelsListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        await ActivateSelectedChannelAsync();
    }

    // ── Navegación con Gamepad y Teclado (IGamepadPage) ────────────

    public bool HandleCommand(UiCommand command)
    {
        if (_showingManualSetup)
        {
            return HandleSetupCommand(command);
        }

        if (_isReorderingChannels)
        {
            if (HandleChannelReorderCommand(command))
                return true;
        }

        if (_isReorderingGuilds)
        {
            if (HandleGuildReorderCommand(command))
                return true;
        }

        switch (command)
        {
            case UiCommand.Context:
                if (_discord.CurrentVoice.IsInVoice)
                {
                    _ = DisconnectFromVoiceWithFeedbackAsync();
                    return true;
                }
                return false;

            case UiCommand.Refresh:
                RefreshDiscordButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return true;

            case UiCommand.Up:
                return MoveBrowserVertical(-1);

            case UiCommand.Down:
                return MoveBrowserVertical(1);

            case UiCommand.Left:
                return MoveBrowserHorizontal(-1);

            case UiCommand.Right:
                return MoveBrowserHorizontal(1);

            case UiCommand.Confirm:
                return ConfirmBrowserFocused();

            default:
                return false;
        }
    }

    private bool HandleChannelReorderCommand(UiCommand command)
    {
        var focused = Keyboard.FocusedElement as DependencyObject;

        if (command == UiCommand.Cancel)
        {
            if (_grabbedChannelId != null)
            {
                var id = _grabbedChannelId;
                _grabbedChannelId = null;
                UpdateSelectedGuildSubtitle(_rawChannels);
                RebindChannelItems(preserveFocus: true, preferredSelectedId: id);
                UISoundService.Play(UiSound.Back);
                return true;
            }

            SetReorderMode(false);
            UISoundService.Play(UiSound.Back);
            return true;
        }

        if (ReferenceEquals(focused, ReorderModeButton))
        {
            if (command == UiCommand.Confirm)
            {
                SetReorderMode(false);
                UISoundService.Play(UiSound.Select);
                return true;
            }
            if (command == UiCommand.Down && ChannelsListBox.Items.Count > 0)
            {
                FocusSelectedChannel();
                UISoundService.Play(UiSound.Move);
                return true;
            }
            return false;
        }

        if (ChannelsListBox.SelectedItem is ChannelItemVm selectedCh)
        {
            if (command == UiCommand.Confirm)
            {
                if (_grabbedChannelId == null)
                {
                    _grabbedChannelId = selectedCh.Id;
                    UISoundService.Play(UiSound.Select);
                }
                else
                {
                    _grabbedChannelId = null;
                    UISoundService.Play(UiSound.Select);
                }

                UpdateSelectedGuildSubtitle(_rawChannels);
                RebindChannelItems(preserveFocus: true, preferredSelectedId: selectedCh.Id);
                return true;
            }

            if (command == UiCommand.Up)
            {
                if (_grabbedChannelId != null)
                {
                    _ = MoveChannelPriorityAsync(_grabbedChannelId, -1);
                    return true;
                }

                if (ChannelsListBox.SelectedIndex <= 0)
                {
                    ReorderModeButton.Focus();
                    UISoundService.Play(UiSound.Move);
                    return true;
                }

                MoveListSelection(ChannelsListBox, -1);
                return true;
            }

            if (command == UiCommand.Down)
            {
                if (_grabbedChannelId != null)
                {
                    _ = MoveChannelPriorityAsync(_grabbedChannelId, 1);
                    return true;
                }

                MoveListSelection(ChannelsListBox, 1);
                return true;
            }

            if (command == UiCommand.Context)
            {
                _ = TogglePinChannelAsync(_grabbedChannelId ?? selectedCh.Id);
                return true;
            }
        }

        return false;
    }

    private bool HandleGuildReorderCommand(UiCommand command)
    {
        var focused = Keyboard.FocusedElement as DependencyObject;

        if (command == UiCommand.Cancel)
        {
            if (_grabbedGuildId != null)
            {
                var id = _grabbedGuildId;
                _grabbedGuildId = null;
                UpdateGuildReorderHint();
                RebindGuildItems(preserveFocus: true, preferredSelectedId: id);
                UISoundService.Play(UiSound.Back);
                return true;
            }

            SetGuildReorderMode(false);
            UISoundService.Play(UiSound.Back);
            return true;
        }

        if (ReferenceEquals(focused, ReorderGuildsButton))
        {
            if (command == UiCommand.Confirm)
            {
                SetGuildReorderMode(false);
                UISoundService.Play(UiSound.Select);
                return true;
            }
            if (command == UiCommand.Down && GuildsListBox.Items.Count > 0)
            {
                FocusSelectedGuild();
                UISoundService.Play(UiSound.Move);
                return true;
            }
            return false;
        }

        if (GuildsListBox.SelectedItem is GuildItemVm selectedGuild)
        {
            if (command == UiCommand.Confirm)
            {
                _grabbedGuildId = _grabbedGuildId == null ? selectedGuild.Id : null;
                UISoundService.Play(UiSound.Select);
                UpdateGuildReorderHint();
                RebindGuildItems(preserveFocus: true, preferredSelectedId: selectedGuild.Id);
                return true;
            }

            if (command == UiCommand.Left || command == UiCommand.Right)
            {
                var delta = command == UiCommand.Left ? -1 : 1;
                if (_grabbedGuildId != null)
                {
                    _ = MoveGuildPriorityAsync(_grabbedGuildId, delta);
                    return true;
                }

                MoveListSelection(GuildsListBox, delta);
                return true;
            }

            if (command == UiCommand.Up && _grabbedGuildId == null)
            {
                ReorderGuildsButton.Focus();
                UISoundService.Play(UiSound.Move);
                return true;
            }

            if (command == UiCommand.Context)
            {
                _ = TogglePinGuildAsync(_grabbedGuildId ?? selectedGuild.Id);
                return true;
            }
        }

        return false;
    }

    private bool HandleSetupCommand(UiCommand command)
    {
        var setupElements = GetVisibleSetupFocusOrder();
        var focused = Keyboard.FocusedElement as UIElement;

        switch (command)
        {
            case UiCommand.Up:
            case UiCommand.Left:
                GamepadNavigator.Move(setupElements, focused, -1);
                return true;

            case UiCommand.Down:
            case UiCommand.Right:
                GamepadNavigator.Move(setupElements, focused, 1);
                return true;

            case UiCommand.Confirm:
                if (focused is Button btn && btn.IsEnabled)
                {
                    btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    return true;
                }
                return false;

            case UiCommand.Cancel when CancelSetupButton.Visibility == Visibility.Visible:
                CancelSetupButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                return true;

            default:
                return false;
        }
    }

    private UIElement[] GetVisibleSetupFocusOrder()
    {
        var list = new List<UIElement>
        {
            OpenPortalButton,
            CopyRedirectButton,
            ClientIdTextBox,
            PasteClientIdButton,
            ClientSecretBox,
            PasteClientSecretButton,
            ConnectDiscordButton,
            CancelSetupButton
        };

        return list.Where(e => e.IsVisible && e.IsEnabled && e.Focusable).ToArray();
    }

    private UIElement[] GetHeaderButtons()
    {
        var list = new List<UIElement> { RefreshDiscordButton, ToggleSetupButton };
        return list.Where(e => e.IsVisible && e.IsEnabled).ToArray();
    }

    private UIElement[] GetMixerHeaderButtons()
    {
        var list = new List<UIElement> { SelfMuteButton, DisconnectVoiceButton };
        return list.Where(e => e.IsVisible && e.IsEnabled).ToArray();
    }

    private bool MoveBrowserVertical(int delta)
    {
        var focused = Keyboard.FocusedElement as DependencyObject;

        // 1. Estante horizontal de servidores
        if (focused != null && IsDescendantOf(focused, GuildsListBox))
        {
            if (delta < 0)
            {
                ReorderGuildsButton.Focus();
                UISoundService.Play(UiSound.Move);
                return true;
            }
            else if (delta > 0)
            {
                if (ChannelsListBox.Items.Count > 0)
                {
                    FocusSelectedChannel();
                }
                else if (ReorderModeButton.IsEnabled)
                {
                    ReorderModeButton.Focus();
                }
                UISoundService.Play(UiSound.Move);
                return true;
            }

            return false;
        }

        // 1b. Botón Ordenar servidores -> sube a cabecera global, baja a estante
        if (ReferenceEquals(focused, ReorderGuildsButton))
        {
            if (delta < 0)
            {
                var headerBtns = GetHeaderButtons();
                if (headerBtns.Length > 0)
                {
                    headerBtns[0].Focus();
                    UISoundService.Play(UiSound.Move);
                    return true;
                }
            }
            else if (delta > 0 && GuildsListBox.Items.Count > 0)
            {
                FocusSelectedGuild();
                UISoundService.Play(UiSound.Move);
                return true;
            }
            return false;
        }

        // 2. Botón Ordenar -> sube al estante, baja a canales
        if (ReferenceEquals(focused, ReorderModeButton))
        {
            if (delta < 0 && GuildsListBox.Items.Count > 0)
            {
                FocusSelectedGuild();
                UISoundService.Play(UiSound.Move);
                return true;
            }
            if (delta > 0 && ChannelsListBox.Items.Count > 0)
            {
                FocusSelectedChannel();
                UISoundService.Play(UiSound.Move);
                return true;
            }
            return false;
        }

        // 3. Lista de canales
        if (focused != null && IsDescendantOf(focused, ChannelsListBox))
        {
            if (delta < 0 && ChannelsListBox.SelectedIndex <= 0)
            {
                ReorderModeButton.Focus();
                UISoundService.Play(UiSound.Move);
                return true;
            }

            MoveListSelection(ChannelsListBox, delta);
            return true;
        }

        // 4. Botones de cabecera del mezclador (SelfMuteButton / DisconnectVoiceButton)
        if (focused is UIElement mixerBtn && GetMixerHeaderButtons().Contains(mixerBtn))
        {
            if (delta < 0 && GuildsListBox.Items.Count > 0)
            {
                FocusSelectedGuild();
                UISoundService.Play(UiSound.Move);
                return true;
            }

            if (delta > 0 && ParticipantsListBox.Visibility == Visibility.Visible && ParticipantsListBox.Items.Count > 0)
            {
                FocusSelectedParticipant();
                UISoundService.Play(UiSound.Move);
                return true;
            }

            return false;
        }

        // 5. Lista de participantes (mezclador)
        if (focused != null && IsDescendantOf(focused, ParticipantsListBox))
        {
            if (delta < 0 && ParticipantsListBox.SelectedIndex <= 0)
            {
                var mixerBtns = GetMixerHeaderButtons();
                if (mixerBtns.Length > 0)
                {
                    mixerBtns[0].Focus();
                    UISoundService.Play(UiSound.Move);
                    return true;
                }
            }

            MoveListSelection(ParticipantsListBox, delta);
            return true;
        }

        // 6. Botones superiores globales: bajar al estante de servidores
        if (delta > 0)
        {
            if (GuildsListBox.Items.Count > 0)
            {
                FocusSelectedGuild();
            }
            else if (ChannelsListBox.Items.Count > 0)
            {
                FocusSelectedChannel();
            }
            UISoundService.Play(UiSound.Move);
            return true;
        }

        return false;
    }

    private bool MoveBrowserHorizontal(int delta)
    {
        var focused = Keyboard.FocusedElement as DependencyObject;
        var headerBtns = GetHeaderButtons();

        if (focused is UIElement el && headerBtns.Contains(el))
        {
            var idx = Array.IndexOf(headerBtns, el);
            var next = Math.Clamp(idx + delta, 0, headerBtns.Length - 1);
            if (next != idx)
            {
                headerBtns[next].Focus();
                UISoundService.Play(UiSound.Move);
            }
            return true;
        }

        if (focused != null && IsDescendantOf(focused, GuildsListBox))
        {
            MoveListSelection(GuildsListBox, delta);
            return true;
        }

        if (ReferenceEquals(focused, ReorderModeButton))
        {
            if (delta > 0)
            {
                var mixerBtns = GetMixerHeaderButtons();
                if (mixerBtns.Length > 0)
                {
                    mixerBtns[0].Focus();
                    UISoundService.Play(UiSound.Move);
                    return true;
                }
            }
            return false;
        }

        if (focused != null && IsDescendantOf(focused, ChannelsListBox))
        {
            if (delta > 0)
            {
                if (ParticipantsListBox.Visibility == Visibility.Visible && ParticipantsListBox.Items.Count > 0)
                {
                    FocusSelectedParticipant();
                }
                else
                {
                    var mixerBtns = GetMixerHeaderButtons();
                    if (mixerBtns.Length > 0)
                    {
                        mixerBtns[0].Focus();
                    }
                }
                UISoundService.Play(UiSound.Move);
                return true;
            }
            return false;
        }

        var mixerHeaderBtns = GetMixerHeaderButtons();
        if (focused is UIElement mBtn && mixerHeaderBtns.Contains(mBtn))
        {
            var idx = Array.IndexOf(mixerHeaderBtns, mBtn);
            if (delta < 0 && idx == 0)
            {
                if (ChannelsListBox.Items.Count > 0)
                {
                    FocusSelectedChannel();
                    UISoundService.Play(UiSound.Move);
                }
                return true;
            }

            var next = Math.Clamp(idx + delta, 0, mixerHeaderBtns.Length - 1);
            if (next != idx)
            {
                mixerHeaderBtns[next].Focus();
                UISoundService.Play(UiSound.Move);
            }
            return true;
        }

        if (focused != null && IsDescendantOf(focused, ParticipantsListBox))
        {
            if (ParticipantsListBox.SelectedItem is ParticipantMixerVm participant)
            {
                if (!participant.IsCurrentUser)
                {
                    _ = AdjustUserVolumeAsync(participant.UserId, delta * 10);
                    return true;
                }

                if (delta < 0 && ChannelsListBox.Items.Count > 0)
                {
                    FocusSelectedChannel();
                    UISoundService.Play(UiSound.Move);
                    return true;
                }
            }
            return false;
        }

        return false;
    }

    private bool ConfirmBrowserFocused()
    {
        var focused = Keyboard.FocusedElement as DependencyObject;

        if (focused is Button btn && btn.IsEnabled)
        {
            btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return true;
        }

        if (focused != null && IsDescendantOf(focused, GuildsListBox))
        {
            if (ChannelsListBox.Items.Count > 0)
            {
                FocusSelectedChannel();
                UISoundService.Play(UiSound.Select);
            }
            return true;
        }

        if (focused != null && IsDescendantOf(focused, ChannelsListBox))
        {
            _ = ActivateSelectedChannelAsync();
            return true;
        }

        if (focused != null && IsDescendantOf(focused, ParticipantsListBox))
        {
            if (ParticipantsListBox.SelectedItem is ParticipantMixerVm participant)
            {
                if (participant.IsCurrentUser)
                {
                    _ = ToggleSelfMuteAsync();
                }
                else
                {
                    _ = ToggleUserMuteAsync(participant.UserId);
                }
                return true;
            }
        }

        return false;
    }

    private void DiscordPage_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox or PasswordBox)
        {
            if (e.Key == Key.Down)
            {
                HandleSetupCommand(UiCommand.Down);
                e.Handled = true;
            }
            else if (e.Key == Key.Up)
            {
                HandleSetupCommand(UiCommand.Up);
                e.Handled = true;
            }
            return;
        }

        if ((_isReorderingChannels || _isReorderingGuilds) && e.Key == Key.Escape)
        {
            if (HandleCommand(UiCommand.Cancel))
            {
                e.Handled = true;
                return;
            }
        }

        switch (e.Key)
        {
            case Key.Up:
                if (HandleCommand(UiCommand.Up)) e.Handled = true;
                break;
            case Key.Down:
                if (HandleCommand(UiCommand.Down)) e.Handled = true;
                break;
            case Key.Left:
                if (HandleCommand(UiCommand.Left)) e.Handled = true;
                break;
            case Key.Right:
                if (HandleCommand(UiCommand.Right)) e.Handled = true;
                break;
            case Key.Return:
                if (HandleCommand(UiCommand.Confirm)) e.Handled = true;
                break;
        }
    }

    public void RestoreFocus()
    {
        if (_showingManualSetup)
        {
            ConnectDiscordButton.Focus();
            return;
        }

        if (_lastFocused is { IsVisible: true, IsEnabled: true } prev &&
            (IsDescendantOf(prev, GuildsListBox) ||
             IsDescendantOf(prev, ChannelsListBox) ||
             IsDescendantOf(prev, ParticipantsListBox)))
        {
            prev.Focus();
            return;
        }

        if (GuildsListBox.Items.Count > 0)
        {
            FocusSelectedGuild();
        }
        else
        {
            ToggleSetupButton.Focus();
        }
    }

    private void FocusSelectedGuild()
    {
        var idx = Math.Max(0, GuildsListBox.SelectedIndex);
        GuildsListBox.SelectedIndex = idx;
        FocusListBoxIndex(GuildsListBox, idx);
    }

    private void FocusSelectedChannel()
    {
        var idx = Math.Max(0, ChannelsListBox.SelectedIndex);
        ChannelsListBox.SelectedIndex = idx;
        FocusListBoxIndex(ChannelsListBox, idx);
    }

    private void FocusSelectedParticipant()
    {
        if (ParticipantsListBox.Items.Count == 0)
            return;

        var idx = Math.Max(0, ParticipantsListBox.SelectedIndex);
        ParticipantsListBox.SelectedIndex = idx;
        FocusListBoxIndex(ParticipantsListBox, idx);
    }

    private static void MoveListSelection(ListBox listBox, int delta)
    {
        if (listBox.Items.Count == 0)
            return;

        var current = listBox.SelectedIndex < 0 ? 0 : listBox.SelectedIndex;
        var next = Math.Clamp(current + delta, 0, listBox.Items.Count - 1);
        if (next == listBox.SelectedIndex)
            return;

        listBox.SelectedIndex = next;
        FocusListBoxIndex(listBox, next);
        UISoundService.Play(UiSound.Move);
    }

    private static void FocusListBoxIndex(ListBox listBox, int index)
    {
        if (index < 0 || index >= listBox.Items.Count)
            return;

        listBox.ScrollIntoView(listBox.Items[index]);
        listBox.UpdateLayout();
        if (listBox.ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem item)
        {
            item.Focus();
        }
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
                return match;

            var nested = FindVisualChild<T>(child);
            if (nested != null)
                return nested;
        }
        return null;
    }

    private static bool IsDescendantOf(DependencyObject? child, DependencyObject ancestor)
    {
        var current = child;
        while (current != null)
        {
            if (ReferenceEquals(current, ancestor))
                return true;
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private void VibrateShort()
    {
        if (Window.GetWindow(this) is MainWindow main)
        {
            main.GamepadInput?.Vibrate(main.ActiveGamepadIndex, 28000, 28000);
            _ = Task.Run(async () =>
            {
                await Task.Delay(140);
                main.GamepadInput?.Vibrate(main.ActiveGamepadIndex, 0, 0);
            });
        }
    }
}
