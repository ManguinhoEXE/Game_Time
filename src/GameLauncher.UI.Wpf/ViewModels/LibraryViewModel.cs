namespace GameLauncher.UI.Wpf.ViewModels;

using GameLauncher.Common.Contracts;
using GameLauncher.Common.Models;
using GameLauncher.Common.Services;
using GameLauncher.Discovery;
using GameLauncher.UI.Wpf.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

/// <summary>
/// Estado no visual de la biblioteca: carga desde caché, discovery en
/// segundo plano con fusión de metadatos, limpieza de desinstalados y
/// orden por recientes (estilo PlayStation). Sin dependencias de WPF.
/// </summary>
public sealed class LibraryViewModel
{
    private readonly IGameDatabase _database;
    private readonly List<GameMetadata> _games = new();
    private bool _discoveryCompleted;

    public LibraryViewModel(IGameDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    /// <summary>Biblioteca ordenada: recientes primero, sin LastPlayed al final.</summary>
    public IReadOnlyList<GameMetadata> Games =>
        _games
            .OrderByDescending(g => g.LastPlayed.HasValue)
            .ThenByDescending(g => g.LastPlayed)
            .ToList();

    public int Count => _games.Count;

    public int IndexOf(GameMetadata game) => _games.IndexOf(game);

    public GameMetadata? GetAt(int index) =>
        index >= 0 && index < _games.Count ? _games[index] : null;

    public GameMetadata? GetById(string gameId)
    {
        var ordered = Games;
        return ordered.FirstOrDefault(g => string.Equals(g.Id, gameId, StringComparison.Ordinal));
    }

    /// <summary>Carga instantánea desde la caché de la base de datos.</summary>
    public async Task LoadCachedAsync()
    {
        var cached = await _database.GetAllGames();
        ReplaceGames(FilterJunkGames(cached));
    }

    public async Task ForceRediscoverAsync()
    {
        _discoveryCompleted = false;
        await RefreshFromDiscoveryAsync();
    }

    /// <summary>
    /// Discovery en segundo plano: fusiona metadatos nuevos con existentes,
    /// borra los juegos ya desinstalados y persiste en batch.
    /// Solo ejecuta el discovery una vez por sesión de la app salvo recarga explícita.
    /// </summary>
    public async Task RefreshFromDiscoveryAsync()
    {
        if (_discoveryCompleted)
            return;

        _discoveryCompleted = true;

        try
        {
            // Discovery corre fuera del hilo UI (DiscoveryFactory usa Task.Run + Task.WhenAll)
            var batch = await DiscoveryFactory.DiscoverAllGamesWithStatus(
                GameSource.Steam,
                GameSource.Epic,
                GameSource.Ubisoft
            );
            var discovered = batch.Games;
            var discoveredKeys = new HashSet<(GameSource Source, string Id)>(
                discovered.Select(g => (g.Source, g.Id)));

            var existing = (await _database.GetAllGames()).ToList();

            foreach (var discoveredGame in discovered)
            {
                var existingGame = existing.FirstOrDefault(g =>
                    g.Id == discoveredGame.Id && g.Source == discoveredGame.Source);

                if (existingGame == null)
                {
                    existing.Add(discoveredGame);
                }
                else
                {
                    // Refrescar TODOS los campos de ruta para que el chequeo de
                    // instalación use datos actuales (no rutas obsoletas de la BD)
                    existingGame.ThemeColor = discoveredGame.ThemeColor ?? existingGame.ThemeColor;
                    // Sin ?? existing: el discovery puede limpiar arte ancho obsoleto (Epic/Ubisoft)
                    existingGame.ArtAssetPath = discoveredGame.ArtAssetPath;
                    if (!string.IsNullOrWhiteSpace(discoveredGame.ThumbnailPath))
                        existingGame.ThumbnailPath = discoveredGame.ThumbnailPath;
                    if (!string.IsNullOrWhiteSpace(discoveredGame.ExecutablePath))
                        existingGame.ExecutablePath = discoveredGame.ExecutablePath;
                    if (!string.IsNullOrWhiteSpace(discoveredGame.LaunchUri))
                        existingGame.LaunchUri = discoveredGame.LaunchUri;
                }
            }

            // Limpieza: borrar de la BD los juegos desinstalados.
            // Si la fuente completó su discovery sin errores y el juego ya no tiene
            // manifest oficial (.acf / .item / registro), se da de baja aunque haya
            // dejado carpetas residuales en disco (p. ej. Epic Games\Fortnite).
            var installed = existing.Where(g =>
                GameInstallationChecker.IsInstalled(g) &&
                (!batch.SucceededSources.Contains(g.Source) || discoveredKeys.Contains((g.Source, g.Id)))
            ).ToList();
            var uninstalled = existing.Except(installed).ToList();

            foreach (var game in uninstalled)
            {
                try
                {
                    await _database.DeleteGame(game.Id);
                }
                catch
                {
                    // best-effort
                }
            }

            await _database.SaveGamesAsync(installed);

            ReplaceGames(FilterJunkGames(installed));
        }
        catch (Exception ex)
        {
            AppLogger.Error("[Library] Discovery falló", ex);
        }
    }

    /// <summary>Se dispara cuando la colección cambió y hay que repintar las cards.</summary>
    public event Action? GamesChanged;

    private void ReplaceGames(List<GameMetadata> games)
    {
        _games.Clear();
        _games.AddRange(games);
        GamesChanged?.Invoke();
    }

    private static List<GameMetadata> FilterJunkGames(IEnumerable<GameMetadata> games) =>
        games.Where(g =>
        {
            if (g == null || !GameInstallationChecker.IsInstalled(g))
                return false;

            var title = g.Title ?? string.Empty;
            return !(g.Id == "228980" || title.Contains("Steamworks", StringComparison.OrdinalIgnoreCase) ||
                     title.Contains("Redistributables", StringComparison.OrdinalIgnoreCase));
        }).ToList();
}
