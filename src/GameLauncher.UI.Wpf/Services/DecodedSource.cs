using GameLauncher.Discovery.Implementations;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;

namespace GameLauncher.UI.Wpf.Services;

/// <summary>
/// Propiedad adjunta para cargar imágenes decodificadas al tamaño de uso real.
/// Evita que WPF decodifique portadas completas (800×1200+ px) para pintarlas
/// en tiles de 190 px: reduce memoria GPU/RAM drásticamente con bibliotecas grandes.
///
/// Además resuelve imágenes REMOTAS (http/https): se descargan UNA vez a
/// %APPDATA%\GameLauncher\Covers y desde entonces se decodifican desde disco
/// (arranques posteriores instantáneos y sin depender de la red).
///
/// Uso:
///   <Image services:DecodedSource.Path="{Binding ThumbnailPath}"
///          Source="{Binding RelativeSource={RelativeSource Self}, Path=(services:DecodedSource.Image)}" />
///
/// NOTA: el binding de Source DEBE usar RelativeSource Self. Un {Binding} plano
/// resolvería la ruta contra el DataContext (GameMetadata, no es DependencyObject)
/// y fallaría silenciosamente dejando Source en null (cards sin portada).
/// </summary>
public static class DecodedSource
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(8)
    };

    private static readonly string CacheDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "GameLauncher", "Covers");

    // Elementos con imagen cargada: al cambiar de monitor/DPI se recodifican
    // al nuevo tamaño físico (si no, quedarían borrosos al mover la ventana).
    private static readonly List<WeakReference<DependencyObject>> Tracked = new();
    private static readonly Dictionary<string, (int Width, int Height)> SizeCache =
        new(StringComparer.OrdinalIgnoreCase);

    static DecodedSource()
    {
        DisplayMetrics.Changed += ReloadTracked;
    }

    public static readonly DependencyProperty PathProperty =
        DependencyProperty.RegisterAttached(
            "Path",
            typeof(string),
            typeof(DecodedSource),
            new PropertyMetadata(null, OnPathChanged));

    private static readonly DependencyPropertyKey ImagePropertyKey =
        DependencyProperty.RegisterAttachedReadOnly(
            "Image",
            typeof(BitmapSource),
            typeof(DecodedSource),
            new PropertyMetadata(null));

    public static readonly DependencyProperty ImageProperty = ImagePropertyKey.DependencyProperty;

    public static string GetPath(DependencyObject obj) => (string)obj.GetValue(PathProperty);
    public static void SetPath(DependencyObject obj, string value) => obj.SetValue(PathProperty, value);

    public static BitmapSource GetImage(DependencyObject obj) => (BitmapSource)obj.GetValue(ImageProperty);
    private static void SetImage(DependencyObject obj, BitmapSource value) => obj.SetValue(ImagePropertyKey, value);

    /// <summary>
    /// Resuelve una ruta (local o URL remota) a un archivo LOCAL decodificable.
    /// Las URL se descargan a la caché si aún no están. Si una URL heredada de Steam
    /// devuelve 404 (juegos recientes con rutas hash SHA-1) o no hay red, resuelve la
    /// ruta hash actual o recurre directamente al archivo local de appcache\librarycache.
    /// </summary>
    internal static async Task<string?> ResolveLocalPathAsync(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        // Soporte para rutas con respaldo separado por '|' (p. ej. header HD | cápsula hash de búsqueda)
        if (path.Contains('|'))
        {
            foreach (var part in path.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var resolved = await ResolveSinglePathAsync(part).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(resolved))
                    return resolved;
            }
            return null;
        }

        return await ResolveSinglePathAsync(path).ConfigureAwait(false);
    }

    private static async Task<string?> ResolveSinglePathAsync(string path)
    {
        if (!IsRemote(path))
            return File.Exists(path) ? path : null;

        foreach (var candidate in GetCandidates(path))
        {
            try
            {
                return await DownloadToCacheAsync(candidate).ConfigureAwait(false);
            }
            catch
            {
                // Variante 2x inexistente o URL antigua: probar siguiente candidato
            }
        }

        // Respaldo para Steam: si una URL heredada dio 404 (p. ej. caché SQLite previa)
        // o no hay conexión, intentar la ruta hash actual y finalmente el archivo local de Steam.
        if (SteamArtworkResolver.TryExtractSteamAppAsset(path, out var appId, out var isHero))
        {
            var resolvedSteamUrl = isHero
                ? SteamArtworkResolver.ResolveHero(appId)
                : SteamArtworkResolver.ResolveCover(appId);

            if (!string.Equals(resolvedSteamUrl, path, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var candidate in GetCandidates(resolvedSteamUrl))
                {
                    try
                    {
                        return await DownloadToCacheAsync(candidate).ConfigureAwait(false);
                    }
                    catch
                    {
                        // Si no hay red o no existe _2x, continuar al siguiente respaldo
                    }
                }
            }

            var localSteamCache = SteamArtworkResolver.TryFindLocalCacheFile(appId, isHero);
            if (!string.IsNullOrWhiteSpace(localSteamCache) && File.Exists(localSteamCache))
                return localSteamCache;
        }

        return null;
    }

    /// <summary>
    /// Variantes a probar cuando la principal no existe. Steam entrega los
    /// assets con sufijo "_2x" para resoluciones altas y sin sufijo como 1x.
    /// </summary>
    private static IEnumerable<string> GetCandidates(string url)
    {
        yield return url;

        const string suffix2xJpg = "_2x.jpg";
        if (url.EndsWith(suffix2xJpg, StringComparison.OrdinalIgnoreCase))
        {
            yield return string.Concat(url.AsSpan(0, url.Length - suffix2xJpg.Length), ".jpg");
            yield break;
        }

        const string suffix2xPng = "_2x.png";
        if (url.EndsWith(suffix2xPng, StringComparison.OrdinalIgnoreCase))
            yield return string.Concat(url.AsSpan(0, url.Length - suffix2xPng.Length), ".png");
    }

    private static bool IsRemote(string path) =>
        path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static async Task<string> DownloadToCacheAsync(string url)
    {
        Directory.CreateDirectory(CacheDir);
        var hash = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(url)));
        var local = Path.Combine(CacheDir, hash + ".img");

        if (File.Exists(local) && new FileInfo(local).Length > 0)
            return local;

        var bytes = await Http.GetByteArrayAsync(url).ConfigureAwait(false);
        await File.WriteAllBytesAsync(local, bytes).ConfigureAwait(false);
        return local;
    }

    private static void OnPathChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var path = e.NewValue as string;

        // Sin cambios efectivos: evitar recargar la misma imagen
        if (string.Equals(path, e.OldValue as string, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            SetImage(d, null!);
            return;
        }

        Register(d);
        _ = LoadAsync(d, path);
    }

    private static Task LoadAsync(DependencyObject d, string path)
    {
        if (IsRemote(path) || path.Contains('|'))
            return LoadRemoteAsync(d, path);

        SetImage(d, DecodeTile(path)!);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Devuelve el ancho de decodificación para que una imagen cubra la caja
    /// física indicada (UniformToFill) sin reescalarla por encima de su tamaño
    /// nativo. 0 si no se pudo leer la imagen.
    /// </summary>
    public static int DecodeWidthForBox(string path, double boxWidth, double boxHeight)
    {
        var (naturalWidth, naturalHeight) = GetPixelSize(path);
        if (naturalWidth <= 0 || naturalHeight <= 0 || boxWidth <= 0 || boxHeight <= 0)
            return 0;

        var scale = Math.Min(
            1.0,
            Math.Max(boxWidth / naturalWidth, boxHeight / naturalHeight));

        return Math.Max(1, (int)Math.Round(naturalWidth * scale));
    }

    private static (int Width, int Height) GetPixelSize(string path)
    {
        lock (SizeCache)
        {
            if (SizeCache.TryGetValue(path, out var cached))
                return cached;
        }

        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var decoder = BitmapDecoder.Create(
                stream,
                BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.None);

            var frame = decoder.Frames[0];
            var size = (frame.PixelWidth, frame.PixelHeight);

            lock (SizeCache)
            {
                SizeCache[path] = size;
            }

            return size;
        }
        catch
        {
            return (0, 0);
        }
    }

    private static BitmapSource? DecodeTile(string path)
    {
        var width = DecodeWidthForBox(path, DisplayMetrics.TileBoxWidth, DisplayMetrics.TileBoxHeight);
        return DecodeLocal(path, width > 0 ? width : DisplayMetrics.TileDecodeWidth);
    }

    private static void Register(DependencyObject d)
    {
        lock (Tracked)
        {
            foreach (var reference in Tracked)
            {
                if (reference.TryGetTarget(out var target) && ReferenceEquals(target, d))
                    return;
            }

            Tracked.Add(new WeakReference<DependencyObject>(d));
        }
    }

    private static void ReloadTracked()
    {
        var app = Application.Current;
        if (app == null)
            return;

        app.Dispatcher.BeginInvoke(new Action(() =>
        {
            var alive = new List<DependencyObject>();

            lock (Tracked)
            {
                for (var i = Tracked.Count - 1; i >= 0; i--)
                {
                    if (Tracked[i].TryGetTarget(out var target))
                        alive.Add(target);
                    else
                        Tracked.RemoveAt(i);
                }
            }

            foreach (var target in alive)
            {
                var path = GetPath(target);
                if (!string.IsNullOrWhiteSpace(path))
                    _ = LoadAsync(target, path);
            }
        }));
    }

    private static async Task LoadRemoteAsync(DependencyObject d, string url)
    {
        try
        {
            // ConfigureAwait(true): el elemento d vive en el hilo de UI y GetPath/
            // SetImage deben ejecutarse ahí; con false lanzaría InvalidOperationException.
            // ResolveLocalPathAsync incluye el fallback 2x → 1x de Steam.
            var local = await ResolveLocalPathAsync(url).ConfigureAwait(true);

            // Guardia anti-carrera: el tile pudo reciclarse con otro juego mientras descargábamos
            if (!string.Equals(GetPath(d), url, StringComparison.OrdinalIgnoreCase))
                return;

            if (local == null)
                return;

            var bitmap = DecodeTile(local);
            if (bitmap != null && string.Equals(GetPath(d), url, StringComparison.OrdinalIgnoreCase))
            {
                SetImage(d, bitmap);
                GameLauncher.Common.Services.AppLogger.Info(
                    $"[DecodedSource] Portada asignada: {url} ({bitmap.PixelWidth}x{bitmap.PixelHeight})");
            }
        }
        catch (Exception ex)
        {
            // Sin red o CDN caído: el tile queda con su color temático de fondo
            GameLauncher.Common.Services.AppLogger.Error($"[DecodedSource] Falta portada remota: {url}", ex);
        }
    }

    private static BitmapSource? DecodeLocal(string path, int decodeWidth)
    {
        try
        {
            if (!File.Exists(path))
                return null;

            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(path, UriKind.Absolute);
            bitmap.DecodePixelWidth = decodeWidth;
            bitmap.EndInit();
            bitmap.Freeze(); // inmutable y compartible entre hilos
            return bitmap;
        }
        catch
        {
            // Ruta inválida o archivo bloqueado: dejar sin arte
            return null;
        }
    }
}
