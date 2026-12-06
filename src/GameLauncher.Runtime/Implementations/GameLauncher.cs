namespace GameLauncher.Runtime.Implementations;

using GameLauncher.Common.Contracts;
using GameLauncher.Common.Models;
using GameLauncher.Runtime.Strategies;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

public class GameProcessLauncher : IGameLauncher
{
    private Dictionary<string, int> _runningGames = new();
    private readonly IEnumerable<IGameLaunchStrategy> _strategies;

    public GameProcessLauncher()
    {
        _strategies = new List<IGameLaunchStrategy>
        {
            new SteamLaunchStrategy(),
            new EpicLaunchStrategy(),
            new ExecutableLaunchStrategy()
        };
    }

    public GameProcessLauncher(IEnumerable<IGameLaunchStrategy> strategies)
    {
        _strategies = strategies;
    }

    public async Task<Process?> LaunchGame(GameMetadata game)
    {
        try
        {
            Console.WriteLine($"[GameLauncher] Preparando lanzamiento: {game.Title}");
            Console.WriteLine($"[GameLauncher] Source: {game.Source}");

            var strategy = _strategies.FirstOrDefault(s => s.CanHandle(game.Source));

            if (strategy == null)
            {
                Console.WriteLine($"[GameLauncher] ❌ No se encontró estrategia para: {game.Source}");
                return null;
            }

            var process = await strategy.LaunchAsync(game);

            if (process != null)
            {
                Console.WriteLine($"[GameLauncher] Proceso iniciado - PID: {process.Id}");

                _runningGames[game.Id] = process.Id;

                // Solo monitorear juegos de ejecución directa (no launchers)
                // Se asume que ExecuteLaunchStrategy maneja juegos locales y Ubisoft usa la misma vía por ahora
                if (strategy is ExecutableLaunchStrategy)
                {
                    _ = Task.Run(() =>
                    {
                        process.WaitForExit();
                        _runningGames.Remove(game.Id);
                        Console.WriteLine($"[GameLauncher] Juego {game.Title} cerrado.");
                    });
                }

                return process;
            }

            Console.WriteLine($"[GameLauncher] ❌ No se pudo iniciar el proceso.");
            return null;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[GameLauncher] ❌ Error al lanzar juego: {ex.Message}");
            return null;
        }
    }

    public async Task<bool> CloseGame(string gameId)
    {
        if (_runningGames.TryGetValue(gameId, out var pid))
        {
            try
            {
                var process = Process.GetProcessById(pid);
                process.Kill();
                await Task.Delay(500);
                _runningGames.Remove(gameId);
                return true;
            }
            catch
            {
                return false;
            }
        }

        return false;
    }

    public async Task<int?> GetGameProcessId(string gameId)
    {
        _runningGames.TryGetValue(gameId, out var pid);
        return pid != 0 ? pid : null;
    }

    public bool IsGameRunning(string gameId) => _runningGames.ContainsKey(gameId);
}
