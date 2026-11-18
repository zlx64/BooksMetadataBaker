using Microsoft.Extensions.Caching.Memory;

namespace BooksMetadataBaker.Services;

public class AggregatedMetadataService(
    IEnumerable<IMetadataSource> sources,
    ILogger<AggregatedMetadataService> logger,
    IConfiguration config,
    IMemoryCache cache)
    : IAggregatedMetadataService
{
    private static readonly string DefaultSourceOrder = "AniList,GoogleBooks,ComicVine";
    private static readonly TimeSpan DefaultCacheTtl = TimeSpan.FromMinutes(5);

    private readonly List<IMetadataSource> orderedSources = OrderSources(sources, config);

    // Baking N volumes of one series fires N uploads; without caching that is
    // N identical AniList/GoogleBooks/ComicVine lookups. Results are cached
    // per (title, type) for a short TTL. Configure with
    // Tools:MetadataCacheSeconds (0 disables). Empty results are never cached
    // — a failed lookup should be retried rather than pinned.
    private readonly TimeSpan? cacheTtl = ResolveCacheTtl(config);

    public async Task<Dictionary<string, string>> FetchMetadataAsync(string title, BookType type, CancellationToken ct = default)
    {
        logger.LogInformation("Fetching aggregated metadata for Title={Title} Type={Type} SourceOrder={Order}",
            title, type, string.Join(",", orderedSources.Select(s => s.GetType().Name)));

        var cacheKey = CacheKey(title, type);
        if (cacheTtl is not null
            && cache.TryGetValue(cacheKey, out Dictionary<string, string>? cached)
            && cached is not null)
        {
            logger.LogDebug("Metadata cache hit for Title={Title} Type={Type}", title, type);
            return new Dictionary<string, string>(cached, StringComparer.OrdinalIgnoreCase);
        }

        var baseMeta = await TryAllSourcesAsync(title, type, ct);

        // Emptiness must be judged before NormalizeTitles — normalization
        // always fills the Title* keys with the fallback title, which would
        // pin a completely failed lookup for the whole TTL.
        var fetchedAnything = baseMeta.Count > 0;
        NormalizeTitles(baseMeta, title);

        if (cacheTtl is not null && fetchedAnything)
            cache.Set(cacheKey, new Dictionary<string, string>(baseMeta, StringComparer.OrdinalIgnoreCase), cacheTtl.Value);

        return baseMeta;
    }

    private async Task<Dictionary<string, string>> TryAllSourcesAsync(string searchTitle, BookType type, CancellationToken ct)
    {
        var results = await Task.WhenAll(orderedSources.Select(s => s.TryFetchAsync(searchTitle, type, ct)));

        for (var i = 0; i < orderedSources.Count; i++)
        {
            var source = orderedSources[i].GetType().Name;
            var dict = results[i];
            logger.LogInformation("Metadata source {Source} returned {Count} field(s) for {Title}{Keys}",
                source, dict.Count, searchTitle,
                dict.Count > 0 ? " (" + string.Join(',', dict.Keys) + ")" : string.Empty);
        }

        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dict in results)
        {
            foreach (var kv in dict)
            {
                if (!merged.ContainsKey(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                    merged[kv.Key] = kv.Value;
            }
        }
        return merged;
    }

    private static string CacheKey(string title, BookType type) =>
        $"metadata:v1:{type}:{title.Trim().ToLowerInvariant()}";

    private static TimeSpan? ResolveCacheTtl(IConfiguration config)
    {
        var raw = config["Tools:MetadataCacheSeconds"];
        if (raw is null || !int.TryParse(raw, out var seconds))
            return DefaultCacheTtl;
        return seconds > 0 ? TimeSpan.FromSeconds(seconds) : null;
    }

    private static List<IMetadataSource> OrderSources(IEnumerable<IMetadataSource> sources, IConfiguration config)
    {
        var order = (config["Tools:SourceOrder"] ?? DefaultSourceOrder)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return sources
            .OrderBy(s =>
            {
                var name = s.GetType().Name;
                var idx = Array.FindIndex(order, o => name.StartsWith(o, StringComparison.OrdinalIgnoreCase));
                return idx == -1 ? int.MaxValue : idx;
            })
            .ToList();
    }

    private static void NormalizeTitles(Dictionary<string, string> meta, string fallbackTitle)
    {
        var english = meta.TryGetValue("TitleEnglish", out var te) ? te : null;
        var romaji = meta.TryGetValue("TitleRomaji", out var tr) ? tr : null;
        var native = meta.TryGetValue("TitleNative", out var tn) ? tn : null;
        var plain = meta.TryGetValue("Title", out var tPlain) ? tPlain : null;

        meta["Title"] = plain ?? fallbackTitle;
        meta["TitleEnglish"] = english ?? fallbackTitle;
        meta["TitleRomaji"] = romaji ?? fallbackTitle;
        meta["TitleNative"] = native ?? fallbackTitle;
    }
}
