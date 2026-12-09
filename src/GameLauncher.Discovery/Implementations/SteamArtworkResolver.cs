namespace GameLauncher.Discovery.Implementations;

using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

/// <summary>
/// Resuelve el arte (portada vertical y hero panorámico) de juegos de Steam.
/// Soporta tanto el CDN clásico (/steam/apps/{appid}/library_600x900_2x.jpg) como
/// el nuevo formato con hash SHA-1 (store_item_assets/steam/apps/{appid}/{sha1}/library_capsule_2x.jpg)
/// leyendo la estructura que el propio cliente de Steam mantiene en appcache\librarycache\{appid},
/// además de ofrecer fallback directo a los archivos locales si no hay red.
/// </summary>
public static class SteamArtworkResolver
{
    private const string LegacyCdnBase = "https://cdn.cloudflare.steamstatic.com/steam/apps";
    private const string HashedStoreCdnBase = "https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps";

    private static readonly Regex SteamAppUrlRegex = new(
        @"/steam/apps/(?<appid>\d+)/",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string? FindSteamDirectory()
    {
        var defaultDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Steam");

        if (Directory.Exists(defaultDir))
            return defaultDir;

        try
        {
            using var hkcu = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var steamPath = hkcu?.GetValue("SteamPath") as string;
            if (!string.IsNullOrWhiteSpace(steamPath))
            {
                var normalized = steamPath.Replace('/', '\\').TrimEnd('\\');
                if (Directory.Exists(normalized))
                    return normalized;
            }
        }
        catch { }

        try
        {
            using var hklm = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam");
            var installPath = hklm?.GetValue("InstallPath") as string;
            if (!string.IsNullOrWhiteSpace(installPath))
            {
                var normalized = installPath.Replace('/', '\\').TrimEnd('\\');
                if (Directory.Exists(normalized))
                    return normalized;
            }
        }
        catch { }

        return null;
    }

    public static string ResolveCover(string appId, string? steamDir = null)
    {
        var cacheDir = GetAppLibraryCacheDir(appId, steamDir);
        if (cacheDir != null && Directory.Exists(cacheDir))
        {
            // 1. Buscar cápsula vertical en subcarpetas SHA-1 (formato nuevo de Steam, ej. ROB RUN)
            var hashedCover = FindHashedAsset(cacheDir, isHero: false, includeHeaderFallback: false);
            if (hashedCover != null)
                return BuildHashedStoreUrl(appId, hashedCover.Value.Sha1, hashedCover.Value.FileName);

            // 2. Si existe portada vertical plana en raíz, el CDN clásico sigue activo para este AppID
            if (FindFlatFiles(cacheDir, "library_600x900", "library_capsule").Any())
                return $"{LegacyCdnBase}/{appId}/library_600x900_2x.jpg";

            // 3. Último recurso en formato nuevo si el juego solo publicó library_header
            var hashedHeader = FindHashedAsset(cacheDir, isHero: false, includeHeaderFallback: true);
            if (hashedHeader != null)
                return BuildHashedStoreUrl(appId, hashedHeader.Value.Sha1, hashedHeader.Value.FileName);
        }

        return $"{LegacyCdnBase}/{appId}/library_600x900_2x.jpg";
    }

    public static string ResolveHero(string appId, string? steamDir = null)
    {
        var cacheDir = GetAppLibraryCacheDir(appId, steamDir);
        if (cacheDir != null && Directory.Exists(cacheDir))
        {
            var hashedHero = FindHashedAsset(cacheDir, isHero: true, includeHeaderFallback: false);
            if (hashedHero != null)
                return BuildHashedStoreUrl(appId, hashedHero.Value.Sha1, hashedHero.Value.FileName);
        }

        return $"{LegacyCdnBase}/{appId}/library_hero_2x.jpg";
    }

    /// <summary>
    /// Devuelve la ruta de imagen ya descargada por Steam en appcache\librarycache\{appid}
    /// para usarla como respaldo local inmediato cuando falla la red o una URL heredada da 404.
    /// </summary>
    public static string? TryFindLocalCacheFile(string appId, bool isHero, string? steamDir = null)
    {
        var cacheDir = GetAppLibraryCacheDir(appId, steamDir);
        if (cacheDir == null || !Directory.Exists(cacheDir))
            return null;

        if (isHero)
        {
            var hashed = FindHashedAsset(cacheDir, isHero: true, includeHeaderFallback: false);
            if (hashed != null)
                return hashed.Value.FullPath;

            return FindFlatFiles(cacheDir, "library_hero").FirstOrDefault();
        }

        var hashedCover = FindHashedAsset(cacheDir, isHero: false, includeHeaderFallback: true);
        if (hashedCover != null)
            return hashedCover.Value.FullPath;

        return FindFlatFiles(cacheDir, "library_600x900", "library_capsule", "library_header", "header")
            .FirstOrDefault();
    }

    /// <summary>
    /// Devuelve la imagen horizontal 16:9 (library_header.jpg / header.jpg) en la caché local de Steam,
    /// ideal para las tarjetas panorámicas de la Tienda sin recortar los logotipos.
    /// </summary>
    public static string? TryFindLocalHorizontalHeader(string appId, string? steamDir = null)
    {
        var cacheDir = GetAppLibraryCacheDir(appId, steamDir);
        if (cacheDir == null || !Directory.Exists(cacheDir))
            return null;

        try
        {
            foreach (var dir in Directory.GetDirectories(cacheDir))
            {
                if (!IsSha1Hex(Path.GetFileName(dir)))
                    continue;

                foreach (var file in Directory.GetFiles(dir))
                {
                    var name = Path.GetFileName(file);
                    if (IsSupportedImageExtension(name) &&
                        !name.Contains("blur", StringComparison.OrdinalIgnoreCase) &&
                        (name.StartsWith("library_header", StringComparison.OrdinalIgnoreCase) ||
                         name.StartsWith("header", StringComparison.OrdinalIgnoreCase)))
                    {
                        return file;
                    }
                }
            }
        }
        catch { }

        return FindFlatFiles(cacheDir, "library_header", "header", "library_capsule", "library_600x900")
            .FirstOrDefault();
    }

    public static bool TryExtractSteamAppAsset(string url, out string appId, out bool isHero)
    {
        appId = string.Empty;
        isHero = false;

        if (string.IsNullOrWhiteSpace(url))
            return false;

        var match = SteamAppUrlRegex.Match(url);
        if (!match.Success)
            return false;

        appId = match.Groups["appid"].Value;
        isHero = url.Contains("hero", StringComparison.OrdinalIgnoreCase);
        return !string.IsNullOrEmpty(appId);
    }

    private static string? GetAppLibraryCacheDir(string appId, string? steamDir)
    {
        var root = string.IsNullOrWhiteSpace(steamDir) ? FindSteamDirectory() : steamDir;
        return string.IsNullOrWhiteSpace(root)
            ? null
            : Path.Combine(root, "appcache", "librarycache", appId);
    }

    private static string BuildHashedStoreUrl(string appId, string sha1, string fileName)
    {
        var ext = Path.GetExtension(fileName);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        if (!stem.EndsWith("_2x", StringComparison.OrdinalIgnoreCase))
            stem += "_2x";

        return $"{HashedStoreCdnBase}/{appId}/{sha1}/{stem}{ext}";
    }

    private static (string Sha1, string FileName, string FullPath)? FindHashedAsset(
        string appCacheDir,
        bool isHero,
        bool includeHeaderFallback)
    {
        try
        {
            var subDirs = Directory.GetDirectories(appCacheDir)
                .Where(d => IsSha1Hex(Path.GetFileName(d)))
                .ToList();

            if (subDirs.Count == 0)
                return null;

            var prefixes = isHero
                ? new[] { "library_hero" }
                : includeHeaderFallback
                    ? new[] { "library_capsule", "library_600x900", "library_header" }
                    : new[] { "library_capsule", "library_600x900" };

            foreach (var prefix in prefixes)
            {
                var candidates = new List<(string Sha1, string FileName, string FullPath)>();
                foreach (var dir in subDirs)
                {
                    var sha1 = Path.GetFileName(dir);
                    foreach (var file in Directory.GetFiles(dir))
                    {
                        var name = Path.GetFileName(file);
                        if (!IsSupportedImageExtension(name))
                            continue;
                        if (name.Contains("blur", StringComparison.OrdinalIgnoreCase))
                            continue;
                        if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                            candidates.Add((sha1, name, file));
                    }
                }

                if (candidates.Count > 0)
                {
                    // Preferir variante base exacta (p. ej. library_capsule.jpg) antes que localizadas
                    return candidates
                        .OrderBy(c => Path.GetFileNameWithoutExtension(c.FileName).Length)
                        .First();
                }
            }
        }
        catch
        {
            // Ignorar errores de acceso puntuales en caché de Steam
        }

        return null;
    }

    private static IReadOnlyList<string> FindFlatFiles(string appCacheDir, params string[] prefixes)
    {
        var results = new List<string>();
        try
        {
            var files = Directory.GetFiles(appCacheDir);
            foreach (var prefix in prefixes)
            {
                var matches = files
                    .Where(f =>
                    {
                        var name = Path.GetFileName(f);
                        return IsSupportedImageExtension(name) &&
                               !name.Contains("blur", StringComparison.OrdinalIgnoreCase) &&
                               name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
                    })
                    .OrderBy(f => Path.GetFileNameWithoutExtension(f).Length);

                results.AddRange(matches);
            }
        }
        catch
        {
            // Ignorar errores de acceso puntuales en caché de Steam
        }

        return results;
    }

    private static bool IsSupportedImageExtension(string fileName) =>
        fileName.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
        fileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase);

    private static bool IsSha1Hex(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length != 40)
            return false;

        foreach (var ch in name)
        {
            var isHex = (ch >= '0' && ch <= '9') ||
                        (ch >= 'a' && ch <= 'f') ||
                        (ch >= 'A' && ch <= 'F');
            if (!isHex)
                return false;
        }

        return true;
    }
}
