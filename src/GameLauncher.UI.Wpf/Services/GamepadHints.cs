using System.Windows;

namespace GameLauncher.UI.Wpf.Services;

/// <summary>
/// Propiedad adjunta para declarar la acción contextual de un control
/// (p.ej. GamepadHints.SetAction(btn, "Jugar")). La barra inferior de la
/// ventana principal la lee del elemento enfocado y muestra el hint.
/// </summary>
public static class GamepadHints
{
    public static readonly DependencyProperty ActionProperty =
        DependencyProperty.RegisterAttached(
            "Action",
            typeof(string),
            typeof(GamepadHints),
            new PropertyMetadata(string.Empty));

    public static string GetAction(DependencyObject obj)
        => (string)obj.GetValue(ActionProperty);

    public static void SetAction(DependencyObject obj, string value)
        => obj.SetValue(ActionProperty, value);

    /// <summary>
    /// Busca el primer hint válido subiendo por el árbol visual
    /// (el propio elemento o cualquiera de sus ancestros).
    /// </summary>
    public static string FindHint(System.Windows.DependencyObject? start)
    {
        var current = start;
        while (current != null)
        {
            if (current is FrameworkElement fe && fe is UIElement { Focusable: true })
            {
                var hint = GetAction(fe);
                if (!string.IsNullOrWhiteSpace(hint))
                {
                    return hint;
                }
            }
            current = System.Windows.Media.VisualTreeHelper.GetParent(current);
        }
        return string.Empty;
    }
}
