namespace GameLauncher.Discovery.Implementations;

using GameLauncher.Common.Contracts;
using GameLauncher.Common.Models;
using GameLauncher.Common.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Servicio híbrido para Epic Games dentro del módulo Tienda:
/// 1. Lee todos los juegos en propiedad de la cuenta local de Epic desde catcache.bin
///    (Base64 UTF-8 JSON del Epic Games Launcher) cruzándolos con los manifests .item instalados.
/// 2. Consulta los juegos gratuitos semanales y próximos regalos oficiales de Epic Games Store
///    (freeGamesPromotions con discountPercentage == 0) en español y moneda regional.
/// 3. Lanza protocolos com.epicgames.launcher:// para instalar o abrir fichas en el cliente Epic.
/// </summary>
public sealed class EpicStoreService : IEpicStoreService
{
    private const string EpicFreeGamesWebUrl = "https://store.epicgames.com/es-ES/free-games";

    private static readonly HttpClient Http = CreateHttpClient();

    private static readonly string[] ExcludedCategoryPaths =
    {
        "addons",
        "dlc",
        "engines",
        "plugins",
        "digitalextras",
        "mods",
        "editors",
        "audience"
    };

    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    private List<SteamStoreItem> _ownedGames = new();
    private Dictionary<string, EpicManifestRecord> _installedByAppName = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, EpicManifestRecord> _installedByCatalogId = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _ownedNamespaces = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _ownedCatalogIds = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _ownedNormalizedTitles = new(StringComparer.OrdinalIgnoreCase);

    private IReadOnlyList<SteamStoreItem>? _cachedFreeGames;
    private DateTime _freeFetchedUtc = DateTime.MinValue;
    private DateTime _ownedFetchedUtc = DateTime.MinValue;

    public int OwnedGamesCount => _ownedGames.Count;

