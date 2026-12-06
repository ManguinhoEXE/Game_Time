namespace GameLauncher.Runtime.Services;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

/// <summary>
/// Modo Boost para gaming: libera recursos del sistema matando procesos
/// de fondo no esenciales (navegadores, mensajería, música, actualizadores...)
/// y prioriza el proceso del juego.
/// </summary>
public static class GameBoostService
{
    // Lista por defecto de procesos no esenciales que consumen CPU/RAM en segundo plano.
    // NOTA: NO incluye clientes de juegos (Steam/Epic/Ubisoft ni sus web helpers),
    // antivirus, ni procesos críticos de Windows: ProcessProtection los excluye siempre.
    private static readonly HashSet<string> DefaultNonEssential = new(StringComparer.OrdinalIgnoreCase)
    {
        // Navegadores
        "chrome", "msedge", "firefox", "opera", "brave", "vivaldi",
        // Mensajería / comunicación
        "discord", "telegram", "skype", "whatsapp", "slack", "teams",
        // Música / streaming
        "spotify", "apple music", "deezer", "pandora",
        // Utilidades de gaming
        "gamebar", "gamingservices", "gamingservicesnet",
        // Actualizadores
        "jucheck", "jusched", "autoupdater",
        // Otros consumidores conocidos
        "onedrive", "dropbox", "ccleaner",
        "notion", "evernote", "obsidian",
        "bitorrent", "utorrent", "qbittorrent",
        "vlc", "mpv", "potplayer",
        "photoshop", "afterfx", "premiere",
        "onecalendar", "mail", "outlook",
        "powerpoint", "excel", "winword",
        "acrobat", "acrord32",
        "nvidia web helper", "nvbackend"
    };

    public static IReadOnlyList<string> DefaultProcessNames => DefaultNonEssential.ToList();

    /// <summary>
    /// Mata los procesos no esenciales en ejecución. Devuelve los nombres de los que fueron terminados.
    /// </summary>
    public static IReadOnlyList<string> KillNonEssentialProcesses(out int killedCount)
    {
        var killed = new List<string>();
        killedCount = 0;

        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (!DefaultNonEssential.Contains(process.ProcessName))
                    continue;

                if (process.Id == Environment.ProcessId)
                    continue;

                // Doble barrera de seguridad: procesos críticos del sistema y
                // clientes/launchers de juegos o software de seguridad jamás.
                if (ProcessProtection.IsSystemCritical(process.ProcessName))
                    continue;

                if (ProcessProtection.IsExcludedFromBoost(process.ProcessName))
                    continue;

                process.Kill();
                killed.Add(process.ProcessName);
                killedCount++;
            }
            catch
            {
                // Proceso ya terminado o sin permisos
            }
            finally
            {
                process.Dispose();
            }
        }

        return killed.Distinct().ToList();
    }

    /// <summary>
    /// Prioriza el proceso del juego (juego en primer plano, se le da prioridad Alta).
    /// </summary>
    public static bool BoostGameProcess(Process process, ProcessPriorityClass priority = ProcessPriorityClass.High)
    {
        if (process == null || process.HasExited)
            return false;

        try
        {
            process.PriorityClass = priority;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Indica si un proceso es esencial para el sistema (no debe matarse).
    /// </summary>
    public static bool IsProcessEssential(string processName)
    {
        return ProcessProtection.IsSystemCritical(processName);
    }
}