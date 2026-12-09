namespace GameLauncher.Discovery.Implementations;

using GameLauncher.Common.Contracts;
using GameLauncher.Common.Models;
using GameLauncher.Common.Services;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Motor híbrido y personalizado de Tienda Steam:
/// 1. Lee instantáneamente TODOS los juegos reales de la cuenta local (appinfo.vdf binario +
///    userdata/librarycache + localconfig.vdf con horas jugadas y etiquetas).
/// 2. Construye recomendaciones personalizadas ("Para Ti") ponderando las etiquetas más jugadas
///    por el usuario y excluyendo los juegos que ya posee.
/// 3. Consulta la Lista de Deseados real del usuario (IWishlistService/GetWishlist) destacando ofertas.
/// 4. Trae catálogos amplios (36–44 juegos) con reseñas reales, moneda local y soporte de mando.
/// </summary>
public sealed class SteamStoreService : ISteamStoreService
{
    private const ulong SteamId64Base = 76561197960265728UL;

    private static readonly HttpClient Http = CreateHttpClient();

    private static readonly Dictionary<int, string> TagNamesEs = new()
    {
        [19] = "Acción",
        [21] = "Aventura",
        [122] = "RPG",
        [597] = "Casual",
        [599] = "Simulación",
        [699] = "Carreras",
        [701] = "Deportes",
        [1625] = "Plataformas",
        [1628] = "Metroidvania",
        [1644] = "Conducción",
        [1647] = "Western",
        [1662] = "Supervivencia",
        [1663] = "FPS",
        [1664] = "Puzles",
        [1667] = "Terror",
        [1671] = "Superhéroes",
        [1680] = "Atracos",
        [1684] = "Fantasía",
        [1685] = "Cooperativo",
        [1695] = "Mundo abierto",
        [1697] = "Tercera persona",
        [1721] = "Terror psicológico",
        [1742] = "Gran historia",
        [1743] = "Lucha",
        [1756] = "Gran banda sonora",
        [1773] = "Arcade",
        [1774] = "Disparos",
        [3814] = "Shooter 3.ª persona",
        [3834] = "Exploración",
        [3841] = "Co-op local",
        [3843] = "Co-op en línea",
        [3859] = "Multijugador",
        [3871] = "2D",
        [3959] = "Roguelite",
        [3978] = "Supervivencia terror",
        [3993] = "Combate",
        [4026] = "Acción exigente",
        [4057] = "Magia",
        [4106] = "Acción y aventura",
        [4166] = "Atmosférico",
        [4231] = "RPG de acción",
        [42804] = " Acción Roguelike",
        [29482] = "Souls-like",
        [620519] = "Hero Shooter"
    };

    // Etiquetas demasiado genéricas para usarlas solas como ancla de consulta en "Para Ti"
    private static readonly HashSet<int> GenericMetaTags = new()
    {
        4182, // Un jugador
        3859, // Multijugador general
        113,  // Free to Play
        492   // Indie general
    };

