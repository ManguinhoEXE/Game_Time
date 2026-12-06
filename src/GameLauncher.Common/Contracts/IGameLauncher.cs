namespace GameLauncher.Common.Contracts;

using GameLauncher.Common.Models;
using System;
using System.Diagnostics;
using System.Threading.Tasks;

public interface IGameLauncher
{
    // 🔥 Cambiar para retornar el Process
    Task<Process?> LaunchGame(GameMetadata game);
    Task<bool> CloseGame(string gameId);
    Task<int?> GetGameProcessId(string gameId);
    bool IsGameRunning(string gameId);
}
