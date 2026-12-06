using GameLauncher.Common.Contracts;
using GameLauncher.Common.Models;
using GameLauncher.Common.Services;
using GameLauncher.Input.SDL.Implementations;
using GameLauncher.Runtime.StateMachine;
using GameLauncher.UI.Wpf.Composition;
using GameLauncher.UI.Wpf.Services;
using GameLauncher.UI.Wpf.ViewModels;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace GameLauncher.UI.Wpf.Views;

/// <summary>
/// Vista de biblioteca. Toda la lógica no visual vive en
/// <see cref="LibraryViewModel"/> (datos) y <see cref="GameSessionService"/>
/// (sesión de juego); este code-behind solo pinta y enruta input.
/// </summary>
public partial class HomePage : Page, IGamepadPage
{
    private readonly LibraryViewModel _library = new(AppServices.Database);
    private readonly GameSessionService _session =
        new(new LauncherStateMachine(), AppServices.GameLauncher, AppServices.Database);

    private IGamepadInput? _gamepadInput;
    private IReadOnlyList<GameMetadata> _orderedGames = Array.Empty<GameMetadata>();
    private int _currentGameIndex = -1;
    private Button? _focusedButton;
    private ScrollViewer? _cardsScrollViewer;
    private bool _cardsBuilt;
    private bool _isLaunching;
    private AmbientMotionService? _ambientMotion;

    // Arte del hero (fondo del juego enfocado) con crossfade
    private string? _heroSource;
    private BitmapImage? _heroBitmap;

    /// <summary>Token anti-carrera: arte solicitado por última vez.</summary>
    private string? _heroArtToken;

    public HomePage()
    {
        InitializeComponent();

        _library.GamesChanged += () => Dispatcher.Invoke(RefreshGameCards);
        _session.StateChanged += Session_StateChanged;
        _session.LaunchFailed += (_, ex) => Dispatcher.Invoke(() =>
        {
            UISoundService.Play(UiSound.Error);
            ToastService.Show($"Error al iniciar: {ex.Message}", ToastType.Error);
        });
        _session.ProcessExited += (_, _) => Dispatcher.InvokeAsync(_session.ReturnToLauncher);

        Loaded += HomePage_Loaded;
        Unloaded += HomePage_Unloaded;
    }

    /// <summary>
    /// La página solo necesita el gamepad para leer el tipo de mando y vibrar.
    /// Start/Guide lo posee <see cref="MainWindow"/> (único dueño del botón).
    /// </summary>
    public void SetGamepadInput(IGamepadInput? gamepadInput)
    {
        _gamepadInput = gamepadInput;
    }

    /// <summary>True si hay una partida en curso (Start debe abrir el cierre).</summary>
    public bool IsGameRunning => _session.RunningGame != null;

    private async void HomePage_Loaded(object sender, RoutedEventArgs e)
    {
        // Ambiencia: estrellas neutras en movimiento (sin aurora azul que se
        // leía como un fondo de color tras las cards al seleccionar)
        AmbientMotionService.EnableMotion = true;
        AmbientMotionService.ShowAurora = false;

        // Capa ambiental (partículas + aurora) sobre el hero
        if (_ambientMotion == null)
        {
            _ambientMotion = new AmbientMotionService(AmbientCanvas, Color.FromRgb(0xE8, 0xEC, 0xF4));
        }
        if (AmbientMotionService.EnableMotion)
        {
            _ambientMotion.Start();
        }

        // Re-suscribir lo que Unloaded desuscribió al salir de la página.
        // KeyDown lo cablea el XAML una sola vez (la página está cacheada).
        Services.DisplayMetrics.Changed -= OnDisplayMetricsChanged;
        Services.DisplayMetrics.Changed += OnDisplayMetricsChanged;
        var hostWindow = Window.GetWindow(this);
        if (hostWindow != null)
        {
            hostWindow.Activated -= HostWindow_Activated;
            hostWindow.Activated += HostWindow_Activated;
        }
        if (!_cardsBuilt)
        {
            // Primera carga: carga INSTANTÁNEA de la biblioteca guardada (caché de la BD)
            await _library.LoadCachedAsync();
            RefreshGameCards();

            // Discovery en segundo plano; la UI ya se ve usable al instante
            _ = _library.RefreshFromDiscoveryAsync();
        }
        else
        {
            // Vuelta a la biblioteca: restaurar foco sin reconstruir nada
            RestoreLibraryFocus();
        }
    }

