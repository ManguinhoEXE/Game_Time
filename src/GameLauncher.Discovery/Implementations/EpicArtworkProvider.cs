namespace GameLauncher.Discovery.Implementations;

using GameLauncher.Common.Services;
using SixImage = SixLabors.ImageSharp.Image;
using SixLabors.ImageSharp.Formats.Png;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

/// <summary>
/// Resuelve el arte de un juego de Epic por orden de calidad:
/// 1) catálogo público de la tienda (portada 1200x1600 / hero 2560x1440),
/// 2) CDN de Epic, 3) ícono del .exe, 4) imágenes en la carpeta del juego,
/// 5) webcache del launcher (por fecha). Los resultados se cachean como PNG
/// en %APPDATA%\GameLauncher\EpicCovers con un sufijo de versión para que
/// mejoras futuras del resolver invaliden el arte antiguo de baja calidad.
/// </summary>
public sealed class EpicArtworkProvider
{
    /// <summary>Subir cuando cambie la lógica de resolución para regenerar caché.</summary>
    private const int CacheVersion = 2;

    private const string StoreContentBase =
        "https://store-content.ak.epicgames.com/api/en-US/content/products/";

    private readonly string _coversPath;

    // HttpClient compartido y reutilizado (evita agotar puertos y handshakes TLS repetidos)
    private static readonly HttpClient SharedHttpClient = CreateSharedHttpClient();

