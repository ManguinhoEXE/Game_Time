namespace GameLauncher.Runtime.Services;

using System;
using System.Collections.Generic;

/// <summary>
/// Única fuente de verdad sobre qué procesos nunca deben terminarse.
/// La comparten el Modo Boost (GameBoostService) y el administrador de
/// procesos (ProcessAdminService) para proteger el sistema y el launcher.
/// </summary>
public static class ProcessProtection
{
    // Procesos críticos de Windows y del propio launcher: matarlos provoca
    // inestabilidad grave o BSOD. Bloqueados siempre, sin excepción.
    private static readonly HashSet<string> SystemCritical = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "Registry",
        "csrss", "wininit", "winlogon", "smss",
        "services", "lsass", "svchost",
        "dwm",
        "GameLauncher.UI.Wpf", "GameLauncher.Service.Watcher"
    };

    // Clientes/launchers de juegos, sus helpers y software de seguridad.
    // El Modo Boost jamás los mata automáticamente.
    private static readonly HashSet<string> BoostExcludedPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam",
        "epic",
        "uplay",
        "ubisoft",
        "upc",
        "eadesktop",
        "battle.net",
        "gog galaxy",
        "riotclient",
        "origin",
        "xbox"
    };

    private static readonly HashSet<string> SecuritySoftware = new(StringComparer.OrdinalIgnoreCase)
    {
        "kaspersky", "avastui", "avastsvc", "avgui", "avgsvc",
        "bitdefender", "bdagent", "mcafee", "mcshield",
        "norton", "n360", "ekrn", "egui", "esetsrv",
        "msmpeng", "securityhealthservice", "smartscreen"
    };

    /// <summary>Nunca debe terminarse, ni manualmente ni en boost.</summary>
    public static bool IsSystemCritical(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
            return false;

        // Normalizar por si llega con extensión ("svchost.exe")
        var normalized = processName;
        if (normalized.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[..^4];
        }

        return SystemCritical.Contains(normalized);
    }

    /// <summary>Excluido del Modo Boost automático (clientes de juegos, helpers y seguridad).</summary>
    public static bool IsExcludedFromBoost(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
            return false;

        foreach (var prefix in BoostExcludedPrefixes)
        {
            if (processName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return SecuritySoftware.Contains(processName);
    }
}
