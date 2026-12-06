namespace GameLauncher.Common.Contracts;

using GameLauncher.Common.Models;
using System.Collections.Generic;
using System.Threading.Tasks;

public interface IGameDatabase
{
    Task<IEnumerable<GameMetadata>> GetAllGames();
    Task<GameMetadata?> GetGame(string id);
    Task SaveGame(GameMetadata game);
    Task SaveGamesAsync(IEnumerable<GameMetadata> games);
    Task DeleteGame(string id);
    Task<IEnumerable<GameMetadata>> GetRecentGames(int count);
    Task UpdateRecentGame(string gameId);
    Task<LauncherSettings> GetSettings();
    Task SaveSettings(LauncherSettings settings);
}