    private static readonly Regex LoginUserBlockRegex = new(
        "\"(?<id>7656119\\d{10})\"\\s*\\{(?<body>[^{}]*)\\}",
        RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex VdfKeyValueRegex = new(
        "\"(?<key>[^\"]+)\"\\s+\"(?<val>[^\"]*)\"",
        RegexOptions.Compiled);

    private static readonly Regex LocalConfigAppBlockRegex = new(
        "\"(?<appid>\\d{2,8})\"\\s*\\{(?<body>[^{}]*)\\}",
        RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex SearchRowRegex = new(
        "<a\\b[^>]*\\bdata-ds-appid=\"(?<id>\\d+)\"[^>]*>(?<body>.*?)</a>",
        RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

    private static readonly Regex RowTitleRegex = new(
        "<span\\s+class=\"title\">(?<t>[^<]+)</span>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex RowImgRegex = new(
        "<img\\b[^>]*\\bsrc=\"(?<src>[^\"]+)\"",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex RowTagIdsRegex = new(
        "data-ds-tagids=\"\\[(?<tags>[0-9,\\s]+)\\]\"",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex RowDiscountPctRegex = new(
        "data-discount=\"(?<pct>\\d+)\"",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex RowPriceFinalAttrRegex = new(
        "data-price-final=\"(?<cents>\\d+)\"",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex RowOrigPriceRegex = new(
        "<div\\s+class=\"discount_original_price\">(?<p>[^<]+)</div>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex RowFinalPriceRegex = new(
        "<div\\s+class=\"discount_final_price\">(?<p>[^<]+)</div>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex RowPlainPriceRegex = new(
        "<div\\s+class=\"[^\"]*\\bsearch_price\\b[^\"]*\">(?<p>.*?)</div>",
        RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

    private static readonly Regex RowReviewTooltipRegex = new(
        "data-tooltip-html=\"(?<tip>[^\"]+)\"",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex ReviewPercentRegex = new(
        "(?<pct>\\d{2,3})\\s*%",
        RegexOptions.Compiled);

    private static readonly HashSet<string> ExcludedNonGameAppIds = new(StringComparer.Ordinal)
    {
        "228980",
        "250820",
        "1070560",
        "1391110",
        "1493710",
        "1628350",
        "1905180" // OBS Studio
    };

    private readonly object _stateGate = new();
    private readonly ConcurrentDictionary<string, SteamStoreAppDetails> _detailsCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<SteamStoreCategory, (DateTime FetchedUtc, IReadOnlyList<SteamStoreItem> Items)> _categoryCache = new();

    private HashSet<string> _installedAppIds = new(StringComparer.Ordinal);
    private HashSet<string> _ownedLibraryAppIds = new(StringComparer.Ordinal);
    private Dictionary<string, int> _playtimeByApp = new(StringComparer.Ordinal);
    private Dictionary<string, long> _lastPlayedByApp = new(StringComparer.Ordinal);
    private Dictionary<int, double> _userTagWeights = new();
    private List<int> _topAnchorTags = new();
    private List<SteamStoreItem> _allUninstalledGames = new();

    private string _countryCode;
    private string _currencyCode = "COP";
    private bool _regionResolved;

    public SteamStoreService()
    {
        _countryCode = DetectInitialCountryCode();
        _currencyCode = MapCountryToDefaultCurrency(_countryCode);
        RefreshLocalSteamState();
    }

    public SteamAccountProfile? ActiveAccount { get; private set; }

    public string CountryCode => _countryCode;

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(14)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) GameLauncher/1.0");
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("es-419,es;q=0.9,en;q=0.7");
        return client;
    }

    private static string DetectInitialCountryCode()
    {
        try
        {
            var twoLetter = RegionInfo.CurrentRegion.TwoLetterISORegionName;
            if (!string.IsNullOrWhiteSpace(twoLetter) && twoLetter.Length == 2)
                return twoLetter.ToUpperInvariant();
        }
        catch { }

        return "CO";
    }

    private static string MapCountryToDefaultCurrency(string cc) => cc.ToUpperInvariant() switch
    {
        "CO" => "COP",
        "MX" => "MXN",
        "CL" => "CLP",
        "PE" => "PEN",
        "BR" => "BRL",
        "UY" => "UYU",
        "CR" => "CRC",
        "ES" => "EUR",
        _ => "USD"
    };

    public void RefreshLocalSteamState()
    {
        var steamDir = SteamArtworkResolver.FindSteamDirectory();
        if (string.IsNullOrWhiteSpace(steamDir) || !Directory.Exists(steamDir))
        {
            lock (_stateGate)
            {
                _installedAppIds = new HashSet<string>(StringComparer.Ordinal);
                _ownedLibraryAppIds = new HashSet<string>(StringComparer.Ordinal);
                _playtimeByApp = new Dictionary<string, int>(StringComparer.Ordinal);
                _lastPlayedByApp = new Dictionary<string, long>(StringComparer.Ordinal);
                _allUninstalledGames = new List<SteamStoreItem>();
                ActiveAccount = null;
            }
            return;
        }

        var appInfoMap = SteamAppInfoReader.ReadAll(steamDir);
        var installed = ScanInstalledSteamApps(steamDir);
        var (accountRaw, userLibraryIds, playtimes, lastPlayed) = ReadActiveUserData(steamDir);
        var globalCacheIds = ScanLocalLibraryCacheIds(steamDir);

        // Unir IDs de la cuenta activa + biblioteca familiar cacheada en este cliente de Steam
        var candidateOwnedIds = new HashSet<string>(userLibraryIds, StringComparer.Ordinal);
        foreach (var id in globalCacheIds)
            candidateOwnedIds.Add(id);
        foreach (var id in installed)
            candidateOwnedIds.Add(id);

        // Filtrar estrictamente JUEGOS reales usando appinfo.vdf (descarta DLCs, Tools, Redistributables, Music)
        var realOwnedGames = new HashSet<string>(StringComparer.Ordinal);
        var uninstalledItems = new List<SteamStoreItem>();

        foreach (var appId in candidateOwnedIds)
        {
            if (ExcludedNonGameAppIds.Contains(appId))
                continue;

            bool isInstalled = installed.Contains(appId);
            if (appInfoMap.TryGetValue(appId, out var info))
            {
                if (!info.IsRealGame)
                    continue;

                realOwnedGames.Add(appId);
                if (isInstalled)
                    continue;

                playtimes.TryGetValue(appId, out var mins);
                lastPlayed.TryGetValue(appId, out var lp);

                var localHorizontal = SteamArtworkResolver.TryFindLocalHorizontalHeader(appId, steamDir);
                var headerPath = !string.IsNullOrWhiteSpace(localHorizontal)
                    ? localHorizontal!
                    : BuildFastlyHeaderWithFallback(appId, string.Empty);

                uninstalledItems.Add(new SteamStoreItem
                {
                    AppId = appId,
                    Title = info.Name,
                    HeaderImageUrl = headerPath,
                    HeroImageUrl = SteamArtworkResolver.TryFindLocalCacheFile(appId, isHero: true, steamDir)
                                   ?? SteamArtworkResolver.ResolveHero(appId, steamDir),
                    IsFree = false,
                    FinalPriceFormatted = mins >= 6 ? FormatPlaytimeShort(mins) : "LISTO PARA INSTALAR",
                    FullControllerSupport = string.Equals(info.ControllerSupport, "full", StringComparison.OrdinalIgnoreCase),
                    Metascore = info.MetacriticScore?.ToString(),
                    RecommendationReason = mins >= 6 ? $"Jugado {FormatPlaytimeShort(mins)}" : "En tu biblioteca Steam",
                    PlaytimeMinutes = mins,
                    LastPlayedUnix = lp,
                    Ownership = SteamOwnershipStatus.OwnedInLibrary
                });
            }
            else if (isInstalled)
            {
                realOwnedGames.Add(appId);
            }
        }

        // Ordenar por prioridad personal: más horas jugadas -> jugado más reciente -> alfabético
        uninstalledItems.Sort((a, b) =>
        {
            int cmpPlay = b.PlaytimeMinutes.CompareTo(a.PlaytimeMinutes);
            if (cmpPlay != 0) return cmpPlay;

            int cmpLast = b.LastPlayedUnix.CompareTo(a.LastPlayedUnix);
            if (cmpLast != 0) return cmpLast;

            return string.Compare(a.Title, b.Title, StringComparison.CurrentCultureIgnoreCase);
        });

        // Calcular perfil de afinidad de etiquetas según horas reales jugadas
        var (tagWeights, anchorTags, topLabels) = ComputeUserTagAffinities(
            realOwnedGames, playtimes, lastPlayed, appInfoMap);

        SteamAccountProfile? finalAccount = null;
        if (accountRaw != null)
        {
            finalAccount = new SteamAccountProfile
            {
                SteamId64 = accountRaw.SteamId64,
                AccountName = accountRaw.AccountName,
                PersonaName = accountRaw.PersonaName,
                LocalLibraryCount = realOwnedGames.Count,
                InstalledCount = installed.Count,
                UninstalledGamesCount = uninstalledItems.Count,
                TopAffinityLabels = topLabels
            };
        }

        lock (_stateGate)
        {
            _installedAppIds = installed;
            _ownedLibraryAppIds = realOwnedGames;
            _playtimeByApp = playtimes;
            _lastPlayedByApp = lastPlayed;
            _userTagWeights = tagWeights;
            _topAnchorTags = anchorTags;
            _allUninstalledGames = uninstalledItems;
            ActiveAccount = finalAccount;
        }
    }

    public IReadOnlyList<SteamStoreItem> GetAllMyUninstalledGames()
    {
        lock (_stateGate)
        {
            return _allUninstalledGames.ToList();
        }
    }

    public SteamOwnershipStatus GetOwnershipStatus(string appId)
    {
        if (string.IsNullOrWhiteSpace(appId))
            return SteamOwnershipStatus.NotOwned;

        lock (_stateGate)
        {
            if (_installedAppIds.Contains(appId))
                return SteamOwnershipStatus.Installed;

            if (_ownedLibraryAppIds.Contains(appId))
                return SteamOwnershipStatus.OwnedInLibrary;
        }

        return SteamOwnershipStatus.NotOwned;
    }

    public async Task<IReadOnlyList<SteamStoreItem>> GetCategoryItemsAsync(
        SteamStoreCategory category,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        RefreshLocalSteamState();

        if (category == SteamStoreCategory.MyLibrary)
        {
            return GetAllMyUninstalledGames();
        }

        await EnsureRegionResolvedAsync(cancellationToken).ConfigureAwait(false);

        if (!forceRefresh &&
            _categoryCache.TryGetValue(category, out var cached) &&
            (DateTime.UtcNow - cached.FetchedUtc).TotalMinutes < 8)
        {
            foreach (var item in cached.Items)
                item.Ownership = GetOwnershipStatus(item.AppId);
            return cached.Items;
        }

        IReadOnlyList<SteamStoreItem> items = category switch
        {
            SteamStoreCategory.ForYou => await BuildPersonalizedForYouAsync(cancellationToken).ConfigureAwait(false),
            SteamStoreCategory.Wishlist => await FetchLiveWishlistAsync(cancellationToken).ConfigureAwait(false),
            SteamStoreCategory.BigDeals => SortUnownedFirst(
                await QueryStoreSearchHtmlAsync("specials=1&filter=topsellers&category1=998", 44, cancellationToken).ConfigureAwait(false)),
            SteamStoreCategory.ControllerFriendly => MarkControllerAndSort(
                await QueryStoreSearchHtmlAsync("category2=28&filter=topsellers&category1=998", 40, cancellationToken).ConfigureAwait(false)),
            SteamStoreCategory.Trending => SortUnownedFirst(
                await QueryStoreSearchHtmlAsync("filter=topsellers&category1=998", 40, cancellationToken).ConfigureAwait(false)),
            _ => Array.Empty<SteamStoreItem>()
        };

        _categoryCache[category] = (DateTime.UtcNow, items);
        return items;
    }

    public async Task<IReadOnlyList<SteamStoreItem>> SearchAsync(
        string query,
        CancellationToken cancellationToken = default)
    {
        var trimmed = (query ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            return Array.Empty<SteamStoreItem>();

        RefreshLocalSteamState();
        await EnsureRegionResolvedAsync(cancellationToken).ConfigureAwait(false);

        // 1. Coincidencias instantáneas en la propia cuenta del usuario (listas para instalar)
        List<SteamStoreItem> localMatches;
        lock (_stateGate)
        {
            localMatches = _allUninstalledGames
                .Where(g => g.Title.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
                .Take(16)
                .ToList();
        }

        // 2. Búsqueda global en la Tienda de Steam con reseñas y descuentos reales
        var remoteMatches = await QueryStoreSearchHtmlAsync(
            $"term={Uri.EscapeDataString(trimmed)}&category1=998",
            36,
            cancellationToken).ConfigureAwait(false);

        var merged = new List<SteamStoreItem>(localMatches.Count + remoteMatches.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var local in localMatches)
        {
            if (seen.Add(local.AppId))
                merged.Add(local);
        }

        foreach (var remote in remoteMatches)
        {
            if (seen.Add(remote.AppId))
                merged.Add(remote);
        }

        return merged;
    }

    private async Task<IReadOnlyList<SteamStoreItem>> BuildPersonalizedForYouAsync(CancellationToken ct)
    {
        List<int> anchors;
        Dictionary<int, double> weights;
        lock (_stateGate)
        {
            anchors = _topAnchorTags.Count > 0 ? _topAnchorTags.ToList() : new List<int> { 1695, 1685, 19 };
            weights = new Dictionary<int, double>(_userTagWeights);
        }

        // Consultar en paralelo los 3 clústeres de mayor afinidad del jugador + ofertas top
        var queryTasks = anchors.Take(3)
            .Select(tag => QueryStoreSearchHtmlWithTagsAsync($"tags={tag}&filter=topsellers&category1=998", 22, ct))
            .Concat(new[]
            {
                QueryStoreSearchHtmlWithTagsAsync("specials=1&filter=topsellers&category1=998", 20, ct)
            })
            .ToArray();

        var batches = await Task.WhenAll(queryTasks).ConfigureAwait(false);

        var scored = new List<(SteamStoreItem Item, double Score)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var batch in batches)
        {
            foreach (var (item, rowTags) in batch)
            {
                if (!seen.Add(item.AppId))
                    continue;

                // Excluir lo que el usuario YA tiene instalado o comprado para que "Para Ti"
                // sea 100 % descubrimiento atractivo y útil
                if (item.Ownership != SteamOwnershipStatus.NotOwned)
                    continue;

                double affinityScore = 0;
                var matchedNames = new List<string>();
                foreach (var t in rowTags)
                {
                    if (weights.TryGetValue(t, out var w))
                    {
                        affinityScore += w;
                    }
                    if (!GenericMetaTags.Contains(t) &&
                        TagNamesEs.TryGetValue(t, out var label) &&
                        !matchedNames.Contains(label))
                    {
                        matchedNames.Add(label);
                    }
                }

                // Ignorar candidatos de la bolsa de ofertas si no cruzan con ningún gusto del usuario
                if (affinityScore <= 0 && matchedNames.Count == 0)
                    continue;

                double reviewBonus = (item.ReviewPositivePercent ?? 78) * 0.45;
                double discountBonus = item.IsDiscounted ? Math.Min(35, item.DiscountPercent * 0.45) : 0;
                double totalScore = affinityScore + reviewBonus + discountBonus;

                if (matchedNames.Count > 0)
                {
                    item.RecommendationReason = "🎯 " + string.Join(" · ", matchedNames.Take(2));
                }
                else
                {
                    item.RecommendationReason = "🎯 Recomendado para ti";
                }

                scored.Add((item, totalScore));
            }
        }

        return scored
            .OrderByDescending(x => x.Score)
            .Take(40)
            .Select(x => x.Item)
            .ToList();
    }

    private async Task<IReadOnlyList<SteamStoreItem>> FetchLiveWishlistAsync(CancellationToken ct)
    {
        var steamId64 = ActiveAccount?.SteamId64;
        if (string.IsNullOrWhiteSpace(steamId64))
            return Array.Empty<SteamStoreItem>();

        var url = $"https://api.steampowered.com/IWishlistService/GetWishlist/v1/?steamid={Uri.EscapeDataString(steamId64)}";
        using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
            return Array.Empty<SteamStoreItem>();

        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("response", out var respNode) ||
            !respNode.TryGetProperty("items", out var itemsArr) ||
            itemsArr.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<SteamStoreItem>();
        }

        var rawWish = new List<(string AppId, long DateAdded)>();
        foreach (var el in itemsArr.EnumerateArray())
        {
            var id = ReadIdString(el, "appid");
            var added = ReadInt64(el, "date_added");
            if (!string.IsNullOrWhiteSpace(id) && !ExcludedNonGameAppIds.Contains(id))
                rawWish.Add((id, added));
        }

        if (rawWish.Count == 0)
            return Array.Empty<SteamStoreItem>();

        var orderedIds = rawWish
            .OrderByDescending(w => w.DateAdded)
            .Take(36)
            .ToList();

        using var throttle = new SemaphoreSlim(5, 5);
        var tasks = orderedIds.Select(async entry =>
        {
            await throttle.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var details = await GetAppDetailsAsync(entry.AppId, ct).ConfigureAwait(false);
                if (details == null)
                    return null;

                bool discounted = details.DiscountPercent > 0;
                return new SteamStoreItem
                {
                    AppId = details.AppId,
                    Title = details.Title,
                    HeaderImageUrl = details.HeaderImageUrl,
                    HeroImageUrl = details.BackgroundUrl ?? SteamArtworkResolver.ResolveHero(details.AppId),
                    IsFree = details.IsFree,
                    IsDiscounted = discounted,
                    DiscountPercent = details.DiscountPercent,
                    OriginalPriceFormatted = details.OriginalPriceFormatted,
                    FinalPriceFormatted = details.FinalPriceFormatted,
                    FullControllerSupport = string.Equals(details.ControllerSupport, "full", StringComparison.OrdinalIgnoreCase),
                    Metascore = details.Metascore?.ToString(),
                    RecommendationReason = discounted ? "🔥 ¡En oferta en tus Deseados!" : "★ En tu Lista de Deseados",
                    LastPlayedUnix = entry.DateAdded,
                    Ownership = GetOwnershipStatus(details.AppId)
                };
            }
            catch
            {
                return null;
            }
            finally
            {
                throttle.Release();
            }
        }).ToArray();

        var resolved = (await Task.WhenAll(tasks).ConfigureAwait(false))
            .Where(x => x != null)
            .Select(x => x!)
            .ToList();

        // Mostrar primero los juegos de la Lista de Deseados que están en oferta ahora mismo
        return resolved
            .OrderByDescending(i => i.IsDiscounted)
            .ThenByDescending(i => i.DiscountPercent)
            .ThenByDescending(i => i.LastPlayedUnix)
            .ToList();
    }

    private async Task EnsureRegionResolvedAsync(CancellationToken ct)
    {
        if (_regionResolved)
            return;

        try
        {
            using var resp = await Http.GetAsync("https://store.steampowered.com/api/featuredcategories?l=spanish", ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var m = Regex.Match(json, "\"currency\"\\s*:\\s*\"(?<cur>[A-Z]{3})\"");
                if (m.Success)
                {
                    _currencyCode = m.Groups["cur"].Value;
                    var mapped = MapCurrencyToCountryCode(_currencyCode);
                    if (!string.IsNullOrWhiteSpace(mapped))
                        _countryCode = mapped!;
                }
            }
        }
        catch { }
        finally
        {
            _regionResolved = true;
        }
    }

    private async Task<IReadOnlyList<SteamStoreItem>> QueryStoreSearchHtmlAsync(
        string queryParams,
        int count,
        CancellationToken ct)
    {
        var withTags = await QueryStoreSearchHtmlWithTagsAsync(queryParams, count, ct).ConfigureAwait(false);
        return withTags.Select(x => x.Item).ToList();
    }

    private async Task<List<(SteamStoreItem Item, List<int> Tags)>> QueryStoreSearchHtmlWithTagsAsync(
        string queryParams,
        int count,
        CancellationToken ct)
    {
        var url = $"https://store.steampowered.com/search/results/?query=&start=0&count={count}&{queryParams}&ndl=1&l=spanish&cc={_countryCode}&infinite=1";
        using var resp = await Http.GetAsync(url, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("results_html", out var htmlProp) ||
            htmlProp.ValueKind != JsonValueKind.String)
        {
            return new List<(SteamStoreItem, List<int>)>();
        }

        var html = htmlProp.GetString() ?? string.Empty;
        var list = new List<(SteamStoreItem, List<int>)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (Match row in SearchRowRegex.Matches(html))
        {
            var appId = row.Groups["id"].Value;
            if (string.IsNullOrWhiteSpace(appId) || ExcludedNonGameAppIds.Contains(appId) || !seen.Add(appId))
                continue;

            var fullAnchor = row.Value;
            var body = row.Groups["body"].Value;

            var titleMatch = RowTitleRegex.Match(body);
            if (!titleMatch.Success)
                continue;

            var title = WebUtility.HtmlDecode(titleMatch.Groups["t"].Value).Trim();
            if (string.IsNullOrWhiteSpace(title))
                continue;

            var imgSrc = RowImgRegex.Match(body).Groups["src"].Value;
            var headerUrl = BuildFastlyHeaderWithFallback(appId, imgSrc);

            var rowTags = new List<int>();
            var tagMatch = RowTagIdsRegex.Match(fullAnchor);
            if (tagMatch.Success)
            {
                foreach (var part in tagMatch.Groups["tags"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (int.TryParse(part.Trim(), out var tid))
                        rowTags.Add(tid);
                }
            }

            int discountPct = 0;
            var discMatch = RowDiscountPctRegex.Match(body);
            if (discMatch.Success)
                int.TryParse(discMatch.Groups["pct"].Value, out discountPct);

            string origPrice = CleanSteamPriceText(RowOrigPriceRegex.Match(body).Groups["p"].Value);
            string finalPrice = CleanSteamPriceText(RowFinalPriceRegex.Match(body).Groups["p"].Value);
            bool isFree = false;

            if (string.IsNullOrWhiteSpace(finalPrice))
            {
                var plainMatch = RowPlainPriceRegex.Match(body);
                if (plainMatch.Success)
                {
                    var stripped = Regex.Replace(plainMatch.Groups["p"].Value, "<[^>]+>", " ");
                    finalPrice = CleanSteamPriceText(stripped);
                }
            }

            var centsMatch = RowPriceFinalAttrRegex.Match(body);
            long finalCents = centsMatch.Success && long.TryParse(centsMatch.Groups["cents"].Value, out var cVal) ? cVal : -1;

            if (finalCents == 0 ||
                finalPrice.Contains("Free", StringComparison.OrdinalIgnoreCase) ||
                finalPrice.Contains("Gratis", StringComparison.OrdinalIgnoreCase) ||
                finalPrice.Contains("gratuito", StringComparison.OrdinalIgnoreCase))
            {
                isFree = true;
                finalPrice = "GRATIS";
            }
            else if (string.IsNullOrWhiteSpace(finalPrice) && finalCents > 0)
            {
                finalPrice = FormatPriceFromCents(finalCents, _currencyCode);
            }
            else if (string.IsNullOrWhiteSpace(finalPrice))
            {
                finalPrice = "Ver en tienda";
            }

            int? reviewPct = null;
            string? reviewSummary = null;
            var tipMatch = RowReviewTooltipRegex.Match(body);
            if (tipMatch.Success)
            {
                var decodedTip = WebUtility.HtmlDecode(tipMatch.Groups["tip"].Value);
                var firstLine = decodedTip.Split(new[] { "<br>", "<br/>", "\n" }, StringSplitOptions.RemoveEmptyEntries)
                    .FirstOrDefault()?.Trim();
                var pctMatch = ReviewPercentRegex.Match(decodedTip);
                if (pctMatch.Success && int.TryParse(pctMatch.Groups["pct"].Value, out var pctVal))
                {
                    reviewPct = pctVal;
                    reviewSummary = $"★ {pctVal}% positivas";
                }
                else if (!string.IsNullOrWhiteSpace(firstLine))
                {
                    reviewSummary = $"★ {firstLine}";
                }
            }

            int mins = 0;
            lock (_stateGate)
            {
                _playtimeByApp.TryGetValue(appId, out mins);
            }

            var item = new SteamStoreItem
            {
                AppId = appId,
                Title = title,
                HeaderImageUrl = headerUrl,
                HeroImageUrl = SteamArtworkResolver.ResolveHero(appId),
                IsFree = isFree,
                IsDiscounted = discountPct > 0,
                DiscountPercent = discountPct,
                OriginalPriceFormatted = discountPct > 0 ? origPrice : string.Empty,
                FinalPriceFormatted = finalPrice,
                Currency = _currencyCode,
                ReviewPositivePercent = reviewPct,
                ReviewSummary = reviewSummary,
                RecommendationReason = reviewSummary,
                PlaytimeMinutes = mins,
                Ownership = GetOwnershipStatus(appId)
            };

            list.Add((item, rowTags));
        }

        return list;
    }

    private static IReadOnlyList<SteamStoreItem> SortUnownedFirst(IReadOnlyList<SteamStoreItem> items) =>
        items.OrderBy(i => i.Ownership != SteamOwnershipStatus.NotOwned ? 1 : 0).ToList();

    private static IReadOnlyList<SteamStoreItem> MarkControllerAndSort(IReadOnlyList<SteamStoreItem> items)
    {
        foreach (var item in items)
            item.FullControllerSupport = true;

        return SortUnownedFirst(items);
    }

    public async Task<SteamStoreAppDetails?> GetAppDetailsAsync(
        string appId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(appId))
            return null;

        int localPlaytime = 0;
        lock (_stateGate)
        {
            _playtimeByApp.TryGetValue(appId, out localPlaytime);
        }

        if (_detailsCache.TryGetValue(appId, out var cached))
        {
            cached.Ownership = GetOwnershipStatus(appId);
            cached.PlaytimeMinutes = localPlaytime;
            return cached;
        }

        await EnsureRegionResolvedAsync(cancellationToken).ConfigureAwait(false);

        var url = $"https://store.steampowered.com/api/appdetails?appids={Uri.EscapeDataString(appId)}&l=spanish&cc={_countryCode}";
        using var response = await Http.GetAsync(url, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (!root.TryGetProperty(appId, out var appNode) ||
            appNode.ValueKind != JsonValueKind.Object ||
            !appNode.TryGetProperty("success", out var successProp) ||
            !successProp.GetBoolean() ||
            !appNode.TryGetProperty("data", out var data) ||
            data.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var appType = ReadString(data, "type");
        if (!string.IsNullOrWhiteSpace(appType) &&
            !string.Equals(appType, "game", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(appType, "demo", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var title = WebUtility.HtmlDecode(ReadString(data, "name") ?? $"App {appId}");
        var shortDesc = WebUtility.HtmlDecode(ReadString(data, "short_description") ?? string.Empty);
        var isFree = data.TryGetProperty("is_free", out var freeEl) && freeEl.ValueKind == JsonValueKind.True;
        var headerImg = ReadString(data, "header_image") ?? BuildFastlyHeaderWithFallback(appId, string.Empty);
        var bgRaw = ReadString(data, "background_raw") ?? ReadString(data, "background");
        var controllerSupport = ReadString(data, "controller_support");

        int discountPct = 0;
        string origFormatted = string.Empty;
        string finalFormatted = isFree ? "GRATIS" : "Ver en tienda";

        if (data.TryGetProperty("price_overview", out var price) && price.ValueKind == JsonValueKind.Object)
        {
            discountPct = (int)ReadInt64(price, "discount_percent");
            origFormatted = CleanSteamPriceText(ReadString(price, "initial_formatted") ?? string.Empty);
            var finalStr = CleanSteamPriceText(ReadString(price, "final_formatted") ?? string.Empty);
            if (!string.IsNullOrWhiteSpace(finalStr))
                finalFormatted = finalStr;
        }

        var genres = new List<string>();
        if (data.TryGetProperty("genres", out var genresArr) && genresArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var g in genresArr.EnumerateArray())
            {
                var desc = ReadString(g, "description");
                if (!string.IsNullOrWhiteSpace(desc))
                    genres.Add(WebUtility.HtmlDecode(desc));
            }
        }

        var developers = new List<string>();
        if (data.TryGetProperty("developers", out var devsArr) && devsArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var d in devsArr.EnumerateArray())
            {
                if (d.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(d.GetString()))
                    developers.Add(WebUtility.HtmlDecode(d.GetString()!));
            }
        }

        string? releaseDate = null;
        if (data.TryGetProperty("release_date", out var relObj) && relObj.ValueKind == JsonValueKind.Object)
        {
            releaseDate = WebUtility.HtmlDecode(ReadString(relObj, "date") ?? string.Empty);
        }

        int? metascore = null;
        if (data.TryGetProperty("metacritic", out var metaObj) &&
            metaObj.ValueKind == JsonValueKind.Object &&
            metaObj.TryGetProperty("score", out var scoreEl) &&
            scoreEl.TryGetInt32(out var scoreVal))
        {
            metascore = scoreVal;
        }

        var screenshots = new List<string>();
        if (data.TryGetProperty("screenshots", out var shotsArr) && shotsArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var shot in shotsArr.EnumerateArray())
            {
                var full = ReadString(shot, "path_full") ?? ReadString(shot, "path_thumbnail");
                if (!string.IsNullOrWhiteSpace(full))
                {
                    screenshots.Add(full);
                    if (screenshots.Count >= 8)
                        break;
                }
            }
        }

        bool hasMovies = false;
        string? movieName = null;
        string? movieThumb = null;
        if (data.TryGetProperty("movies", out var moviesArr) &&
            moviesArr.ValueKind == JsonValueKind.Array &&
            moviesArr.GetArrayLength() > 0)
        {
            hasMovies = true;
            var firstMovie = moviesArr[0];
            movieName = WebUtility.HtmlDecode(ReadString(firstMovie, "name") ?? "Tráiler oficial");
            movieThumb = ReadString(firstMovie, "thumbnail");
        }

        var details = new SteamStoreAppDetails
        {
            AppId = appId,
            Title = title,
            ShortDescription = shortDesc,
            HeaderImageUrl = headerImg,
            BackgroundUrl = screenshots.FirstOrDefault() ?? bgRaw,
            IsFree = isFree,
            DiscountPercent = discountPct,
            OriginalPriceFormatted = origFormatted,
            FinalPriceFormatted = finalFormatted,
            ControllerSupport = controllerSupport,
            Genres = genres,
            Developers = developers,
            ReleaseDate = releaseDate,
            Metascore = metascore,
            Screenshots = screenshots,
            HasMovies = hasMovies,
            FirstMovieName = movieName,
            FirstMovieThumbnail = movieThumb,
            PlaytimeMinutes = localPlaytime,
            Ownership = GetOwnershipStatus(appId)
        };

        _detailsCache[appId] = details;
        return details;
    }

    public bool StartSteamInstall(string appId)
    {
        if (string.IsNullOrWhiteSpace(appId))
            return false;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = $"steam://install/{appId.Trim()}",
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"[SteamStore] Error lanzando steam://install/{appId}", ex);
            return false;
        }
    }

    public bool OpenInSteamClientStore(string appId)
    {
        if (string.IsNullOrWhiteSpace(appId))
            return false;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = $"steam://store/{appId.Trim()}",
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"[SteamStore] Error lanzando steam://store/{appId}", ex);
            return false;
        }
    }

    private static (Dictionary<int, double> Weights, List<int> Anchors, List<string> TopLabels) ComputeUserTagAffinities(
        HashSet<string> ownedRealGameIds,
        Dictionary<string, int> playtimes,
        Dictionary<string, long> lastPlayed,
        IReadOnlyDictionary<string, LocalSteamAppInfo> appInfoMap)
    {
        var scores = new Dictionary<int, double>();
        long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        foreach (var appId in ownedRealGameIds)
        {
            if (ExcludedNonGameAppIds.Contains(appId) || !appInfoMap.TryGetValue(appId, out var info))
                continue;

            playtimes.TryGetValue(appId, out var mins);
            lastPlayed.TryGetValue(appId, out var lp);

            // Dar mucho mayor peso a los juegos donde el usuario realmente invirtió horas
            double hoursWeight = mins > 0
                ? Math.Log10(mins + 10) * (1.0 + Math.Min(3.0, mins / 600.0))
                : 0.35;

            if (lp > 0 && (nowUnix - lp) < 86400L * 120)
                hoursWeight *= 1.35; // Bonus por jugados en los últimos 4 meses

            int limit = Math.Min(6, info.StoreTags.Count);
            for (int i = 0; i < limit; i++)
            {
                int tag = info.StoreTags[i];
                double rankFactor = 1.0 - (i * 0.11);
                scores[tag] = (scores.TryGetValue(tag, out var cur) ? cur : 0) + (hoursWeight * rankFactor);
            }
        }

        var anchors = scores
            .Where(kv => !GenericMetaTags.Contains(kv.Key) && TagNamesEs.ContainsKey(kv.Key))
            .OrderByDescending(kv => kv.Value)
            .Select(kv => kv.Key)
            .Take(4)
            .ToList();

        if (anchors.Count == 0)
            anchors.AddRange(new[] { 1695, 1685, 19 });

        var labels = anchors
            .Select(t => TagNamesEs.TryGetValue(t, out var name) ? name : string.Empty)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Take(3)
            .ToList();

        return (scores, anchors, labels);
    }

    private static string BuildFastlyHeaderWithFallback(string appId, string fallbackUrl)
    {
        var primary = $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{appId}/header.jpg";
        return string.IsNullOrWhiteSpace(fallbackUrl)
            ? primary
            : $"{primary}|{fallbackUrl}";
    }

    private static string CleanSteamPriceText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var decoded = WebUtility.HtmlDecode(raw).Trim();
        decoded = Regex.Replace(decoded, "\\s+", " ");
        // En monedas sin centavos como COP/CLP, quitar ",00" final para mejor lectura en tarjetas
        if (decoded.EndsWith(",00", StringComparison.Ordinal))
            decoded = decoded.Substring(0, decoded.Length - 3);

        return decoded;
    }

    private static string FormatPlaytimeShort(int minutes)
    {
        double hours = minutes / 60.0;
        return hours >= 10
            ? $"{hours:0} h jugadas"
            : $"{hours:0.0} h jugadas";
    }

    private static string FormatPriceFromCents(long cents, string currency)
    {
        if (cents <= 0)
            return "GRATIS";

        var amount = cents / 100.0m;
        var upper = (currency ?? "USD").ToUpperInvariant();

        return upper switch
        {
            "COP" => "COL$ " + amount.ToString("#,0", new CultureInfo("es-CO")),
            "CLP" => "CLP$ " + amount.ToString("#,0", new CultureInfo("es-CL")),
            "ARS" => "ARS$ " + amount.ToString("#,0.##", new CultureInfo("es-AR")),
            "MXN" => "Mex$ " + amount.ToString("#,0.00", new CultureInfo("es-MX")),
            "PEN" => "S/. " + amount.ToString("0.00", CultureInfo.InvariantCulture),
            "BRL" => "R$ " + amount.ToString("#,0.00", new CultureInfo("pt-BR")),
            "EUR" => amount.ToString("0.00", new CultureInfo("es-ES")) + " €",
            "USD" => "US$ " + amount.ToString("0.00", CultureInfo.InvariantCulture),
            _ => $"{upper} {amount:#,0.##}"
        };
    }

    private static string? MapCurrencyToCountryCode(string? currency) =>
        (currency ?? string.Empty).ToUpperInvariant() switch
        {
            "COP" => "CO",
            "MXN" => "MX",
            "ARS" => "AR",
            "CLP" => "CL",
            "PEN" => "PE",
            "BRL" => "BR",
            "UYU" => "UY",
            "CRC" => "CR",
            "EUR" => "ES",
            _ => null
        };

    private static HashSet<string> ScanInstalledSteamApps(string steamDir)
    {
        var installed = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var libraryDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steamDir };
            var vdfPath = Path.Combine(steamDir, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdfPath))
            {
                var content = File.ReadAllText(vdfPath);
                foreach (Match m in Regex.Matches(content, "\"([A-Za-z]:\\\\[^\"]+)\""))
                {
                    var dir = m.Groups[1].Value.Replace("\\\\", "\\");
                    if (Directory.Exists(dir))
                        libraryDirs.Add(dir);
                }
            }

            foreach (var lib in libraryDirs)
            {
                var appsDir = Path.Combine(lib, "steamapps");
                if (!Directory.Exists(appsDir))
                    continue;

                foreach (var acf in Directory.GetFiles(appsDir, "appmanifest_*.acf"))
                {
                    try
                    {
                        var text = File.ReadAllText(acf);
                        if (!Regex.IsMatch(text, "\"StateFlags\"\\s+\"4\""))
                            continue;

                        var idMatch = Regex.Match(text, "\"appid\"\\s+\"(?<id>\\d+)\"");
                        var dirMatch = Regex.Match(text, "\"installdir\"\\s+\"(?<dir>[^\"]+)\"");
                        if (idMatch.Success && dirMatch.Success)
                        {
                            var gameFolder = Path.Combine(appsDir, "common", dirMatch.Groups["dir"].Value);
                            if (Directory.Exists(gameFolder))
                                installed.Add(idMatch.Groups["id"].Value);
                        }
                    }
                    catch { }
                }
            }
        }
        catch { }

        return installed;
    }

