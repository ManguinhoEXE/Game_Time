using GameLauncher.Common.Contracts;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace GameLauncher.UI.Wpf.Services;

/// <summary>
/// Paleta y formas de las teclas del mando para la guía de botones.
/// Centraliza el color por plataforma (Xbox, PlayStation, Nintendo) y la
/// creación de los "keycaps", de modo que la barra inferior y los diálogos
/// muestren exactamente el mismo lenguaje visual.
/// </summary>
public static class ControllerVisuals
{
    private static readonly Color Accent = Color.FromRgb(0x3D, 0x8B, 0xFF);
    private static readonly Color AccentSecondary = Color.FromRgb(0x8B, 0x5C, 0xFF);

    private static readonly Color XboxGreen = Color.FromRgb(0x2F, 0xD6, 0x7E);
    private static readonly Color XboxRed = Color.FromRgb(0xFF, 0x5C, 0x5C);
    private static readonly Color XboxBlue = Color.FromRgb(0x3D, 0x8B, 0xFF);
    private static readonly Color XboxYellow = Color.FromRgb(0xFF, 0xC2, 0x4B);

    private static readonly Color PlayStationBlue = Color.FromRgb(0x3D, 0x8B, 0xFF);
    private static readonly Color PlayStationRed = Color.FromRgb(0xFF, 0x5C, 0x5C);
    private static readonly Color PlayStationPink = Color.FromRgb(0xFF, 0x6F, 0xB5);
    private static readonly Color PlayStationGreen = Color.FromRgb(0x2F, 0xD6, 0x7E);

    private static readonly Color NintendoNeutral = Color.FromRgb(0x3A, 0x43, 0x56);

    /// <summary>Color neutro para teclas sin identidad de plataforma (LB/RB, D-pad).</summary>
    public static Color NeutralKey => NintendoNeutral;

    /// <summary>Color de la tecla física (no del glifo) según plataforma.</summary>
    public static Color GetFaceColor(GamepadButton button, ControllerType type) => (button, type) switch
    {
        (GamepadButton.A, ControllerType.Xbox) => XboxGreen,
        (GamepadButton.B, ControllerType.Xbox) => XboxRed,
        (GamepadButton.X, ControllerType.Xbox) => XboxBlue,
        (GamepadButton.Y, ControllerType.Xbox) => XboxYellow,

        // PlayStation: ✖ azul, ○ rojo, □ rosa, △ verde.
        (GamepadButton.A, ControllerType.PlayStation) => PlayStationBlue,
        (GamepadButton.B, ControllerType.PlayStation) => PlayStationRed,
        (GamepadButton.X, ControllerType.PlayStation) => PlayStationPink,
        (GamepadButton.Y, ControllerType.PlayStation) => PlayStationGreen,

        // Switch Pro: botones gris neutro con letra blanca.
        (_, ControllerType.Nintendo) => NintendoNeutral,

        (GamepadButton.A, _) => Accent,
        (GamepadButton.B, _) => AccentSecondary,
        _ => NintendoNeutral
    };

    /// <summary>Glifo y color del botón guía/central según la plataforma.</summary>
    public static (string Glyph, Color Color) GetGuide(ControllerType type) => type switch
    {
        ControllerType.Xbox => ("X", Color.FromRgb(0x10, 0x7C, 0x10)),
        ControllerType.PlayStation => ("PS", Color.FromRgb(0x00, 0x70, 0xD1)),
        ControllerType.Nintendo => ("\u2302", Color.FromRgb(0xE6, 0x00, 0x12)), // ⌂
        _ => ("\u2630", Accent) // ☰
    };

    /// <summary>Degradado del keycap: luz arriba, color base y sombra abajo.</summary>
    public static Brush CreateKeycapBrush(Color color)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.15, 0),
            EndPoint = new Point(0.85, 1)
        };
        brush.GradientStops.Add(new GradientStop(Lighten(color, 0.42), 0));
        brush.GradientStops.Add(new GradientStop(color, 0.55));
        brush.GradientStops.Add(new GradientStop(Darken(color, 0.18), 1));
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// Pinta un keycap con su degradado y un glow propio (no congelado) para
    /// poder animarlo al pulsar el botón.
    /// </summary>
    public static void PaintKeycap(Border keycap, Color color)
    {
        keycap.Background = CreateKeycapBrush(color);
        keycap.Effect = new DropShadowEffect
        {
            BlurRadius = 16,
            ShadowDepth = 2,
            Direction = 270,
            Opacity = 0.45,
            Color = Darken(color, 0.2)
        };
    }

    public static void PaintFaceKeycap(Border keycap, GamepadButton button, ControllerType type)
        => PaintKeycap(keycap, GetFaceColor(button, type));

    public static void PaintGuideKeycap(Border keycap, ControllerType type)
        => PaintKeycap(keycap, GetGuide(type).Color);

    public static Color Lighten(Color color, double amount) => Color.FromRgb(
        (byte)(color.R + (255 - color.R) * amount),
        (byte)(color.G + (255 - color.G) * amount),
        (byte)(color.B + (255 - color.B) * amount));

    public static Color Darken(Color color, double amount) => Color.FromRgb(
        (byte)(color.R * (1 - amount)),
        (byte)(color.G * (1 - amount)),
        (byte)(color.B * (1 - amount)));
}
