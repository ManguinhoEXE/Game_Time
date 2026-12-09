using GameLauncher.Common.Contracts;
using GameLauncher.Common.Services;
using GameLauncher.Input.SDL.Implementations;
using GameLauncher.UI.Wpf.Composition;
using GameLauncher.UI.Wpf.Services;
using GameLauncher.UI.Wpf.Views;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace GameLauncher.UI.Wpf;

public partial class MainWindow : Window
{
    private const int LibraryPageIndex = 0;
    private const int StorePageIndex = 1;
    private const int DiscordPageIndex = 2;
    private const int ExitPageIndex = 3;
    private const int ModuleCount = 3;

    private IGamepadInput? _gamepadInput;
    private MouseVisibilityManager? _mouseManager;
    private readonly ViewModels.MainViewModel _viewModel;

    private HomePage? _homePage;
    private StorePage? _storePage;
    private DiscordPage? _discordPage;

    /// <summary>Historial real de navegación: B vuelve por donde se vino.</summary>
    private readonly Stack<int> _navigationHistory = new();

    private IGamepadModal? _activeModal;
    private UIElement? _lastFocusedBeforeMenu;
    private bool _isSplashVisible = true;
    private bool _isDiscordOverlayMode;

    /// <summary>Acceso al gamepad para que las páginas lean el tipo de mando.</summary>
    public IGamepadInput? GamepadInput => _gamepadInput;

    /// <summary>Último mando que envió input: se usa para vibración y etiquetas.</summary>
    public int ActiveGamepadIndex { get; private set; }

    public bool InputRoutingSuspended { get; set; }
    public bool IsMenuOpen { get; private set; }

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = (ViewModels.MainViewModel)DataContext;
        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
        Deactivated += MainWindow_Deactivated;

        // Con PerMonitorV2 la ventana se repinta al DPI de cada pantalla; hay
        // que recalcular las métricas para re-decodificar el arte a ese tamaño.
        DpiChanged += MainWindow_DpiChanged;

        // Hints contextuales: cualquier control que reciba foco actualiza la barra.
        AddHandler(UIElement.GotFocusEvent, new RoutedEventHandler(OnAnyGotFocus), true);
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _mouseManager = new MouseVisibilityManager(this);

        InitializeGamepad();

        var settings = await AppServices.Database.GetSettings();
        AccentThemeService.Apply(settings.AccentColor);

        // Proyectar el launcher en el monitor elegido en Ajustes y ajustar la
        // decodificación de imágenes a su resolución/DPI reales.
        MonitorService.ApplyToWindow(this, settings.LauncherMonitorIndex);
        DisplayMetrics.Apply(MonitorService.GetMonitor(settings.LauncherMonitorIndex));

        _homePage = CreateHomePage();
        NavigateToPageCore(LibraryPageIndex);

        AppServices.Discord.StateChanged += OnGlobalDiscordStateChanged;
        AppServices.Discord.VoiceStateChanged += OnGlobalDiscordVoiceChanged;
        AppServices.Discord.VoiceSettingsChanged += OnGlobalDiscordVoiceSettingsChanged;

        // Reconexión silenciosa en segundo plano si ya estaba vinculado antes
        if (!string.IsNullOrWhiteSpace(settings.DiscordClientId) &&
            !string.IsNullOrWhiteSpace(settings.DiscordAccessToken))
        {
            _ = Task.Run(() => AppServices.Discord.EnsureConnectedAsync(interactiveAuthorize: false));
        }

        Console.WriteLine("[MainWindow] ✅ Cargado completamente");

