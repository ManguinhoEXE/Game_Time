namespace GameLauncher.Discovery.Implementations;

using GameLauncher.Common.Contracts;
using GameLauncher.Common.Models;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

/// <summary>
/// Detecta juegos instalados desde Ubisoft Connect (anteriormente Uplay)
/// </summary>
public class UbisoftDiscovery : IGameDiscovery
{
    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        "ubisoft_discovery_debug.log"
    );

    public GameSource Source => GameSource.Ubisoft;

    private class UbisoftGameInfo
    {
        public string InstallId { get; set; } = "";
        public string Name { get; set; } = "";
        public string InstallDir { get; set; } = "";
        public string IconPath { get; set; } = "";
    }

    private void Log(string message)
    {
        Console.WriteLine(message);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}\n");
        }
        catch { }
    }

    public async Task<IEnumerable<GameMetadata>> DiscoverInstalledGames()
    {
        Log("[UbisoftDiscovery] ============ INICIANDO DISCOVERY (REGISTRO) ============");
        
        var games = new List<GameMetadata>();
        await Task.Run(() => DiscoverFromRegistry(games));

        Log($"[UbisoftDiscovery] TOTAL JUEGOS DESCUBIERTOS: {games.Count}");
        Log($"[UbisoftDiscovery] Log guardado en: {LogPath}");
        return games;
    }

    private void DiscoverFromRegistry(List<GameMetadata> games)
    {
        try
        {
            var registryPath = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";
            
            Log($"[UbisoftDiscovery] 🔍 Buscando en registro: HKLM\\{registryPath}");
            
            using var uninstallKey = Registry.LocalMachine.OpenSubKey(registryPath);
            if (uninstallKey == null)
            {
                Log("[UbisoftDiscovery] ❌ No se pudo abrir clave de registro");
                return;
            }

            var uplayKeys = uninstallKey.GetSubKeyNames()
                .Where(name => name.StartsWith("Uplay Install ", StringComparison.OrdinalIgnoreCase))
                .ToList();
            
            Log($"[UbisoftDiscovery] ✅ Encontradas {uplayKeys.Count} claves de Uplay Install");

            foreach (var keyName in uplayKeys)
            {
                try
                {
                    using var gameKey = uninstallKey.OpenSubKey(keyName);
                    if (gameKey == null) continue;

                    var displayName = gameKey.GetValue("DisplayName") as string;
                    var installLocation = gameKey.GetValue("InstallLocation") as string;
                    var displayIcon = gameKey.GetValue("DisplayIcon") as string;
                    var installId = keyName.Replace("Uplay Install ", "").Trim();
                    
                    if (string.IsNullOrEmpty(displayName) || string.IsNullOrEmpty(installLocation))
                    {
                        Log($"[UbisoftDiscovery] ⏭️ Saltando {keyName} (datos incompletos)");
                        continue;
                    }
                    
                    installLocation = installLocation.Replace("/", "\\").TrimEnd('\\');
                    
                    Log($"[UbisoftDiscovery] 🎮 Encontrado: {displayName}");
                    Log($"[UbisoftDiscovery]   - ID: {installId}");
                    Log($"[UbisoftDiscovery]   - Ubicación: {installLocation}");
                    Log($"[UbisoftDiscovery]   - Icono: {displayIcon}");
                    
                    var gameInfo = new UbisoftGameInfo
                    {
                        InstallId = installId,
                        Name = displayName,
                        InstallDir = installLocation,
                        IconPath = displayIcon ?? ""
                    };
                    
                    ProcessGameInfo(gameInfo, games);
                }
                catch (Exception ex)
                {
                    Log($"[UbisoftDiscovery] ⚠️ Error procesando {keyName}: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            Log($"[UbisoftDiscovery] ❌ Error accediendo al registro: {ex.Message}");
            Log($"[UbisoftDiscovery] Stack: {ex.StackTrace}");
        }
    }

    private void ProcessGameInfo(UbisoftGameInfo gameInfo, List<GameMetadata> games)
    {
        Log($"[UbisoftDiscovery] 🎮 Procesando: {gameInfo.Name}");
        
        if (!Directory.Exists(gameInfo.InstallDir))
        {
            Log($"[UbisoftDiscovery]   ❌ Carpeta no existe: {gameInfo.InstallDir}");
            return;
        }
        
        Log($"[UbisoftDiscovery]   ✅ Carpeta existe");
        
        var game = CreateGameMetadata(gameInfo);
        if (game != null && !games.Any(g => g.Id == game.Id))
        {
            games.Add(game);
            Log($"[UbisoftDiscovery]   ✅ Juego agregado");
        }
    }

    private GameMetadata? CreateGameMetadata(UbisoftGameInfo gameInfo)
    {
        try
        {
            var exePath = FindMainExecutable(gameInfo.InstallDir, gameInfo.Name);
            var thumbnailPath = ProcessIcon(gameInfo.InstallId, gameInfo.IconPath);

            return new GameMetadata
            {
                Id = gameInfo.InstallId,
                Title = gameInfo.Name,
                Source = GameSource.Ubisoft,
                LaunchUri = $"uplay://launch/{gameInfo.InstallId}",
                ExecutablePath = exePath ?? gameInfo.InstallDir,
                ThumbnailPath = thumbnailPath,
                ArtAssetPath = null,
                ThemeColor = GetUbisoftThemeColor(gameInfo.InstallId, gameInfo.Name),
            };
        }
        catch (Exception ex)
        {
            Log($"[UbisoftDiscovery]   ⚠️ Error creando metadata: {ex.Message}");
            return null;
        }
    }

    private static string GetUbisoftThemeColor(string id, string name)
    {
        var seed = HashCode.Combine(id, name);
        var r = (byte)(20 + (Math.Abs(seed / 5) % 110));
        var g = (byte)(90 + (Math.Abs(seed / 11) % 140));
        var b = (byte)(110 + (Math.Abs(seed / 17) % 120));
        return $"#{r:X2}{g:X2}{b:X2}";
    }

    private string? FindMainExecutable(string installDir, string gameName)
    {
        try
        {
            var exeFiles = Directory.GetFiles(installDir, "*.exe", SearchOption.AllDirectories)
                .Where(f => !IsSystemFile(f))
                .ToList();

            if (!exeFiles.Any())
                return null;

            var cleanGameName = CleanGameName(gameName);
            
            var matchingExe = exeFiles.FirstOrDefault(exe =>
            {
                var exeName = Path.GetFileNameWithoutExtension(exe).ToLowerInvariant();
                var cleanExeName = CleanGameName(exeName);
                return cleanExeName.Contains(cleanGameName) || cleanGameName.Contains(cleanExeName);
            });

            if (matchingExe != null)
                return matchingExe;

            return exeFiles.OrderByDescending(f => new FileInfo(f).Length).FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private string ProcessIcon(string installId, string iconPath)
    {
        try
        {
            var coversPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "GameLauncher",
                "UbisoftCovers"
            );
            Directory.CreateDirectory(coversPath);

            var outputPath = Path.Combine(coversPath, $"{installId}.ico");
            
            if (File.Exists(outputPath))
            {
                Log($"[UbisoftDiscovery]   🎨 Icono en caché");
                return new Uri(outputPath).AbsoluteUri;
            }

            if (!string.IsNullOrWhiteSpace(iconPath) && File.Exists(iconPath))
            {
                File.Copy(iconPath, outputPath, true);
                Log($"[UbisoftDiscovery]   ✅ Icono copiado desde registro");
                return new Uri(outputPath).AbsoluteUri;
            }

            return string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string CleanGameName(string input)
    {
        var cleaned = input.ToLowerInvariant();
        cleaned = Regex.Replace(cleaned, @"[^a-z0-9]+", "");
        return cleaned;
    }

    private static bool IsSystemFile(string filePath)
    {
        var fileName = Path.GetFileName(filePath).ToLowerInvariant();
        return fileName.Contains("unins") || fileName.Contains("install") || fileName.Contains("setup");
    }
}
