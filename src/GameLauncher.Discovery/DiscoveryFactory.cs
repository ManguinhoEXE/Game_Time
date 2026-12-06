namespace GameLauncher.Discovery;

using GameLauncher.Common.Contracts;
using GameLauncher.Common.Models;
using GameLauncher.Discovery.Implementations;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

public class DiscoveryFactory
{
    public static IGameDiscovery CreateDiscovery(GameSource source) => source switch
    {
        GameSource.Steam => new SteamDiscovery(),
        GameSource.Epic => new EpicDiscovery(),
        GameSource.Ubisoft => new UbisoftDiscovery(),
        _ => throw new NotSupportedException($"Discovery for {source} not yet implemented"),
    };

    /// <summary>
    /// Descubre juegos de todas las fuentes EN PARALELO (Task.WhenAll).
    /// Cada fuente se ejecuta en un hilo de thread-pool (Task.Run), de modo que
    /// el trabajo síncrono de Steam/Epic/Ubisoft NO bloquea el hilo de UI.
    /// </summary>
    public static async Task<IReadOnlyList<GameMetadata>> DiscoverAllGames(
        params GameSource[] sources)
    {
        var tasks = sources
            .Select(source => Task.Run(() => DiscoverSource(source)))
            .ToArray();

        var results = await Task.WhenAll(tasks);

        return results.SelectMany(r => r).ToList();
    }

    private static async Task<IReadOnlyList<GameMetadata>> DiscoverSource(GameSource source)
    {
        try
        {
            var discovery = CreateDiscovery(source);
            var games = await discovery.DiscoverInstalledGames();
            return games?.ToList() ?? new List<GameMetadata>();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[DiscoveryFactory] ❌ Error descubriendo {source}: {ex.Message}");
            return new List<GameMetadata>();
        }
    }
}