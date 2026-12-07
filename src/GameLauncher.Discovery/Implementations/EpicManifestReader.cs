namespace GameLauncher.Discovery.Implementations;

using GameLauncher.Common.Services;
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

/// <summary>
/// Registro plano de un manifest .item de Epic ya validado.
/// </summary>
public sealed record EpicManifestRecord(
    string AppName,
    string DisplayName,
    string? InstallLocation,
    string? CatalogNamespace,
    string? CatalogItemId,
    DateTime? InstallDate);

/// <summary>
/// Lee y valida manifests .item del Epic Games Launcher:
/// descarta instalaciones incompletas, DLC/expansiones y manifests
/// obsoletos cuya carpeta de instalación ya no existe.
/// </summary>
public static class EpicManifestReader
{
    private static readonly string[] DlcKeywords =
    {
        "dlc", "expansion", "season pass", "addon", "add-on", "classic", "edition upgrade"
    };

    public static async Task<EpicManifestRecord?> TryParseAsync(string filePath)
    {
        try
        {
            var json = await File.ReadAllTextAsync(filePath);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var appName = root.GetProperty("AppName").GetString();
            var displayName = root.GetProperty("DisplayName").GetString();
            var installLocation = root.GetProperty("InstallLocation").GetString();

            string? catalogNamespace = null;
            string? catalogItemId = null;
            DateTime? installDate = null;

            if (root.TryGetProperty("CatalogNamespace", out var ns))
                catalogNamespace = ns.GetString();

            if (root.TryGetProperty("CatalogItemId", out var itemId))
                catalogItemId = itemId.GetString();

            if (root.TryGetProperty("InstallSessionId", out _))
                installDate = new FileInfo(filePath).LastWriteTime;

            if (root.TryGetProperty("bIsIncompleteInstall", out var incomplete) && incomplete.GetBoolean())
            {
                AppLogger.Debug("[EpicReader] Instalación incompleta ignorada");
                return null;
            }

            if (DlcKeywords.Any(keyword => displayName?.ToLower().Contains(keyword) == true))
            {
                AppLogger.Debug($"[EpicReader] DLC/expansión ignorado: {displayName}");
                return null;
            }

            if (string.IsNullOrEmpty(appName) || string.IsNullOrEmpty(displayName))
            {
                AppLogger.Debug("[EpicReader] Manifest con datos incompletos");
                return null;
            }

            // El juego NO está instalado si la carpeta de instalación no existe
            // o quedó como carpeta residual sin ejecutables tras desinstalar
            if (string.IsNullOrWhiteSpace(installLocation) ||
                !Directory.Exists(installLocation) ||
                !HasAnyExecutable(installLocation))
            {
                AppLogger.Debug($"[EpicReader] Manifest obsoleto o sin binarios ('{installLocation}')");
                return null;
            }

            AppLogger.Info($"[EpicReader] Juego válido: {displayName} ({appName})");
            return new EpicManifestRecord(
                appName, displayName, installLocation,
                catalogNamespace, catalogItemId, installDate);
        }
        catch (Exception ex)
        {
            AppLogger.Error("[EpicReader] Error parseando manifest", ex);
            return null;
        }
    }

    private static bool HasAnyExecutable(string installLocation)
    {
        try
        {
            return Directory.EnumerateFiles(installLocation, "*.exe", SearchOption.AllDirectories)
                .Any(path => !path.Contains(@"\.egstore\", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }
}
