namespace GameLauncher.Common.Contracts;

using GameLauncher.Common.Models;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

public interface ISteamStoreService
{
    SteamAccountProfile? ActiveAccount { get; }

    string CountryCode { get; }

    void RefreshLocalSteamState();

    SteamOwnershipStatus GetOwnershipStatus(string appId);

    Task<IReadOnlyList<SteamStoreItem>> GetCategoryItemsAsync(
        SteamStoreCategory category,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SteamStoreItem>> SearchAsync(
        string query,
        CancellationToken cancellationToken = default);

    IReadOnlyList<SteamStoreItem> GetAllMyUninstalledGames();

    Task<SteamStoreAppDetails?> GetAppDetailsAsync(
        string appId,
        CancellationToken cancellationToken = default);

    bool StartSteamInstall(string appId);

    bool OpenInSteamClientStore(string appId);
}