    private static HashSet<string> ScanLocalLibraryCacheIds(string steamDir)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var cacheRoot = Path.Combine(steamDir, "appcache", "librarycache");
            if (!Directory.Exists(cacheRoot))
                return set;

            foreach (var dir in Directory.GetDirectories(cacheRoot))
            {
                var name = Path.GetFileName(dir);
                if (!string.IsNullOrEmpty(name) && name.All(char.IsDigit))
                    set.Add(name);
            }
        }
        catch { }

        return set;
    }

    private static (
        SteamAccountProfile? Profile,
        HashSet<string> UserLibraryIds,
        Dictionary<string, int> PlaytimeByApp,
        Dictionary<string, long> LastPlayedByApp) ReadActiveUserData(string steamDir)
    {
        var userIds = new HashSet<string>(StringComparer.Ordinal);
        var playtimes = new Dictionary<string, int>(StringComparer.Ordinal);
        var lastPlayed = new Dictionary<string, long>(StringComparer.Ordinal);

        try
        {
            var loginVdf = Path.Combine(steamDir, "config", "loginusers.vdf");
            if (!File.Exists(loginVdf))
                return (null, userIds, playtimes, lastPlayed);

            var content = File.ReadAllText(loginVdf);
            string? bestId64 = null;
            string bestAccount = string.Empty;
            string bestPersona = string.Empty;
            long bestScore = -1;

            foreach (Match block in LoginUserBlockRegex.Matches(content))
            {
                var id64 = block.Groups["id"].Value;
                var body = block.Groups["body"].Value;

                var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (Match kv in VdfKeyValueRegex.Matches(body))
                    dict[kv.Groups["key"].Value] = kv.Groups["val"].Value;

                dict.TryGetValue("AccountName", out var accName);
                dict.TryGetValue("PersonaName", out var persona);
                dict.TryGetValue("MostRecent", out var mostRecent);
                dict.TryGetValue("AutoLogin", out var autoLogin);
                dict.TryGetValue("timestamp", out var tsStr);
                long.TryParse(tsStr, out var ts);

                long score = ts;
                if (mostRecent == "1") score += 10_000_000_000L;
                if (autoLogin == "1") score += 5_000_000_000L;

                if (score > bestScore)
                {
                    bestScore = score;
                    bestId64 = id64;
                    bestAccount = accName ?? string.Empty;
                    bestPersona = !string.IsNullOrWhiteSpace(persona) ? persona : (accName ?? "Steam");
                }
            }

            if (string.IsNullOrEmpty(bestId64))
                return (null, userIds, playtimes, lastPlayed);

            if (ulong.TryParse(bestId64, out var id64Num) && id64Num > SteamId64Base)
            {
                var accountId32 = (id64Num - SteamId64Base).ToString(CultureInfo.InvariantCulture);
                var userDir = Path.Combine(steamDir, "userdata", accountId32);

                // 1. Todos los JSON de librarycache del usuario activo (juegos propios + préstamo familiar)
                var userLibCache = Path.Combine(userDir, "config", "librarycache");
                if (Directory.Exists(userLibCache))
                {
                    foreach (var file in Directory.GetFiles(userLibCache, "*.json"))
                    {
                        var stem = Path.GetFileNameWithoutExtension(file);
                        if (!string.IsNullOrEmpty(stem) && stem != "0" && stem.All(char.IsDigit))
                            userIds.Add(stem);
                    }
                }

                // 2. Horas jugadas (Playtime en minutos) y última sesión (LastPlayed) en localconfig.vdf
                var localConfigPath = Path.Combine(userDir, "config", "localconfig.vdf");
                if (File.Exists(localConfigPath))
                {
                    var lcText = File.ReadAllText(localConfigPath);
                    foreach (Match m in LocalConfigAppBlockRegex.Matches(lcText))
                    {
                        var appId = m.Groups["appid"].Value;
                        var body = m.Groups["body"].Value;

                        var mLp = Regex.Match(body, "\"LastPlayed\"\\s+\"(?<v>\\d+)\"");
                        if (mLp.Success && long.TryParse(mLp.Groups["v"].Value, out var lpVal) && lpVal > 0)
                        {
                            lastPlayed[appId] = lpVal;
                            userIds.Add(appId);
                        }

                        var mPt = Regex.Match(body, "\"Playtime\"\\s+\"(?<v>\\d+)\"");
                        if (mPt.Success && int.TryParse(mPt.Groups["v"].Value, out var ptVal) && ptVal > 0)
                        {
                            playtimes[appId] = ptVal;
                            userIds.Add(appId);
                        }
                    }
                }
            }

            var profile = new SteamAccountProfile
            {
                SteamId64 = bestId64,
                AccountName = bestAccount,
                PersonaName = bestPersona
            };

            return (profile, userIds, playtimes, lastPlayed);
        }
        catch
        {
            return (null, userIds, playtimes, lastPlayed);
        }
    }

    private static string? ReadString(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el))
            return null;

        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString(),
            JsonValueKind.Number => el.GetRawText(),
            _ => null
        };
    }

    private static string ReadIdString(JsonElement obj, string prop) =>
        ReadString(obj, prop) ?? string.Empty;

    private static long ReadInt64(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el))
            return 0;

        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var val))
            return val;

        if (el.ValueKind == JsonValueKind.String && long.TryParse(el.GetString(), out var parsed))
            return parsed;

        return 0;
    }
}
