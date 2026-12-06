using GameLauncher.Common.Models;
using System.IO;

namespace GameLauncher.UI.Wpf.Services;

/// <summary>
/// Verifica si un juego está realmente instalado en disco.
/// La señal varía por fuente:
/// - Steam / Ubisoft / otros: el ejecutable (ExecutablePath).
/// - Epic: la CARPETA de instalación (ExecutablePath apunta al InstallLocation, no al exe).
/// </summary>
public static class GameInstallationChecker
{
    public static bool IsInstalled(GameMetadata game)
    {
        if (game == null)
            return false;

        switch (game.Source)
        {
            case GameSource.Epic:
                return !string.IsNullOrWhiteSpace(game.ExecutablePath) && Directory.Exists(game.ExecutablePath);

            default:
                return !string.IsNullOrWhiteSpace(game.ExecutablePath) && File.Exists(game.ExecutablePath);
        }
    }
}