using System.Diagnostics;
using System.Threading.Tasks;
using GameLauncher.Common.Models;

namespace GameLauncher.Runtime.Strategies;

public interface IGameLaunchStrategy
{
    bool CanHandle(GameSource source);
    Task<Process?> LaunchAsync(GameMetadata game);
}
