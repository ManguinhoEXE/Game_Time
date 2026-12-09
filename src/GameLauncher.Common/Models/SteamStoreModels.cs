namespace GameLauncher.Common.Models;

using System;
using System.Collections.Generic;

public enum StorePlatform
{
    Steam = 0,
    Epic = 1
}

public enum EpicStoreCategory
{
    FreeGiveaways = 0,
    MyOwnedGames = 1
}

public enum SteamOwnershipStatus
{
    NotOwned = 0,
    OwnedInLibrary = 1,
    Installed = 2
}

public enum SteamStoreCategory
{
    ForYou = 0,
    Wishlist = 1,
    BigDeals = 2,
    ControllerFriendly = 3,
    Trending = 4,
    MyLibrary = 5
}

public sealed class SteamAccountProfile
{
    public string SteamId64 { get; init; } = string.Empty;
    public string AccountName { get; init; } = string.Empty;
    public string PersonaName { get; init; } = string.Empty;
    public int LocalLibraryCount { get; init; }
    public int InstalledCount { get; init; }
    public int UninstalledGamesCount { get; init; }
    public IReadOnlyList<string> TopAffinityLabels { get; init; } = Array.Empty<string>();
}

public sealed class SteamStoreItem
{
    public StorePlatform Platform { get; init; } = StorePlatform.Steam;
    public string AppId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string? Description { get; init; }
    public string HeaderImageUrl { get; init; } = string.Empty;
    public string? HeroImageUrl { get; set; }
    public string? StoreWebUrl { get; init; }
    public string? EpicInstallUri { get; init; }
    public string? EpicLauncherStoreUri { get; init; }
    public bool IsUpcomingFree { get; init; }
    public IReadOnlyList<string> PreviewScreenshots { get; init; } = Array.Empty<string>();
    public bool IsFree { get; init; }
    public bool IsDiscounted { get; init; }
    public int DiscountPercent { get; init; }
    public string OriginalPriceFormatted { get; init; } = string.Empty;
    public string FinalPriceFormatted { get; init; } = string.Empty;
    public string Currency { get; init; } = string.Empty;
    public bool FullControllerSupport { get; set; }
    public string? Metascore { get; set; }
    public string? ReviewSummary { get; set; }
    public int? ReviewPositivePercent { get; set; }
    public string? RecommendationReason { get; set; }
    public int PlaytimeMinutes { get; init; }
    public long LastPlayedUnix { get; init; }
    public SteamOwnershipStatus Ownership { get; set; }
}

public sealed class SteamStoreAppDetails
{
    public string AppId { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string ShortDescription { get; init; } = string.Empty;
    public string HeaderImageUrl { get; init; } = string.Empty;
    public string? BackgroundUrl { get; init; }
    public bool IsFree { get; init; }
    public int DiscountPercent { get; init; }
    public string OriginalPriceFormatted { get; init; } = string.Empty;
    public string FinalPriceFormatted { get; init; } = string.Empty;
    public string? ControllerSupport { get; init; }
    public IReadOnlyList<string> Genres { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Developers { get; init; } = Array.Empty<string>();
    public string? ReleaseDate { get; init; }
    public int? Metascore { get; init; }
    public IReadOnlyList<string> Screenshots { get; init; } = Array.Empty<string>();
    public bool HasMovies { get; init; }
    public string? FirstMovieName { get; init; }
    public string? FirstMovieThumbnail { get; init; }
    public int PlaytimeMinutes { get; set; }
    public SteamOwnershipStatus Ownership { get; set; }
}
