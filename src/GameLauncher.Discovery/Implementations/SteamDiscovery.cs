namespace GameLauncher.Discovery.Implementations;

using GameLauncher.Common.Contracts;
using GameLauncher.Common.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

public class SteamDiscovery : IGameDiscovery
{
    public GameSource Source => GameSource.Steam;

    public async Task<IEnumerable<GameMetadata>> DiscoverInstalledGames()
    {
        var games = new List<GameMetadata>();
        var steamDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Steam"
        );

        Console.WriteLine($"[SteamDiscovery] Buscando Steam en: {steamDir}");

        if (!Directory.Exists(steamDir))
        {
            Console.WriteLine($"[SteamDiscovery] ❌ Steam no encontrado");
            return games;
        }

        var libraryFoldersFile = Path.Combine(steamDir, "steamapps", "libraryfolders.vdf");

        Console.WriteLine($"[SteamDiscovery] Buscando libraryfolders.vdf: {libraryFoldersFile}");

        if (!File.Exists(libraryFoldersFile))
        {
            Console.WriteLine($"[SteamDiscovery] ❌ libraryfolders.vdf no encontrado");
            return games;
        }

        try
        {
            var steamLibraryPaths = ParseVdfLibraryFolders(libraryFoldersFile);
            
            Console.WriteLine($"[SteamDiscovery] Carpetas encontradas: {steamLibraryPaths.Count}");

            foreach (var folderPath in steamLibraryPaths)
            {
                Console.WriteLine($"[SteamDiscovery] Leyendo carpeta: {folderPath}");

                var appsDir = Path.Combine(folderPath, "steamapps");
                if (Directory.Exists(appsDir))
                {
                    var manifestFiles = Directory.GetFiles(appsDir, "appmanifest_*.acf");
                    Console.WriteLine($"[SteamDiscovery] Manifests encontrados: {manifestFiles.Length}");

                    foreach (var manifestFile in manifestFiles)
                    {
                        var game = ParseSteamAppManifest(manifestFile, folderPath);
                        if (game != null)
                            games.Add(game);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[SteamDiscovery] ERROR: {ex.Message}");
        }

        Console.WriteLine($"[SteamDiscovery] TOTAL JUEGOS DESCUBIERTOS: {games.Count}");
        return games;
    }

    private List<string> ParseVdfLibraryFolders(string vdfFile)
    {
        var paths = new List<string>();
        
        try
        {
            var content = File.ReadAllText(vdfFile);
            var lines = content.Split('\n');
            
            foreach (var line in lines)
            {
                var trimmed = line.Trim();
                if (trimmed.StartsWith("\"") && trimmed.Contains(":\\"))
                {
                    var match = System.Text.RegularExpressions.Regex.Match(trimmed, "\"([A-Z]:\\\\[^\"]+)\"");
                    if (match.Success)
                    {
                        var path = match.Groups[1].Value.Replace("\\\\", "\\");
                        if (Directory.Exists(path))
                        {
                            paths.Add(path);
                            Console.WriteLine($"[SteamDiscovery] Ruta de librería encontrada: {path}");
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[SteamDiscovery] Error parsing VDF: {ex.Message}");
        }
        
        return paths;
    }

    private GameMetadata? ParseSteamAppManifest(string filePath, string folderPath)
    {
        try
        {
            var content = File.ReadAllText(filePath);
            var appId = ExtractValue(content, "\"appid\"");
            var name = ExtractValue(content, "\"name\"");
            var installdir = ExtractValue(content, "\"installdir\"");
            var stateFlag = ExtractValue(content, "\"StateFlags\"");

            Console.WriteLine($"[SteamDiscovery] Archivo: {Path.GetFileName(filePath)}");
            Console.WriteLine($"  - AppID: {appId}");
            Console.WriteLine($"  - Nombre: {name}");
            Console.WriteLine($"  - Install Dir: {installdir}");
            Console.WriteLine($"  - StateFlags: {stateFlag}");

            if (string.IsNullOrEmpty(appId) || string.IsNullOrEmpty(name))
                return null;

            if (appId == "228980" || name.Contains("Steamworks Common Redistributables", StringComparison.OrdinalIgnoreCase))
                return null;

            if (stateFlag != "4")
                return null;

            // El juego NO está instalado si falta la carpeta del juego en la librería
            // (un .acf huérfano con StateFlags=4 se descarta si el juego se desinstaló)
            var gameDir = Path.Combine(folderPath, "steamapps", "common", installdir ?? "");
            if (string.IsNullOrWhiteSpace(installdir) || !Directory.Exists(gameDir))
            {
                Console.WriteLine($"[SteamDiscovery] ❌ IGNORADO: no instalado (no existe '{gameDir}')");
                return null;
            }

            var exePath = FindGameExecutable(folderPath, installdir);
            var themeColor = GetSteamThemeColor(appId);

            return new GameMetadata
            {
                Id = appId,
                Title = name,
                Source = GameSource.Steam,
                LaunchUri = $"steam://launch/{appId}",
                ExecutablePath = exePath,
                // 2x = 600×900 reales (el 1x solo entrega 300×450 y se veía
                // borroso al escalar en pantallas 4K). Si un juego no tiene 2x,
                // DecodedSource reintenta con la variante 1x.
                ThumbnailPath = $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/library_600x900_2x.jpg",
                // Hero oficial actualizado (hasta 3840×1240). page_bg_generated_v6b
                // era arte heredado y en algunos juegos (p. ej. Overwatch) quedaba desfasado.
                ArtAssetPath = $"https://cdn.cloudflare.steamstatic.com/steam/apps/{appId}/library_hero_2x.jpg",
                ThemeColor = themeColor,
            };
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[SteamDiscovery] ERROR parsing {Path.GetFileName(filePath)}: {ex.Message}");
            return null;
        }
    }

    private static string GetSteamThemeColor(string appId)
    {
        var hash = appId.GetHashCode();
        var r = (byte)(80 + (Math.Abs(hash) % 120));
        var g = (byte)(40 + (Math.Abs(hash / 7) % 120));
        var b = (byte)(100 + (Math.Abs(hash / 13) % 120));
        return $"#{r:X2}{g:X2}{b:X2}";
    }

    private string FindGameExecutable(string folderPath, string installdir)
    {
        try
        {
            var gameDir = Path.Combine(folderPath, "steamapps", "common", installdir);

            if (!Directory.Exists(gameDir))
                return "";

            var exeFiles = Directory.GetFiles(gameDir, "*.exe", SearchOption.TopDirectoryOnly);
            if (exeFiles.Length > 0)
            {
                var mainExe = exeFiles.FirstOrDefault(f => 
                    f.Contains(installdir, StringComparison.OrdinalIgnoreCase)) ?? exeFiles[0];
                
                return mainExe;
            }

            return "";
        }
        catch
        {
            return "";
        }
    }

    private static string? ExtractValue(string content, string key)
    {
        var startIdx = content.IndexOf(key);
        if (startIdx == -1) return null;

        var valueStart = content.IndexOf('"', startIdx + key.Length) + 1;
        var valueEnd = content.IndexOf('"', valueStart);

        return valueEnd > valueStart ? content.Substring(valueStart, valueEnd - valueStart) : null;
    }
}
