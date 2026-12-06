using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace GameLauncher.UI.Wpf.Services;

/// <summary>
/// Capa de vida ambiental estilo consola moderna (PS5/Switch): partículas suaves
/// flotando hacia arriba + manchas de aurora en deriva lenta sobre el hero.
///
/// Presupuesto de rendimiento acotado:
///  - Un solo bucle (CompositionTarget.Rendering) con delta time acotado.
///  - Elementos congelables y sin BlurEffect (las auroras usan caída radial).
///  - Se detiene automáticamente si la página no es visible o se desactiva.
/// </summary>
public sealed class AmbientMotionService
{
    /// <summary>Interruptor global (respeta futura opción "reducir movimiento").</summary>
    public static bool EnableMotion { get; set; } = true;

    /// <summary>Manchas de aurora grandes: apáguelas si se leen como velo de color
    /// sobre el hero; las partículas ("estrellas") son independientes.</summary>
    public static bool ShowAurora { get; set; } = true;

    private const int ParticleCount = 36;
    private const int BlobCount = 3;

    private readonly Canvas _host;
    private readonly Random _random = new();

    private readonly List<(Ellipse Shape, double X, double Y, double Vy, double Amplitude, double Phase)> _particles = new();
    private readonly List<(Ellipse Shape, double BaseX, double BaseY, double RadiusX, double RadiusY, double Speed, double Phase)> _blobs = new();
    private readonly Color _tint;

    private TimeSpan _lastTime;
    private bool _sceneBuilt;
    private bool _running;
    private double _elapsedSeconds;

    public AmbientMotionService(Canvas host, Color tint)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _tint = tint;
    }

    public void Start()
    {
        if (_running)
        {
            return;
        }

        _running = true;
        _lastTime = TimeSpan.Zero;
        CompositionTarget.Rendering += OnRendering;
    }

    public void Stop()
    {
        if (!_running)
        {
            return;
        }

        _running = false;
        CompositionTarget.Rendering -= OnRendering;
        ClearScene();
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (!_running || !EnableMotion || _host.Visibility != Visibility.Visible)
        {
            return;
        }

        var renderingArgs = (RenderingEventArgs)e;
        var currentTime = renderingArgs.RenderingTime;
        var deltaTimeMs = (currentTime - _lastTime).TotalMilliseconds;
        _lastTime = currentTime;

        // Delta acotado: tras pausas (p.ej. juego lanzado) evita saltos gigantes
        if (deltaTimeMs <= 0 || deltaTimeMs > 60)
        {
            return;
        }

        if (!_sceneBuilt && _host.ActualWidth > 0 && _host.ActualHeight > 0)
        {
            BuildScene(_host.ActualWidth, _host.ActualHeight);
        }

        if (!_sceneBuilt)
        {
            return;
        }

        var dtSeconds = deltaTimeMs / 1000.0;
        _elapsedSeconds += dtSeconds;
        var width = _host.ActualWidth;
        var height = _host.ActualHeight;

        foreach (var particle in _particles)
        {
            var newY = particle.Y - particle.Vy * dtSeconds;
            if (newY < -12)
            {
                newY = height + 12;
            }

            var swayX = particle.X + Math.Sin(_elapsedSeconds * 0.9 + particle.Phase) * particle.Amplitude;
            particle.Shape.SetValue(Canvas.LeftProperty, swayX);
            particle.Shape.SetValue(Canvas.TopProperty, newY);
            particle.Shape.Opacity = 0.18 + 0.22 * (0.5 + 0.5 * Math.Sin(_elapsedSeconds * 1.4 + particle.Phase * 1.7));
        }

        for (var i = 0; i < _blobs.Count; i++)
        {
            var blob = _blobs[i];
            var t = _elapsedSeconds * blob.Speed + blob.Phase;
            var x = blob.BaseX + Math.Sin(t) * blob.RadiusX;
            var y = blob.BaseY + Math.Cos(t * 0.73 + i) * blob.RadiusY;

            blob.Shape.SetValue(Canvas.LeftProperty, x - blob.Shape.Width / 2);
            blob.Shape.SetValue(Canvas.TopProperty, y - blob.Shape.Height / 2);
        }
    }

    private void BuildScene(double width, double height)
    {
        _host.Children.Clear();
        _particles.Clear();
        _blobs.Clear();

        // ── Auroras: manchas radiales grandes sin BlurEffect (caída a transparente) ──
        if (ShowAurora)
        {
            for (var i = 0; i < BlobCount; i++)
            {
                var size = 520 + i * 190;
                var brush = new RadialGradientBrush(new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(0x2E, _tint.R, _tint.G, _tint.B), 0),
                    new GradientStop(Color.FromArgb(0x14, _tint.R, _tint.G, _tint.B), 0.55),
                    new GradientStop(Color.FromArgb(0x00, _tint.R, _tint.G, _tint.B), 1)
                });
                brush.Freeze();

                var blob = new Ellipse
                {
                    Width = size,
                    Height = size,
                    Fill = brush,
                    IsHitTestVisible = false
                };

                Panel.SetZIndex(blob, i);

                _host.Children.Add(blob);
                _blobs.Add((
                    blob,
                    width * (0.22 + 0.28 * i),
                    height * (0.35 + 0.18 * i),
                    width * 0.08,
                    height * 0.06,
                    0.05 + 0.02 * i,
                    i * 2.1));
            }
        }

        // ── Partículas ascendentes ──
        for (var i = 0; i < ParticleCount; i++)
        {
            var radius = 1.4 + _random.NextDouble() * 2.6;
            var particleBrush = new SolidColorBrush(Color.FromArgb(
                (byte)(90 + _random.Next(70)),
                (byte)Math.Min(255, _tint.R + 80),
                (byte)Math.Min(255, _tint.G + 90),
                255));
            particleBrush.Freeze();

            var dot = new Ellipse
            {
                Width = radius * 2,
                Height = radius * 2,
                Fill = particleBrush,
                IsHitTestVisible = false
            };

            _host.Children.Add(dot);

            var x = _random.NextDouble() * width;
            var y = _random.NextDouble() * height;
            dot.SetValue(Canvas.LeftProperty, x);
            dot.SetValue(Canvas.TopProperty, y);

            _particles.Add((
                dot,
                x,
                y,
                8 + _random.NextDouble() * 22,          // velocidad vertical px/s
                6 + _random.NextDouble() * 18,           // amplitud del balanceo
                _random.NextDouble() * Math.PI * 2));    // fase
        }

        _sceneBuilt = true;
    }

    private void ClearScene()
    {
        _host.Children.Clear();
        _particles.Clear();
        _blobs.Clear();
        _sceneBuilt = false;
    }
}
