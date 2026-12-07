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
    private static readonly string[] HelperExecutableKeywords =
    {
        "crashpad_handler",
        "unitycrashhandler",
        "crashreportclient",
        "crs-handler",
        "dotnetfx",
        "vcredist",
        "vc_redist",
        "dxsetup",
        "ueprereqsetup",
        "easyanticheat",
        "eosbootstrapper",
        "activationui",
        "cleanup",
        "touchup",
        "eaappinstaller",
        "overlayinjector",
        "unins000",
        "uninstall"
    };

    public GameSource Source => GameSource.Steam;

    public async Task<IEnumerable<GameMetadata>> DiscoverInstalledGames()
    {
        var games = new List<GameMetadata>();
        var steamDir = SteamArtworkResolver.FindSteamDirectory() ?? Path.Combine(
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

        var steamLibraryPaths = ParseVdfLibraryFolders(libraryFoldersFile);
        if (steamLibraryPaths.Count == 0 && Directory.Exists(steamDir))
            steamLibraryPaths.Add(steamDir);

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
                    var game = ParseSteamAppManifest(manifestFile, folderPath, steamDir);
                    if (game != null)
                        games.Add(game);
                }
            }
        }

        Console.WriteLine($"[SteamDiscovery] TOTAL JUEGOS DESCUBIERTOS: {games.Count}");
        return await Task.FromResult(games);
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

    private GameMetadata? ParseSteamAppManifest(string filePath, string folderPath, string steamDir)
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

            var exePath = FindGameExecutable(folderPath, installdir, name);
            if (string.IsNullOrWhiteSpace(exePath))
            {
                Console.WriteLine($"[SteamDiscovery] ❌ IGNORADO: sin ejecutable válido en '{gameDir}'");
                return null;
            }

            var themeColor = GetSteamThemeColor(appId);

            return new GameMetadata
            {
                Id = appId,
                Title = name,
                Source = GameSource.Steam,
                LaunchUri = $"steam://launch/{appId}",
                ExecutablePath = exePath,
                ThumbnailPath = SteamArtworkResolver.ResolveCover(appId, steamDir),
                ArtAssetPath = SteamArtworkResolver.ResolveHero(appId, steamDir),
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

    private string FindGameExecutable(string folderPath, string installdir, string gameTitle)
    {
        try
        {
            var gameDir = Path.Combine(folderPath, "steamapps", "common", installdir);

            if (!Directory.Exists(gameDir))
                return "";

            // Priorizar ejecutables en la raíz del juego y luego en subcarpetas (p. ej. Hades II / Ship, Binaries/Win64)
            var topExes = Directory.GetFiles(gameDir, "*.exe", SearchOption.TopDirectoryOnly);
            var allExes = topExes.Length > 0
                ? topExes.Concat(Directory.GetFiles(gameDir, "*.exe", SearchOption.AllDirectories)
                    .Except(topExes, StringComparer.OrdinalIgnoreCase)).ToArray()
                : Directory.GetFiles(gameDir, "*.exe", SearchOption.AllDirectories);

            if (allExes.Length == 0)
                return "";

            var candidates = allExes
                .Where(f => !IsHelperExecutable(Path.GetFileNameWithoutExtension(f)))
                .ToArray();

            if (candidates.Length == 0)
                return "";

            var normalizedDir = NormalizeToken(installdir);
            var normalizedTitle = NormalizeToken(gameTitle);

            // 1. Coincidencia exacta por nombre de ejecutable (no por la ruta completa)
            var exact = candidates.FirstOrDefault(f =>
            {
                var exeToken = NormalizeToken(Path.GetFileNameWithoutExtension(f));
                return exeToken.Length > 0 &&
                       (string.Equals(exeToken, normalizedDir, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(exeToken, normalizedTitle, StringComparison.OrdinalIgnoreCase));
            });
            if (exact != null)
                return exact;

            // 2. Coincidencia parcial sobre el nombre del archivo ejecutable
            var partial = candidates.FirstOrDefault(f =>
            {
                var exeName = Path.GetFileNameWithoutExtension(f);
                var exeToken = NormalizeToken(exeName);
                return (normalizedDir.Length >= 3 && exeToken.Contains(normalizedDir, StringComparison.OrdinalIgnoreCase)) ||
                       (normalizedTitle.Length >= 3 && exeToken.Contains(normalizedTitle, StringComparison.OrdinalIgnoreCase)) ||
                       (exeToken.Length >= 4 && normalizedDir.Contains(exeToken, StringComparison.OrdinalIgnoreCase));
            });
            if (partial != null)
                return partial;

            return candidates[0];
        }
        catch
        {
            return "";
        }
    }

    private static bool IsHelperExecutable(string exeNameWithoutExtension) =>
        HelperExecutableKeywords.Any(k =>
            exeNameWithoutExtension.Contains(k, StringComparison.OrdinalIgnoreCase));

    private static string NormalizeToken(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        return new string(value.Where(char.IsLetterOrDigit).ToArray());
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
