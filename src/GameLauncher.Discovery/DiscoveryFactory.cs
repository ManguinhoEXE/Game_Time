namespace GameLauncher.Discovery;

using GameLauncher.Common.Contracts;
using GameLauncher.Common.Models;
using GameLauncher.Discovery.Implementations;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

public sealed record DiscoveryBatchResult(
    IReadOnlyList<GameMetadata> Games,
    IReadOnlySet<GameSource> SucceededSources);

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
        var batch = await DiscoverAllGamesWithStatus(sources);
        return batch.Games;
    }

    /// <summary>
    /// Igual que <see cref="DiscoverAllGames"/> pero informa qué fuentes completaron
    /// su escaneo sin excepciones, permitiendo dar de baja juegos cuyos manifests
    /// oficiales (.acf / .item / registro Uninstall) ya fueron eliminados al desinstalar.
    /// </summary>
    public static async Task<DiscoveryBatchResult> DiscoverAllGamesWithStatus(
        params GameSource[] sources)
    {
        var tasks = sources
            .Select(source => Task.Run(() => DiscoverSource(source)))
            .ToArray();

        var results = await Task.WhenAll(tasks);

        var games = results.SelectMany(r => r.Games).ToList();
        var succeeded = new HashSet<GameSource>(
            results.Where(r => r.Succeeded).Select(r => r.Source));

        return new DiscoveryBatchResult(games, succeeded);
    }

    private static async Task<(GameSource Source, IReadOnlyList<GameMetadata> Games, bool Succeeded)> DiscoverSource(GameSource source)
    {
        try
        {
            var discovery = CreateDiscovery(source);
            var games = await discovery.DiscoverInstalledGames();
            return (source, games?.ToList() ?? new List<GameMetadata>(), true);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[DiscoveryFactory] ❌ Error descubriendo {source}: {ex.Message}");
            return (source, new List<GameMetadata>(), false);
        }
    }
}