    /// <summary>
    /// Devuelve el foco a la biblioteca (usado tras el splash y al volver de un juego).
    /// </summary>
    public void FocusHome()
    {
        var count = _orderedGames.Count;
        if (count == 0)
        {
            this.Focus();
            return;
        }

        var index = _currentGameIndex < 0 ? 0 : Math.Min(_currentGameIndex, count - 1);
        FocusCardAt(index);
    }

    private void RestoreLibraryFocus()
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (_orderedGames.Count == 0)
            {
                return;
            }

            var index = _currentGameIndex < 0 ? 0 : Math.Min(_currentGameIndex, _orderedGames.Count - 1);
            FocusCardAt(index);
        }, DispatcherPriority.Loaded);
    }

    private void OnDisplayMetricsChanged()
    {
        // Nuevo monitor/DPI: re-decodificar el hero al tamaño físico actual
        _heroBitmap = null;
        _heroSource = null;
        _heroArtToken = null;
        UpdateGameInfo();
    }

    private void HomePage_Unloaded(object sender, RoutedEventArgs e)
    {
        // KeyDown lo cablea el XAML: no desuscribir aquí o al volver a la
        // Biblioteca (página cacheada) se perdería la navegación por teclado.
        Services.DisplayMetrics.Changed -= OnDisplayMetricsChanged;
        var hostWindow = Window.GetWindow(this);
        if (hostWindow != null)
        {
            hostWindow.Activated -= HostWindow_Activated;
        }
        _ambientMotion?.Stop();
    }

    private void HostWindow_Activated(object? sender, EventArgs e)
    {
        if (!_session.ShouldReturnOnWindowActivated())
            return;

        _session.ReturnToLauncher();
    }

    private void RefreshGameCards()
    {
        // Preservar la posición del usuario aunque la lista se reconstruya
        var previousIndex = Math.Max(_currentGameIndex, 0);

        _focusedButton = null;
        _currentGameIndex = -1;

        // El ViewModel entrega recientes primero (estilo PlayStation).
        // Guardamos la MISMA lista que se muestra: los índices de foco deben
        // referirse al orden visual, no al orden interno del ViewModel.
        _orderedGames = _library.Games;

        // El ListBox virtualizado crea/recicla contenedores según necesidad
        GameCardsList.ItemsSource = _orderedGames;

        _cardsBuilt = true;

        if (_orderedGames.Count > 0)
        {
            Dispatcher.InvokeAsync(() =>
            {
                FocusCardAt(Math.Min(previousIndex, _orderedGames.Count - 1));
            }, DispatcherPriority.Loaded);
        }
    }

    private GameMetadata? GetOrderedAt(int index) =>
        index >= 0 && index < _orderedGames.Count ? _orderedGames[index] : null;

    private int IndexOfOrdered(GameMetadata game)
    {
        for (var i = 0; i < _orderedGames.Count; i++)
        {
            if (ReferenceEquals(_orderedGames[i], game) ||
                string.Equals(_orderedGames[i].Id, game.Id, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Devuelve los botones de tarjeta actualmente materializados por la
    /// virtualización (los no visibles no existen en el árbol visual).
    /// </summary>
    private List<Button> GetRealizedCardButtons()
    {
        var buttons = new List<Button>(_library.Count);
        foreach (var item in GameCardsList.Items)
        {
            if (GameCardsList.ItemContainerGenerator.ContainerFromItem(item) is DependencyObject container &&
                FindDescendantButton(container) is Button button)
            {
                buttons.Add(button);
            }
        }
        return buttons;
    }

    private static Button? FindDescendantButton(DependencyObject parent)
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is Button button)
            {
                return button;
            }

            var descendant = FindDescendantButton(child);
            if (descendant != null)
            {
                return descendant;
            }
        }
        return null;
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                return match;
            }

            var descendant = FindVisualChild<T>(child);
            if (descendant != null)
            {
                return descendant;
            }
        }
        return null;
    }

    /// <summary>
    /// Fuerza la realización del contenedor del índice y mueve el foco ahí.
    /// Con virtualización el contenedor puede no existir todavía: se hace
    /// ScrollIntoView y se reintenta en el dispatcher hasta materializarlo.
    /// </summary>
    private void FocusCardAt(int index, int attempt = 0)
    {
        if (index < 0 || index >= _orderedGames.Count)
        {
            return;
        }

        GameCardsList.SelectedIndex = index;

        var item = _orderedGames[index];
        GameCardsList.ScrollIntoView(item);
        GameCardsList.UpdateLayout();

        if (GameCardsList.ItemContainerGenerator.ContainerFromIndex(index) is DependencyObject container &&
            FindDescendantButton(container) is Button button)
        {
            _currentGameIndex = index;
            button.Focus();
            UpdateGameInfo();
            AutoScrollToCard();
            return;
        }

        if (attempt < 4)
        {
            Dispatcher.InvokeAsync(
                () => FocusCardAt(index, attempt + 1),
                DispatcherPriority.Loaded);
        }
    }

    private void GameCard_GotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is GameMetadata game)
        {
            _currentGameIndex = IndexOfOrdered(game);
            GameCardsList.SelectedIndex = _currentGameIndex;

            // Solo se actualizan las capas del botón anterior y del nuevo (O(1) en vez de O(n))
            if (_focusedButton != null && !ReferenceEquals(_focusedButton, btn))
            {
                Panel.SetZIndex(_focusedButton, 0);

                var previousItem = ItemsControl.ContainerFromElement(GameCardsList, _focusedButton) as ListBoxItem;
                if (previousItem != null)
                {
                    Panel.SetZIndex(previousItem, 0);
                }

                UISoundService.Play(UiSound.Move);
            }

            Panel.SetZIndex(btn, 1000);
            // El tile escalado debe flotar por encima de sus vecinos: el ZIndex
            // relevante es el del contenedor virtualizado, no el del botón interno.
            if (ItemsControl.ContainerFromElement(GameCardsList, btn) is ListBoxItem item)
            {
                Panel.SetZIndex(item, 1000);
            }

            _focusedButton = btn;

            UpdateGameInfo();
            AutoScrollToCard();
        }
    }

    private void GameCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.DataContext is GameMetadata game)
        {
            _ = LaunchSelectedGame(game.Id);
        }
    }

    private void UpdateGameInfo()
    {
        // El estante de cards es ahora la cabecera: solo actualiza el hero
        ApplyHeroArt(GetOrderedAt(_currentGameIndex));
    }

    private void ApplyHeroArt(GameMetadata? game)
    {
        var art = ResolveHeroArt(game);

        // Modo gradiente (sin arte ancho): codificar el tema para detectar cambios
        if (string.IsNullOrWhiteSpace(art))
        {
            var gradientKey = "gradient:" + (game?.ThemeColor ?? string.Empty);
            if (string.Equals(gradientKey, _heroSource, StringComparison.OrdinalIgnoreCase))
                return;

            _heroSource = gradientKey;
            _heroBitmap = null;
            HeroImage.BeginAnimation(UIElement.OpacityProperty, null);
            HeroImage.Source = null;
            HeroImage.Opacity = 0;
            ApplyHeroGradient(game?.ThemeColor);
            return;
        }

        if (string.Equals(art, _heroSource, StringComparison.OrdinalIgnoreCase))
            return;

        // Marcar de inmediato para evitar reentradas; el arte llega en background
        _heroSource = art;
        _heroArtToken = art;
        HeroGradient.Background = Brushes.Transparent;
        _ = LoadHeroArtAsync(art, game?.ThemeColor);
    }

    private async Task LoadHeroArtAsync(string art, string? themeHex)
    {
        try
        {
            // Resuelve URL→archivo local en caché (descarga una sola vez)
            var local = await Services.DecodedSource.ResolveLocalPathAsync(art).ConfigureAwait(true);

            // El hero pudo cambiar mientras descargábamos
            if (!string.Equals(_heroArtToken, art, StringComparison.OrdinalIgnoreCase))
                return;

            if (local == null)
            {
                ShowHeroGradientFallback(themeHex);
                return;
            }

            // Decodificar el hero a la resolución física real del monitor
            // (UniformToFill: manda la dimensión que cubre la pantalla).
            var decodeWidth = Services.DecodedSource.DecodeWidthForBox(
                local,
                Services.DisplayMetrics.HeroBoxWidth,
                Services.DisplayMetrics.HeroBoxHeight);

            if (decodeWidth <= 0)
                decodeWidth = Services.DisplayMetrics.MonitorPixelWidth;

            AppLogger.Debug($"[Hero] Decodificando a {decodeWidth}px: {Path.GetFileName(local)}");

            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(local, UriKind.Absolute);
            bitmap.DecodePixelWidth = decodeWidth;
            bitmap.EndInit();
            bitmap.Freeze();

            _heroBitmap = bitmap;
            HeroImage.Opacity = 0;
            HeroImage.Source = bitmap;

            var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(300))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            HeroImage.BeginAnimation(UIElement.OpacityProperty, fade);
        }
        catch
        {
            ShowHeroGradientFallback(themeHex);
        }
    }

    private void ShowHeroGradientFallback(string? themeHex)
    {
        _heroBitmap = null;
        HeroImage.Source = null;
        HeroImage.Opacity = 0;
        ApplyHeroGradient(themeHex);
    }

    /// <summary>
    /// Solo se usa como hero el arte ANCHO dedicado. Nunca la misma portada
    /// (se vería como la cover agrandada) ni el header 460x215 de Steam.
    /// </summary>
    private static string? ResolveHeroArt(GameMetadata? game)
    {
        if (game == null)
            return null;

        var hero = game.ArtAssetPath;
        if (string.IsNullOrWhiteSpace(hero))
            return null;

        if (string.Equals(hero, game.ThumbnailPath, StringComparison.OrdinalIgnoreCase))
            return null;

        if (hero.Contains("/header.jpg", StringComparison.OrdinalIgnoreCase))
            return null;

        return hero;
    }

    private void ApplyHeroGradient(string? themeHex)
    {
        // Tinte de ThemeColor eliminado: el fallback queda neutro, igual al
        // fondo de página, sin lavado azul tras las cards al seleccionar
        var top = Color.FromRgb(14, 17, 22);
        HeroGradient.Background = new LinearGradientBrush(top, Color.FromRgb(14, 17, 22), 90.0);
    }

    private static Color TryParseColor(string? hex)
    {
        if (!string.IsNullOrWhiteSpace(hex))
        {
            try
            {
                return (Color)ColorConverter.ConvertFromString(hex)!;
            }
            catch { }
        }

        return Color.FromRgb(61, 139, 255);
    }

    private static Color BlendColor(Color from, Color to, double factor)
    {
        byte BlendChannel(byte c1, byte c2) => (byte)Math.Round(c1 + (c2 - c1) * factor);
        return Color.FromRgb(
            BlendChannel(from.R, to.R),
            BlendChannel(from.G, to.G),
            BlendChannel(from.B, to.B));
    }

    private void AutoScrollToCard()
    {
        if (_currentGameIndex < 0 || _currentGameIndex >= _orderedGames.Count)
        {
            return;
        }

        EnsureCardsScrollViewer();
        if (_cardsScrollViewer == null)
        {
            return;
        }

        try
        {
            var button = _focusedButton;
            if (button == null)
            {
                return;
            }

            var position = button.TransformToAncestor(_cardsScrollViewer).Transform(new Point(0, 0));
            var viewportWidth = _cardsScrollViewer.ViewportWidth;
            var target = _cardsScrollViewer.HorizontalOffset
                         + position.X + (button.ActualWidth / 2)
                         - (viewportWidth / 2);

            if (target < 0) target = 0;

            _cardsScrollViewer.ScrollToHorizontalOffset(target);
        }
        catch
        {
            _cardsScrollViewer.ScrollToHorizontalOffset(_currentGameIndex * 222);
        }

        ApplyHeroParallax();
    }

    /// <summary>
    /// Parallax sutil estilo consola: el hero se desplaza levemente en sentido
    /// contrario al recorrido del estante para dar sensación de profundidad.
    /// </summary>
    private void ApplyHeroParallax()
    {
        EnsureCardsScrollViewer();
        if (_cardsScrollViewer == null || HeroImage.Source == null)
        {
            return;
        }

        var scrollable = _cardsScrollViewer.ScrollableWidth;
        var ratio = scrollable > 0 ? _cardsScrollViewer.HorizontalOffset / scrollable : 0.5;

        // Ligero sobrescanco del hero (ScaleTransform 1.06) para que el
        // desplazamiento no descubra bordes en ningún extremo.
        var parallaxX = -26 * ratio + 13;

        HeroParallax.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(HeroParallax.X, parallaxX, TimeSpan.FromMilliseconds(320))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
    }

    private void EnsureCardsScrollViewer()
    {
        _cardsScrollViewer ??= FindVisualChild<ScrollViewer>(GameCardsList);
    }

    // ── Comandos semánticos (gamepad y teclado) ───────────────────

    public bool HandleCommand(UiCommand command)
    {
        switch (command)
        {
            case UiCommand.Left:
                MoveCard(-1);
                return true;

            case UiCommand.Right:
                MoveCard(1);
                return true;

            case UiCommand.Confirm:
                var game = GetOrderedAt(_currentGameIndex);
                if (game == null)
                {
                    return false;
                }

                _ = LaunchSelectedGame(game.Id);
                return true;

            case UiCommand.Refresh:
                _ = ReloadLibraryAsync();
                return true;

            default:
                return false;
        }
    }

    public void RestoreFocus() => FocusHome();

    private void MoveCard(int delta)
    {
        if (_orderedGames.Count == 0)
        {
            return;
        }

        if (_currentGameIndex < 0)
        {
            FocusCardAt(0);
            return;
        }

        var next = Math.Clamp(_currentGameIndex + delta, 0, _orderedGames.Count - 1);
        if (next == _currentGameIndex)
        {
            return;
        }

        FocusCardAt(next);
    }

    private async Task ReloadLibraryAsync()
    {
        await _library.LoadCachedAsync();
        ToastService.Show("Biblioteca recargada.", ToastType.Info);
    }

    private void HomePage_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Left || e.Key == Key.Right)
        {
            MoveCard(e.Key == Key.Left ? -1 : 1);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Return || e.Key == Key.Space)
        {
            HandleCommand(UiCommand.Confirm);
            e.Handled = true;
        }
    }

    private void Cards_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        EnsureCardsScrollViewer();
        if (_cardsScrollViewer != null)
        {
            _cardsScrollViewer.ScrollToHorizontalOffset(_cardsScrollViewer.HorizontalOffset - e.Delta);
        }
        e.Handled = true;
    }

    private void Session_StateChanged(object? sender, LauncherStateChangedEventArgs e)
    {
        GamepadLogger.Log($"[HomePage] StateMachine: {e.PreviousState} -> {e.NewState}");

        Dispatcher.InvokeAsync(() =>
        {
            if (e.NewState == LauncherState.Launching)
            {
                DisableGamepadInput();
                _ambientMotion?.Stop();
            }
            else if (e.NewState == LauncherState.Idle)
            {
                EnableGamepadInput();
                RestoreFocus();
                if (AmbientMotionService.EnableMotion)
                {
                    _ambientMotion?.Start();
                }
            }
            else if (e.NewState == LauncherState.Returning)
            {
                RestoreAfterGameExit();
            }
        });
    }

    private async Task LaunchSelectedGame(string gameId)
    {
        // Guard anti doble-lanzamiento: dos A rápidas no inician el juego dos veces.
        if (_isLaunching)
        {
            return;
        }

        var game = _library.GetById(gameId);
        if (game == null)
        {
            return;
        }

        _isLaunching = true;
        try
        {
            UISoundService.Play(UiSound.Launch);

            Vibrate(32768, 32768);
            await Task.Delay(200);
            Vibrate(0, 0);

            var launched = await _session.TryLaunchAsync(game);
            if (!launched)
            {
                // Feedback de error: vibración corta (el toast lo emite LaunchFailed)
                Vibrate(65535, 0);
                await Task.Delay(100);
                Vibrate(0, 0);
            }
        }
        finally
        {
            _isLaunching = false;
        }
    }

    private void Vibrate(ushort left, ushort right)
    {
        var index = (Window.GetWindow(this) as MainWindow)?.ActiveGamepadIndex ?? 0;
        _gamepadInput?.Vibrate(index, left, right);
    }

    private bool _isCloseDialogOpen;

    /// <summary>
    /// Start/Guide lo enruta <see cref="MainWindow"/> cuando hay partida.
    /// Esta es la única implementación del flujo de cierre (sin dobles menús).
    /// </summary>
    public async Task RequestCloseGameAsync()
    {
        if (_session.RunningGame == null || _isCloseDialogOpen)
        {
            return;
        }

        // Fuentes con launcher propio (Steam/Epic): volver al launcher sin matar
        // nada; no hay riesgo de pérdida de datos, no requiere confirmación.
        if (GameSessionService.IsLauncherSource(_session.RunningGame))
        {
            Vibrate(65535, 0);
            await Task.Delay(200);
            Vibrate(0, 0);
            _session.ReturnToLauncher();

            var hostWindow = Window.GetWindow(this);
            if (hostWindow != null)
            {
                Dispatcher.Invoke(() =>
                {
                    hostWindow.Activate();
                    hostWindow.Focus();
                    RestoreFocus();
                });
            }
            return;
        }

        await ShowCloseGameConfirmationAsync();
    }

    /// <summary>
    /// Diálogo de confirmación estilo consola antes de forzar el cierre del juego.
    /// Se registra como modal en <see cref="MainWindow"/> para que A/B lleguen
    /// al diálogo incluso con la navegación de partida suprimida.
    /// </summary>
    private async Task ShowCloseGameConfirmationAsync()
    {
        _isCloseDialogOpen = true;
        var mainWindow = Window.GetWindow(this) as MainWindow;

        try
        {
            if (_gamepadInput != null)
            {
                _gamepadInput.SuppressNavigation = false;
            }

            var type = mainWindow?.GamepadInput?.DetectedType ?? ControllerType.Unknown;
            var dialog = new CloseGameConfirmationDialog(
                _session.RunningGame?.Title ?? "el juego",
                type);

            var confirmed = mainWindow != null
                ? mainWindow.ShowControllerDialog(dialog) == true
                : dialog.ShowDialog() == true;

            if (!confirmed)
            {
                return;
            }

            await _session.CloseRunningGameAsync();
        }
        finally
        {
            _isCloseDialogOpen = false;

            // Si seguimos en partida, restaurar el modo suprimido; si el juego
            // se cerró, RestoreAfterGameExit → Idle → EnableGamepadInput lo hace.
            if (_gamepadInput != null && _session.CurrentState == LauncherState.InGame)
            {
                _gamepadInput.SuppressNavigation = true;
            }
        }

        var hostWindow = Window.GetWindow(this);
        if (hostWindow != null)
        {
            Dispatcher.Invoke(() =>
            {
                hostWindow.Activate();
                hostWindow.Focus();
                RestoreFocus();
            });
        }
    }

    private void DisableGamepadInput()
    {
        // Modo juego: el polling permanece activo pero suprimido, de forma que
        // solo START (botón guía) llega al launcher y permite abrir el diálogo
        // de cierre. El resto de pulsaciones no se filtran al juego en curso.
        if (_gamepadInput != null)
        {
            _gamepadInput.SuppressNavigation = true;
        }
    }

    private void EnableGamepadInput()
    {
        if (_gamepadInput != null)
        {
            _gamepadInput.SuppressNavigation = false;
            _gamepadInput.StartPolling();
        }
    }

    private void RestoreAfterGameExit()
    {
        _session.EndSession();

        var mainWindow = Window.GetWindow(this);
        if (mainWindow != null)
        {
            Dispatcher.Invoke(() =>
            {
                mainWindow.Activate();
                mainWindow.Focus();
                RestoreFocus();
            });
        }
    }
}