    public EpicArtworkProvider()
    {
        _coversPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "GameLauncher", "EpicCovers");
        Directory.CreateDirectory(_coversPath);
    }

    private static HttpClient CreateSharedHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36");
        client.DefaultRequestHeaders.TryAddWithoutValidation(
            "Accept",
            "application/json,image/avif,image/webp,image/apng,image/*,*/*;q=0.8");
        return client;
    }

    private string CoverOutputPath(EpicManifestRecord record) =>
        Path.Combine(_coversPath, $"{record.AppName}_v{CacheVersion}.png");

    private string HeroOutputPath(EpicManifestRecord record) =>
        Path.Combine(_coversPath, $"{record.AppName}_hero_v{CacheVersion}.png");

    /// <summary>Portada vertical para la card. Cadena vacía si no se consigue.</summary>
    public async Task<string> GetThumbnailAsync(EpicManifestRecord record)
    {
        try
        {
            var outputPath = CoverOutputPath(record);

            if (File.Exists(outputPath))
            {
                AppLogger.Debug($"[EpicArt] Portada en caché: {Path.GetFileName(outputPath)}");
                return ToUri(outputPath);
            }

            var found =
                await TryLoadFromStoreAsync(record, outputPath, hero: false)
                || await TryDownloadFromCdnAsync(record, outputPath)
                || TryExtractExeIcon(record, outputPath)
                || await TryLoadFromGameFolderAsync(record, outputPath)
                || await TryLoadFromCacheByDateAsync(record, outputPath);

            if (found)
                return ToUri(outputPath);

            AppLogger.Info($"[EpicArt] Sin portada para: {record.DisplayName}");
            return "";
        }
        catch (Exception ex)
        {
            AppLogger.Error("[EpicArt] Error buscando portada", ex);
            return "";
        }
    }

    /// <summary>
    /// Arte ancho landscape 16:9 para el hero de fondo, separado de la portada.
    /// Null si no se consigue (la UI usa entonces un gradiente del ThemeColor).
    /// </summary>
    public async Task<string?> GetHeroAsync(EpicManifestRecord record)
    {
        try
        {
            var outputPath = HeroOutputPath(record);

            if (File.Exists(outputPath))
            {
                AppLogger.Debug($"[EpicArt] Hero en caché: {Path.GetFileName(outputPath)}");
                return ToUri(outputPath);
            }

            if (await TryLoadFromStoreAsync(record, outputPath, hero: true))
                return ToUri(outputPath);

            if (await TryDownloadHeroFromCdnAsync(record, outputPath))
                return ToUri(outputPath);

            if (await TryLoadHeroFromCacheAsync(record, outputPath))
                return ToUri(outputPath);
        }
        catch (Exception ex)
        {
            AppLogger.Error("[EpicArt] Error buscando hero", ex);
        }

        return null;
    }

    private static string ToUri(string path) => new Uri(path).AbsoluteUri;

    // ---------- Catálogo público de la tienda de Epic ----------

    /// <summary>
    /// La tienda expone el contenido del producto por slug (p. ej. "rocket-league"),
    /// con arte oficial actual: carátula vertical 1200x1600 y hero 2560x1440.
    /// </summary>
    private async Task<bool> TryLoadFromStoreAsync(EpicManifestRecord record, string outputPath, bool hero)
    {
        foreach (var slug in GetSlugCandidates(record))
        {
            try
            {
                var json = await SharedHttpClient.GetStringAsync(StoreContentBase + Uri.EscapeDataString(slug));
                var imageUrls = ParseStoreImageUrls(json);
                if (imageUrls.Count == 0)
                    continue;

                var candidate = SelectStoreImage(imageUrls, slug, hero);
                if (candidate == null)
                    continue;

                if (await TryDownloadImageAsync(candidate, outputPath, hero))
                {
                    AppLogger.Info(
                        $"[EpicArt] {(hero ? "Hero" : "Portada")} de tienda: {record.DisplayName} ← {slug}");
                    return true;
                }
            }
            catch (HttpRequestException)
            {
                // Slug sin producto en la tienda (404) o red caída: probar el siguiente
            }
            catch (Exception ex)
            {
                AppLogger.Debug($"[EpicArt] Contenido de tienda falló para '{slug}': {ex.Message}");
            }
        }

        return false;
    }

    private static IEnumerable<string> GetSlugCandidates(EpicManifestRecord record)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var fromTitle = Slugify(record.DisplayName);
        if (!string.IsNullOrEmpty(fromTitle) && seen.Add(fromTitle))
            yield return fromTitle;

        var fromApp = Slugify(record.AppName);
        if (!string.IsNullOrEmpty(fromApp) && seen.Add(fromApp))
            yield return fromApp;

        // Algunos productos no usan guiones (p. ej. "R.E.P.O." → "repo")
        var compact = fromTitle.Replace("-", "");
        if (compact.Length > 2 && seen.Add(compact))
            yield return compact;
    }

    private static string Slugify(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "";

        var normalized = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(normalized.Length);
        var lastWasSeparator = false;

        foreach (var c in normalized)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (category == UnicodeCategory.NonSpacingMark)
                continue;

            // Apóstrofos se eliminan sin separador ("Assassin's" → "assassins")
            if (c is '\'' or '\u2019')
                continue;

            if (char.IsLetterOrDigit(c))
            {
                builder.Append(char.ToLowerInvariant(c));
                lastWasSeparator = false;
            }
            else if (!lastWasSeparator)
            {
                builder.Append('-');
                lastWasSeparator = true;
            }
        }

        return builder.ToString().Trim('-');
    }

    private static List<string> ParseStoreImageUrls(string json)
    {
        var urls = new List<string>();

        using var doc = JsonDocument.Parse(json);
        CollectImageUrls(doc.RootElement, urls);

        return urls.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void CollectImageUrls(JsonElement element, List<string> urls)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                    CollectImageUrls(property.Value, urls);
                break;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    CollectImageUrls(item, urls);
                break;

            case JsonValueKind.String:
                var value = element.GetString();
                if (IsImageUrl(value))
                    urls.Add(value!);
                break;
        }
    }

    private static bool IsImageUrl(string? value)
    {
        if (string.IsNullOrEmpty(value) ||
            (!value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
             !value.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            return false;

        var path = value.Split('?')[0];
        return path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
               path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
               path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
               path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase);
    }

    private static string? SelectStoreImage(List<string> urls, string slug, bool hero)
    {
        var compactSlug = slug.Replace("-", "");
        string? best = null;
        var bestScore = int.MinValue;

        foreach (var url in urls)
        {
            var file = Path.GetFileName(url.Split('?')[0]).ToLowerInvariant();
            int score;

            if (hero)
            {
                if (file.Contains("2560x1440")) score = 100;
                else if (file.Contains("3840x2160")) score = 90;
                else if (file.Contains("1920x1080")) score = 60;
                else continue;

                if (file.Contains("logo") || file.Contains("icon")) score -= 60;
            }
            else
            {
                if (file.Contains("1200x1600")) score = 120;
                else if (file.Contains("600x900")) score = 110;
                else if (file.Contains("2560x1440")) score = 40;
                else if (file.Contains("1920x1080")) score = 30;
                else continue;
            }

            // Nombre del producto principal: egs-{slug-compacto}-... Evita DLC.
            if (file.StartsWith($"egs-{compactSlug}-") || file.StartsWith($"egs-{slug}-"))
                score += 60;

            if (file.Contains("dlc") || file.Contains("starterpack") || file.Contains("starter-pack") ||
                file.Contains("soundtrack") || file.Contains("digitalextras") || file.Contains("addon"))
                score -= 80;

            if (score > bestScore)
            {
                bestScore = score;
                best = url;
            }
        }

        return best;
    }

    private async Task<bool> TryDownloadImageAsync(string url, string outputPath, bool hero)
    {
        try
        {
            using var response = await SharedHttpClient.GetAsync(url);
            if (!response.IsSuccessStatusCode)
                return false;

            var bytes = await response.Content.ReadAsByteArrayAsync();
            using var stream = new MemoryStream(bytes);
            using var image = await SixImage.LoadAsync(stream);

            if (hero)
            {
                if (image.Width <= image.Height || image.Width < 1280)
                    return false;
            }
            else if (image.Width < 400 || image.Height < 400)
            {
                return false;
            }

            using var outputStream = File.Create(outputPath);
            await image.SaveAsync(outputStream, new PngEncoder());
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Debug($"[EpicArt] Descarga de arte falló: {ex.Message}");
            return false;
        }
    }

    // ---------- Portada: estrategias antiguas ----------

    private bool TryExtractExeIcon(EpicManifestRecord record, string outputPath)
    {
        try
        {
            if (string.IsNullOrEmpty(record.InstallLocation) || !Directory.Exists(record.InstallLocation))
                return false;

            var exeFiles = Directory.EnumerateFiles(record.InstallLocation, "*.exe", SearchOption.TopDirectoryOnly).ToList();
            if (!exeFiles.Any())
                return false;

            var mainExe = exeFiles
                .OrderByDescending(f =>
                {
                    var name = Path.GetFileNameWithoutExtension(f).ToLower();
                    var gameNamePart = record.DisplayName.Split(' ')[0].ToLower();
                    return name.Contains(gameNamePart) ? 1 : 0;
                })
                .ThenByDescending(f => new FileInfo(f).Length)
                .FirstOrDefault();

            if (string.IsNullOrEmpty(mainExe))
                return false;

            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(mainExe);
            if (icon == null)
                return false;

            using var bmp = icon.ToBitmap();
            using var scaledBmp = new System.Drawing.Bitmap(256, 256);
            using (var g = System.Drawing.Graphics.FromImage(scaledBmp))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                g.DrawImage(bmp, 0, 0, 256, 256);
            }

            scaledBmp.Save(outputPath, System.Drawing.Imaging.ImageFormat.Png);
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Debug($"[EpicArt] Ícono del exe no disponible: {ex.Message}");
            return false;
        }
    }

    private async Task<bool> TryLoadFromGameFolderAsync(EpicManifestRecord record, string outputPath)
    {
        var gameImage = FindImageInGameFolder(record.InstallLocation);
        if (string.IsNullOrEmpty(gameImage))
            return false;

        try
        {
            using var fileStream = File.OpenRead(gameImage);
            using var image = await SixImage.LoadAsync(fileStream);
            using var outputStream = File.Create(outputPath);
            await image.SaveAsync(outputStream, new PngEncoder());
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Debug($"[EpicArt] Imagen de carpeta ilegible: {ex.Message}");
            return false;
        }
    }

    private async Task<bool> TryLoadFromCacheByDateAsync(EpicManifestRecord record, string outputPath)
    {
        if (!record.InstallDate.HasValue || record.InstallDate.Value == DateTime.MinValue)
            return false;

        try
        {
            foreach (var cachePath in EnumerateWebCachePaths())
            {
                var candidates = Directory.GetFiles(cachePath)
                    .Where(f => IsImageBySignature(f))
                    .Select(f => new FileInfo(f))
                    .Where(info =>
                    {
                        var timeDiff = Math.Abs((info.LastWriteTime - record.InstallDate!.Value).TotalDays);
                        return timeDiff <= 7 && info.Length > 500000;
                    })
                    .OrderByDescending(info => info.Length)
                    .ToList();

                if (!candidates.Any())
                    continue;

                using var fileStream = File.OpenRead(candidates[0].FullName);
                using var image = await SixImage.LoadAsync(fileStream);
                using var outputStream = File.Create(outputPath);
                await image.SaveAsync(outputStream, new PngEncoder());
                return true;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Debug($"[EpicArt] Caché por fecha falló: {ex.Message}");
        }

        return false;
    }

    private async Task<bool> TryDownloadFromCdnAsync(EpicManifestRecord record, string outputPath)
    {
        if (string.IsNullOrEmpty(record.CatalogNamespace) || string.IsNullOrEmpty(record.CatalogItemId))
            return false;

        var cdnUrls = new[]
        {
            $"https://cdn1.epicgames.com/offer/{record.CatalogNamespace}/EGS_{record.AppName}_Landscape_2560x1440.jpg",
            $"https://cdn1.epicgames.com/{record.CatalogNamespace}/{record.CatalogItemId}/Thumbnail.jpg",
            $"https://cdn1.epicgames.com/salesEvent/salesEvent/EGS_{record.AppName}_Landscape_2560x1440.jpg"
        };

        foreach (var url in cdnUrls)
        {
            if (await TryDownloadImageAsync(url, outputPath, hero: false))
                return true;
        }

        return false;
    }

    // ---------- Hero: estrategias antiguas ----------

    private async Task<bool> TryDownloadHeroFromCdnAsync(EpicManifestRecord record, string outputPath)
    {
        if (string.IsNullOrEmpty(record.CatalogNamespace))
            return false;

        var cdnUrls = new[]
        {
            $"https://cdn1.epicgames.com/offer/{record.CatalogNamespace}/EGS_{record.AppName}_Landscape_2560x1440.jpg",
            $"https://cdn1.epicgames.com/salesEvent/salesEvent/EGS_{record.AppName}_Landscape_2560x1440.jpg",
            $"https://cdn1.epicgames.com/{record.CatalogNamespace}/{record.CatalogItemId}/Landscape_2560x1440.jpg"
        };

        foreach (var url in cdnUrls)
        {
            if (await TryDownloadImageAsync(url, outputPath, hero: true))
                return true;
        }

        return false;
    }

    private async Task<bool> TryLoadHeroFromCacheAsync(EpicManifestRecord record, string outputPath)
    {
        try
        {
            foreach (var cachePath in EnumerateWebCachePaths())
            {
                var candidates = Directory.GetFiles(cachePath)
                    .Where(f => IsImageBySignature(f))
                    .Select(f => new FileInfo(f))
                    .Where(info => info.Length > 500000)
                    .OrderByDescending(info => info.Length)
                    .Take(20)
                    .ToList();

                foreach (var candidate in candidates)
                {
                    try
                    {
                        using var fs = File.OpenRead(candidate.FullName);
                        using var probe = SixImage.Load(fs);
                        if (probe.Width > probe.Height && probe.Width >= 1280)
                        {
                            fs.Position = 0;
                            using var finalImage = await SixImage.LoadAsync(fs);
                            using var outputStream = File.Create(outputPath);
                            await finalImage.SaveAsync(outputStream, new PngEncoder());
                            return true;
                        }
                    }
                    catch { }
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Debug($"[EpicArt] Hero desde caché falló: {ex.Message}");
        }

        return false;
    }

    // ---------- Utilidades de caché/imágenes ----------

    private IEnumerable<string> EnumerateWebCachePaths()
    {
        var epicSavedPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EpicGamesLauncher", "Saved"
        );

        if (!Directory.Exists(epicSavedPath))
            yield break;

        var webcacheDirs = Directory.GetDirectories(epicSavedPath, "webcache_*")
            .OrderByDescending(d => new DirectoryInfo(d).LastWriteTime);

        foreach (var webcacheDir in webcacheDirs)
        {
            var cachePath = Path.Combine(webcacheDir, "Cache");
            if (Directory.Exists(cachePath))
                yield return cachePath;
        }
    }

    private static string? FindImageInGameFolder(string? installLocation)
    {
        try
        {
            if (string.IsNullOrEmpty(installLocation) || !Directory.Exists(installLocation))
                return null;

            var patterns = new[]
            {
                "*cover*.jpg", "*cover*.png",
                "*poster*.jpg", "*poster*.png",
                "*thumbnail*.jpg", "*thumbnail*.png",
                "*image*.jpg", "*image*.png",
                "*icon*.jpg", "*icon*.png"
            };

            foreach (var pattern in patterns)
            {
                var file = Directory.EnumerateFiles(installLocation, pattern, SearchOption.AllDirectories)
                    .Select(f => new FileInfo(f))
                    .Where(info => info.Length > 50000)
                    .OrderByDescending(info => info.Length)
                    .FirstOrDefault();

                if (file != null)
                    return file.FullName;
            }

            var allImages = Directory.EnumerateFiles(installLocation, "*.*", SearchOption.AllDirectories)
                .Select(f => new FileInfo(f))
                .Where(info =>
                {
                    var ext = Path.GetExtension(info.Name).ToLower();
                    return (ext == ".jpg" || ext == ".jpeg" || ext == ".png") && info.Length > 100000;
                })
                .OrderByDescending(info => info.Length)
                .Take(5)
                .ToList();

            return allImages.FirstOrDefault()?.FullName;
        }
        catch (Exception ex)
        {
            AppLogger.Debug($"[EpicArt] Búsqueda en carpeta falló: {ex.Message}");
            return null;
        }
    }

    private static bool IsImageBySignature(string filePath)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (fs.Length < 4)
                return false;

            var header = new byte[12];
            fs.Read(header, 0, 12);

            if (header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47)
                return true; // PNG

            if (header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
                return true; // JPEG

            if (header[0] == 0x52 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x46 &&
                header[8] == 0x57 && header[9] == 0x45 && header[10] == 0x42 && header[11] == 0x50)
                return true; // WEBP

            return false;
        }
        catch
        {
            return false;
        }
    }
}
