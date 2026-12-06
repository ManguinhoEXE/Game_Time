using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace GameLauncher.UI.Wpf.Services;

/// <summary>
/// Navegación espacial geométrica estilo consola: con ⬅️➡️⬆️⬇️ se mueve el foco
/// al control más cercano EN LA DIRECCIÓN PEDIDA usando posiciones reales en
/// pantalla (centros geométricos), sin importar el orden lógico de la colección.
/// </summary>
public static class SpatialFocusManager
{
    public static bool TryMoveFocus(UIElement current, IReadOnlyList<UIElement> candidates, int dx, int dy)
    {
        if (candidates.Count == 0)
        {
            return false;
        }

        var root = FindRoot(current);
        if (root == null)
        {
            return false;
        }

        var origin = GetCenter(current, root);
        UIElement? best = null;
        var bestScore = double.MaxValue;

        foreach (var candidate in candidates)
        {
            if (candidate == null ||
                ReferenceEquals(candidate, current) ||
                !candidate.Focusable ||
                !candidate.IsEnabled ||
                !candidate.IsVisible)
            {
                continue;
            }

            var center = GetCenter(candidate, root);
            var vectorX = center.X - origin.X;
            var vectorY = center.Y - origin.Y;

            // Descartar candidatos que no estén en la dirección solicitada
            if (dx < 0 && vectorX >= -1) continue;
            if (dx > 0 && vectorX <= 1) continue;
            if (dy < 0 && vectorY >= -1) continue;
            if (dy > 0 && vectorY <= 1) continue;

            // Distancia en el eje principal + penalización del desvío perpendicular
            var primary = dx != 0 ? Math.Abs(vectorX) : Math.Abs(vectorY);
            var perpendicular = dx != 0 ? Math.Abs(vectorY) : Math.Abs(vectorX);
            var score = primary + perpendicular * 2.5;

            if (score < bestScore)
            {
                bestScore = score;
                best = candidate;
            }
        }

        if (best != null)
        {
            best.Focus();
            (best as FrameworkElement)?.BringIntoView();
            return true;
        }

        return false;
    }

    private static Point GetCenter(UIElement element, Visual root)
    {
        var transform = element.TransformToAncestor(root);
        var topLeft = transform.Transform(new Point(0, 0));
        return new Point(
            topLeft.X + element.RenderSize.Width / 2,
            topLeft.Y + element.RenderSize.Height / 2);
    }

    private static Visual? FindRoot(DependencyObject start)
    {
        var current = start;
        while (VisualTreeHelper.GetParent(current) is DependencyObject parent)
        {
            current = parent;
        }
        return current as Visual;
    }
}
