using GameLauncher.Common.Contracts;
using GameLauncher.UI.Wpf.Services;
using System.Windows;
using System.Windows.Input;

namespace GameLauncher.UI.Wpf.Views;

/// <summary>
/// Confirmación temática navegable con gamepad. La acción segura (Cancelar)
/// queda preseleccionada para que un A accidental nunca ejecute la acción
/// destructiva.
/// </summary>
public partial class ControllerConfirmDialog : Window, IGamepadModal
{
    private int _selectedIndex = 1; // 0 = confirmar, 1 = cancelar

    public ControllerConfirmDialog(
        string title,
        string message,
        string confirmText = "Aceptar",
        bool danger = false,
        ControllerType controllerType = ControllerType.Unknown)
    {
        InitializeComponent();

        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;

        if (danger)
        {
            ConfirmButton.Style = (Style)FindResource("DangerButtonStyle");
        }
        else
        {
            ConfirmButton.Style = (Style)FindResource("PrimaryButtonStyle");
        }

        HintFaceA.Text = ButtonLabels.GetFaceButton(GamepadButton.A, controllerType);
        HintFaceB.Text = ButtonLabels.GetFaceButton(GamepadButton.B, controllerType);
        ControllerVisuals.PaintFaceKeycap(HintAKeycap, GamepadButton.A, controllerType);
        ControllerVisuals.PaintFaceKeycap(HintBKeycap, GamepadButton.B, controllerType);

        Loaded += (_, _) =>
        {
            UpdateFocus();
        };

        KeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Key.Left:
                    _selectedIndex = 0;
                    UpdateFocus();
                    e.Handled = true;
                    break;

                case Key.Right:
                    _selectedIndex = 1;
                    UpdateFocus();
                    e.Handled = true;
                    break;

                case Key.Escape:
                    Cancel();
                    e.Handled = true;
                    break;
            }
        };
    }

    public bool HandleCommand(UiCommand command)
    {
        switch (command)
        {
            case UiCommand.Left:
                _selectedIndex = 0;
                UpdateFocus();
                return true;

            case UiCommand.Right:
                _selectedIndex = 1;
                UpdateFocus();
                return true;

            case UiCommand.Confirm:
                if (_selectedIndex == 0)
                {
                    Accept();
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

    private void UpdateFocus()
    {
        ( _selectedIndex == 0 ? ConfirmButton : CancelButton).Focus();
    }

    private void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        Accept();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        Cancel();
    }

    private void Accept()
    {
        UISoundService.Play(UiSound.Select);
        DialogResult = true;
    }

    private void Cancel()
    {
        UISoundService.Play(UiSound.Back);
        DialogResult = false;
    }
}
