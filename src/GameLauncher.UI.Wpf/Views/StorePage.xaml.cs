namespace GameLauncher.UI.Wpf.Views;

using GameLauncher.Common.Contracts;
using GameLauncher.Common.Models;
using GameLauncher.Common.Services;
using GameLauncher.UI.Wpf.Composition;
using GameLauncher.UI.Wpf.Services;
using Microsoft.Web.WebView2.Core;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

public partial class StorePage : Page, IGamepadPage
{
    private const int PageChunkSize = 48;

    // Columnas del estante de carátulas. Debe coincidir con el UniformGrid.Columns
    // de CatalogListBox: la navegación con mando salta de columna y de fila con
    // este valor.
    private const int CatalogColumns = 8;

    private static readonly Regex WebAppIdRegex = new(@"/app/(?<id>\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly ISteamStoreService _steamStore = AppServices.SteamStore;
    private readonly IEpicStoreService _epicStore = AppServices.EpicStore;
    private readonly ObservableCollection<StoreCardItemVm> _displayedItems = new();

    private static readonly (StorePlatform Platform, SteamStoreCategory SteamCat, EpicStoreCategory EpicCat)[] UnifiedBarRoute =
    {
        (StorePlatform.Steam, SteamStoreCategory.ForYou, EpicStoreCategory.FreeGiveaways),
        (StorePlatform.Steam, SteamStoreCategory.Wishlist, EpicStoreCategory.FreeGiveaways),
        (StorePlatform.Steam, SteamStoreCategory.BigDeals, EpicStoreCategory.FreeGiveaways),
        (StorePlatform.Steam, SteamStoreCategory.ControllerFriendly, EpicStoreCategory.FreeGiveaways),
        (StorePlatform.Steam, SteamStoreCategory.MyLibrary, EpicStoreCategory.FreeGiveaways),
        (StorePlatform.Epic, SteamStoreCategory.ForYou, EpicStoreCategory.FreeGiveaways),
        (StorePlatform.Epic, SteamStoreCategory.ForYou, EpicStoreCategory.MyOwnedGames)
    };

    private StorePlatform _activePlatform = StorePlatform.Steam;
    private SteamStoreCategory _activeSteamCategory = SteamStoreCategory.ForYou;
    private EpicStoreCategory _activeEpicCategory = EpicStoreCategory.FreeGiveaways;

    private IReadOnlyList<SteamStoreItem> _allCurrentItems = Array.Empty<SteamStoreItem>();
    private SteamStoreItem? _selectedItem;
    private SteamStoreAppDetails? _selectedDetails;
    private IReadOnlyList<string> _currentGallery = Array.Empty<string>();
    private int _galleryIndex;

    private CancellationTokenSource? _detailsCts;
    private CancellationTokenSource? _loadCts;
    private string? _heroToken;
    private string? _activeHeroUrl;
    private bool _isShowingSearch;
    private bool _isWebOverlayOpen;
    private bool _webViewInitialized;
    private StorePlatform _activeWebPlatform = StorePlatform.Steam;
    private string? _activeWebAppId;
    private bool _initialLoaded;
    private bool _isAppendingChunk;
    private UIElement? _focusBeforeWebOverlay;

    public sealed class StoreCardItemVm
    {
        public required SteamStoreItem Model { get; init; }
        public string AppId => Model.AppId;
        public string Title => Model.Title;
        public string HeaderImageUrl => Model.HeaderImageUrl;

        /// <summary>
        /// Carátula vertical para el estante de la tienda. Steam publica
        /// library_600x900_2x.jpg por appid; si no existe, DecodedSource cae al
        /// capsule 16:9 que ya trae el item (separador "|").
        /// </summary>
        public string CoverImageUrl => Model.Platform == StorePlatform.Steam && !string.IsNullOrEmpty(Model.AppId)
            ? $"https://cdn.cloudflare.steamstatic.com/steam/apps/{Model.AppId}/library_600x900_2x.jpg|{Model.HeaderImageUrl}"
            : Model.HeaderImageUrl;
        public string ReasonText => !string.IsNullOrWhiteSpace(Model.RecommendationReason)
            ? Model.RecommendationReason!
            : (Model.PlaytimeMinutes >= 6 ? $"Jugado {Model.PlaytimeMinutes / 60.0:0.#} h" : string.Empty);
        public Visibility ReasonVisibility => string.IsNullOrWhiteSpace(ReasonText)
            ? Visibility.Collapsed
            : Visibility.Visible;

        public Visibility DiscountVisibility => Model.IsDiscounted && Model.DiscountPercent > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        public string DiscountText => $"-{Model.DiscountPercent}%";
        public string OriginalPriceText => Model.OriginalPriceFormatted;
        public string FinalPriceText => Model.Ownership == SteamOwnershipStatus.Installed
            ? "INSTALADO"
            : Model.FinalPriceFormatted;

        public Brush FinalPriceBrush => Model.Ownership == SteamOwnershipStatus.Installed
            ? new SolidColorBrush(Color.FromRgb(0x4A, 0xDE, 0x80))
            : Model.IsFree || Model.IsDiscounted
                ? new SolidColorBrush(Color.FromRgb(0x86, 0xEF, 0xAC))
                : Brushes.White;

        public Visibility ControllerBadgeVisibility => Model.FullControllerSupport
            ? Visibility.Visible
            : Visibility.Collapsed;

        public Visibility OwnershipBadgeVisibility => Model.Ownership != SteamOwnershipStatus.NotOwned
            ? Visibility.Visible
            : Visibility.Collapsed;

        public string OwnershipBadgeText => Model.Ownership switch
        {
            SteamOwnershipStatus.Installed => "✓ INSTALADO",
            SteamOwnershipStatus.OwnedInLibrary => Model.Platform == StorePlatform.Epic ? "✓ EN PROPIEDAD" : "✓ EN TU CUENTA",
            _ => string.Empty
        };

        public Brush OwnershipBadgeBackground => Model.Ownership == SteamOwnershipStatus.Installed
            ? new SolidColorBrush(Color.FromArgb(0xE6, 0x0D, 0x28, 0x18))
            : new SolidColorBrush(Color.FromArgb(0xE6, 0x10, 0x22, 0x38));

        public Brush OwnershipBadgeBorder => Model.Ownership == SteamOwnershipStatus.Installed
            ? new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E))
            : new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));

        public Brush OwnershipBadgeForeground => Model.Ownership == SteamOwnershipStatus.Installed
            ? new SolidColorBrush(Color.FromRgb(0x4A, 0xDE, 0x80))
            : new SolidColorBrush(Color.FromRgb(0x7D, 0xD3, 0xFC));
    }

    public StorePage()
    {
        InitializeComponent();
        CatalogListBox.ItemsSource = _displayedItems;
        Loaded += StorePage_Loaded;
        ConfigureGamepadHints();
    }

    private void ConfigureGamepadHints()
    {
        GamepadHints.SetAction(PlatformSteamBtn, "Cambiar a tienda y biblioteca de Steam");
        GamepadHints.SetAction(PlatformEpicBtn, "Cambiar a regalos y juegos en propiedad de Epic Games");
        GamepadHints.SetAction(TabSpecialsBtn, "Ver recomendaciones personalizadas de Steam");
        GamepadHints.SetAction(TabTopSellersBtn, "Ver tu Lista de Deseados de Steam");
        GamepadHints.SetAction(TabNewReleasesBtn, "Ver las mejores ofertas de Steam");
        GamepadHints.SetAction(TabComingSoonBtn, "Ver juegos ideales para mando");
        GamepadHints.SetAction(TabMyAccountBtn, "Ver todos tus juegos de Steam por instalar");
        GamepadHints.SetAction(TabEpicFreeBtn, "Ver los juegos que Epic Games está regalando");
        GamepadHints.SetAction(TabEpicOwnedBtn, "Ver todos tus juegos en propiedad de Epic Games");
        GamepadHints.SetAction(SearchTextBox, "Escribir juego a buscar");
        GamepadHints.SetAction(SearchBtn, "Buscar juegos");
        GamepadHints.SetAction(OpenAccountWebBtn, "Abrir sesión web y carrito de la tienda activa");
        GamepadHints.SetAction(RefreshStoreBtn, "Actualizar catálogo y estado local");
        GamepadHints.SetAction(PrevShotBtn, "Captura anterior");
        GamepadHints.SetAction(NextShotBtn, "Siguiente captura");
        GamepadHints.SetAction(WatchTrailerBtn, "Ver tráiler / multimedia en panel integrado");
        GamepadHints.SetAction(WebBackBtn, "Página anterior");
        GamepadHints.SetAction(WebForwardBtn, "Página siguiente");
        GamepadHints.SetAction(WebWishlistBtn, "Abrir Deseados / Juegos Gratis");
        GamepadHints.SetAction(WebCartBtn, "Abrir Carrito");
        GamepadHints.SetAction(WebInstallBtn, "Instalar juego");
        GamepadHints.SetAction(WebCloseBtn, "Volver al escaparate nativo");
    }

    private async void StorePage_Loaded(object sender, RoutedEventArgs e)
    {
        _steamStore.RefreshLocalSteamState();
        _ = _epicStore.RefreshLocalEpicStateAsync();

        SyncHeaderAndPlatformTabs();

        if (!_initialLoaded)
        {
            _initialLoaded = true;
            await LoadActiveViewAsync(forceRefresh: false);
        }
        else
        {
            await RefreshVisibleOwnershipAsync();
            RestoreFocus();
        }
    }

    private void SyncHeaderAndPlatformTabs()
    {
        SteamTabsPanel.Visibility = _activePlatform == StorePlatform.Steam ? Visibility.Visible : Visibility.Collapsed;
        EpicTabsPanel.Visibility = _activePlatform == StorePlatform.Epic ? Visibility.Visible : Visibility.Collapsed;

        var acc = _steamStore.ActiveAccount;
        if (acc != null && !string.IsNullOrWhiteSpace(acc.PersonaName))
        {
            TabMyAccountBtn.Content = acc.UninstalledGamesCount > 0
                ? $"📦 Mi Steam ({acc.UninstalledGamesCount})"
                : "📦 Mi Steam";
        }
        else
        {
            TabMyAccountBtn.Content = "📦 Mi Steam";
        }

        TabEpicOwnedBtn.Content = _epicStore.OwnedGamesCount > 0
            ? $"📦 Mi Epic Games ({_epicStore.OwnedGamesCount})"
            : "📦 Mi Epic Games";

        if (_activePlatform == StorePlatform.Steam)
        {
            AccountButtonText.Text = acc != null && !string.IsNullOrWhiteSpace(acc.PersonaName)
                ? $"{acc.PersonaName} · Carrito"
                : "Cuenta / Carrito";
        }
        else
        {
            AccountButtonText.Text = "Tienda Web Epic";
        }

        UpdateTriggerAndFaceLabels();
        UpdateTabButtonHighlights();
    }

    private void UpdateTriggerAndFaceLabels()
    {
        // Referencia DualSense 5: L2 / R2 en la barra superior y □ / △ cuando es PlayStation (o por defecto DualSense)
        var detected = (Window.GetWindow(this) as MainWindow)?.GamepadInput?.DetectedType ?? ControllerType.PlayStation;
        var effectiveType = detected == ControllerType.Unknown || detected == ControllerType.Generic
            ? ControllerType.PlayStation
            : detected;

        var l2 = ButtonLabels.GetShoulder(GamepadButton.LeftTrigger, effectiveType);
        var r2 = ButtonLabels.GetShoulder(GamepadButton.RightTrigger, effectiveType);
        var btnSearch = ButtonLabels.GetFaceButton(GamepadButton.X, effectiveType);
        var btnRefresh = ButtonLabels.GetFaceButton(GamepadButton.Y, effectiveType);

        L2TriggerText.Text = l2;
        R2TriggerText.Text = r2;
        CatalogSubHintText.Text = $"{l2} / {r2} Sección  ·  {btnSearch} Buscar  ·  {btnRefresh} Actualizar";
    }

    private void PulseTriggerBadge(Border badge)
    {
        if (badge.RenderTransform is not ScaleTransform scale)
        {
            scale = new ScaleTransform(1, 1);
            badge.RenderTransformOrigin = new Point(0.5, 0.5);
            badge.RenderTransform = scale;
        }

        var anim = new DoubleAnimation(1.0, 1.18, TimeSpan.FromMilliseconds(95))
        {
            AutoReverse = true,
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
    }

    private async Task CycleUnifiedBarAsync(int delta)
    {
        PulseTriggerBadge(delta < 0 ? L2TriggerBadge : R2TriggerBadge);
        UISoundService.Play(UiSound.Move);

        int currentIndex = 0;
        for (int i = 0; i < UnifiedBarRoute.Length; i++)
        {
            var stop = UnifiedBarRoute[i];
            if (stop.Platform == StorePlatform.Steam &&
                _activePlatform == StorePlatform.Steam &&
                stop.SteamCat == _activeSteamCategory)
            {
                currentIndex = i;
                break;
            }

            if (stop.Platform == StorePlatform.Epic &&
                _activePlatform == StorePlatform.Epic &&
                stop.EpicCat == _activeEpicCategory)
            {
                currentIndex = i;
                break;
            }
        }

        int len = UnifiedBarRoute.Length;
        int nextIndex = ((currentIndex + delta) % len + len) % len;
        var target = UnifiedBarRoute[nextIndex];

        if (target.Platform == StorePlatform.Steam)
        {
            await LoadSteamCategoryAsync(target.SteamCat, forceRefresh: false);
        }
        else
        {
            await LoadEpicCategoryAsync(target.EpicCat, forceRefresh: false);
        }
    }

    private void L2TriggerBadge_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _ = CycleUnifiedBarAsync(-1);
        e.Handled = true;
    }

    private void R2TriggerBadge_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _ = CycleUnifiedBarAsync(1);
        e.Handled = true;
    }

    private void UpdateTabButtonHighlights()
    {
        var activeBg = FindResource("Brush.AccentOverlay") as Brush ?? Brushes.DarkSlateBlue;
        var activeBorder = FindResource("Brush.Accent") as Brush ?? Brushes.DodgerBlue;
        var idleBg = FindResource("Brush.Surface") as Brush ?? Brushes.Black;
        var idleBorder = FindResource("Brush.Border") as Brush ?? Brushes.Gray;
        var activeFg = FindResource("Brush.TextPrimary") as Brush ?? Brushes.White;
        var idleFg = FindResource("Brush.TextSecondary") as Brush ?? Brushes.LightGray;

        void PaintBtn(Button btn, bool active)
        {
            btn.Background = active ? activeBg : idleBg;
            btn.BorderBrush = active ? activeBorder : idleBorder;
            btn.Foreground = active ? activeFg : idleFg;
        }

        PaintBtn(PlatformSteamBtn, _activePlatform == StorePlatform.Steam);
        PaintBtn(PlatformEpicBtn, _activePlatform == StorePlatform.Epic);

        var steamTabs = new (Button Btn, SteamStoreCategory Cat)[]
        {
            (TabSpecialsBtn, SteamStoreCategory.ForYou),
            (TabTopSellersBtn, SteamStoreCategory.Wishlist),
            (TabNewReleasesBtn, SteamStoreCategory.BigDeals),
            (TabComingSoonBtn, SteamStoreCategory.ControllerFriendly),
            (TabMyAccountBtn, SteamStoreCategory.MyLibrary)
        };

        foreach (var (btn, cat) in steamTabs)
        {
            PaintBtn(btn, _activePlatform == StorePlatform.Steam && !_isShowingSearch && cat == _activeSteamCategory);
        }

        var epicTabs = new (Button Btn, EpicStoreCategory Cat)[]
        {
            (TabEpicFreeBtn, EpicStoreCategory.FreeGiveaways),
            (TabEpicOwnedBtn, EpicStoreCategory.MyOwnedGames)
        };

        foreach (var (btn, cat) in epicTabs)
        {
            PaintBtn(btn, _activePlatform == StorePlatform.Epic && !_isShowingSearch && cat == _activeEpicCategory);
        }
    }

    private async Task LoadActiveViewAsync(bool forceRefresh)
    {
        if (_activePlatform == StorePlatform.Steam)
        {
            await LoadSteamCategoryAsync(_activeSteamCategory, forceRefresh);
        }
        else
        {
            await LoadEpicCategoryAsync(_activeEpicCategory, forceRefresh);
        }
    }

    private async Task LoadSteamCategoryAsync(SteamStoreCategory category, bool forceRefresh)
    {
        _loadCts?.Cancel();
        var cts = new CancellationTokenSource();
        _loadCts = cts;

        _activePlatform = StorePlatform.Steam;
        _isShowingSearch = false;
        _activeSteamCategory = category;
        SyncHeaderAndPlatformTabs();

        CatalogHeaderTitle.Text = category switch
        {
            SteamStoreCategory.ForYou => _steamStore.ActiveAccount is { TopAffinityLabels.Count: > 0 } acc
                ? $"🎯 Para ti · según lo que más juegas ({string.Join(", ", acc.TopAffinityLabels)})"
                : "🎯 Recomendado para ti en Steam",
            SteamStoreCategory.Wishlist => "★ Tu Lista de Deseados de Steam (ofertas primero)",
            SteamStoreCategory.BigDeals => "🔥 Grandes ofertas en Steam",
            SteamStoreCategory.ControllerFriendly => "🎮 Ideales para jugar con mando",
            SteamStoreCategory.Trending => "🏆 Tendencias en Steam",
            SteamStoreCategory.MyLibrary => _steamStore.ActiveAccount != null
                ? $"📦 Biblioteca Steam: {_steamStore.ActiveAccount.UninstalledGamesCount} juegos de {_steamStore.ActiveAccount.PersonaName} por instalar"
                : "📦 Tu biblioteca de Steam por instalar",
            _ => "Tienda Steam"
        };

        ShowCatalogStatus("🛍️", "Cargando catálogo de Steam...");

        try
        {
            var items = await _steamStore.GetCategoryItemsAsync(category, forceRefresh, cts.Token);
            if (cts.IsCancellationRequested)
                return;

            SyncHeaderAndPlatformTabs();
            BindCatalogItems(items, focusFirstCard: true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLogger.Error("[StorePage] Error cargando categoría de Steam", ex);
            ShowCatalogStatus("⚠️", "No se pudo conectar con la Tienda de Steam. Verifica tu conexión o pulsa Y para reintentar.");
        }
    }

    private async Task LoadEpicCategoryAsync(EpicStoreCategory category, bool forceRefresh)
    {
        _loadCts?.Cancel();
        var cts = new CancellationTokenSource();
        _loadCts = cts;

        _activePlatform = StorePlatform.Epic;
        _isShowingSearch = false;
        _activeEpicCategory = category;
        SyncHeaderAndPlatformTabs();

        CatalogHeaderTitle.Text = category switch
        {
            EpicStoreCategory.FreeGiveaways => "🎁 Juegos que Epic Games está regalando",
            EpicStoreCategory.MyOwnedGames => "📦 Tus juegos en propiedad de Epic Games (listos para jugar o instalar)",
            _ => "Epic Games"
        };

        ShowCatalogStatus("⬛", category == EpicStoreCategory.FreeGiveaways
            ? "Consultando promociones gratuitas de Epic Games..."
            : "Leyendo tu biblioteca de Epic Games...");

        try
        {
            IReadOnlyList<SteamStoreItem> items = category == EpicStoreCategory.FreeGiveaways
                ? await _epicStore.GetFreeGiveawaysAsync(_steamStore.CountryCode, forceRefresh, cts.Token)
                : await _epicStore.GetOwnedGamesAsync(forceRefresh, cts.Token);

            if (cts.IsCancellationRequested)
                return;

            SyncHeaderAndPlatformTabs();
            if (category == EpicStoreCategory.MyOwnedGames)
            {
                CatalogHeaderTitle.Text = $"📦 Tus juegos en propiedad de Epic Games ({items.Count} juegos)";
            }

            BindCatalogItems(items, focusFirstCard: true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLogger.Error("[StorePage] Error cargando categoría de Epic Games", ex);
            ShowCatalogStatus("⚠️", "No se pudo cargar Epic Games. Verifica tu conexión o pulsa Y para reintentar.");
        }
    }

    private async Task ExecuteSearchAsync(string query)
    {
        var trimmed = (query ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            await LoadActiveViewAsync(forceRefresh: false);
            return;
        }

        _loadCts?.Cancel();
        var cts = new CancellationTokenSource();
        _loadCts = cts;

        _isShowingSearch = true;
        UpdateTabButtonHighlights();

        var storeName = _activePlatform == StorePlatform.Epic ? "Epic Games" : "Steam";
        CatalogHeaderTitle.Text = $"🔍 Resultados en {storeName} para \"{trimmed}\"";
        ShowCatalogStatus("🔍", $"Buscando \"{trimmed}\" en {storeName}...");

        try
        {
            IReadOnlyList<SteamStoreItem> results = _activePlatform == StorePlatform.Epic
                ? await _epicStore.SearchEpicAsync(trimmed, _steamStore.CountryCode, cts.Token)
                : await _steamStore.SearchAsync(trimmed, cts.Token);

            if (cts.IsCancellationRequested)
                return;

            BindCatalogItems(results, focusFirstCard: true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLogger.Error("[StorePage] Error en búsqueda", ex);
            ShowCatalogStatus("⚠️", "Error al realizar la búsqueda. Intenta nuevamente.");
        }
    }

    private void BindCatalogItems(IReadOnlyList<SteamStoreItem> items, bool focusFirstCard)
    {
        _allCurrentItems = items;
        _displayedItems.Clear();

        if (items.Count == 0)
        {
            string emptyMsg;
            if (_activePlatform == StorePlatform.Epic && _activeEpicCategory == EpicStoreCategory.MyOwnedGames && !_isShowingSearch)
            {
                emptyMsg = "No se encontró caché local de tu biblioteca de Epic Games. Inicia sesión una vez en Epic Games Launcher o usa el botón 'Tienda Web Epic'.";
            }
            else if (_activePlatform == StorePlatform.Steam && _activeSteamCategory == SteamStoreCategory.MyLibrary && !_isShowingSearch)
            {
                emptyMsg = "No se detectaron juegos pendientes de instalar en tu cuenta local de Steam.";
            }
            else
            {
                emptyMsg = "No se encontraron juegos para esta vista.";
            }

            ShowCatalogStatus("📭", emptyMsg);
            return;
        }

        CatalogStatusOverlay.Visibility = Visibility.Collapsed;
        AppendNextChunk();
        CatalogListBox.SelectedIndex = 0;

        if (focusFirstCard)
        {
            FocusCatalogIndex(0);
        }
    }

    private void AppendNextChunk()
    {
        if (_isAppendingChunk || _displayedItems.Count >= _allCurrentItems.Count)
            return;

        _isAppendingChunk = true;
        try
        {
            int start = _displayedItems.Count;
            int end = Math.Min(start + PageChunkSize, _allCurrentItems.Count);
            for (int i = start; i < end; i++)
            {
                _displayedItems.Add(new StoreCardItemVm { Model = _allCurrentItems[i] });
            }
        }
        finally
        {
            _isAppendingChunk = false;
        }
    }

    private void CatalogListBox_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange <= 0 || _displayedItems.Count >= _allCurrentItems.Count)
            return;

        if (e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - 260)
        {
            AppendNextChunk();
        }
    }

    private async Task RefreshVisibleOwnershipAsync()
    {
        _steamStore.RefreshLocalSteamState();
        await _epicStore.RefreshLocalEpicStateAsync();
        SyncHeaderAndPlatformTabs();

        if (_allCurrentItems.Count == 0)
            return;

        if (_activePlatform == StorePlatform.Steam)
        {
            var selectedIdx = Math.Max(0, CatalogListBox.SelectedIndex);
            foreach (var item in _allCurrentItems)
            {
                if (item.Platform == StorePlatform.Steam)
                    item.Ownership = _steamStore.GetOwnershipStatus(item.AppId);
            }

            int shownCount = _displayedItems.Count;
            _displayedItems.Clear();
            for (int i = 0; i < Math.Min(shownCount, _allCurrentItems.Count); i++)
            {
                _displayedItems.Add(new StoreCardItemVm { Model = _allCurrentItems[i] });
            }

            if (_displayedItems.Count > 0)
                CatalogListBox.SelectedIndex = Math.Min(selectedIdx, _displayedItems.Count - 1);
        }
        else if (!_isShowingSearch && _activeEpicCategory == EpicStoreCategory.MyOwnedGames)
        {
            var refreshed = await _epicStore.GetOwnedGamesAsync(forceRefresh: false);
            BindCatalogItems(refreshed, focusFirstCard: false);
        }

        if (_selectedItem != null)
        {
            UpdateSpotlightActionButtons(_selectedItem, _selectedDetails);
        }
    }

    private void ShowCatalogStatus(string icon, string message)
    {
        CatalogStatusIcon.Text = icon;
        CatalogStatusText.Text = message;
        CatalogStatusOverlay.Visibility = Visibility.Visible;
    }

    private void FocusCatalogIndex(int index, int attempt = 0)
    {
        if (index < 0)
            return;

        while (index >= _displayedItems.Count && _displayedItems.Count < _allCurrentItems.Count)
        {
            AppendNextChunk();
        }

        if (index >= _displayedItems.Count - 6 && _displayedItems.Count < _allCurrentItems.Count)
        {
            AppendNextChunk();
        }

        if (index >= CatalogListBox.Items.Count)
            return;

        CatalogListBox.SelectedIndex = index;
        var item = CatalogListBox.Items[index];
        CatalogListBox.ScrollIntoView(item);
        CatalogListBox.UpdateLayout();

        if (CatalogListBox.ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem lbi)
        {
            GamepadHints.SetAction(lbi, $"Elegir acción para {(item as StoreCardItemVm)?.Title ?? "juego"}");
            lbi.Focus();
            return;
        }

        if (attempt < 4)
        {
            Dispatcher.InvokeAsync(() => FocusCatalogIndex(index, attempt + 1), DispatcherPriority.Loaded);
        }
    }

    private void CatalogListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CatalogListBox.SelectedItem is not StoreCardItemVm vm)
            return;

        if (CatalogListBox.SelectedIndex >= _displayedItems.Count - 6 &&
            _displayedItems.Count < _allCurrentItems.Count)
        {
            AppendNextChunk();
        }

        if (CatalogListBox.ItemContainerGenerator.ContainerFromItem(vm) is ListBoxItem lbi)
        {
            GamepadHints.SetAction(lbi, $"Elegir acción para {vm.Title}");
        }

        _selectedItem = vm.Model;
        _selectedDetails = null;
        ApplyQuickSpotlight(vm.Model);

        if (vm.Model.Platform == StorePlatform.Steam)
        {
            _ = LoadSpotlightDetailsDebouncedAsync(vm.Model);
        }
    }

    private void CatalogListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_selectedItem != null)
        {
            PrimaryActionBtn.Focus();
            ExecutePrimaryAction();
        }
    }

    private void ApplyQuickSpotlight(SteamStoreItem item)
    {
        DetailTitleText.Text = item.Title;

        if (item.Platform == StorePlatform.Epic)
        {
            DetailMetaSubtitleText.Text = !string.IsNullOrWhiteSpace(item.RecommendationReason)
                ? $"Epic Games  ·  {item.RecommendationReason}"
                : "Epic Games Store";
            DetailDescriptionText.Text = !string.IsNullOrWhiteSpace(item.Description)
                ? item.Description!
                : "Juego disponible a través de Epic Games.";
            DetailGenresText.Text = item.IsFree
                ? "Promoción gratuita oficial"
                : item.IsUpcomingFree
                    ? "Próximo regalo semanal"
                    : "Biblioteca Epic Games";
            DetailMetascorePill.Visibility = Visibility.Collapsed;
            DetailControllerPill.Visibility = Visibility.Collapsed;
            WatchTrailerBtn.Visibility = !string.IsNullOrWhiteSpace(item.StoreWebUrl) && (item.IsFree || item.IsUpcomingFree)
                ? Visibility.Visible
                : Visibility.Collapsed;

            var epicGallery = new List<string>();
            if (!string.IsNullOrWhiteSpace(item.HeaderImageUrl))
                epicGallery.Add(item.HeaderImageUrl);
            foreach (var shot in item.PreviewScreenshots)
            {
                if (!epicGallery.Contains(shot, StringComparer.OrdinalIgnoreCase))
                    epicGallery.Add(shot);
            }

            _currentGallery = epicGallery;
            _galleryIndex = 0;
            ApplyGalleryImage();
            ApplyHeroArt(item.HeroImageUrl ?? item.HeaderImageUrl);
            ApplyPriceAndOwnershipDisplay(item, null);
            UpdateSpotlightActionButtons(item, null);
            return;
        }

        DetailMetaSubtitleText.Text = item.PlaytimeMinutes >= 6
            ? $"Steam AppID {item.AppId}  ·  Jugado {item.PlaytimeMinutes / 60.0:0.#} h"
            : $"Steam AppID {item.AppId}";
        DetailDescriptionText.Text = "Cargando sinopsis, capturas y detalles de la tienda...";
        DetailGenresText.Text = item.ReviewSummary ?? string.Empty;
        DetailMetascorePill.Visibility = !string.IsNullOrWhiteSpace(item.Metascore) ? Visibility.Visible : Visibility.Collapsed;
        DetailMetascoreText.Text = $"★ {item.Metascore}";
        DetailControllerPill.Visibility = item.FullControllerSupport ? Visibility.Visible : Visibility.Collapsed;
        DetailControllerText.Text = "🎮 Mando completo";
        WatchTrailerBtn.Visibility = Visibility.Collapsed;

        _currentGallery = string.IsNullOrWhiteSpace(item.HeaderImageUrl)
            ? Array.Empty<string>()
            : new[] { item.HeaderImageUrl };
        _galleryIndex = 0;
        ApplyGalleryImage();
        ApplyHeroArt(item.HeroImageUrl ?? item.HeaderImageUrl);
        ApplyPriceAndOwnershipDisplay(item, null);
        UpdateSpotlightActionButtons(item, null);
    }

    private async Task LoadSpotlightDetailsDebouncedAsync(SteamStoreItem item)
    {
        _detailsCts?.Cancel();
        var cts = new CancellationTokenSource();
        _detailsCts = cts;

        try
        {
            await Task.Delay(130, cts.Token);
            var details = await _steamStore.GetAppDetailsAsync(item.AppId, cts.Token);
            if (cts.IsCancellationRequested ||
                details == null ||
                _selectedItem?.AppId != item.AppId ||
                _selectedItem?.Platform != StorePlatform.Steam)
            {
                return;
            }

            _selectedDetails = details;
            item.Ownership = details.Ownership;
            if (string.Equals(details.ControllerSupport, "full", StringComparison.OrdinalIgnoreCase))
                item.FullControllerSupport = true;

            DetailTitleText.Text = details.Title;

            var metaParts = new List<string>();
            if (details.Developers.Count > 0)
                metaParts.Add(string.Join(", ", details.Developers.Take(2)));
            if (!string.IsNullOrWhiteSpace(details.ReleaseDate))
                metaParts.Add(details.ReleaseDate!);
            if (details.PlaytimeMinutes >= 6)
                metaParts.Add($"{details.PlaytimeMinutes / 60.0:0.#} h jugadas");

            DetailMetaSubtitleText.Text = metaParts.Count > 0
                ? string.Join("  ·  ", metaParts)
                : $"Steam AppID {details.AppId}";

            DetailDescriptionText.Text = !string.IsNullOrWhiteSpace(details.ShortDescription)
                ? details.ShortDescription
                : "Sin descripción corta disponible en Steam.";

            DetailGenresText.Text = details.Genres.Count > 0
                ? string.Join(" · ", details.Genres.Take(4))
                : (item.ReviewSummary ?? string.Empty);

            if (details.Metascore.HasValue)
            {
                DetailMetascoreText.Text = $"★ {details.Metascore.Value}";
                DetailMetascorePill.Visibility = Visibility.Visible;
            }
            else if (!string.IsNullOrWhiteSpace(item.ReviewSummary))
            {
                DetailMetascoreText.Text = item.ReviewSummary!;
                DetailMetascorePill.Visibility = Visibility.Visible;
            }
            else
            {
                DetailMetascorePill.Visibility = Visibility.Collapsed;
            }

            if (!string.IsNullOrWhiteSpace(details.ControllerSupport))
            {
                DetailControllerText.Text = string.Equals(details.ControllerSupport, "full", StringComparison.OrdinalIgnoreCase)
                    ? "🎮 Mando completo"
                    : "🎮 Mando parcial";
                DetailControllerPill.Visibility = Visibility.Visible;
            }
            else
            {
                DetailControllerPill.Visibility = Visibility.Collapsed;
            }

            WatchTrailerBtn.Visibility = details.HasMovies ? Visibility.Visible : Visibility.Collapsed;

            var gallery = new List<string>();
            if (!string.IsNullOrWhiteSpace(details.HeaderImageUrl))
                gallery.Add(details.HeaderImageUrl);
            foreach (var shot in details.Screenshots)
            {
                if (!gallery.Contains(shot, StringComparer.OrdinalIgnoreCase))
                    gallery.Add(shot);
            }

            _currentGallery = gallery;
            _galleryIndex = gallery.Count > 1 ? 1 : 0;
            ApplyGalleryImage();

            var bestHero = details.Screenshots.FirstOrDefault() ?? details.BackgroundUrl ?? item.HeroImageUrl ?? details.HeaderImageUrl;
            ApplyHeroArt(bestHero);

            ApplyPriceAndOwnershipDisplay(item, details);
            UpdateSpotlightActionButtons(item, details);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLogger.Error($"[StorePage] Error cargando detalles de AppID {item.AppId}", ex);
        }
    }

    private void ApplyPriceAndOwnershipDisplay(SteamStoreItem item, SteamStoreAppDetails? details)
    {
        var ownership = details?.Ownership ?? item.Ownership;
        bool isEpic = item.Platform == StorePlatform.Epic;
        DetailPriceHeaderLabel.Text = isEpic ? "ESTADO / PROMOCIÓN EN EPIC GAMES" : "PRECIO EN STEAM";

        switch (ownership)
        {
            case SteamOwnershipStatus.Installed:
                DetailOwnershipText.Text = isEpic ? "✓ Instalado (Epic Games)" : "✓ Instalado en tu PC";
                DetailOwnershipPill.Background = new SolidColorBrush(Color.FromArgb(0x33, 0x22, 0xC5, 0x5E));
                DetailOwnershipPill.BorderBrush = new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
                DetailOwnershipText.Foreground = new SolidColorBrush(Color.FromRgb(0x4A, 0xDE, 0x80));
                break;

            case SteamOwnershipStatus.OwnedInLibrary:
                DetailOwnershipText.Text = isEpic
                    ? "✓ En propiedad en Epic (listo para instalar)"
                    : "✓ En tu cuenta Steam (listo para instalar)";
                DetailOwnershipPill.Background = new SolidColorBrush(Color.FromArgb(0x33, 0x38, 0xBD, 0xF8));
                DetailOwnershipPill.BorderBrush = new SolidColorBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
                DetailOwnershipText.Foreground = new SolidColorBrush(Color.FromRgb(0x7D, 0xD3, 0xFC));
                break;

            default:
                DetailOwnershipText.Text = isEpic
                    ? (item.IsFree ? "🎁 Regalo semanal Epic Games" : "⏳ Próximo regalo Epic Games")
                    : "Tienda de Steam";
                DetailOwnershipPill.Background = new SolidColorBrush(Color.FromArgb(0x28, 0x3D, 0x8B, 0xFF));
                DetailOwnershipPill.BorderBrush = new SolidColorBrush(Color.FromRgb(0x3D, 0x8B, 0xFF));
                DetailOwnershipText.Foreground = new SolidColorBrush(Color.FromRgb(0x7D, 0xB4, 0xFF));
                break;
        }

        int discount = details?.DiscountPercent ?? item.DiscountPercent;
        string origPrice = !string.IsNullOrWhiteSpace(details?.OriginalPriceFormatted)
            ? details!.OriginalPriceFormatted
            : item.OriginalPriceFormatted;
        string finalPrice = !string.IsNullOrWhiteSpace(details?.FinalPriceFormatted)
            ? details!.FinalPriceFormatted
            : item.FinalPriceFormatted;

        if (discount > 0)
        {
            DetailDiscountText.Text = $"-{discount}%";
            DetailDiscountBadge.Visibility = Visibility.Visible;
            DetailOriginalPriceText.Text = origPrice;
            DetailOriginalPriceText.Visibility = !string.IsNullOrWhiteSpace(origPrice) ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            DetailDiscountBadge.Visibility = Visibility.Collapsed;
            DetailOriginalPriceText.Visibility = Visibility.Collapsed;
        }

        DetailFinalPriceText.Text = finalPrice;
    }

    private void UpdateSpotlightActionButtons(SteamStoreItem item, SteamStoreAppDetails? details)
    {
        var ownership = details?.Ownership ?? item.Ownership;
        var primaryStyle = FindResource("PrimaryButtonStyle") as Style;
        var successStyle = FindResource("SuccessButtonStyle") as Style;
        var modernStyle = FindResource("ModernButtonStyle") as Style;

        if (item.Platform == StorePlatform.Epic)
        {
            OpenSteamClientBtn.Content = "🚀 App Epic";
            GamepadHints.SetAction(OpenSteamClientBtn, "Abrir en el cliente de escritorio Epic Games Launcher");

            switch (ownership)
            {
                case SteamOwnershipStatus.Installed:
                    PrimaryActionBtn.Content = "▶ Jugar ahora";
                    PrimaryActionBtn.Style = successStyle;
                    GamepadHints.SetAction(PrimaryActionBtn, $"Jugar a {item.Title}");

                    SecondaryWebOrInstallBtn.Content = "🌐 Epic Web";
                    GamepadHints.SetAction(SecondaryWebOrInstallBtn, "Abrir ficha en panel integrado de Epic");
                    break;

                case SteamOwnershipStatus.OwnedInLibrary:
                    PrimaryActionBtn.Content = "⬇ Instalar con Epic";
                    PrimaryActionBtn.Style = successStyle;
                    GamepadHints.SetAction(PrimaryActionBtn, $"Instalar {item.Title} con Epic Games Launcher");

                    SecondaryWebOrInstallBtn.Content = "🌐 Epic Web";
                    GamepadHints.SetAction(SecondaryWebOrInstallBtn, "Ver en panel integrado de Epic Games");
                    break;

                default:
                    if (item.IsFree && !item.IsUpcomingFree)
                    {
                        PrimaryActionBtn.Content = "🎁 Reclamar gratis en Epic";
                        PrimaryActionBtn.Style = primaryStyle;
                        GamepadHints.SetAction(PrimaryActionBtn, $"Reclamar {item.Title} gratis en tu cuenta de Epic");

                        SecondaryWebOrInstallBtn.Content = "⬇ Instalar";
                        GamepadHints.SetAction(SecondaryWebOrInstallBtn, "Abrir biblioteca de Epic para instalar tras reclamar");
                    }
                    else
                    {
                        PrimaryActionBtn.Content = "⏳ Ver adelanto en Epic";
                        PrimaryActionBtn.Style = modernStyle;
                        GamepadHints.SetAction(PrimaryActionBtn, $"Ver ficha de {item.Title} en panel integrado de Epic");

                        SecondaryWebOrInstallBtn.Content = "🎁 Regalos Epic";
                        GamepadHints.SetAction(SecondaryWebOrInstallBtn, "Abrir página oficial de juegos gratis de Epic");
                    }
                    break;
            }

            if (Window.GetWindow(this) is MainWindow mwEpic)
                mwEpic.RefreshHints();
            return;
        }

        // Acciones de Steam
        bool isFree = details?.IsFree ?? item.IsFree;
        OpenSteamClientBtn.Content = "🚀 App Steam";
        GamepadHints.SetAction(OpenSteamClientBtn, $"Abrir {item.Title} en la app de escritorio de Steam");

        switch (ownership)
        {
            case SteamOwnershipStatus.Installed:
                PrimaryActionBtn.Content = "▶ Jugar ahora";
                PrimaryActionBtn.Style = successStyle;
                GamepadHints.SetAction(PrimaryActionBtn, $"Jugar a {item.Title}");

                SecondaryWebOrInstallBtn.Content = "🌐 Ficha Web";
                GamepadHints.SetAction(SecondaryWebOrInstallBtn, "Abrir página del juego en panel Steam");
                break;

            case SteamOwnershipStatus.OwnedInLibrary:
                PrimaryActionBtn.Content = "⬇ Instalar con mi Steam";
                PrimaryActionBtn.Style = successStyle;
                GamepadHints.SetAction(PrimaryActionBtn, $"Instalar {item.Title} en Steam");

                SecondaryWebOrInstallBtn.Content = "🌐 Panel Web";
                GamepadHints.SetAction(SecondaryWebOrInstallBtn, "Ver ficha o DLC en panel Steam");
                break;

            default:
                if (isFree && !string.Equals(item.FinalPriceFormatted, "PRÓXIMAMENTE", StringComparison.OrdinalIgnoreCase))
                {
                    PrimaryActionBtn.Content = "⬇ Instalar gratis (Steam)";
                    PrimaryActionBtn.Style = successStyle;
                    GamepadHints.SetAction(PrimaryActionBtn, $"Instalar gratis {item.Title}");

                    SecondaryWebOrInstallBtn.Content = "🌐 Panel Web";
                    GamepadHints.SetAction(SecondaryWebOrInstallBtn, "Ver ficha en panel Steam");
                }
                else
                {
                    PrimaryActionBtn.Content = "🛒 Comprar con mi cuenta";
                    PrimaryActionBtn.Style = primaryStyle;
                    GamepadHints.SetAction(PrimaryActionBtn, $"Comprar {item.Title} en panel integrado");

                    SecondaryWebOrInstallBtn.Content = "⬇ Instalar";
                    GamepadHints.SetAction(SecondaryWebOrInstallBtn, "Iniciar instalación si ya lo tienes en Steam");
                }
                break;
        }

        if (Window.GetWindow(this) is MainWindow mw)
        {
            mw.RefreshHints();
        }
    }

    private void ApplyGalleryImage()
    {
        if (_currentGallery.Count == 0)
        {
            DecodedSource.SetPath(SpotlightPreviewBrush, string.Empty);
            ShotCounterText.Text = "Sin imagen";
            PrevShotBtn.IsEnabled = false;
            NextShotBtn.IsEnabled = false;
            return;
        }

        _galleryIndex = ((_galleryIndex % _currentGallery.Count) + _currentGallery.Count) % _currentGallery.Count;
        DecodedSource.SetPath(SpotlightPreviewBrush, _currentGallery[_galleryIndex]);

        ShotCounterText.Text = _currentGallery.Count == 1
            ? "Portada"
            : $"{_galleryIndex + 1} / {_currentGallery.Count}";
        PrevShotBtn.IsEnabled = _currentGallery.Count > 1;
        NextShotBtn.IsEnabled = _currentGallery.Count > 1;
    }

    private async void ApplyHeroArt(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || string.Equals(url, _activeHeroUrl, StringComparison.OrdinalIgnoreCase))
            return;

        _activeHeroUrl = url;
        _heroToken = url;

        try
        {
            var local = await DecodedSource.ResolveLocalPathAsync(url).ConfigureAwait(true);
            if (!string.Equals(_heroToken, url, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(local))
                return;

            var decodeW = DecodedSource.DecodeWidthForBox(local, DisplayMetrics.HeroBoxWidth, DisplayMetrics.HeroBoxHeight);
            if (decodeW <= 0)
                decodeW = DisplayMetrics.MonitorPixelWidth;

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(local, UriKind.Absolute);
            bmp.DecodePixelWidth = decodeW;
            bmp.EndInit();
            bmp.Freeze();

            StoreHeroImage.Source = bmp;
            StoreHeroImage.BeginAnimation(
                UIElement.OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
        }
        catch
        {
        }
    }

    // ── Acciones híbridas (Steam + Epic + WebView2) ────────────────

    private void ExecutePrimaryAction()
    {
        if (_selectedItem == null)
            return;

        var ownership = _selectedDetails?.Ownership ?? _selectedItem.Ownership;

        if (_selectedItem.Platform == StorePlatform.Epic)
        {
            if (ownership == SteamOwnershipStatus.Installed)
            {
                if (Window.GetWindow(this) is MainWindow mw)
                {
                    UISoundService.Play(UiSound.Launch);
                    mw.LaunchOrFocusGameFromStore(_selectedItem.AppId);
                }
                return;
            }

            if (ownership == SteamOwnershipStatus.OwnedInLibrary)
            {
                TriggerEpicInstall(_selectedItem);
                return;
            }

            var targetEpicUrl = !string.IsNullOrWhiteSpace(_selectedItem.StoreWebUrl)
                ? _selectedItem.StoreWebUrl!
                : "https://store.epicgames.com/es-ES/free-games";

            _ = OpenWebOverlayAsync(targetEpicUrl, StorePlatform.Epic, _selectedItem.AppId, _selectedItem.Title);
            return;
        }

        // Steam
        bool isFree = _selectedDetails?.IsFree ?? _selectedItem.IsFree;

        if (ownership == SteamOwnershipStatus.Installed)
        {
            if (Window.GetWindow(this) is MainWindow mw)
            {
                UISoundService.Play(UiSound.Launch);
                mw.LaunchOrFocusGameFromStore(_selectedItem.AppId);
            }
            return;
        }

        if (ownership == SteamOwnershipStatus.OwnedInLibrary ||
            (isFree && !string.Equals(_selectedItem.FinalPriceFormatted, "PRÓXIMAMENTE", StringComparison.OrdinalIgnoreCase)))
        {
            TriggerSteamInstall(_selectedItem.AppId, _selectedItem.Title);
            return;
        }

        _ = OpenWebOverlayAsync(
            $"https://store.steampowered.com/app/{_selectedItem.AppId}/?l=spanish",
            StorePlatform.Steam,
            _selectedItem.AppId,
            _selectedItem.Title);
    }

    private void PrimaryActionBtn_Click(object sender, RoutedEventArgs e)
    {
        ExecutePrimaryAction();
    }

    private void SecondaryWebOrInstallBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedItem == null)
            return;

        var ownership = _selectedDetails?.Ownership ?? _selectedItem.Ownership;

        if (_selectedItem.Platform == StorePlatform.Epic)
        {
            if (ownership != SteamOwnershipStatus.NotOwned)
            {
                var webUrl = !string.IsNullOrWhiteSpace(_selectedItem.StoreWebUrl)
                    ? _selectedItem.StoreWebUrl!
                    : "https://store.epicgames.com/es-ES/";
                _ = OpenWebOverlayAsync(webUrl, StorePlatform.Epic, _selectedItem.AppId, _selectedItem.Title);
            }
            else if (_selectedItem.IsUpcomingFree)
            {
                _ = OpenWebOverlayAsync("https://store.epicgames.com/es-ES/free-games", StorePlatform.Epic, null, "Regalos de Epic Games");
            }
            else
            {
                TriggerEpicInstall(_selectedItem);
            }
            return;
        }

        bool isFree = _selectedDetails?.IsFree ?? _selectedItem.IsFree;
        if (ownership == SteamOwnershipStatus.Installed ||
            ownership == SteamOwnershipStatus.OwnedInLibrary ||
            (isFree && !string.Equals(_selectedItem.FinalPriceFormatted, "PRÓXIMAMENTE", StringComparison.OrdinalIgnoreCase)))
        {
            _ = OpenWebOverlayAsync(
                $"https://store.steampowered.com/app/{_selectedItem.AppId}/?l=spanish",
                StorePlatform.Steam,
                _selectedItem.AppId,
                _selectedItem.Title);
        }
        else
        {
            TriggerSteamInstall(_selectedItem.AppId, _selectedItem.Title);
        }
    }

    private void OpenSteamClientBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedItem == null)
            return;

        if (_selectedItem.Platform == StorePlatform.Epic)
        {
            if (_epicStore.OpenInEpicClient(_selectedItem))
            {
                UISoundService.Play(UiSound.Select);
                ToastService.Show($"Abriendo Epic Games Launcher para '{_selectedItem.Title}'...", ToastType.Info);
            }
            else
            {
                UISoundService.Play(UiSound.Error);
                ToastService.Show("No se pudo abrir Epic Games Launcher.", ToastType.Error);
            }
            return;
        }

        if (_steamStore.OpenInSteamClientStore(_selectedItem.AppId))
        {
            UISoundService.Play(UiSound.Select);
            ToastService.Show($"Abriendo '{_selectedItem.Title}' en el cliente de Steam...", ToastType.Info);
        }
        else
        {
            UISoundService.Play(UiSound.Error);
            ToastService.Show("No se pudo invocar el cliente de Steam.", ToastType.Error);
        }
    }

    private void TriggerSteamInstall(string appId, string title)
    {
        if (_steamStore.StartSteamInstall(appId))
        {
            UISoundService.Play(UiSound.Launch);
            ToastService.Show($"Steam iniciará la instalación de '{title}'. Confirma en la ventana de Steam.", ToastType.Success);
        }
        else
        {
            UISoundService.Play(UiSound.Error);
            ToastService.Show("No se pudo iniciar steam://install. Verifica que Steam esté instalado.", ToastType.Error);
        }
    }

    private void TriggerEpicInstall(SteamStoreItem item)
    {
        if (_epicStore.StartEpicInstall(item))
        {
            UISoundService.Play(UiSound.Launch);
            ToastService.Show($"Epic Games Launcher abrirá la instalación de '{item.Title}'.", ToastType.Success);
        }
        else
        {
            UISoundService.Play(UiSound.Error);
            ToastService.Show("No se pudo abrir Epic Games Launcher. Verifica que esté instalado.", ToastType.Error);
        }
    }

    private void PrevShotBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_currentGallery.Count <= 1)
            return;

        _galleryIndex--;
        ApplyGalleryImage();
        UISoundService.Play(UiSound.Move);
    }

    private void NextShotBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_currentGallery.Count <= 1)
            return;

        _galleryIndex++;
        ApplyGalleryImage();
        UISoundService.Play(UiSound.Move);
    }

    private void WatchTrailerBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedItem == null)
            return;

        if (_selectedItem.Platform == StorePlatform.Epic)
        {
            var url = !string.IsNullOrWhiteSpace(_selectedItem.StoreWebUrl)
                ? _selectedItem.StoreWebUrl!
                : "https://store.epicgames.com/es-ES/free-games";
            _ = OpenWebOverlayAsync(url, StorePlatform.Epic, _selectedItem.AppId, _selectedItem.Title);
            return;
        }

        _ = OpenWebOverlayAsync(
            $"https://store.steampowered.com/app/{_selectedItem.AppId}/?l=spanish",
            StorePlatform.Steam,
            _selectedItem.AppId,
            $"Tráiler y multimedia · {_selectedItem.Title}");
    }

    private async void PlatformSteamBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activePlatform == StorePlatform.Steam && !_isShowingSearch)
            return;

        UISoundService.Play(UiSound.Select);
        _activePlatform = StorePlatform.Steam;
        await LoadSteamCategoryAsync(_activeSteamCategory, forceRefresh: false);
    }

    private async void PlatformEpicBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activePlatform == StorePlatform.Epic && !_isShowingSearch)
            return;

        UISoundService.Play(UiSound.Select);
        _activePlatform = StorePlatform.Epic;
        await LoadEpicCategoryAsync(_activeEpicCategory, forceRefresh: false);
    }

    private async void CategoryTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<SteamStoreCategory>(tag, out var cat))
        {
            UISoundService.Play(UiSound.Select);
            await LoadSteamCategoryAsync(cat, forceRefresh: false);
        }
    }

    private async void EpicCategoryTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<EpicStoreCategory>(tag, out var cat))
        {
            UISoundService.Play(UiSound.Select);
            await LoadEpicCategoryAsync(cat, forceRefresh: false);
        }
    }

    private async void SearchBtn_Click(object sender, RoutedEventArgs e)
    {
        UISoundService.Play(UiSound.Select);
        await ExecuteSearchAsync(SearchTextBox.Text);
    }

    private async void SearchTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Return)
        {
            e.Handled = true;
            UISoundService.Play(UiSound.Select);
            await ExecuteSearchAsync(SearchTextBox.Text);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (CatalogListBox.Items.Count > 0)
            {
                FocusCatalogIndex(Math.Max(0, CatalogListBox.SelectedIndex));
            }
        }
    }

    private void OpenAccountWebBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activePlatform == StorePlatform.Epic)
        {
            _ = OpenWebOverlayAsync(
                "https://store.epicgames.com/es-ES/free-games",
                StorePlatform.Epic,
                _selectedItem?.AppId,
                "Epic Games Store · Regalos y Cuenta");
            return;
        }

        var accName = _steamStore.ActiveAccount?.PersonaName;
        var label = !string.IsNullOrWhiteSpace(accName)
            ? $"Cuenta Steam ({accName}) · Carrito"
            : "Cuenta Steam · Carrito";

        _ = OpenWebOverlayAsync("https://store.steampowered.com/cart/?l=spanish", StorePlatform.Steam, _selectedItem?.AppId, label);
    }

    private async void RefreshStoreBtn_Click(object sender, RoutedEventArgs e)
    {
        await ReloadAllStoreAndLibraryAsync();
    }

    private async Task ReloadAllStoreAndLibraryAsync()
    {
        UISoundService.Play(UiSound.Select);
        _steamStore.RefreshLocalSteamState();
        await _epicStore.RefreshLocalEpicStateAsync();
        SyncHeaderAndPlatformTabs();

        if (_isShowingSearch && !string.IsNullOrWhiteSpace(SearchTextBox.Text))
        {
            await ExecuteSearchAsync(SearchTextBox.Text);
        }
        else
        {
            await LoadActiveViewAsync(forceRefresh: true);
        }

        if (Window.GetWindow(this) is MainWindow mw)
        {
            await mw.RefreshLibraryInBackgroundAsync();
        }
    }

    // ── Panel WebView2 integrado con sesión persistente (Steam & Epic) ─

    private async Task OpenWebOverlayAsync(string url, StorePlatform platform, string? appId, string titleHint)
    {
        _focusBeforeWebOverlay = Keyboard.FocusedElement as UIElement;
        _activeWebPlatform = platform;
        _activeWebAppId = appId;
        _isWebOverlayOpen = true;

        WebWishlistBtn.Content = platform == StorePlatform.Epic ? "🎁 Juegos Gratis" : "★ Deseados";
        WebCartBtn.Content = "🛒 Carrito (X)";
        WebInstallBtn.Visibility = !string.IsNullOrWhiteSpace(_activeWebAppId) || platform == StorePlatform.Epic
            ? Visibility.Visible
            : Visibility.Collapsed;

        var storeBadge = platform == StorePlatform.Epic ? "Epic Games" : "Steam";
        WebTitleText.Text = $"🔒 {titleHint} · Sesión de {storeBadge} persistente";
        WebOverlayBorder.Visibility = Visibility.Visible;
        WebLoadingOverlay.Visibility = Visibility.Visible;
        UISoundService.Play(UiSound.Select);

        try
        {
            if (!_webViewInitialized)
            {
                var userDataFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "GameLauncher",
                    "SteamWebView");

                Directory.CreateDirectory(userDataFolder);
                var env = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
                await SteamWebView.EnsureCoreWebView2Async(env);

                SteamWebView.CoreWebView2.Settings.AreDevToolsEnabled = false;
                SteamWebView.CoreWebView2.Settings.IsStatusBarEnabled = false;
                SteamWebView.CoreWebView2.NavigationStarting += CoreWebView2_NavigationStarting;
                SteamWebView.CoreWebView2.NavigationCompleted += CoreWebView2_NavigationCompleted;
                SteamWebView.CoreWebView2.DocumentTitleChanged += CoreWebView2_DocumentTitleChanged;
                SteamWebView.CoreWebView2.NewWindowRequested += CoreWebView2_NewWindowRequested;

                _webViewInitialized = true;
            }

            SteamWebView.Visibility = Visibility.Visible;
            SteamWebView.CoreWebView2.Navigate(url);
            WebCloseBtn.Focus();
        }
        catch (Exception ex)
        {
            AppLogger.Error("[StorePage] No se pudo inicializar WebView2; abriendo cliente nativo", ex);
            CloseWebOverlay();
            if (platform == StorePlatform.Epic)
            {
                _epicStore.OpenInEpicClient(_selectedItem);
            }
            else if (!string.IsNullOrWhiteSpace(appId))
            {
                _steamStore.OpenInSteamClientStore(appId);
            }
            ToastService.Show("WebView2 no disponible; se abrió en el cliente de escritorio.", ToastType.Warning);
        }
    }

    private static bool IsClientProtocolUri(string uri) =>
        uri.StartsWith("steam://", StringComparison.OrdinalIgnoreCase) ||
        uri.StartsWith("com.epicgames.launcher://", StringComparison.OrdinalIgnoreCase);

    private void CoreWebView2_NewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(e.Uri))
        {
            e.Handled = true;
            if (IsClientProtocolUri(e.Uri))
            {
                LaunchClientProtocolDirect(e.Uri);
            }
            else
            {
                SteamWebView.CoreWebView2?.Navigate(e.Uri);
            }
        }
    }

    private void CoreWebView2_NavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.Uri))
            return;

        if (IsClientProtocolUri(e.Uri))
        {
            e.Cancel = true;
            LaunchClientProtocolDirect(e.Uri);
            return;
        }

        if (e.Uri.Contains("epicgames.com", StringComparison.OrdinalIgnoreCase))
        {
            _activeWebPlatform = StorePlatform.Epic;
            WebWishlistBtn.Content = "🎁 Juegos Gratis";
        }
        else if (e.Uri.Contains("steampowered.com", StringComparison.OrdinalIgnoreCase))
        {
            _activeWebPlatform = StorePlatform.Steam;
            WebWishlistBtn.Content = "★ Deseados";
            var m = WebAppIdRegex.Match(e.Uri);
            if (m.Success)
            {
                _activeWebAppId = m.Groups["id"].Value;
                WebInstallBtn.Visibility = Visibility.Visible;
            }
        }
    }

    private void CoreWebView2_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        WebLoadingOverlay.Visibility = Visibility.Collapsed;
        WebBackBtn.IsEnabled = SteamWebView.CanGoBack;
        WebForwardBtn.IsEnabled = SteamWebView.CanGoForward;
    }

    private void CoreWebView2_DocumentTitleChanged(object? sender, object e)
    {
        var title = SteamWebView.CoreWebView2?.DocumentTitle;
        if (!string.IsNullOrWhiteSpace(title))
        {
            WebTitleText.Text = $"🔒 {title}";
        }
    }

    private void LaunchClientProtocolDirect(string protocolUri)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = protocolUri,
                UseShellExecute = true
            });
            UISoundService.Play(UiSound.Launch);
            ToastService.Show("Acción enviada al cliente de escritorio.", ToastType.Success);
        }
        catch (Exception ex)
        {
            AppLogger.Error($"[StorePage] Error lanzando {protocolUri}", ex);
        }
    }

    private void CloseWebOverlay()
    {
        if (!_isWebOverlayOpen)
            return;

        _isWebOverlayOpen = false;
        SteamWebView.Visibility = Visibility.Collapsed;
        WebOverlayBorder.Visibility = Visibility.Collapsed;
        WebLoadingOverlay.Visibility = Visibility.Collapsed;
        UISoundService.Play(UiSound.Back);

        _ = RefreshVisibleOwnershipAsync();

        Dispatcher.BeginInvoke(() =>
        {
            if (_focusBeforeWebOverlay is { IsVisible: true, IsEnabled: true })
            {
                _focusBeforeWebOverlay.Focus();
            }
            else
            {
                RestoreFocus();
            }
        }, DispatcherPriority.Loaded);
    }

    private void WebBackBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_webViewInitialized && SteamWebView.CanGoBack)
        {
            SteamWebView.GoBack();
            UISoundService.Play(UiSound.Move);
        }
    }

    private void WebForwardBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_webViewInitialized && SteamWebView.CanGoForward)
        {
            SteamWebView.GoForward();
            UISoundService.Play(UiSound.Move);
        }
    }

    private void WebWishlistBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!_webViewInitialized)
            return;

        if (_activeWebPlatform == StorePlatform.Epic)
        {
            SteamWebView.CoreWebView2?.Navigate("https://store.epicgames.com/es-ES/free-games");
            UISoundService.Play(UiSound.Select);
            return;
        }

        var id64 = _steamStore.ActiveAccount?.SteamId64;
        var wishUrl = !string.IsNullOrWhiteSpace(id64)
            ? $"https://store.steampowered.com/wishlist/profiles/{id64}/?l=spanish"
            : "https://store.steampowered.com/wishlist/?l=spanish";
        SteamWebView.CoreWebView2?.Navigate(wishUrl);
        UISoundService.Play(UiSound.Select);
    }

    private void WebCartBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!_webViewInitialized)
            return;

        var cartUrl = _activeWebPlatform == StorePlatform.Epic
            ? "https://store.epicgames.com/es-ES/cart"
            : "https://store.steampowered.com/cart/?l=spanish";

        SteamWebView.CoreWebView2?.Navigate(cartUrl);
        UISoundService.Play(UiSound.Select);
    }

    private void WebInstallBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeWebPlatform == StorePlatform.Epic)
        {
            if (_selectedItem?.Platform == StorePlatform.Epic)
            {
                TriggerEpicInstall(_selectedItem);
            }
            else
            {
                _epicStore.OpenInEpicClient();
            }
            return;
        }

        var targetId = _activeWebAppId ?? _selectedItem?.AppId;
        if (!string.IsNullOrWhiteSpace(targetId))
        {
            TriggerSteamInstall(targetId!, _selectedItem?.Title ?? $"App {targetId}");
        }
    }

    private void WebCloseBtn_Click(object sender, RoutedEventArgs e)
    {
        CloseWebOverlay();
    }

    // ── Navegación 100 % con mando y teclado ───────────────────────

    public bool HandleCommand(UiCommand command)
    {
        if (_isWebOverlayOpen)
        {
            return HandleWebOverlayCommand(command);
        }

        switch (command)
        {
            case UiCommand.TriggerLeft: // Gatillo L2 -> sección anterior en toda la barra Steam/Epic
                _ = CycleUnifiedBarAsync(-1);
                return true;

            case UiCommand.TriggerRight: // Gatillo R2 -> siguiente sección en toda la barra Steam/Epic
                _ = CycleUnifiedBarAsync(1);
                return true;

            case UiCommand.Context: // Botón Cuadrado / X -> ir directo al buscador
                SearchTextBox.Focus();
                SearchTextBox.SelectAll();
                UISoundService.Play(UiSound.Select);
                return true;

            case UiCommand.Refresh: // Botón Y -> recargar catálogo y estado local
                _ = ReloadAllStoreAndLibraryAsync();
                return true;

            case UiCommand.Cancel: // Botón B
                return HandleNativeCancel();

            case UiCommand.Confirm: // Botón A
                return HandleNativeConfirm();

            case UiCommand.Left:
                return MoveNativeHorizontal(-1);

            case UiCommand.Right:
                return MoveNativeHorizontal(1);

            case UiCommand.Up:
                return MoveNativeVertical(-1);

            case UiCommand.Down:
                return MoveNativeVertical(1);

            default:
                return false;
        }
    }

    private bool HandleWebOverlayCommand(UiCommand command)
    {
        var toolbarButtons = new Button[]
        {
            WebBackBtn, WebForwardBtn, WebWishlistBtn, WebCartBtn, WebInstallBtn, WebCloseBtn
        }.Where(b => b.IsVisible && b.IsEnabled).ToArray();

        switch (command)
        {
            case UiCommand.Cancel:
                CloseWebOverlay();
                return true;

            case UiCommand.TriggerLeft: // L2 en WebView2 = página atrás
                WebBackBtn_Click(this, new RoutedEventArgs());
                return true;

            case UiCommand.TriggerRight: // R2 en WebView2 = página adelante
                WebForwardBtn_Click(this, new RoutedEventArgs());
                return true;

            case UiCommand.Context: // X = Ir al Carrito
                WebCartBtn_Click(this, new RoutedEventArgs());
                return true;

            case UiCommand.Refresh: // Y = Instalar
                WebInstallBtn_Click(this, new RoutedEventArgs());
                return true;

            case UiCommand.Up:
                ScrollWebView(-300);
                return true;

            case UiCommand.Down:
                ScrollWebView(300);
                return true;

            case UiCommand.Left:
            case UiCommand.Right:
                if (toolbarButtons.Length > 0)
                {
                    var delta = command == UiCommand.Left ? -1 : 1;
                    var focused = Keyboard.FocusedElement as Button;
                    var idx = focused != null ? Array.IndexOf(toolbarButtons, focused) : toolbarButtons.Length - 1;
                    if (idx < 0) idx = toolbarButtons.Length - 1;
                    var next = Math.Clamp(idx + delta, 0, toolbarButtons.Length - 1);
                    toolbarButtons[next].Focus();
                    UISoundService.Play(UiSound.Move);
                }
                return true;

            case UiCommand.Confirm:
                if (Keyboard.FocusedElement is Button btn && btn.IsEnabled)
                {
                    btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    return true;
                }
                return false;

            default:
                return true;
        }
    }

    private void ScrollWebView(int deltaY)
    {
        if (!_webViewInitialized || SteamWebView.CoreWebView2 == null)
            return;

        _ = SteamWebView.CoreWebView2.ExecuteScriptAsync(
            $"window.scrollBy({{ top: {deltaY}, left: 0, behavior: 'smooth' }});");
    }

    private bool HandleNativeCancel()
    {
        var focused = Keyboard.FocusedElement as DependencyObject;

        if (focused != null && IsInSpotlightPanel(focused) && CatalogListBox.Items.Count > 0)
        {
            FocusCatalogIndex(Math.Max(0, CatalogListBox.SelectedIndex));
            UISoundService.Play(UiSound.Back);
            return true;
        }

        if (_isShowingSearch)
        {
            SearchTextBox.Text = string.Empty;
            UISoundService.Play(UiSound.Back);
            _ = LoadActiveViewAsync(forceRefresh: false);
            return true;
        }

        return false;
    }

    private bool HandleNativeConfirm()
    {
        var focused = Keyboard.FocusedElement as DependencyObject;

        if (ReferenceEquals(focused, SearchTextBox))
        {
            _ = ExecuteSearchAsync(SearchTextBox.Text);
            return true;
        }

        if (focused is Button btn && btn.IsEnabled)
        {
            btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return true;
        }

        if (focused != null && IsDescendantOf(focused, CatalogListBox))
        {
            if (PrimaryActionBtn.IsVisible && PrimaryActionBtn.IsEnabled)
            {
                PrimaryActionBtn.Focus();
                UISoundService.Play(UiSound.Select);
                return true;
            }
        }

        return false;
    }

    private UIElement[] GetTopBarControls()
    {
        var list = new List<UIElement>
        {
            PlatformSteamBtn,
            PlatformEpicBtn
        };

        if (_activePlatform == StorePlatform.Steam)
        {
            list.AddRange(new UIElement[]
            {
                TabSpecialsBtn,
                TabTopSellersBtn,
                TabNewReleasesBtn,
                TabComingSoonBtn,
                TabMyAccountBtn
            });
        }
        else
        {
            list.AddRange(new UIElement[]
            {
                TabEpicFreeBtn,
                TabEpicOwnedBtn
            });
        }

        list.AddRange(new UIElement[]
        {
            SearchTextBox,
            SearchBtn,
            OpenAccountWebBtn,
            RefreshStoreBtn
        });

        return list.Where(c => c.IsVisible && c.IsEnabled).ToArray();
    }

    private Button[] GetSpotlightMediaButtons()
    {
        var btns = new[] { PrevShotBtn, NextShotBtn, WatchTrailerBtn };
        return btns.Where(b => b.IsVisible && b.IsEnabled).ToArray();
    }

    private Button[] GetSpotlightActionButtons()
    {
        var btns = new[] { PrimaryActionBtn, SecondaryWebOrInstallBtn, OpenSteamClientBtn };
        return btns.Where(b => b.IsVisible && b.IsEnabled).ToArray();
    }

    private Button GetActiveCategoryButton()
    {
        if (_activePlatform == StorePlatform.Epic)
        {
            return _activeEpicCategory == EpicStoreCategory.MyOwnedGames
                ? TabEpicOwnedBtn
                : TabEpicFreeBtn;
        }

        return _activeSteamCategory switch
        {
            SteamStoreCategory.Wishlist => TabTopSellersBtn,
            SteamStoreCategory.BigDeals => TabNewReleasesBtn,
            SteamStoreCategory.ControllerFriendly => TabComingSoonBtn,
            SteamStoreCategory.MyLibrary => TabMyAccountBtn,
            _ => TabSpecialsBtn
        };
    }

    private bool MoveNativeHorizontal(int delta)
    {
        var focused = Keyboard.FocusedElement as DependencyObject;
        var topControls = GetTopBarControls();

        if (focused is UIElement topEl && topControls.Contains(topEl))
        {
            var idx = Array.IndexOf(topControls, topEl);
            var next = Math.Clamp(idx + delta, 0, topControls.Length - 1);
            if (next != idx)
            {
                topControls[next].Focus();
                UISoundService.Play(UiSound.Move);
            }
            return true;
        }

        if (focused != null && IsDescendantOf(focused, CatalogListBox))
        {
            int count = _allCurrentItems.Count;
            if (count == 0)
                return false;

            int idx = Math.Max(0, CatalogListBox.SelectedIndex);
            int col = idx % CatalogColumns;

            if (delta < 0)
            {
                if (col > 0)
                {
                    FocusCatalogIndex(idx - 1);
                    UISoundService.Play(UiSound.Move);
                }
                return true;
            }

            if (col < CatalogColumns - 1 && idx + 1 < count)
            {
                FocusCatalogIndex(idx + 1);
                UISoundService.Play(UiSound.Move);
                return true;
            }

            if (PrimaryActionBtn.IsVisible && PrimaryActionBtn.IsEnabled)
            {
                PrimaryActionBtn.Focus();
                UISoundService.Play(UiSound.Move);
                return true;
            }
        }

        var mediaBtns = GetSpotlightMediaButtons();
        if (focused is Button mBtn && mediaBtns.Contains(mBtn))
        {
            var idx = Array.IndexOf(mediaBtns, mBtn);
            if (delta < 0 && idx == 0)
            {
                var actions = GetSpotlightActionButtons();
                if (actions.Length > 0)
                {
                    actions[^1].Focus();
                    UISoundService.Play(UiSound.Move);
                    return true;
                }
            }

            var next = Math.Clamp(idx + delta, 0, mediaBtns.Length - 1);
            if (next != idx)
            {
                mediaBtns[next].Focus();
                UISoundService.Play(UiSound.Move);
            }
            return true;
        }

        var actionBtns = GetSpotlightActionButtons();
        if (focused is Button aBtn && actionBtns.Contains(aBtn))
        {
            var idx = Array.IndexOf(actionBtns, aBtn);
            if (delta > 0 && idx == actionBtns.Length - 1 && mediaBtns.Length > 0)
            {
                mediaBtns[0].Focus();
                UISoundService.Play(UiSound.Move);
                return true;
            }

            var next = Math.Clamp(idx + delta, 0, actionBtns.Length - 1);
            if (next != idx)
            {
                actionBtns[next].Focus();
                UISoundService.Play(UiSound.Move);
            }
            return true;
        }

        return false;
    }

    private bool MoveNativeVertical(int delta)
    {
        var focused = Keyboard.FocusedElement as DependencyObject;
        var topControls = GetTopBarControls();

        if (focused is UIElement topEl && topControls.Contains(topEl))
        {
            if (delta > 0)
            {
                if (CatalogListBox.Items.Count > 0)
                {
                    FocusCatalogIndex(Math.Max(0, CatalogListBox.SelectedIndex));
                }
                else
                {
                    PrimaryActionBtn.Focus();
                }
                UISoundService.Play(UiSound.Move);
                return true;
            }
            return false;
        }

        if (focused != null && IsDescendantOf(focused, CatalogListBox))
        {
            int totalCount = _allCurrentItems.Count;
            if (totalCount == 0)
                return false;

            int idx = Math.Max(0, CatalogListBox.SelectedIndex);
            if (delta < 0)
            {
                if (idx < CatalogColumns)
                {
                    GetActiveCategoryButton().Focus();
                    UISoundService.Play(UiSound.Move);
                    return true;
                }

                FocusCatalogIndex(idx - CatalogColumns);
                UISoundService.Play(UiSound.Move);
                return true;
            }

            int target = idx + CatalogColumns;
            if (target < totalCount)
            {
                FocusCatalogIndex(target);
                UISoundService.Play(UiSound.Move);
                return true;
            }

            // Desde la última fila del estante, bajar directo a los botones de la ficha inferior
            if (PrimaryActionBtn.IsVisible && PrimaryActionBtn.IsEnabled)
            {
                PrimaryActionBtn.Focus();
                UISoundService.Play(UiSound.Move);
                return true;
            }

            return true;
        }

        var mediaBtns = GetSpotlightMediaButtons();
        if (focused is Button mBtn && mediaBtns.Contains(mBtn))
        {
            if (delta < 0)
            {
                if (CatalogListBox.Items.Count > 0)
                {
                    FocusCatalogIndex(Math.Max(0, CatalogListBox.SelectedIndex));
                }
                else
                {
                    OpenAccountWebBtn.Focus();
                }
                UISoundService.Play(UiSound.Move);
                return true;
            }

            if (delta > 0 && PrimaryActionBtn.IsVisible && PrimaryActionBtn.IsEnabled)
            {
                PrimaryActionBtn.Focus();
                UISoundService.Play(UiSound.Move);
                return true;
            }
        }

        var actionBtns = GetSpotlightActionButtons();
        if (focused is Button aBtn && actionBtns.Contains(aBtn))
        {
            if (delta < 0)
            {
                if (CatalogListBox.Items.Count > 0)
                {
                    FocusCatalogIndex(Math.Max(0, CatalogListBox.SelectedIndex));
                }
                else
                {
                    OpenAccountWebBtn.Focus();
                }
                UISoundService.Play(UiSound.Move);
                return true;
            }
        }

        return false;
    }

    private void StorePage_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ReferenceEquals(Keyboard.FocusedElement, SearchTextBox))
        {
            if (e.Key == Key.Down)
            {
                e.Handled = true;
                MoveNativeVertical(1);
            }
            return;
        }

        if (_isWebOverlayOpen)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CloseWebOverlay();
            }
            return;
        }

        switch (e.Key)
        {
            case Key.PageUp:
                _ = CycleUnifiedBarAsync(-1);
                e.Handled = true;
                break;
            case Key.PageDown:
                _ = CycleUnifiedBarAsync(1);
                e.Handled = true;
                break;
            case Key.Left:
                if (MoveNativeHorizontal(-1)) e.Handled = true;
                break;
            case Key.Right:
                if (MoveNativeHorizontal(1)) e.Handled = true;
                break;
            case Key.Up:
                if (MoveNativeVertical(-1)) e.Handled = true;
                break;
            case Key.Down:
                if (MoveNativeVertical(1)) e.Handled = true;
                break;
            case Key.Return:
                if (HandleNativeConfirm()) e.Handled = true;
                break;
        }
    }

    public void RestoreFocus()
    {
        if (_isWebOverlayOpen)
        {
            WebCloseBtn.Focus();
            return;
        }

        if (CatalogListBox.Items.Count > 0)
        {
            FocusCatalogIndex(Math.Max(0, CatalogListBox.SelectedIndex));
            return;
        }

        GetActiveCategoryButton().Focus();
    }

    private bool IsInSpotlightPanel(DependencyObject element) =>
        IsDescendantOf(element, SpotlightContentGrid);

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
}
