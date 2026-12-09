namespace GameLauncher.Common.Contracts;

using GameLauncher.Common.Models;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

public interface IEpicStoreService
{
    int OwnedGamesCount { get; }

    int InstalledGamesCount { get; }

    Task RefreshLocalEpicStateAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SteamStoreItem>> GetFreeGiveawaysAsync(
        string countryCode = "CO",
        bool forceRefresh = false,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SteamStoreItem>> GetOwnedGamesAsync(
        bool forceRefresh = false,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SteamStoreItem>> SearchEpicAsync(
        string query,
        string countryCode = "CO",
        CancellationToken cancellationToken = default);

    bool StartEpicInstall(SteamStoreItem item);

    bool OpenInEpicClient(SteamStoreItem? item = null);
}
