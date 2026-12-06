namespace GameLauncher.UI.Wpf.Services;

using GameLauncher.Common.Services;
using System;
using System.Windows;
using System.Windows.Media;

/// <summary>
/// Métricas de presentación del monitor activo. El layout se diseña sobre un
/// lienzo de 1920×1080 dentro de un Viewbox, así que el factor
/// <see cref="Scale"/> (unidades de diseño → píxeles físicos) permite decodificar
/// cada imagen exactamente al tamaño con el que se va a pintar: nítida en 4K y
/// sin malgastar memoria en 720p.
///
/// <see cref="Changed"/> se dispara al mover la ventana a otro monitor o al
/// cambiar el escalado de Windows, para que las portadas/hero se recodifiquen.
/// </summary>
public static class DisplayMetrics
{
    public const double DesignWidth = 1920;
    public const double DesignHeight = 1080;
    public const double TileDesignWidth = 200;
    public const double TileDesignHeight = 300;

    /// <summary>Margen extra para el zoom de foco de las cards (×1.06).</summary>
    public const double Overscan = 1.06;

    // Sobreescalado del hero en HomePage.xaml (parallax sin descubrir bordes).
    private const double HeroOverscanX = 1.06;
    private const double HeroOverscanY = 1.08;

    /// <summary>Se dispara cuando cambian resolución/DPI y hay que re-decodificar arte.</summary>
    public static event Action? Changed;

    public static int MonitorPixelWidth { get; private set; } = 1920;
    public static int MonitorPixelHeight { get; private set; } = 1080;

    /// <summary>Píxeles físicos por DIP (1.0 = 100 %, 1.5 = 150 %).</summary>
    public static double DpiScale { get; private set; } = 1.0;

    /// <summary>Píxeles físicos por unidad de diseño del Viewbox.</summary>
    public static double Scale { get; private set; } = 1.0;

    /// <summary>Caja física que ocupa una portada de card (200×300 de diseño).</summary>
    public static double TileBoxWidth => TileDesignWidth * Scale * Overscan;
    public static double TileBoxHeight => TileDesignHeight * Scale * Overscan;

    /// <summary>Caja física que ocupa el hero de fondo (pantalla completa).</summary>
    public static double HeroBoxWidth => MonitorPixelWidth * HeroOverscanX;
    public static double HeroBoxHeight => MonitorPixelHeight * HeroOverscanY;

    /// <summary>Ancho de decodificación de respaldo si no se puede leer la imagen.</summary>
    public static int TileDecodeWidth => Math.Clamp((int)Math.Ceiling(TileBoxWidth), 160, 1200);

    /// <summary>Aplica la geometría del monitor elegido en Ajustes.</summary>
    public static void Apply(MonitorInfo? monitor)
    {
        if (monitor == null)
            return;

        ApplyCore(monitor.Width, monitor.Height, monitor.Scale, monitor.DeviceName, monitor.DpiPercent);
    }

    /// <summary>
    /// Recalcula desde la ventana real (útil tras WM_DPICHANGED). Se difiere al
    /// dispatcher porque WPF actualiza ActualWidth/Height después del evento.
    /// </summary>
    public static void ApplyFromWindow(Window window)
    {
        if (window == null)
            return;

        // Preferir la geometría exacta del monitor (evita desajustes de bordes
        // de la ventana maximizada y conserva el nombre del dispositivo).
        var monitor = MonitorService.GetMonitorForWindow(window);
        if (monitor != null)
        {
            Apply(monitor);
            return;
        }

        var dpi = VisualTreeHelper.GetDpi(window);
        var width = (int)Math.Round(window.ActualWidth * dpi.DpiScaleX);
        var height = (int)Math.Round(window.ActualHeight * dpi.DpiScaleY);

        if (width <= 0 || height <= 0)
            return;

        ApplyCore(width, height, dpi.DpiScaleX, "ventana", (int)Math.Round(dpi.DpiScaleX * 100));
    }

    private static void ApplyCore(int pixelWidth, int pixelHeight, double dpiScale, string device, int dpiPercent)
    {
        var scale = Math.Min(pixelWidth / DesignWidth, pixelHeight / DesignHeight);
        if (scale <= 0)
            return;

        var changed =
            pixelWidth != MonitorPixelWidth ||
            pixelHeight != MonitorPixelHeight ||
            Math.Abs(dpiScale - DpiScale) > 0.001 ||
            Math.Abs(scale - Scale) > 0.001;

        MonitorPixelWidth = pixelWidth;
        MonitorPixelHeight = pixelHeight;
        DpiScale = dpiScale;
        Scale = scale;

        AppLogger.Info(
            $"[Display] {device}: {pixelWidth}×{pixelHeight} @ {dpiPercent}% · " +
            $"escala UI {scale:0.00}× · card {TileBoxWidth:0}×{TileBoxHeight:0} px · " +
            $"hero {HeroBoxWidth:0}×{HeroBoxHeight:0} px");

        if (changed)
            Changed?.Invoke();
    }
}
