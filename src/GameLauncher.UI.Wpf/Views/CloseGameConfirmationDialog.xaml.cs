using GameLauncher.Common.Contracts;
using GameLauncher.UI.Wpf.Services;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace GameLauncher.UI.Wpf.Views;

/// <summary>
/// Confirmación para cerrar el juego en curso. Navegable con gamepad y con la
/// acción segura (Cancelar) preseleccionada.
/// </summary>
public partial class CloseGameConfirmationDialog : Window, IGamepadModal
{
    private const string AccentHex = "#3D8BFF";
    private const string DangerHex = "#FF5C5C";
    private const string SurfaceHex = "#1E232C";
    private const string BorderIdleHex = "#2A3140";

    private int _selectedIndex = 1; // 0 = Cerrar, 1 = Cancelar (seguro por defecto)

    public CloseGameConfirmationDialog(
        string gameName,
        ControllerType controllerType = ControllerType.Unknown)
    {
        InitializeComponent();

        GameNameTextBlock.Text = gameName;
        GameNameTextBlock.Visibility = string.IsNullOrWhiteSpace(gameName) ? Visibility.Collapsed : Visibility.Visible;

        HintFaceA.Text = ButtonLabels.GetFaceButton(GamepadButton.A, controllerType);
        HintFaceB.Text = ButtonLabels.GetFaceButton(GamepadButton.B, controllerType);
        ControllerVisuals.PaintFaceKeycap(HintAKeycap, GamepadButton.A, controllerType);
        ControllerVisuals.PaintFaceKeycap(HintBKeycap, GamepadButton.B, controllerType);

        Loaded += (_, _) =>
        {
            UpdateButtonFocus();
        };

        KeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Key.Left:
                    _selectedIndex = 0;
                    UpdateButtonFocus();
                    e.Handled = true;
                    break;

                case Key.Right:
                    _selectedIndex = 1;
                    UpdateButtonFocus();
                    e.Handled = true;
                    break;

                case Key.Escape:
                    Cancel();
                    e.Handled = true;
                    break;

                // Return/Space los consume el Button enfocado (click nativo).
            }
        };
    }

    /// <summary>True = cerrar el juego; False/Null = cancelar.</summary>
    public bool Confirmed => DialogResult == true;

    public bool HandleCommand(UiCommand command)
    {
        switch (command)
        {
            case UiCommand.Left:
                _selectedIndex = 0;
                UpdateButtonFocus();
                return true;

            case UiCommand.Right:
                _selectedIndex = 1;
                UpdateButtonFocus();
                return true;

            case UiCommand.Confirm:
                if (_selectedIndex == 0)
                {
                    CloseGame();
                }
                else
                {
                    Cancel();
                }
                return true;

            case UiCommand.Cancel:
            case UiCommand.Menu:
                Cancel();
                return true;

            default:
                return false;
        }
    }

    private void UpdateButtonFocus()
    {
        bool closeSelected = _selectedIndex == 0;

        ApplyButtonVisual(CloseButton, closeSelected, DangerHex);
        ApplyButtonVisual(CancelButton, !closeSelected, AccentHex);

        (closeSelected ? CloseButton : CancelButton).Focus();
    }

    private static void ApplyButtonVisual(System.Windows.Controls.Button button, bool selected, string accentHex)
    {
        button.Background = new SolidColorBrush(
            (Color)ColorConverter.ConvertFromString(selected ? accentHex : SurfaceHex)!);
        button.BorderBrush = new SolidColorBrush(
            (Color)ColorConverter.ConvertFromString(selected ? accentHex : BorderIdleHex)!);
        button.Opacity = selected ? 1.0 : 0.75;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        CloseGame();
    }

    private void CloseGame()
    {
        UISoundService.Play(UiSound.Select);
        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        Cancel();
    }

    private void Cancel()
    {
        UISoundService.Play(UiSound.Back);
        DialogResult = false;
    }
}
