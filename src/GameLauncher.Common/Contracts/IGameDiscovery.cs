namespace GameLauncher.Common.Contracts;

using GameLauncher.Common.Models;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

public interface IGameDiscovery
{
    Task<IEnumerable<GameMetadata>> DiscoverInstalledGames();
    GameSource Source { get; }
}