        AnimateSplashBar();
        await Task.Delay(650);
        HideSplash();
        UpdateButtonLabels();
    }

    private HomePage CreateHomePage()
    {
        var page = new HomePage();
        page.SetGamepadInput(_gamepadInput);
        page.RunningGameChanged += (_, _) => Dispatcher.InvokeAsync(UpdateInGameUi);
        return page;
    }

    private async void MainWindow_Deactivated(object? sender, EventArgs e)
    {
        if (_homePage?.HasRunningGame != true || _homePage.IsActivelyInGame || _activeModal != null)
            return;

        // Pequeño margen para que Windows asigne la nueva ventana en primer plano
        await Task.Delay(180);
        if (_homePage?.HasRunningGame == true && !_homePage.IsActivelyInGame)
        {
            _homePage.CheckReturnedToGameFromOs();
            if (_homePage.IsActivelyInGame)
            {
                _isDiscordOverlayMode = false;
                Topmost = false;
                UpdateInGameUi();
            }
        }
    }

    private void MainWindow_DpiChanged(object sender, DpiChangedEventArgs e)
    {
        // WPF actualiza tamaño/DPI después del evento: recalcular en el dispatcher
        Dispatcher.BeginInvoke(
            new Action(() => DisplayMetrics.ApplyFromWindow(this)),
            DispatcherPriority.Loaded);
    }

    private void AnimateSplashBar()
    {
        var pulse = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(700))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
        };
        if (SplashBar.RenderTransform is ScaleTransform scale)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
        }
    }

    private void HideSplash()
    {
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(450))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        fade.Completed += (_, _) =>
        {
            SplashOverlay.Visibility = Visibility.Collapsed;
            _isSplashVisible = false;
            GameHintBar.Visibility = Visibility.Visible;
            RestorePageFocus();
            UpdateHintBar();
        };
        SplashOverlay.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        AppServices.Discord.StateChanged -= OnGlobalDiscordStateChanged;
        AppServices.Discord.VoiceStateChanged -= OnGlobalDiscordVoiceChanged;
        AppServices.Discord.VoiceSettingsChanged -= OnGlobalDiscordVoiceSettingsChanged;
        AppServices.Discord.Dispose();

        _gamepadInput?.Shutdown();
        _gamepadInput?.Dispose();

        _mouseManager?.Shutdown();

        GamepadLogger.Shutdown();
    }

    private void InitializeGamepad()
    {
        try
        {
            _gamepadInput = new SDLGamepadInput();

            _gamepadInput.GamepadConnected += OnGamepadConnected;
            _gamepadInput.GamepadDisconnected += OnGamepadDisconnected;
            _gamepadInput.ButtonPressed += OnGamepadButtonPressed;
            _gamepadInput.NavigationRequested += OnGamepadNavigation;
            _gamepadInput.HomeTogglePressed += OnHomeTogglePressed;
            _gamepadInput.HomeHoldPressed += OnHomeHoldPressed;

            _gamepadInput.Initialize();

            Console.WriteLine("[MainWindow] 🎮 Gamepad inicializado");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[MainWindow] ❌ Error inicializando gamepad: {ex.Message}");
        }
    }

    private void OnGamepadConnected(object? sender, GamepadInputEventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            ActiveGamepadIndex = e.GamepadIndex;
            Console.WriteLine($"[MainWindow] ✅ GAMEPAD {e.GamepadIndex} CONECTADO");
            UpdateButtonLabels();
        });
    }

    private void OnGamepadDisconnected(object? sender, GamepadInputEventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            Console.WriteLine($"[MainWindow] ❌ GAMEPAD {e.GamepadIndex} DESCONECTADO");
            ShowToast("Mando desconectado. Reconectalo para seguir navegando.", ToastType.Warning);
        });
    }

    /// <summary>
    /// Actualiza las etiquetas de la barra de hints inferior según el tipo de mando detectado.
    /// </summary>
    private void UpdateButtonLabels()
    {
        ApplyHintVisuals(_gamepadInput?.DetectedType ?? ControllerType.Unknown);
        UpdateHintBar();
    }

    /// <summary>
    /// Aplica color, glifo y forma de los keycaps según la plataforma detectada.
    /// </summary>
    private void ApplyHintVisuals(ControllerType type)
    {
        var faceA = ButtonLabels.GetFaceButton(GamepadButton.A, type);
        var faceB = ButtonLabels.GetFaceButton(GamepadButton.B, type);
        var (guideGlyph, guideColor) = ControllerVisuals.GetGuide(type);

        HintA.Text = faceA;
        HintB.Text = faceB;
        HintX.Text = ButtonLabels.GetFaceButton(GamepadButton.X, type);
        HintLB.Text = ButtonLabels.GetShoulder(GamepadButton.LeftShoulder, type);
        HintRB.Text = ButtonLabels.GetShoulder(GamepadButton.RightShoulder, type);
        HintGuide.Text = guideGlyph;

        PaintKeycap(HintAKeycap, ControllerVisuals.GetFaceColor(GamepadButton.A, type));
        PaintKeycap(HintBKeycap, ControllerVisuals.GetFaceColor(GamepadButton.B, type));
        PaintKeycap(HintXKeycap, ControllerVisuals.GetFaceColor(GamepadButton.X, type));
        PaintKeycap(HintLBKeycap, ControllerVisuals.NeutralKey);
        PaintKeycap(HintRBKeycap, ControllerVisuals.NeutralKey);
        PaintKeycap(HintGuideKeycap, guideColor);

        // Pie del menú global
        MenuHintA.Text = faceA;
        MenuHintB.Text = faceB;
        MenuHintGuide.Text = guideGlyph;

        PaintKeycap(MenuHintAKeycap, ControllerVisuals.GetFaceColor(GamepadButton.A, type));
        PaintKeycap(MenuHintBKeycap, ControllerVisuals.GetFaceColor(GamepadButton.B, type));
        PaintKeycap(MenuHintGuideKeycap, guideColor);
    }

    /// <summary>
    /// Da a cada tecla su propio degradado y glow (no congelado) para que el
    /// pulso se pueda animar sin compartir efectos entre controles.
    /// </summary>
    private static void PaintKeycap(Border keycap, Color color)
        => ControllerVisuals.PaintKeycap(keycap, color);

    /// <summary>Micro-animación de la tecla: escala y destello al pulsarla.</summary>
    private void PulseHint(Border keycap)
    {
        if (keycap.RenderTransform is not ScaleTransform scale)
        {
            scale = new ScaleTransform(1, 1);
            keycap.RenderTransformOrigin = new Point(0.5, 0.5);
            keycap.RenderTransform = scale;
        }

        var pulse = new DoubleAnimation(1, 1.16, TimeSpan.FromMilliseconds(90))
        {
            AutoReverse = true,
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);

        if (keycap.Effect is DropShadowEffect glow)
        {
            var flash = new DoubleAnimation(0.45, 1.0, TimeSpan.FromMilliseconds(90))
            {
                AutoReverse = true,
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            glow.BeginAnimation(DropShadowEffect.OpacityProperty, flash);
        }
    }

    private void PulseHintFor(GamepadButton button)
    {
        var menu = IsMenuOpen;
        switch (button)
        {
            case GamepadButton.A:
                PulseHint(menu ? MenuHintAKeycap : HintAKeycap);
                break;
            case GamepadButton.B:
                PulseHint(menu ? MenuHintBKeycap : HintBKeycap);
                break;
            case GamepadButton.X when !menu && HintContextPanel.Visibility == Visibility.Visible:
                PulseHint(HintXKeycap);
                break;
            case GamepadButton.LeftShoulder when !menu:
                PulseHint(HintLBKeycap);
                break;
            case GamepadButton.RightShoulder when !menu:
                PulseHint(HintRBKeycap);
                break;
        }
    }

    // ── Enrutado semántico de input ────────────────────────────────

    private void OnGamepadButtonPressed(object? sender, GamepadButtonEventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => OnGamepadButtonPressed(sender, e));
            return;
        }

        if (_isSplashVisible)
            return;

        ActiveGamepadIndex = e.GamepadIndex;
        _mouseManager?.OnGamepadActivity();

        PulseHintFor(e.Button);

        // View/Share: vuelve directo a la biblioteca sin pasar por el menú.
        if (e.Button == GamepadButton.Back)
        {
            if (_activeModal == null && !IsMenuOpen)
            {
                GoHome();
            }
            return;
        }

        var command = e.Button switch
        {
            GamepadButton.A => (UiCommand?)UiCommand.Confirm,
            GamepadButton.B => UiCommand.Cancel,
            GamepadButton.X => UiCommand.Context,
            GamepadButton.Y => UiCommand.Refresh,
            GamepadButton.LeftShoulder => UiCommand.PageLeft,
            GamepadButton.RightShoulder => UiCommand.PageRight,
            GamepadButton.LeftTrigger => UiCommand.TriggerLeft,
            GamepadButton.RightTrigger => UiCommand.TriggerRight,
            GamepadButton.Start => UiCommand.Menu,
            _ => null
        };

        if (command.HasValue)
        {
            DispatchCommand(command.Value);
        }
    }

    private void OnGamepadNavigation(object? sender, GamepadNavigationEventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => OnGamepadNavigation(sender, e));
            return;
        }

        if (_isSplashVisible)
            return;

        ActiveGamepadIndex = e.GamepadIndex;
        _mouseManager?.OnGamepadActivity();

        var command = e.Direction switch
        {
            NavigationDirection.Up => UiCommand.Up,
            NavigationDirection.Down => UiCommand.Down,
            NavigationDirection.Left => UiCommand.Left,
            _ => UiCommand.Right
        };

        DispatchCommand(command);
    }

    /// <summary>
    /// Único punto de entrada de comandos. Prioridad: modal → menú → página → global.
    /// </summary>
    private bool DispatchCommand(UiCommand command)
    {
        if (_activeModal != null)
        {
            return _activeModal.HandleCommand(command);
        }

        if (IsMenuOpen)
        {
            return HandleMenuCommand(command);
        }

        if (InputRoutingSuspended)
        {
            return false;
        }

        switch (command)
        {
            case UiCommand.PageLeft:
                NavigateModule(-1);
                return true;

            case UiCommand.PageRight:
                NavigateModule(1);
                return true;

            case UiCommand.Menu:
                ToggleMenu();
                return true;

            case UiCommand.Cancel:
                // Dar prioridad a sub-modos internos de la página activa (p. ej.
                // salir de ordenar canales/servidores o de configuración en Discord).
                if (MainFrame.Content is IGamepadPage cancelPage && cancelPage.HandleCommand(UiCommand.Cancel))
                {
                    return true;
                }
                return HandleBackRequested();
        }

        if (MainFrame.Content is IGamepadPage page)
        {
            return page.HandleCommand(command);
        }

        return false;
    }

    private bool HandleBackRequested()
    {
        // Si estamos en Discord mientras hay una partida abierta (ya sea superpuesto
        // con Play mantenido o tras navegar desde el Home), B vuelve directo al juego
        // y vuelve a bloquear el mando en el launcher.
        if (MainFrame.Content is DiscordPage && _homePage?.HasRunningGame == true)
        {
            _ = ResumeActiveGameAsync();
            return true;
        }

        // En la raíz (Biblioteca) B abre el menú global en lugar de salir.
        if (MainFrame.Content is HomePage)
        {
            ShowMenu();
            return true;
        }

        return NavigateBack();
    }

    /// <summary>
    /// Pulsación corta del botón PS / Guide ('K'):
    /// - Dentro de un juego: superpone el apartado de Discord sobre la partida (Topmost).
    /// - Si ya estamos en Discord con juego abierto: vuelve directo al juego y bloquea el mando.
    /// - En cualquier otra vista del launcher: va directo al apartado de Discord.
    /// </summary>
    private void OnHomeTogglePressed(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => OnHomeTogglePressed(sender, e));
            return;
        }

        if (_isSplashVisible || _activeModal != null || InputRoutingSuspended)
            return;

        _mouseManager?.OnGamepadActivity();
        PulseHint(IsMenuOpen ? MenuHintGuideKeycap : HintGuideKeycap);

        if (IsMenuOpen)
        {
            HideMenu();
        }

        // 1. Estamos dentro del juego -> abrir Discord superpuesto sobre la partida
        if (_homePage?.IsActivelyInGame == true)
        {
            _isDiscordOverlayMode = true;
            PulseController(30000, 30000, 110);
            _homePage.SuspendGameForOverlay();
            NavigateToPageCore(DiscordPageIndex);
            GameWindowPlacementService.BringLauncherToFront(this, keepTopmost: true);
            UISoundService.Play(UiSound.Select);
            UpdateInGameUi();
            return;
        }

        // 2. Ya estamos en Discord mientras hay juego abierto -> volver directo al juego
        if (_homePage?.HasRunningGame == true && MainFrame.Content is DiscordPage)
        {
            _ = ResumeActiveGameAsync();
            return;
        }

        // 3. Estamos en Home o Tienda (con o sin juego pausado) -> ir directo a Discord
        if (MainFrame.Content is not DiscordPage)
        {
            if (_homePage?.HasRunningGame == true)
            {
                _isDiscordOverlayMode = true;
                NavigateToPage(DiscordPageIndex);
                GameWindowPlacementService.BringLauncherToFront(this, keepTopmost: true);
            }
            else
            {
                NavigateToPage(DiscordPageIndex);
            }

            UISoundService.Play(UiSound.Select);
            UpdateInGameUi();
        }
    }

    /// <summary>
    /// Dejar presionado el botón PS / Guide ('K' ~0.45 s):
    /// - Dentro del juego o desde cualquier módulo: va al Home de los juegos (Biblioteca),
    ///   enfocando el juego activo si hay una partida en curso.
    /// </summary>
    private void OnHomeHoldPressed(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => OnHomeHoldPressed(sender, e));
            return;
        }

        if (_isSplashVisible || _activeModal != null || InputRoutingSuspended)
            return;

        _mouseManager?.OnGamepadActivity();
        PulseHint(IsMenuOpen ? MenuHintGuideKeycap : HintGuideKeycap);

        if (IsMenuOpen)
        {
            HideMenu();
        }

        _isDiscordOverlayMode = false;
        Topmost = false;
        PulseController(42000, 20000, 140);

        if (_homePage?.IsActivelyInGame == true)
        {
            _navigationHistory.Clear();
            NavigateToPageCore(LibraryPageIndex);
            _homePage.SuspendGameToHome();
            GameWindowPlacementService.BringLauncherToFront(this, keepTopmost: false);
            UISoundService.Play(UiSound.Back);
            UpdateInGameUi();
            return;
        }

        GoHome();
        if (_homePage?.HasRunningGame == true)
        {
            _homePage.SuspendGameToHome();
        }
        UpdateInGameUi();
    }

    private void PulseController(ushort left, ushort right, int durationMs)
    {
        if (_gamepadInput == null)
            return;

        var idx = ActiveGamepadIndex;
        _ = Task.Run(async () =>
        {
            try
            {
                _gamepadInput.Vibrate(idx, left, right);
                await Task.Delay(durationMs).ConfigureAwait(false);
                _gamepadInput.Vibrate(idx, 0, 0);
            }
            catch { }
        });
    }

    private async Task ResumeActiveGameAsync()
    {
        if (_homePage?.HasRunningGame != true)
            return;

        _isDiscordOverlayMode = false;
        Topmost = false;

        if (IsMenuOpen)
        {
            HideMenu();
        }

        var resumed = await _homePage.ResumeRunningGameAsync();
        if (!resumed)
        {
            ShowToast("La partida ya se había cerrado.", ToastType.Info);
        }

        UpdateInGameUi();
    }

    private void InGameStatusBanner_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _ = ResumeActiveGameAsync();
        e.Handled = true;
    }

    // ── Menú desplegable (Guide/Start) ─────────────────────────────

    public void ToggleMenu()
    {
        if (IsMenuOpen)
            HideMenu();
        else
            ShowMenu();
    }

    public void ShowMenu()
    {
        if (IsMenuOpen || _isSplashVisible || _activeModal != null)
            return;

        IsMenuOpen = true;
        _lastFocusedBeforeMenu = Keyboard.FocusedElement as UIElement;
        GameHintBar.Visibility = Visibility.Collapsed;

        UpdateMenuGameControls();
        UpdateMenuDiscordControls();
        _ = AppServices.Discord.RefreshSelectedVoiceChannelAsync();
        MenuOverlay.Visibility = Visibility.Visible;

        var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        MenuOverlay.BeginAnimation(UIElement.OpacityProperty, fadeIn);

        UISoundService.Play(UiSound.Move);

        // Seleccionar y focusar el primer item visible del ListBox
        Dispatcher.BeginInvoke(() =>
        {
            var firstIndex = GetFirstVisibleMenuIndex();
            MenuListBox.SelectedIndex = firstIndex;
            if (firstIndex >= 0)
            {
                (MenuListBox.ItemContainerGenerator.ContainerFromIndex(firstIndex) as ListBoxItem)?.Focus();
            }
        }, DispatcherPriority.Loaded);
    }

    public void HideMenu()
    {
        if (!IsMenuOpen) return;
        IsMenuOpen = false;

        var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(120))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        fadeOut.Completed += (_, _) =>
        {
            MenuOverlay.Visibility = Visibility.Collapsed;
        };
        MenuOverlay.BeginAnimation(UIElement.OpacityProperty, fadeOut);

        UISoundService.Play(UiSound.Back);

        GameHintBar.Visibility = _isSplashVisible ? Visibility.Collapsed : Visibility.Visible;

        // Devolver el foco exactamente al control que lo tenía antes del menú.
        Dispatcher.BeginInvoke(() =>
        {
            if (_lastFocusedBeforeMenu is { IsVisible: true, IsEnabled: true } element)
            {
                element.Focus();
            }
            else
            {
                RestorePageFocus();
            }

            UpdateHintBar();
        }, DispatcherPriority.Loaded);
    }

    private bool HandleMenuCommand(UiCommand command)
    {
        switch (command)
        {
            case UiCommand.Up:
                MoveMenuSelection(-1);
                return true;

            case UiCommand.Down:
                MoveMenuSelection(1);
                return true;

            case UiCommand.Confirm:
                ConfirmMenuSelection();
                return true;

            case UiCommand.Cancel:
            case UiCommand.Menu:
                HideMenu();
                return true;

            default:
                // El menú consume el resto para que nada se ejecute detrás.
                return true;
        }
    }

    private int GetFirstVisibleMenuIndex()
    {
        for (int i = 0; i < MenuListBox.Items.Count; i++)
        {
            if (MenuListBox.Items[i] is ListBoxItem { Visibility: Visibility.Visible })
                return i;
        }
        return -1;
    }

    private void MoveMenuSelection(int delta)
    {
        var visibleIndices = new List<int>();
        for (int i = 0; i < MenuListBox.Items.Count; i++)
        {
            if (MenuListBox.Items[i] is ListBoxItem { Visibility: Visibility.Visible })
            {
                visibleIndices.Add(i);
            }
        }

        if (visibleIndices.Count == 0) return;

        var currentPos = visibleIndices.IndexOf(MenuListBox.SelectedIndex);
        if (currentPos < 0) currentPos = 0;

        var nextPos = Math.Clamp(currentPos + delta, 0, visibleIndices.Count - 1);
        var nextIndex = visibleIndices[nextPos];
        if (nextIndex == MenuListBox.SelectedIndex) return;

        MenuListBox.SelectedIndex = nextIndex;
        (MenuListBox.ItemContainerGenerator.ContainerFromIndex(nextIndex) as ListBoxItem)?.Focus();
        UISoundService.Play(UiSound.Move);
    }

    private async void ConfirmMenuSelection()
    {
        if (MenuListBox.SelectedItem is not ListBoxItem { Tag: string tag })
            return;

        if (tag == "resume_game")
        {
            HideMenu();
            await ResumeActiveGameAsync();
            return;
        }

        if (tag == "close_game")
        {
            HideMenu();
            if (_homePage != null)
            {
                await _homePage.RequestCloseGameAsync();
            }
            UpdateInGameUi();
            return;
        }

        if (tag == "disconnect_voice")
        {
            var chName = AppServices.Discord.CurrentVoice.ChannelName;
            var ok = await AppServices.Discord.LeaveVoiceChannelAsync();
            if (ok)
            {
                UISoundService.Play(UiSound.Back);
                ShowToast($"Desconectado de #{chName ?? "voz"}", ToastType.Info);
                HideMenu();
            }
            else
            {
                UISoundService.Play(UiSound.Error);
                ShowToast(AppServices.Discord.LastError ?? "No se pudo desconectar de Discord.", ToastType.Error);
            }
            return;
        }

        if (tag == "toggle_self_mute")
        {
            var targetMute = !AppServices.Discord.IsSelfMuted;
            var ok = await AppServices.Discord.SetSelfMuteAsync(targetMute);
            if (ok)
            {
                UISoundService.Play(targetMute ? UiSound.Back : UiSound.Select);
                ShowToast(targetMute ? "Micrófono silenciado" : "Micrófono activado", ToastType.Info);
                UpdateMenuDiscordControls();
            }
            else
            {
                UISoundService.Play(UiSound.Error);
                ShowToast(AppServices.Discord.LastError ?? "No se pudo cambiar el estado del micrófono.", ToastType.Error);
            }
            return;
        }

        if (int.TryParse(tag, out int index))
        {
            UISoundService.Play(UiSound.Select);
            HideMenu();

            if (index == ExitPageIndex)
            {
                ShowExitConfirmation();
                return;
            }

            NavigateToPage(index);
        }
    }

    private void OnGlobalDiscordStateChanged(object? sender, EventArgs e)
    {
        Dispatcher.InvokeAsync(UpdateMenuDiscordControls);
    }

    private void OnGlobalDiscordVoiceChanged(object? sender, Common.Models.DiscordVoiceState e)
    {
        Dispatcher.InvokeAsync(UpdateMenuDiscordControls);
    }

    private void OnGlobalDiscordVoiceSettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.InvokeAsync(UpdateMenuDiscordControls);
    }

    private void UpdateMenuGameControls()
    {
        var running = _homePage?.RunningGame;
        if (running != null)
        {
            MenuResumeGameSubtitle.Text = $"Reanudar '{running.Title}' y bloquear el mando en el launcher";
            MenuCloseGameSubtitle.Text = $"Forzar cierre de '{running.Title}'";
            MenuResumeGameItem.Visibility = Visibility.Visible;
            MenuCloseGameItem.Visibility = Visibility.Visible;
        }
        else
        {
            MenuResumeGameItem.Visibility = Visibility.Collapsed;
            MenuCloseGameItem.Visibility = Visibility.Collapsed;
        }
    }

    public void RefreshHints()
    {
        UpdateInGameUi();
    }

    private void UpdateInGameUi()
    {
        var running = _homePage?.RunningGame;
        var suspendedInLauncher = running != null && _homePage?.IsActivelyInGame == false;

        if (running == null)
        {
            _isDiscordOverlayMode = false;
            if (Topmost)
                Topmost = false;
        }

        if (suspendedInLauncher && running != null)
        {
            InGameStatusTitleText.Text = $"🎮 {running.Title}";
            InGameStatusHintText.Text = MainFrame.Content is DiscordPage
                ? "  ·  B o PS para volver al juego"
                : "  ·  Pulsa A en su tarjeta para reanudar";
            InGameStatusBanner.Visibility = Visibility.Visible;
        }
        else
        {
            InGameStatusBanner.Visibility = Visibility.Collapsed;
        }

        if (IsMenuOpen)
        {
            UpdateMenuGameControls();
        }

        UpdateHintBar();
    }

    private void UpdateMenuDiscordControls()
    {
        var discord = AppServices.Discord;
        var voice = discord.CurrentVoice;

        NavDiscordVoiceDot.Visibility = voice.IsInVoice ? Visibility.Visible : Visibility.Collapsed;

        if (discord.State == Common.Models.DiscordConnectionState.Connected)
        {
            MenuToggleSelfMuteItem.Visibility = Visibility.Visible;
            if (discord.IsSelfMuted)
            {
                MenuSelfMuteIcon.Text = "🎙";
                MenuSelfMuteTitle.Text = "Activar mi micrófono";
                MenuSelfMuteTitle.Foreground = new SolidColorBrush(Color.FromRgb(0x4A, 0xDE, 0x80));
                MenuSelfMuteSubtitle.Text = "Tu micrófono está silenciado en Discord";
            }
            else
            {
                MenuSelfMuteIcon.Text = "🔇";
                MenuSelfMuteTitle.Text = "Silenciar mi micrófono";
                MenuSelfMuteTitle.Foreground = FindResource("Brush.TextPrimary") as Brush ?? Brushes.White;
                MenuSelfMuteSubtitle.Text = "Tu micrófono está activo en Discord";
            }
        }
        else
        {
            MenuToggleSelfMuteItem.Visibility = Visibility.Collapsed;
        }

        if (voice.IsInVoice)
        {
            MenuDiscordDot.Fill = new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
            var serverPart = !string.IsNullOrWhiteSpace(voice.GuildName) ? $" · {voice.GuildName}" : string.Empty;
            MenuDiscordStatusText.Text = $"🔊 En voz: #{voice.ChannelName ?? "Canal"}{serverPart}";
            MenuDiscordStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x4A, 0xDE, 0x80));

            if (voice.Users.Count > 0)
            {
                MenuDiscordUsersText.Text = "En sala: " + string.Join("  ·  ",
                    voice.Users.Select(u => $"{u.StatusGlyph} {u.DisplayName}"));
                MenuDiscordUsersText.Visibility = Visibility.Visible;
            }
            else
            {
                MenuDiscordUsersText.Visibility = Visibility.Collapsed;
            }

            MenuDisconnectVoiceSubtitle.Text = $"Salir de #{voice.ChannelName ?? "voz"}{serverPart}";
            MenuDisconnectVoiceItem.Visibility = Visibility.Visible;
        }
        else
        {
            MenuDisconnectVoiceItem.Visibility = Visibility.Collapsed;
            MenuDiscordUsersText.Visibility = Visibility.Collapsed;

            if (discord.State == Common.Models.DiscordConnectionState.Connected)
            {
                MenuDiscordDot.Fill = new SolidColorBrush(Color.FromRgb(0x58, 0x65, 0xF2));
                MenuDiscordStatusText.Text = $"🎧 Discord (@{discord.CurrentUsername ?? "conectado"}) · Sin canal de voz";
                MenuDiscordStatusText.Foreground = FindResource("Brush.TextSecondary") as Brush ?? Brushes.Gray;
            }
            else
            {
                MenuDiscordDot.Fill = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80));
                MenuDiscordStatusText.Text = "🎧 Discord · Entra a Discord para vincular o elegir canal";
                MenuDiscordStatusText.Foreground = FindResource("Brush.TextSecondary") as Brush ?? Brushes.Gray;
            }
        }
    }

    private void ShowExitConfirmation()
    {
        if (Confirm(
                "Salir de GameLauncher",
                "¿Seguro que querés cerrar el launcher? Se cerrará la sesión actual.",
                "Salir",
                danger: true))
        {
            Application.Current.Shutdown();
        }
    }

    private void MenuListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // La selección visual ya la maneja el Style.
    }

    private void MenuListBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Return || e.Key == Key.A)
        {
            ConfirmMenuSelection();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            HideMenu();
            e.Handled = true;
        }
    }

    private void MenuOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        HideMenu();
    }

    private void MenuCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
    }

    private void MenuListBox_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (MenuListBox.SelectedItem is ListBoxItem)
        {
            ConfirmMenuSelection();
        }
    }

    // ── Navegación de páginas / módulos ────────────────────────────

    private void NavigateModule(int delta)
    {
        if (MainFrame.Content == null)
        {
            NavigateToPageCore(LibraryPageIndex);
            return;
        }

        var current = _viewModel.SelectedIndex;
        var target = ((current + delta) % ModuleCount + ModuleCount) % ModuleCount;
        if (target == current)
        {
            return;
        }

        _navigationHistory.Push(current);
        NavigateToPageCore(target);
        UISoundService.Play(UiSound.Move);
    }

    /// <summary>Navegación directa (menú, atajos 1-3).</summary>
    public void NavigateToPage(int index)
    {
        if (index == ExitPageIndex)
        {
            ShowExitConfirmation();
            return;
        }

        if (index < 0 || index >= ModuleCount)
        {
            return;
        }

        var current = _viewModel.SelectedIndex;
        if (MainFrame.Content != null && current != index)
        {
            _navigationHistory.Push(current);
        }

        NavigateToPageCore(index);
    }

    private void NavigateToPageCore(int index)
    {
        if (index < 0 || index >= ModuleCount)
        {
            index = LibraryPageIndex;
        }

        _viewModel.SetSelectedIndex(index);

        Page page = index switch
        {
            StorePageIndex => _storePage ??= new StorePage(),
            DiscordPageIndex => _discordPage ??= new DiscordPage(),
            _ => _homePage ??= CreateHomePage()
        };

        if (index == LibraryPageIndex && _isDiscordOverlayMode)
        {
            // Al pasar a Biblioteca desde el overlay de Discord, desactivar Topmost forzado
            _isDiscordOverlayMode = false;
            Topmost = false;
        }

        NavigateTo(page);
        UpdateModuleBar(index);

        GameHintBar.Visibility = IsMenuOpen ? Visibility.Collapsed : Visibility.Visible;
        UpdateInGameUi();

        Dispatcher.BeginInvoke(
            new Action(() => (page as IGamepadPage)?.RestoreFocus()),
            DispatcherPriority.Loaded);
    }

    /// <summary>Vuelve por el historial; si no hay historial, va a la biblioteca.</summary>
    public bool NavigateBack()
    {
        if (_navigationHistory.Count > 0)
        {
            NavigateToPageCore(_navigationHistory.Pop());
            UISoundService.Play(UiSound.Back);
            return true;
        }

        if (_viewModel.SelectedIndex != LibraryPageIndex)
        {
            NavigateToPageCore(LibraryPageIndex);
            UISoundService.Play(UiSound.Back);
            return true;
        }

        return false;
    }

    /// <summary>Atajo View/Share: biblioteca y limpieza del historial.</summary>
    public void GoHome()
    {
        _navigationHistory.Clear();
        NavigateToPageCore(LibraryPageIndex);
        UISoundService.Play(UiSound.Back);
    }

    public void LaunchOrFocusGameFromStore(string steamAppId)
    {
        NavigateToPage(LibraryPageIndex);
        if (_homePage != null)
        {
            _ = _homePage.FocusAndLaunchByIdAsync(steamAppId);
        }
    }

    public async Task RefreshLibraryInBackgroundAsync()
    {
        if (_homePage != null)
        {
            await _homePage.ReloadLibraryAsync();
        }
    }

    private void UpdateModuleBar(int activeIndex)
    {
        var items = new[] { NavItem0, NavItem1, NavItem2 };
        var labels = new[] { NavLabel0, NavLabel1, NavLabel2 };
        var activeBackground = FindResource("Brush.AccentOverlay") as Brush;
        var activeForeground = FindResource("Brush.Accent") as Brush;
        var idleForeground = FindResource("Brush.TextSecondary") as Brush;

        for (var i = 0; i < items.Length; i++)
        {
            items[i].Background = i == activeIndex ? activeBackground : Brushes.Transparent;
            labels[i].Foreground = i == activeIndex ? activeForeground : idleForeground;
        }
    }

    private void UpdateHintBar()
    {
        if (_isSplashVisible)
        {
            return;
        }

        var hasRunningGame = _homePage?.HasRunningGame == true;
        var onDiscord = MainFrame.Content is DiscordPage;

        if (onDiscord && hasRunningGame)
        {
            HintBLabel.Text = "Volver al juego";
            HintGuideLabel.Text = "Volver · Mantener: Home";
        }
        else
        {
            HintBLabel.Text = MainFrame.Content is HomePage ? "Menú" : "Volver";
            HintGuideLabel.Text = "Discord · Mantener: Home";
        }

        var focused = Keyboard.FocusedElement as DependencyObject;
        var hint = focused != null ? GamepadHints.FindHint(focused) : string.Empty;
        SetHintActionLabel(hint);
        UpdateContextHintForFocus(focused);
    }

    private void UpdateContextHintForFocus(DependencyObject? focused)
    {
        bool showCloseRunningHint = MainFrame.Content is HomePage &&
                                    focused != null &&
                                    GamepadHints.GetIsRunningGame(focused);

        var vis = showCloseRunningHint ? Visibility.Visible : Visibility.Collapsed;
        HintContextSeparator.Visibility = vis;
        HintContextPanel.Visibility = vis;
    }

    /// <summary>Cambia la acción de A con un fundido suave (sin saltos secos).</summary>
    private void SetHintActionLabel(string hint)
    {
        var text = string.IsNullOrWhiteSpace(hint) ? "Seleccionar" : hint;
        if (HintALabel.Text == text)
        {
            return;
        }

        HintALabel.Text = text;
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        HintALabel.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    private void OnAnyGotFocus(object sender, RoutedEventArgs e)
    {
        if (_isSplashVisible || IsMenuOpen)
        {
            return;
        }

        if (e.OriginalSource is DependencyObject focused)
        {
            UpdateFocusHint(focused);
        }
    }

    private void UpdateFocusHint(DependencyObject focused)
    {
        var hint = GamepadHints.FindHint(focused);
        SetHintActionLabel(hint);
        UpdateContextHintForFocus(focused);
    }

    private void RestorePageFocus()
    {
        if (MainFrame.Content is IGamepadPage page)
        {
            page.RestoreFocus();
        }
        else if (MainFrame.Content is UIElement element)
        {
            element.Focus();
        }
    }

    // ── Diálogos modales navegables con mando ──────────────────────

    /// <summary>
    /// Muestra un diálogo registrándolo como modal de input: mientras esté
    /// abierto, A/B/D-Pad se enrutan a él y no a la página de fondo.
    /// </summary>
    public bool? ShowControllerDialog(Window dialog)
    {
        if (dialog is not IGamepadModal modal)
        {
            throw new ArgumentException("El diálogo debe implementar IGamepadModal.", nameof(dialog));
        }

        var previousModal = _activeModal;
        var previousSuspended = InputRoutingSuspended;

        _activeModal = modal;
        InputRoutingSuspended = true;

        try
        {
            return dialog.ShowDialog();
        }
        finally
        {
            _activeModal = previousModal;
            InputRoutingSuspended = previousSuspended;

            Dispatcher.BeginInvoke(new Action(RestorePageFocus), DispatcherPriority.Loaded);
        }
    }

    /// <summary>Confirmación temática con acción segura (Cancelar) preseleccionada.</summary>
    public bool Confirm(string title, string message, string confirmText = "Aceptar", bool danger = false)
    {
        var type = _gamepadInput?.DetectedType ?? ControllerType.Unknown;
        var dialog = new ControllerConfirmDialog(title, message, confirmText, danger, type)
        {
            Owner = this
        };

        return ShowControllerDialog(dialog) == true;
    }

    // ── Toasts ─────────────────────────────────────────────────────

    public void ShowToast(string message, ToastType type = ToastType.Info)
    {
        var accent = type switch
        {
            ToastType.Success => FindResource("Brush.Success") as Brush,
            ToastType.Warning => FindResource("Brush.Warning") as Brush,
            ToastType.Error => FindResource("Brush.Danger") as Brush,
            _ => FindResource("Brush.Accent") as Brush
        };

        var toast = new Border
        {
            Background = FindResource("Brush.Surface") as Brush,
            BorderBrush = FindResource("Brush.Border") as Brush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16, 10, 18, 10),
            Margin = new Thickness(0, 8, 0, 0),
            MaxWidth = 420,
            Opacity = 0,
            RenderTransform = new TranslateTransform(24, 0),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 22,
                ShadowDepth = 4,
                Opacity = 0.45
            }
        };

        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new Border
        {
            Width = 4,
            CornerRadius = new CornerRadius(2),
            Margin = new Thickness(0, 0, 12, 0),
            Background = accent ?? Brushes.DodgerBlue,
            VerticalAlignment = VerticalAlignment.Stretch
        });
        content.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = 14,
            FontWeight = FontWeights.Medium,
            Foreground = FindResource("Brush.TextPrimary") as Brush,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 360,
            VerticalAlignment = VerticalAlignment.Center
        });
        toast.Child = content;

        ToastPanel.Children.Add(toast);
        while (ToastPanel.Children.Count > 3)
        {
            ToastPanel.Children.RemoveAt(0);
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        toast.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        if (toast.RenderTransform is TranslateTransform translate)
        {
            translate.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(24, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        }

        var dismissTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(3.2)
        };
        dismissTimer.Tick += (_, _) =>
        {
            dismissTimer.Stop();
            DismissToast(toast);
        };
        dismissTimer.Start();
    }

    private void DismissToast(Border toast)
    {
        var fadeOut = new DoubleAnimation(toast.Opacity, 0, TimeSpan.FromMilliseconds(240))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        fadeOut.Completed += (_, _) => ToastPanel.Children.Remove(toast);
        toast.BeginAnimation(UIElement.OpacityProperty, fadeOut);
    }

    private void NavigateTo(Page page)
    {
        var newIndex = _viewModel.SelectedIndex;
        var direction = newIndex >= _lastPageIndex ? 1 : -1;
        _lastPageIndex = newIndex;

        MainFrame.Navigate(page);

        while (MainFrame.NavigationService.CanGoBack)
        {
            MainFrame.NavigationService.RemoveBackEntry();
        }

        AnimatePageIn(page, direction);
    }

    private int _lastPageIndex;

    private static void AnimatePageIn(Page page, int direction)
    {
        const double slideDistance = 36;

        var translate = new TranslateTransform(direction * slideDistance, 10);
        page.RenderTransform = translate;
        page.Opacity = 0;

        var duration = TimeSpan.FromMilliseconds(240);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        translate.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(direction * slideDistance, 0, duration) { EasingFunction = ease });
        translate.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(10, 0, duration) { EasingFunction = ease });
        page.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
    }

    private void MainWindow_OnKeyDown(object sender, KeyEventArgs e)
    {
        if (_isSplashVisible || e.Handled)
        {
            return;
        }

        // ESC = atrás real (nunca un MessageBox nativo)
        if (e.Key == Key.Escape)
        {
            if (IsMenuOpen)
            {
                HideMenu();
            }
            else
            {
                DispatchCommand(UiCommand.Cancel);
            }

            e.Handled = true;
            return;
        }

        // Ctrl+Q = Salir rápido
        if (e.Key == Key.Q && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Application.Current.Shutdown();
            e.Handled = true;
            return;
        }

        // Números 1-3 = Módulos (Biblioteca · Tienda · Discord)
        if (e.Key is Key.D1 or Key.NumPad1)
        {
            NavigateToPage(LibraryPageIndex);
            e.Handled = true;
            return;
        }

        if (e.Key is Key.D2 or Key.NumPad2)
        {
            NavigateToPage(StorePageIndex);
            e.Handled = true;
            return;
        }

        if (e.Key is Key.D3 or Key.NumPad3)
        {
            NavigateToPage(DiscordPageIndex);
            e.Handled = true;
            return;
        }

        // M o F2 = Abrir menú (equivalente a Play corto)
        if (e.Key is Key.M or Key.F2)
        {
            OnHomeTogglePressed(this, EventArgs.Empty);
            e.Handled = true;
            return;
        }

        // F3 = Superponer Discord / acción de Play mantenido
        if (e.Key == Key.F3)
        {
            OnHomeHoldPressed(this, EventArgs.Empty);
            e.Handled = true;
        }
    }
}
