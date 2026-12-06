using System;
using System.Diagnostics;
using System.Threading.Tasks;
using GameLauncher.Common.Models;

namespace GameLauncher.Runtime.Strategies;

public class SteamLaunchStrategy : IGameLaunchStrategy
{
    public bool CanHandle(GameSource source) => source == GameSource.Steam;

    public Task<Process?> LaunchAsync(GameMetadata game)
    {
        Console.WriteLine($"[GameLauncher] 🚀 Estrategia de lanzamiento: {nameof(SteamLaunchStrategy)} para {game.Title}");
        
        var psi = new ProcessStartInfo
        {
            FileName = game.LaunchUri,
            UseShellExecute = true,
        };

        var process = Process.Start(psi);
        if (process != null)
        {
            Console.WriteLine($"[GameLauncher] ⚠️ Launcher Steam detectado. El proceso retornado se cerrará pronto.");
            Console.WriteLine($"[GameLauncher] 💡 El juego real es un proceso hijo separado.");
        }

        return Task.FromResult(process);
    }
}