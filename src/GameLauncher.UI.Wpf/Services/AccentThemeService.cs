using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace GameLauncher.UI.Wpf.Services;

/// <summary>
/// Personalización del color de acento estilo consola (temas de PS5/Switch).
/// Sustituye en caliente las entradas de la paleta de acento en los recursos
/// de aplicación. Las vistas consumen estas claves con DynamicResource, por lo
/// que el cambio es inmediato sin reiniciar ni recargar páginas.
/// </summary>
public static class AccentThemeService
{
    public const string DefaultAccentHex = "#3D8BFF";

    /// <summary>Paleta lista para elegir en Ajustes.</summary>
    public static readonly string[] PresetHexes =
    {
        "#3D8BFF", // azul eléctrico (por defecto)
        "#8B5CFF", // violeta
        "#2FD67E", // verde
        "#FF9F43", // naranja
        "#FF5C5C", // rojo coral
        "#FF6B9D"  // rosa
    };

    public static bool IsValid(string? hex) => TryParse(hex, out _);

    public static void Apply(string? hex)
    {
        if (!TryParse(hex, out var accent))
        {
            return;
        }

        var resources = Application.Current?.Resources;
        if (resources == null)
        {
            return;
        }

        var overlay = Color.FromArgb(0x59, accent.R, accent.G, accent.B);
        var soft = DeriveSoftTone(accent);
        var secondary = DeriveSecondary(accent);

        Replace(resources, "Color.Accent", accent);
        Replace(resources, "Color.AccentOverlay", overlay);
        Replace(resources, "Color.AccentSoft", soft);
        Replace(resources, "Color.AccentSecondary", secondary);

        ReplaceFrozen(resources, "Brush.Accent", new SolidColorBrush(accent));
        ReplaceFrozen(resources, "Brush.AccentOverlay", new SolidColorBrush(overlay));
        ReplaceFrozen(resources, "Brush.AccentSoft", new SolidColorBrush(soft));
        ReplaceFrozen(resources, "Brush.AccentSecondary", new SolidColorBrush(secondary));

        var gradient = new LinearGradientBrush(accent, secondary, 45.0);
        gradient.Freeze();
        if (resources.Contains("Brush.AccentGradient"))
        {
            resources["Brush.AccentGradient"] = gradient;
        }

        var shadow = new DropShadowEffect
        {
            BlurRadius = 28,
            ShadowDepth = 0,
            Opacity = 0.55,
            Color = accent
        };
        shadow.Freeze();
        if (resources.Contains("Shadow.Accent"))
        {
            resources["Shadow.Accent"] = shadow;
        }
    }

    private static void Replace(ResourceDictionary resources, string key, object value)
    {
        if (resources.Contains(key))
        {
            resources[key] = value;
        }
    }

    private static void ReplaceFrozen(ResourceDictionary resources, string key, SolidColorBrush brush)
    {
        if (resources.Contains(key))
        {
            brush.Freeze();
            resources[key] = brush;
        }
    }

    /// <summary>Tono oscuro derivado (equivalente al #1E3A5F del azul por defecto).</summary>
    private static Color DeriveSoftTone(Color accent)
    {
        return Color.FromRgb(
            (byte)(accent.R * 0.34 + 8),
            (byte)(accent.G * 0.32 + 12),
            (byte)(accent.B * 0.30 + 16));
    }

    /// <summary>Variante complementaria desplazando el matiz ~40°.</summary>
    private static Color DeriveSecondary(Color accent)
    {
        ConvertRgbToHsv(accent, out var h, out var s, out var v);
        h = (h + 40.0) % 360.0;
        return ConvertHsvToRgb(h, s, v);
    }

    private static bool TryParse(string? hex, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(hex))
        {
            return false;
        }

        try
        {
            var parsed = (Color)ColorConverter.ConvertFromString(hex.Trim())!;
            color = Color.FromRgb(parsed.R, parsed.G, parsed.B);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static void ConvertRgbToHsv(Color c, out double h, out double s, out double v)
    {
        var r = c.R / 255.0;
        var g = c.G / 255.0;
        var b = c.B / 255.0;

        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;

        h = 0;
        if (delta > 0)
        {
            if (max == r) h = 60.0 * (((g - b) / delta) % 6);
            else if (max == g) h = 60.0 * ((b - r) / delta + 2);
            else h = 60.0 * ((r - g) / delta + 4);
        }
        if (h < 0) h += 360.0;

        s = max <= 0 ? 0 : delta / max;
        v = max;
    }

    private static Color ConvertHsvToRgb(double h, double s, double v)
    {
        var c = v * s;
        var x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
        var m = v - c;

        var (r, g, b) = (h % 360) switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };

        return Color.FromRgb(
            (byte)Math.Round((r + m) * 255),
            (byte)Math.Round((g + m) * 255),
            (byte)Math.Round((b + m) * 255));
    }
}
