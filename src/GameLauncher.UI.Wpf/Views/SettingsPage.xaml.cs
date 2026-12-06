using GameLauncher.Common.Contracts;
using GameLauncher.Common.Models;
using GameLauncher.Runtime.Services;
using GameLauncher.UI.Wpf.Composition;
using GameLauncher.UI.Wpf.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace GameLauncher.UI.Wpf.Views;

public partial class SettingsPage : Page, IGamepadPage
{
    private IGameDatabase? _gameDatabase;
    private bool _isUpdatingSliders;
    private UIElement? _lastFocused;

    public SettingsPage()
    {
        InitializeComponent();
        Loaded += SettingsPage_Loaded;
        AddHandler(UIElement.GotFocusEvent, new RoutedEventHandler(SettingsPage_GotFocus), true);
    }

    private void SettingsPage_GotFocus(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is UIElement element && !ReferenceEquals(element, this))
        {
            _lastFocused = element;
        }
    }

    private async void SettingsPage_Loaded(object sender, RoutedEventArgs e)
    {
        _gameDatabase = AppServices.Database;

        var settings = await _gameDatabase!.GetSettings();
        StartWithWindowsCheck.IsChecked = settings.StartWithWindows;
        DisableSteamGuideCheck.IsChecked = settings.DisableSteamGuideCapture;
        UiSoundsCheck.IsChecked = settings.UiSoundsEnabled;
        UISoundService.IsEnabled = settings.UiSoundsEnabled;

        _pendingAccent = AccentThemeService.IsValid(settings.AccentColor)
            ? settings.AccentColor
            : LauncherSettings.DefaultAccentColor;
        InitAccentPicker();
        InitMonitorPicker(settings.LauncherMonitorIndex);

        // Brillo actual
        if (BrightnessService.TryGetBrightness(out var brightness))
        {
            BrightnessSlider.IsEnabled = true;
            _isUpdatingSliders = true;
            BrightnessSlider.Value = Math.Clamp(brightness, 0, 100);
            _isUpdatingSliders = false;
        }
        else
        {
            BrightnessSlider.IsEnabled = false;
            BrightnessValueText.Text = "No soportado";
        }

        BuildFocusOrder();
        _ = Dispatcher.InvokeAsync(RestoreFocus, DispatcherPriority.Loaded);
    }

    // ── Efecto hover en tarjetas ──────────────────────────────────

    private void Card_MouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is Border card)
            card.Opacity = 0.94;
    }

    private void Card_MouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is Border card)
            card.Opacity = 1.0;
    }

    // ── Focus visual: solo colorear el marco ──────────────────────

    private static readonly Brush AccentFocusBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FF2563EB"));

    private void FocusableElement_GotFocus(object sender, RoutedEventArgs e)
    {
        if (sender is Slider)
        {
            BrightnessCard.BorderBrush = AccentFocusBrush;
        }
    }

    private void FocusableElement_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is Slider)
        {
            BrightnessCard.BorderBrush = FindResource("Brush.Border") as Brush ?? BrightnessCard.BorderBrush;
        }
    }

    private void AccentPicker_GotFocus(object sender, RoutedEventArgs e)
    {
        AccentPickerBorder.BorderBrush = AccentFocusBrush;
    }

    private void AccentPicker_LostFocus(object sender, RoutedEventArgs e)
    {
        AccentPickerBorder.BorderBrush = FindResource("Brush.Border") as Brush ?? AccentPickerBorder.BorderBrush;
    }

    private void MonitorPicker_GotFocus(object sender, RoutedEventArgs e)
    {
        MonitorPickerBorder.BorderBrush = AccentFocusBrush;
    }

    private void MonitorPicker_LostFocus(object sender, RoutedEventArgs e)
    {
        MonitorPickerBorder.BorderBrush = FindResource("Brush.Border") as Brush ?? MonitorPickerBorder.BorderBrush;
    }

    // ── Brillo ─────────────────────────────────────────────────────

    private void BrightnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        var value = (int)Math.Round(e.NewValue);
        BrightnessValueText.Text = $"{value}%";

        if (_isUpdatingSliders) return;

        BrightnessService.TrySetBrightness(value);
    }

    // ── Boost ──────────────────────────────────────────────────────

    private async void BoostButton_Click(object sender, RoutedEventArgs e)
    {
        var killed = await Task.Run(() => GameBoostService.KillNonEssentialProcesses(out var count));

        BoostStatusBorder.Visibility = Visibility.Visible;

        if (killed.Count == 0)
        {
            BoostStatusText.Text = "No había procesos no esenciales en segundo plano.";
            BoostStatusBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1A34D278"));
        }
        else
        {
            BoostStatusText.Text = $"Liberados: {string.Join(", ", killed.Select(k => k.ToUpperInvariant()))}";
            BoostStatusBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1A34D278"));
        }

        // Animación de entrada
        var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200));
        BoostStatusBorder.BeginAnimation(UIElement.OpacityProperty, fadeIn);
    }

    private void BoostGameButton_Click(object sender, RoutedEventArgs e)
    {
        var process = GameSessionService.ActiveGameProcess;
        BoostStatusBorder.Visibility = Visibility.Visible;

        if (process == null || process.HasExited)
        {
            BoostStatusText.Text = "No hay un juego en ejecución para priorizar.";
            BoostStatusBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1AFFA726"));
            return;
        }

        if (GameBoostService.BoostGameProcess(process))
        {
            BoostStatusText.Text = $"Juego {process.ProcessName} priorizado a ALTA.";
            BoostStatusBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1A34D278"));
        }
        else
        {
            BoostStatusText.Text = "No se pudo priorizar el juego (falta de permisos).";
            BoostStatusBorder.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1AFFA726"));
        }

        var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200));
        BoostStatusBorder.BeginAnimation(UIElement.OpacityProperty, fadeIn);
    }

    // ── Guardar ────────────────────────────────────────────────────

    private async void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_gameDatabase == null) return;

        var settings = await _gameDatabase.GetSettings();
        settings.StartWithWindows = StartWithWindowsCheck.IsChecked ?? false;
        settings.DisableSteamGuideCapture = DisableSteamGuideCheck.IsChecked ?? false;
        settings.UiSoundsEnabled = UiSoundsCheck.IsChecked ?? true;
        settings.AccentColor = _pendingAccent;
        settings.LauncherMonitorIndex = _monitorIndex;
        UISoundService.IsEnabled = settings.UiSoundsEnabled;

        try
        {
            await _gameDatabase.SaveSettings(settings);

            if (Window.GetWindow(this) is MainWindow mainWindow)
            {
                MonitorService.ApplyToWindow(mainWindow, _monitorIndex);
                DisplayMetrics.Apply(MonitorService.GetMonitor(_monitorIndex));
            }

            ToastService.Show("Ajustes guardados correctamente.", ToastType.Success);
            UISoundService.Play(UiSound.Select);
        }
        catch (Exception ex)
        {
            ToastService.Show($"Error al guardar: {ex.Message}", ToastType.Error);
        }
    }

    // ── Color de acento ────────────────────────────────────────────

    private string _pendingAccent = LauncherSettings.DefaultAccentColor;
    private int _accentIndex;
    private (string Hex, string Name)[] _accentChoices = Array.Empty<(string, string)>();

    private void InitAccentPicker()
    {
        _accentChoices = new[]
        {
            ("#2563EB", "Azul"),
            ("#7C3AED", "Violeta"),
            ("#059669", "Verde"),
            ("#EA580C", "Naranja"),
            ("#E11D48", "Rojo coral"),
            ("#DB2777", "Rosa")
        };

        // Buscar el índice del color guardado
        _accentIndex = 0;
        for (int i = 0; i < _accentChoices.Length; i++)
        {
            if (string.Equals(_accentChoices[i].Hex, _pendingAccent, StringComparison.OrdinalIgnoreCase))
            {
                _accentIndex = i;
                break;
            }
        }

        ApplyAccentVisual(_accentIndex);
    }

    private void AccentPicker_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Left || e.Key == Key.Right)
        {
            ChangeAccent(e.Key == Key.Left ? -1 : 1);
            e.Handled = true;
        }
        else if (e.Key == Key.Return || e.Key == Key.A)
        {
            // Confirmar color (ya se aplicó en tiempo real)
            UISoundService.Play(UiSound.Select);
            e.Handled = true;
        }
    }

    private void ChangeAccent(int delta)
    {
        if (_accentChoices.Length == 0) return;

        _accentIndex = (_accentIndex + delta + _accentChoices.Length) % _accentChoices.Length;
        ApplyAccentVisual(_accentIndex);
        UISoundService.Play(UiSound.Move);
    }

    private void ApplyAccentVisual(int index)
    {
        var (hex, name) = _accentChoices[index];
        _pendingAccent = hex;
        AccentThemeService.Apply(hex);

        var color = (Color)ColorConverter.ConvertFromString(hex);
        AccentPreviewBrush.Color = color;
        AccentColorName.Text = name;
        AccentColorHex.Text = hex.ToUpperInvariant();
        AccentPositionText.Text = $"{index + 1} / {_accentChoices.Length}";
    }

    // ── Pantalla del launcher ──────────────────────────────────────

    private IReadOnlyList<MonitorInfo> _monitors = Array.Empty<MonitorInfo>();
    private int _monitorIndex;

    private void InitMonitorPicker(int savedIndex)
    {
        _monitors = MonitorService.GetMonitors();

        if (_monitors.Count == 0)
        {
            MonitorPickerBorder.IsEnabled = false;
            MonitorNameText.Text = "No se detectaron pantallas";
            MonitorDetailText.Text = "—";
            MonitorPositionText.Text = "0 / 0";
            return;
        }

        var match = _monitors.FirstOrDefault(m => m.Index == savedIndex);
        _monitorIndex = match?.Index ?? 0;
        ApplyMonitorVisual();
    }

    private void MonitorPicker_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Left || e.Key == Key.Right)
        {
            ChangeMonitor(e.Key == Key.Left ? -1 : 1);
            e.Handled = true;
        }
        else if (e.Key == Key.Return || e.Key == Key.A)
        {
            UISoundService.Play(UiSound.Select);
            e.Handled = true;
        }
    }

    private bool ChangeMonitor(int delta)
    {
        if (_monitors.Count == 0)
        {
            return false;
        }

        _monitorIndex = (_monitorIndex + delta + _monitors.Count) % _monitors.Count;
        ApplyMonitorVisual();
        UISoundService.Play(UiSound.Move);
        return true;
    }

    private void ApplyMonitorVisual()
    {
        var monitor = _monitors[_monitorIndex];
        MonitorNameText.Text = monitor.DisplayName;
        MonitorDetailText.Text = $"{monitor.Resolution} · {monitor.DeviceName} · {monitor.DpiPercent}%";
        MonitorPositionText.Text = $"{_monitorIndex + 1} / {_monitors.Count}";
    }

    // ── Comandos semánticos (gamepad) ──────────────────────────────

    /// <summary>
    /// La ventana principal traduce el mando a estos comandos. Devolver
    /// <c>false</c> deja que la ventana aplique el comportamiento global
    /// (B = volver, LB/RB = módulo, Start = menú).
    /// </summary>
    public bool HandleCommand(UiCommand command)
    {
        var focused = Keyboard.FocusedElement as UIElement;

        switch (command)
        {
            case UiCommand.Up:
                MoveFocus(-1);
                return true;

            case UiCommand.Down:
                MoveFocus(1);
                return true;

            case UiCommand.Left:
                return HandleHorizontal(-1, focused);

            case UiCommand.Right:
                return HandleHorizontal(1, focused);

            case UiCommand.Confirm:
                ActivateFocused();
                return true;

            default:
                return false;
        }
    }

    public void RestoreFocus()
    {
        if (_lastFocused is { IsVisible: true, IsEnabled: true } element)
        {
            element.Focus();
            (element as FrameworkElement)?.BringIntoView();
            return;
        }

        var first = _focusOrder.FirstOrDefault(e => e.Focusable && e.IsEnabled && e.IsVisible);
        first?.Focus();
        (first as FrameworkElement)?.BringIntoView();
    }

    private void MoveFocus(int delta)
    {
        var focused = Keyboard.FocusedElement as UIElement;
        GamepadNavigator.Move(_focusOrder, focused, delta);
    }

    /// <summary>
    /// ◀ ▶ ajusta el control enfocado si es un slider o un selector; en el
    /// resto de controles desplaza el foco horizontalmente.
    /// </summary>
    private bool HandleHorizontal(int delta, UIElement? focused)
    {
        if (focused == AccentPickerBorder)
        {
            ChangeAccent(delta);
            return true;
        }

        if (focused == MonitorPickerBorder)
        {
            ChangeMonitor(delta);
            return true;
        }

        if (focused is Slider slider && slider.IsEnabled)
        {
            var step = slider.TickFrequency > 0 ? slider.TickFrequency : 1;
            slider.Value = Math.Clamp(slider.Value + step * delta, slider.Minimum, slider.Maximum);
            UISoundService.Play(UiSound.Move);
            return true;
        }

        MoveFocus(delta);
        return true;
    }

    /// <summary>A activa el control enfocado sin simular teclas.</summary>
    private void ActivateFocused()
    {
        switch (Keyboard.FocusedElement)
        {
            case Button button when button.IsEnabled:
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                break;

            case CheckBox check when check.IsEnabled:
                check.IsChecked = !(check.IsChecked ?? false);
                UISoundService.Play(UiSound.Select);
                break;

            case Slider:
            case Border:
                UISoundService.Play(UiSound.Select);
                break;
        }
    }

    // ── Focus order ────────────────────────────────────────────────

    private UIElement[] _focusOrder = Array.Empty<UIElement>();

    private void BuildFocusOrder()
    {
        var order = new List<UIElement>
        {
            BrightnessSlider,
            MonitorPickerBorder,
            BoostButton,
            BoostGameButton,
            StartWithWindowsCheck,
            DisableSteamGuideCheck,
            UiSoundsCheck,
            AccentPickerBorder,
            SaveSettingsButton
        };

        _focusOrder = order.ToArray();

        GamepadHints.SetAction(BrightnessSlider, "Ajustar brillo");
        GamepadHints.SetAction(MonitorPickerBorder, "◀ ▶ Elegir pantalla");
        GamepadHints.SetAction(BoostButton, "Liberar recursos");
        GamepadHints.SetAction(BoostGameButton, "Priorizar juego");
        GamepadHints.SetAction(StartWithWindowsCheck, "Alternar inicio automático");
        GamepadHints.SetAction(DisableSteamGuideCheck, "Alternar captura de Guide");
        GamepadHints.SetAction(UiSoundsCheck, "Alternar sonido de interfaz");
        GamepadHints.SetAction(AccentPickerBorder, "◀ ▶ Cambiar color");
        GamepadHints.SetAction(SaveSettingsButton, "Guardar cambios");
    }

    // ── Navegación ─────────────────────────────────────────────────

    private void SettingsPage_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            NavigateBack();
            e.Handled = true;
        }
    }

    private void SettingsPage_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Up || e.Key == Key.Down || e.Key == Key.Left || e.Key == Key.Right)
        {
            var focused = Keyboard.FocusedElement as UIElement;

            if (focused is Slider && (e.Key == Key.Left || e.Key == Key.Right))
                return;
            if (focused == AccentPickerBorder && (e.Key == Key.Left || e.Key == Key.Right))
                return;
            if (focused == MonitorPickerBorder && (e.Key == Key.Left || e.Key == Key.Right))
                return;

            int delta;
            switch (e.Key)
            {
                case Key.Left: delta = -1; break;
                case Key.Right: delta = 1; break;
                case Key.Up: delta = -1; break;
                default: delta = 1; break;
            }

            GamepadNavigator.Move(_focusOrder, focused, delta);
            e.Handled = true;
        }
    }

    private void NavigateBack()
    {
        if (Window.GetWindow(this) is MainWindow mainWindow)
        {
            mainWindow.NavigateBack();
        }
    }
}
