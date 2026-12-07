using GameLauncher.Common.Models;
using System;
using System.IO;
using System.Linq;

namespace GameLauncher.UI.Wpf.Services;

/// <summary>
/// Verifica si un juego está realmente instalado en disco.
/// La señal varía por fuente:
/// - Steam / Ubisoft / otros: el ejecutable (ExecutablePath).
/// - Epic: archivo ejecutable directo o carpeta InstallLocation que aún conserve binarios (.exe),
///   descartando carpetas residuales vacías o con solo restos de configuración/.egstore tras desinstalar.
/// </summary>
public static class GameInstallationChecker
{
    private static readonly string[] IgnoredExeSubstrings =
    {
        "crashpad_handler",
        "unitycrashhandler",
        "crashreportclient",
        "crs-handler",
        "ueprereqsetup",
        "dxsetup",
        "vcredist",
        "vc_redist",
        "dotnetfx",
        "unins000",
        "uninstall"
    };

    public static bool IsInstalled(GameMetadata game)
    {
        if (game == null || string.IsNullOrWhiteSpace(game.ExecutablePath))
            return false;

        switch (game.Source)
        {
            case GameSource.Epic:
                if (File.Exists(game.ExecutablePath))
                    return true;

                return Directory.Exists(game.ExecutablePath) && HasGameExecutable(game.ExecutablePath);

            default:
                return File.Exists(game.ExecutablePath);
        }
    }

    private static bool HasGameExecutable(string installDirectory)
    {
        try
        {
            foreach (var exePath in Directory.EnumerateFiles(installDirectory, "*.exe", SearchOption.AllDirectories))
            {
                if (exePath.Contains(@"\.egstore\", StringComparison.OrdinalIgnoreCase))
                    continue;

                var name = Path.GetFileNameWithoutExtension(exePath);
                if (IgnoredExeSubstrings.Any(s => name.Contains(s, StringComparison.OrdinalIgnoreCase)))
                    continue;

                return true;
            }
        }
        catch
        {
            // Sin permisos o error de E/S puntual: no asumir instalado si no se pudo verificar
        }

        return false;
    }
}