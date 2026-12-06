using System;
using System.Diagnostics;
using System.Threading.Tasks;
using GameLauncher.Common.Models;

namespace GameLauncher.Runtime.Strategies;

public class ExecutableLaunchStrategy : IGameLaunchStrategy
{
    public bool CanHandle(GameSource source) 
        => source != GameSource.Steam && source != GameSource.Epic;

    public Task<Process?> LaunchAsync(GameMetadata game)
    {
        Console.WriteLine($"[GameLauncher] 🚀 Estrategia de lanzamiento: {nameof(ExecutableLaunchStrategy)} para {game.Title}");
        
        var psi = new ProcessStartInfo
        {
            FileName = game.ExecutablePath,
            UseShellExecute = true,
        };

        var process = Process.Start(psi);
        return Task.FromResult(process);
    }
}