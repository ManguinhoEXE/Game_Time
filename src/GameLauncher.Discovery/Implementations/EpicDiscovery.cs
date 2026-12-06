namespace GameLauncher.Discovery.Implementations;

using GameLauncher.Common.Contracts;
using GameLauncher.Common.Models;
using GameLauncher.Common.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

/// <summary>
/// Descubre juegos instalados de Epic: enumera los manifests .item,
/// los valida con <see cref="EpicManifestReader"/> y resuelve el arte
/// con <see cref="EpicArtworkProvider"/>. Solo orquesta.
/// </summary>
public class EpicDiscovery : IGameDiscovery
{
    private readonly EpicArtworkProvider _artwork = new();

    public GameSource Source => GameSource.Epic;

    public async Task<IEnumerable<GameMetadata>> DiscoverInstalledGames()
    {
        var manifestsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests"
        );

        var games = new List<GameMetadata>();

        if (!Directory.Exists(manifestsPath))
        {
            AppLogger.Info("[EpicDiscovery] Carpeta de manifests inexistente; sin juegos de Epic");
            return games;
        }

        try
        {
            var manifestFiles = Directory.GetFiles(manifestsPath, "*.item");
            AppLogger.Info($"[EpicDiscovery] {manifestFiles.Length} manifests encontrados");

            foreach (var manifestFile in manifestFiles)
            {
                var record = await EpicManifestReader.TryParseAsync(manifestFile);
                if (record == null)
                    continue;

                var thumbnailPath = await _artwork.GetThumbnailAsync(record);
                var heroPath = await _artwork.GetHeroAsync(record);

                games.Add(new GameMetadata
                {
                    Id = record.AppName,
                    Title = record.DisplayName,
                    Source = GameSource.Epic,
                    LaunchUri = $"com.epicgames.launcher://apps/{record.AppName}?action=launch&silent=true",
                    ExecutablePath = record.InstallLocation ?? "",
                    ThumbnailPath = thumbnailPath,
                    ArtAssetPath = heroPath,
                    ThemeColor = GetEpicThemeColor(record.AppName, record.DisplayName),
                });
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("[EpicDiscovery] Error en discovery", ex);
        }

        AppLogger.Info($"[EpicDiscovery] {games.Count} juegos descubiertos");
        return games;
    }

    private static string GetEpicThemeColor(string appName, string displayName)
    {
        var seed = HashCode.Combine(appName, displayName);
        var r = (byte)(30 + (Math.Abs(seed) % 180));
        var g = (byte)(20 + (Math.Abs(seed / 11) % 120));
        var b = (byte)(90 + (Math.Abs(seed / 17) % 150));
        return $"#{r:X2}{g:X2}{b:X2}";
    }
}
