using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GameLauncher.UI.Wpf.Services;

/// <summary>
/// Navegación con gamepad/teclado entre controles.
/// ◀▶ (-1/1): mueven secuencialmente en la lista (izq/der).
/// ▲▼ (-2/2): saltan entre filas (mismo contenedor horizontal = misma fila → se omite).
/// </summary>
public static class GamepadNavigator
{
    public static void Move(IReadOnlyList<UIElement> order, UIElement? current, int delta)
    {
        if (order.Count == 0) return;

        if (current == null)
        {
            if (order.Count > 0)
            {
                FocusAndReveal(order[0]);
            }
            return;
        }

        int idx = -1;
        for (int i = 0; i < order.Count; i++)
        {
            if (ReferenceEquals(order[i], current)) { idx = i; break; }
        }

        bool horizontal = delta == -1 || delta == 1;

        if (horizontal)
            MoveLinear(order, idx, delta > 0 ? 1 : -1);
        else
            MoveSkipSameRow(order, idx, delta > 0 ? 1 : -1);
    }

    private static void MoveLinear(IReadOnlyList<UIElement> order, int currentIdx, int direction)
    {
        for (int step = 1; step <= order.Count; step++)
        {
            int candidate = (currentIdx + direction * step) % order.Count;
            if (candidate < 0) candidate += order.Count;

            var el = order[candidate];
            if (el != null && el.Focusable && el.IsEnabled && el.IsVisible)
            {
                FocusAndReveal(el);
                UISoundService.Play(UiSound.Move);
                return;
            }
        }
    }

    private static void MoveSkipSameRow(IReadOnlyList<UIElement> order, int currentIdx, int direction)
    {
        var current = order[currentIdx];
        int currentRowId = GetRowId(current!);

        for (int step = 1; step <= order.Count; step++)
        {
            int candidate = (currentIdx + direction * step) % order.Count;
            if (candidate < 0) candidate += order.Count;

            var el = order[candidate];
            if (el == null || !el.Focusable || !el.IsEnabled || !el.IsVisible) continue;

            int rowId = GetRowId(el);
            if (rowId == currentRowId) continue;

            int firstInRow = FindFirstInRow(order, rowId);
            var target = order[firstInRow];
            if (target != null && target.Focusable && target.IsEnabled && target.IsVisible)
            {
                FocusAndReveal(target);
                UISoundService.Play(UiSound.Move);
            }
            return;
        }
    }

    private static int FindFirstInRow(IReadOnlyList<UIElement> order, int rowId)
    {
        for (int i = 0; i < order.Count; i++)
        {
            if (GetRowId(order[i]!) == rowId) return i;
        }
        return -1;
    }

    private static void FocusAndReveal(UIElement element)
    {
        element.Focus();
        (element as FrameworkElement)?.BringIntoView();
    }

    private static int GetRowId(UIElement el)
    {
        var parent = FindHorizontalParent(el);
        if (parent == null) return el.GetHashCode();
        return parent.GetHashCode();
    }

    private static DependencyObject? FindHorizontalParent(UIElement el)
    {
        DependencyObject current = el;
        while (current != null)
        {
            var parent = VisualTreeHelper.GetParent(current);
            if (parent is StackPanel { Orientation: Orientation.Horizontal })
                return parent;
            current = parent;
        }
        return null;
    }
}