    public int InstalledGamesCount => _installedByAppName.Count;

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(14)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) GameLauncher/1.0");
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("es-ES,es;q=0.9,en;q=0.7");
        return client;
    }

    public async Task RefreshLocalEpicStateAsync(CancellationToken cancellationToken = default)
    {
        await _refreshLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var installedByApp = new Dictionary<string, EpicManifestRecord>(StringComparer.OrdinalIgnoreCase);
            var installedByCat = new Dictionary<string, EpicManifestRecord>(StringComparer.OrdinalIgnoreCase);

            var manifestsDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Epic", "EpicGamesLauncher", "Data", "Manifests");

            if (Directory.Exists(manifestsDir))
            {
                foreach (var file in Directory.GetFiles(manifestsDir, "*.item"))
                {
                    var rec = await EpicManifestReader.TryParseAsync(file).ConfigureAwait(false);
                    if (rec == null)
                        continue;

                    installedByApp[rec.AppName] = rec;
                    if (!string.IsNullOrWhiteSpace(rec.CatalogItemId))
                        installedByCat[rec.CatalogItemId!] = rec;
                }
            }

            var ownedList = new List<SteamStoreItem>();
            var ownedNs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ownedCat = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ownedTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenAppKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var catCachePath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Epic", "EpicGamesLauncher", "Data", "Catalog", "catcache.bin");

            if (File.Exists(catCachePath))
            {
                try
                {
                    string base64;
                    using (var fs = new FileStream(catCachePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var sr = new StreamReader(fs, Encoding.UTF8))
                    {
                        base64 = await sr.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
                    }

                    if (!string.IsNullOrWhiteSpace(base64))
                    {
                        var bytes = Convert.FromBase64String(base64.Trim());
                        var json = Encoding.UTF8.GetString(bytes);
                        using var doc = JsonDocument.Parse(json);

                        if (doc.RootElement.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var el in doc.RootElement.EnumerateArray())
                            {
                                var parsed = TryParseCatalogCacheEntry(el, installedByApp, installedByCat);
                                if (parsed == null)
                                    continue;

                                if (!seenAppKeys.Add(parsed.Value.DedupeKey))
                                    continue;

                                ownedList.Add(parsed.Value.Item);
                                if (!string.IsNullOrWhiteSpace(parsed.Value.Namespace))
                                    ownedNs.Add(parsed.Value.Namespace);
                                if (!string.IsNullOrWhiteSpace(parsed.Value.CatalogId))
                                    ownedCat.Add(parsed.Value.CatalogId);
                                ownedTitles.Add(NormalizeTitle(parsed.Value.Item.Title));
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Error("[EpicStore] Error leyendo catcache.bin", ex);
                }
            }

            // Asegurar que cualquier juego instalado por manifest .item esté presente aunque falte catcache.bin
            foreach (var rec in installedByApp.Values)
            {
                if (!seenAppKeys.Add(rec.AppName))
                    continue;

                ownedTitles.Add(NormalizeTitle(rec.DisplayName));
                if (!string.IsNullOrWhiteSpace(rec.CatalogNamespace))
                    ownedNs.Add(rec.CatalogNamespace!);
                if (!string.IsNullOrWhiteSpace(rec.CatalogItemId))
                    ownedCat.Add(rec.CatalogItemId!);

                ownedList.Add(new SteamStoreItem
                {
                    Platform = StorePlatform.Epic,
                    AppId = rec.AppName,
                    Title = rec.DisplayName,
                    Description = "Juego instalado en tu biblioteca local de Epic Games.",
                    HeaderImageUrl = string.Empty,
                    StoreWebUrl = "https://store.epicgames.com/es-ES/",
                    EpicLauncherStoreUri = "com.epicgames.launcher://library",
                    FinalPriceFormatted = "INSTALADO",
                    RecommendationReason = "✓ Instalado · Listo para jugar",
                    Ownership = SteamOwnershipStatus.Installed
                });
            }

            // Ordenar instalados primero y luego alfabéticamente
            ownedList.Sort((a, b) =>
            {
                int ownCmp = (b.Ownership == SteamOwnershipStatus.Installed ? 1 : 0)
                    .CompareTo(a.Ownership == SteamOwnershipStatus.Installed ? 1 : 0);
                if (ownCmp != 0)
                    return ownCmp;

                return string.Compare(a.Title, b.Title, StringComparison.CurrentCultureIgnoreCase);
            });

            _installedByAppName = installedByApp;
            _installedByCatalogId = installedByCat;
            _ownedGames = ownedList;
            _ownedNamespaces = ownedNs;
            _ownedCatalogIds = ownedCat;
            _ownedNormalizedTitles = ownedTitles;
            _ownedFetchedUtc = DateTime.UtcNow;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    public async Task<IReadOnlyList<SteamStoreItem>> GetOwnedGamesAsync(
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        if (forceRefresh || _ownedGames.Count == 0 || (DateTime.UtcNow - _ownedFetchedUtc).TotalMinutes > 3)
        {
            await RefreshLocalEpicStateAsync(cancellationToken).ConfigureAwait(false);
        }

        return _ownedGames.ToList();
    }

    public async Task<IReadOnlyList<SteamStoreItem>> GetFreeGiveawaysAsync(
        string countryCode = "CO",
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        await GetOwnedGamesAsync(forceRefresh: false, cancellationToken).ConfigureAwait(false);

        if (!forceRefresh &&
            _cachedFreeGames != null &&
            (DateTime.UtcNow - _freeFetchedUtc).TotalMinutes < 10)
        {
            return _cachedFreeGames;
        }

        var cc = string.IsNullOrWhiteSpace(countryCode) ? "CO" : countryCode.Trim().ToUpperInvariant();
        var url = $"https://store-site-backend-static-ipv4.ak.epicgames.com/freeGamesPromotions?locale=es-ES&country={cc}&allowCountries={cc}";

        using var resp = await Http.GetAsync(url, cancellationToken).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);

        var activeFree = new List<SteamStoreItem>();
        var upcomingFree = new List<SteamStoreItem>();

        if (doc.RootElement.TryGetProperty("data", out var dataEl) &&
            dataEl.TryGetProperty("Catalog", out var catEl) &&
            catEl.TryGetProperty("searchStore", out var searchEl) &&
            searchEl.TryGetProperty("elements", out var elements) &&
            elements.ValueKind == JsonValueKind.Array)
        {
            var esCulture = new CultureInfo("es-ES");

            foreach (var el in elements.EnumerateArray())
            {
                var title = ReadString(el, "title");
                var id = ReadString(el, "id");
                if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(id))
                    continue;

                if (!el.TryGetProperty("promotions", out var promos) || promos.ValueKind != JsonValueKind.Object)
                    continue;

                var nowPromo = FindZeroCostWindow(promos, "promotionalOffers");
                var nextPromo = nowPromo == null ? FindZeroCostWindow(promos, "upcomingPromotionalOffers") : null;
                if (nowPromo == null && nextPromo == null)
                    continue;

                bool isFreeNow = nowPromo != null;
                var window = nowPromo ?? nextPromo!.Value;

                var desc = ReadString(el, "description") ?? "Promoción gratuita por tiempo limitado en Epic Games Store.";
                var ns = ReadString(el, "namespace") ?? string.Empty;
                var slug = ResolveOfferSlug(el);
                var webUrl = !string.IsNullOrWhiteSpace(slug)
                    ? $"https://store.epicgames.com/es-ES/p/{slug}"
                    : EpicFreeGamesWebUrl;
                var epicStoreUri = !string.IsNullOrWhiteSpace(slug)
                    ? $"com.epicgames.launcher://store/es-ES/p/{slug}"
                    : "com.epicgames.launcher://store";

                var (headerImg, heroImg, shots) = ExtractArtwork(el, resizeCard: true);

                string origFormatted = string.Empty;
                long origPriceNum = 0;
                if (el.TryGetProperty("price", out var priceObj) &&
                    priceObj.TryGetProperty("totalPrice", out var totalObj) &&
                    totalObj.ValueKind == JsonValueKind.Object)
                {
                    origPriceNum = ReadInt64(totalObj, "originalPrice");
                    if (totalObj.TryGetProperty("fmtPrice", out var fmtObj) && fmtObj.ValueKind == JsonValueKind.Object)
                    {
                        origFormatted = (ReadString(fmtObj, "originalPrice") ?? string.Empty).Replace('\u00A0', ' ').Trim();
                    }
                }

                // Comprobar si el usuario ya lo reclamó o lo tiene instalado
                var matchedOwned = FindMatchingOwnedGame(id, ns, title!);
                var ownership = matchedOwned?.Ownership ?? SteamOwnershipStatus.NotOwned;
                var appId = matchedOwned?.AppId ?? id!;
                var installUri = matchedOwned?.EpicInstallUri;

                string reason;
                string finalLabel;
                if (isFreeNow)
                {
                    var endStr = window.EndUtc.HasValue
                        ? window.EndUtc.Value.ToLocalTime().ToString("dd MMM", esCulture)
                        : "esta semana";
                    reason = ownership != SteamOwnershipStatus.NotOwned
                        ? $"✓ Ya reclamado · Gratis hasta {endStr}"
                        : $"🎁 Gratis ahora · Termina el {endStr}";
                    finalLabel = "GRATIS AHORA";
                }
                else
                {
                    var startStr = window.StartUtc.HasValue
                        ? window.StartUtc.Value.ToLocalTime().ToString("dd MMM", esCulture)
                        : "pronto";
                    reason = $"⏳ Próximo regalo · Desde el {startStr}";
                    finalLabel = $"GRATIS EL {startStr.ToUpperInvariant()}";
                }

                var item = new SteamStoreItem
                {
                    Platform = StorePlatform.Epic,
                    AppId = appId,
                    Title = title!,
                    Description = desc,
                    HeaderImageUrl = headerImg,
                    HeroImageUrl = shots.FirstOrDefault() ?? heroImg ?? headerImg,
                    StoreWebUrl = webUrl,
                    EpicInstallUri = installUri,
                    EpicLauncherStoreUri = epicStoreUri,
                    IsUpcomingFree = !isFreeNow,
                    PreviewScreenshots = shots,
                    IsFree = isFreeNow,
                    IsDiscounted = isFreeNow && origPriceNum > 0,
                    DiscountPercent = isFreeNow ? 100 : 0,
                    OriginalPriceFormatted = isFreeNow && origPriceNum > 0 ? origFormatted : string.Empty,
                    FinalPriceFormatted = finalLabel,
                    RecommendationReason = reason,
                    Ownership = ownership
                };

                if (isFreeNow)
                    activeFree.Add(item);
                else
                    upcomingFree.Add(item);
            }
        }

        var combined = activeFree.Concat(upcomingFree).ToList();
        _cachedFreeGames = combined;
        _freeFetchedUtc = DateTime.UtcNow;
        return combined;
    }

    public async Task<IReadOnlyList<SteamStoreItem>> SearchEpicAsync(
        string query,
        string countryCode = "CO",
        CancellationToken cancellationToken = default)
    {
        var trimmed = (query ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            return await GetOwnedGamesAsync(forceRefresh: false, cancellationToken).ConfigureAwait(false);

        var owned = await GetOwnedGamesAsync(forceRefresh: false, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<SteamStoreItem> free = Array.Empty<SteamStoreItem>();
        try
        {
            free = await GetFreeGiveawaysAsync(countryCode, forceRefresh: false, cancellationToken).ConfigureAwait(false);
        }
        catch { }

        var results = new List<SteamStoreItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in free.Concat(owned))
        {
            if (item.Title.Contains(trimmed, StringComparison.OrdinalIgnoreCase) &&
                seen.Add(NormalizeTitle(item.Title)))
            {
                results.Add(item);
            }
        }

        return results;
    }

    public bool StartEpicInstall(SteamStoreItem item)
    {
        if (item == null)
            return false;

        var targetUri = !string.IsNullOrWhiteSpace(item.EpicInstallUri)
            ? item.EpicInstallUri!
            : !string.IsNullOrWhiteSpace(item.AppId)
                ? $"com.epicgames.launcher://apps/{Uri.EscapeDataString(item.AppId)}?action=install"
                : "com.epicgames.launcher://library";

        return LaunchProtocol(targetUri);
    }

    public bool OpenInEpicClient(SteamStoreItem? item = null)
    {
        var uri = !string.IsNullOrWhiteSpace(item?.EpicLauncherStoreUri)
            ? item!.EpicLauncherStoreUri!
            : "com.epicgames.launcher://library";

        return LaunchProtocol(uri);
    }

    private static bool LaunchProtocol(string uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = uri,
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"[EpicStore] Error lanzando protocolo {uri}", ex);
            return false;
        }
    }

    private static (SteamStoreItem Item, string DedupeKey, string Namespace, string CatalogId)? TryParseCatalogCacheEntry(
        JsonElement el,
        Dictionary<string, EpicManifestRecord> installedByApp,
        Dictionary<string, EpicManifestRecord> installedByCat)
    {
        var catalogId = ReadString(el, "id") ?? string.Empty;
        var title = ReadString(el, "title") ?? string.Empty;
        var ns = ReadString(el, "namespace") ?? string.Empty;

        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(catalogId))
            return null;

        // Filtrar únicamente juegos reales (path == "games" y sin categorías de DLC/motor/extras)
        bool hasGamesCategory = false;
        if (el.TryGetProperty("categories", out var cats) && cats.ValueKind == JsonValueKind.Array)
        {
            foreach (var c in cats.EnumerateArray())
            {
                var path = ReadString(c, "path") ?? string.Empty;
                if (path.Equals("games", StringComparison.OrdinalIgnoreCase))
                    hasGamesCategory = true;

                if (ExcludedCategoryPaths.Any(ex =>
                        path.Equals(ex, StringComparison.OrdinalIgnoreCase) ||
                        path.StartsWith(ex + "/", StringComparison.OrdinalIgnoreCase) ||
                        path.EndsWith("/" + ex, StringComparison.OrdinalIgnoreCase)))
                {
                    return null;
                }
            }
        }

        if (!hasGamesCategory)
            return null;

        string appName = string.Empty;
        if (el.TryGetProperty("releaseInfo", out var relArr) &&
            relArr.ValueKind == JsonValueKind.Array &&
            relArr.GetArrayLength() > 0)
        {
            foreach (var r in relArr.EnumerateArray())
            {
                var aid = ReadString(r, "appId");
                if (!string.IsNullOrWhiteSpace(aid))
                {
                    appName = aid!;
                    break;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(appName))
            return null;

        bool isInstalled = installedByApp.TryGetValue(appName, out var instRec) ||
                           installedByCat.TryGetValue(catalogId, out instRec);

        var effectiveAppId = instRec?.AppName ?? appName;
        var desc = ReadString(el, "description");
        if (string.IsNullOrWhiteSpace(desc) || string.Equals(desc, title, StringComparison.OrdinalIgnoreCase))
        {
            desc = isInstalled
                ? "Juego de Epic Games instalado en tu PC y listo para iniciar."
                : "Juego en propiedad en tu cuenta de Epic Games, listo para descargar e instalar.";
        }

        var (headerImg, heroImg, shots) = ExtractArtwork(el, resizeCard: true);
        var installToken = !string.IsNullOrWhiteSpace(ns)
            ? $"{ns}:{catalogId}:{effectiveAppId}"
            : effectiveAppId;
        var installUri = $"com.epicgames.launcher://apps/{Uri.EscapeDataString(installToken)}?action=install";

        var item = new SteamStoreItem
        {
            Platform = StorePlatform.Epic,
            AppId = effectiveAppId,
            Title = title,
            Description = desc,
            HeaderImageUrl = headerImg,
            HeroImageUrl = heroImg ?? headerImg,
            StoreWebUrl = $"https://store.epicgames.com/es-ES/browse?q={Uri.EscapeDataString(title)}&sortBy=relevancy",
            EpicInstallUri = installUri,
            EpicLauncherStoreUri = "com.epicgames.launcher://library",
            PreviewScreenshots = shots,
            FinalPriceFormatted = isInstalled ? "INSTALADO" : "EN PROPIEDAD",
            RecommendationReason = isInstalled
                ? "✓ Instalado · Listo para jugar"
                : "✓ En tu cuenta Epic · Listo para instalar",
            Ownership = isInstalled ? SteamOwnershipStatus.Installed : SteamOwnershipStatus.OwnedInLibrary
        };

        return (item, effectiveAppId, ns, catalogId);
    }

    private SteamStoreItem? FindMatchingOwnedGame(string offerId, string ns, string title)
    {
        var normTitle = NormalizeTitle(title);
        return _ownedGames.FirstOrDefault(g =>
            string.Equals(NormalizeTitle(g.Title), normTitle, StringComparison.OrdinalIgnoreCase) ||
            (!string.IsNullOrWhiteSpace(ns) &&
             g.EpicInstallUri != null &&
             g.EpicInstallUri.Contains(Uri.EscapeDataString(ns + ":"), StringComparison.OrdinalIgnoreCase)) ||
            string.Equals(g.AppId, offerId, StringComparison.OrdinalIgnoreCase));
    }

    private static (DateTime? StartUtc, DateTime? EndUtc)? FindZeroCostWindow(JsonElement promos, string arrayPropName)
    {
        if (!promos.TryGetProperty(arrayPropName, out var outerArr) || outerArr.ValueKind != JsonValueKind.Array)
            return null;

        foreach (var group in outerArr.EnumerateArray())
        {
            if (!group.TryGetProperty("promotionalOffers", out var innerArr) || innerArr.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var offer in innerArr.EnumerateArray())
            {
                if (!offer.TryGetProperty("discountSetting", out var ds) || ds.ValueKind != JsonValueKind.Object)
                    continue;

                // En la API de Epic, discountPercentage == 0 significa que el usuario paga 0 % (100 % GRATIS)
                if (!ds.TryGetProperty("discountPercentage", out var pctEl) ||
                    pctEl.ValueKind != JsonValueKind.Number ||
                    !pctEl.TryGetInt32(out var pctVal) ||
                    pctVal != 0)
                {
                    continue;
                }

                DateTime? start = TryParseUtc(ReadString(offer, "startDate"));
                DateTime? end = TryParseUtc(ReadString(offer, "endDate"));
                return (start, end);
            }
        }

        return null;
    }

    private static DateTime? TryParseUtc(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso))
            return null;

        if (DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
            return dto.UtcDateTime;

        return null;
    }

    private static string? ResolveOfferSlug(JsonElement el)
    {
        if (el.TryGetProperty("catalogNs", out var catNs) &&
            catNs.ValueKind == JsonValueKind.Object &&
            catNs.TryGetProperty("mappings", out var maps) &&
            maps.ValueKind == JsonValueKind.Array)
        {
            foreach (var m in maps.EnumerateArray())
            {
                var type = ReadString(m, "pageType");
                var slug = CleanSlug(ReadString(m, "pageSlug"));
                if (!string.IsNullOrWhiteSpace(slug) &&
                    (string.IsNullOrWhiteSpace(type) || type.Equals("productHome", StringComparison.OrdinalIgnoreCase)))
                {
                    return slug;
                }
            }
        }

        if (el.TryGetProperty("offerMappings", out var offerMaps) && offerMaps.ValueKind == JsonValueKind.Array)
        {
            foreach (var m in offerMaps.EnumerateArray())
            {
                var slug = CleanSlug(ReadString(m, "pageSlug"));
                if (!string.IsNullOrWhiteSpace(slug))
                    return slug;
            }
        }

        var prodSlug = CleanSlug(ReadString(el, "productSlug"));
        if (!string.IsNullOrWhiteSpace(prodSlug))
            return prodSlug;

        var urlSlug = CleanSlug(ReadString(el, "urlSlug"));
        if (!string.IsNullOrWhiteSpace(urlSlug) && !IsHexGuid32(urlSlug!))
            return urlSlug;

        return null;
    }

    private static string? CleanSlug(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var s = raw.Trim().Trim('/');
        if (s.EndsWith("/home", StringComparison.OrdinalIgnoreCase))
            s = s.Substring(0, s.Length - 5);

        return s.Length == 0 || s.Equals("[]", StringComparison.Ordinal) ? null : s;
    }

    private static bool IsHexGuid32(string s) =>
        s.Length == 32 && s.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'));

    private static (string HeaderUrl, string? HeroUrl, List<string> Screenshots) ExtractArtwork(JsonElement el, bool resizeCard)
    {
        string? wide = null;
        string? tall = null;
        string? fallback = null;
        var shots = new List<string>();

        if (el.TryGetProperty("keyImages", out var imgs) && imgs.ValueKind == JsonValueKind.Array)
        {
            foreach (var img in imgs.EnumerateArray())
            {
                var type = ReadString(img, "type") ?? string.Empty;
                var url = ReadString(img, "url");
                if (string.IsNullOrWhiteSpace(url) || !url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    continue;

                fallback ??= url;

                if (type.Equals("DieselGameBox", StringComparison.OrdinalIgnoreCase) ||
                    type.Equals("OfferImageWide", StringComparison.OrdinalIgnoreCase) ||
                    type.Equals("DieselStoreFrontWide", StringComparison.OrdinalIgnoreCase) ||
                    type.Equals("Featured", StringComparison.OrdinalIgnoreCase))
                {
                    wide ??= url;
                }
                else if (type.Equals("DieselGameBoxTall", StringComparison.OrdinalIgnoreCase) ||
                         type.Equals("OfferImageTall", StringComparison.OrdinalIgnoreCase) ||
                         type.Equals("Thumbnail", StringComparison.OrdinalIgnoreCase))
                {
                    tall ??= url;
                }
                else if (type.Equals("featuredMedia", StringComparison.OrdinalIgnoreCase) ||
                         type.Equals("GalleryImage", StringComparison.OrdinalIgnoreCase))
                {
                    if (shots.Count < 8 && !shots.Contains(url, StringComparer.OrdinalIgnoreCase))
                        shots.Add(url);
                }
            }
        }

        var rawBest = wide ?? shots.FirstOrDefault() ?? tall ?? fallback ?? string.Empty;
        var cardUrl = resizeCard ? AppendEpicResizeParam(rawBest, 460) : rawBest;
        var heroUrl = !string.IsNullOrWhiteSpace(wide) ? AppendEpicResizeParam(wide!, 1600) : null;

        return (cardUrl, heroUrl, shots);
    }

    private static string AppendEpicResizeParam(string url, int height)
    {
        if (string.IsNullOrWhiteSpace(url) || url.Contains('?'))
            return url;

        if (url.Contains("epicgames.com/", StringComparison.OrdinalIgnoreCase))
            return $"{url}?h={height}&resize=1";

        return url;
    }

    private static string NormalizeTitle(string title) =>
        new string((title ?? string.Empty).Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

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
