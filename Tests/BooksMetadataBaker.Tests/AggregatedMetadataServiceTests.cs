using BooksMetadataBaker.Models;
using BooksMetadataBaker.Services;
using BooksMetadataBaker.Services.Abstract;
using BooksMetadataBaker.Services.Helpers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BooksMetadataBaker.Tests;

public class AggregatedMetadataServiceTests
{
    private sealed class SourceA : IMetadataSource
    {
        private readonly Dictionary<string, string> data;
        public SourceA(Dictionary<string, string> data) => this.data = data;
        public Task<Dictionary<string, string>> TryFetchAsync(string title, BookType type, CancellationToken ct) =>
            Task.FromResult(new Dictionary<string, string>(data, StringComparer.OrdinalIgnoreCase));
    }

    private sealed class SourceB : IMetadataSource
    {
        private readonly Dictionary<string, string> data;
        public SourceB(Dictionary<string, string> data) => this.data = data;
        public Task<Dictionary<string, string>> TryFetchAsync(string title, BookType type, CancellationToken ct) =>
            Task.FromResult(new Dictionary<string, string>(data, StringComparer.OrdinalIgnoreCase));
    }

    // Returns data once, then empty — lets tests observe how often the source
    // was actually consulted and whether empty results get pinned by the cache.
    private sealed class CountingSource : IMetadataSource
    {
        public int Calls;
        private readonly Dictionary<string, string> data;
        public CountingSource(Dictionary<string, string> data) => this.data = data;
        public Task<Dictionary<string, string>> TryFetchAsync(string title, BookType type, CancellationToken ct)
        {
            Calls++;
            var result = Calls == 1 ? new Dictionary<string, string>(data, StringComparer.OrdinalIgnoreCase) : [];
            return Task.FromResult(result);
        }
    }

    private static AggregatedMetadataService CreateService(
        IEnumerable<IMetadataSource> sources,
        IDictionary<string, string?>? extraConfig = null)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(extraConfig ?? new Dictionary<string, string?>())
            .Build();
        return new AggregatedMetadataService(sources, NullLogger<AggregatedMetadataService>.Instance, config,
            new MemoryCache(new MemoryCacheOptions()));
    }

    [Fact]
    public async Task Merge_FirstSourceWinsPerKey()
    {
        var service = CreateService(new IMetadataSource[]
        {
            new SourceA(new() { ["Title"] = "From A", ["Authors"] = "A Author", ["Description"] = "A desc" }),
            new SourceB(new() { ["Title"] = "From B", ["Publisher"] = "B Publisher" })
        });

        var meta = await service.FetchMetadataAsync("Some Book", BookType.Book);

        Assert.Equal("From A", meta["Title"]);
        Assert.Equal("A Author", meta["Authors"]);
        Assert.Equal("B Publisher", meta["Publisher"]);
    }

    [Fact]
    public async Task Merge_SourceOrderConfigChangesPriority()
    {
        var service = CreateService(
            new IMetadataSource[]
            {
                new SourceA(new() { ["Title"] = "From A" }),
                new SourceB(new() { ["Title"] = "From B" })
            },
            new Dictionary<string, string?> { ["Tools:SourceOrder"] = "SourceB,SourceA" });

        var meta = await service.FetchMetadataAsync("Some Book", BookType.Book);

        Assert.Equal("From B", meta["Title"]);
    }

    [Fact]
    public async Task Merge_SourceOrderWinsOverExactTitleMatch()
    {
        // Regression: an exact Title match in a later source must not steal
        // priority from the first source in the configured order (AniList data
        // must keep winning over a same-named Google Books hit for LightNovels).
        var service = CreateService(new IMetadataSource[]
        {
            new SourceA(new() { ["Title"] = "Different Title", ["Description"] = "A desc" }),
            new SourceB(new() { ["Title"] = "My Book", ["Description"] = "B desc", ["Publisher"] = "B Pub" })
        });

        var meta = await service.FetchMetadataAsync("My Book", BookType.Book);

        Assert.Equal("Different Title", meta["Title"]);
        Assert.Equal("A desc", meta["Description"]);
        Assert.Equal("B Pub", meta["Publisher"]);
    }

    [Fact]
    public async Task Merge_AniListSeriesTitleBeatsGoogleBooksVolumeTitle()
    {
        // e2e finding (keyed Google Books run): for a LightNovel matched on
        // AniList, Google Books also returns a plain "Title" — but it is a
        // volume-specific edition title ("… Vol. 8"). The per-field first-wins
        // merge must keep AniList's series-level title and series start year.
        var service = CreateService(new IMetadataSource[]
        {
            new SourceA(new()
            {
                ["Title"] = "Grimgar of Fantasy and Ash",
                ["TitleEnglish"] = "Grimgar of Fantasy and Ash",
                ["Authors"] = "Ao Juumonji",
                ["StartDate"] = "2013-06-25",
                ["Source"] = "AniList"
            }),
            new SourceB(new()
            {
                ["Title"] = "Grimgar of Fantasy and Ash (Light Novel) Vol. 8",
                ["Authors"] = "Ao Jyumonji",
                ["PublishedDate"] = "2018-10-30",
                ["Publisher"] = "National Geographic Books",
                ["Source"] = "GoogleBooks"
            })
        });

        var meta = await service.FetchMetadataAsync("Grimgar of Fantasy and Ash", BookType.LightNovel);

        Assert.Equal("Grimgar of Fantasy and Ash", meta["Title"]);
        Assert.Equal("Ao Juumonji", meta["Authors"]);
        Assert.Equal("AniList", meta["Source"]);
        // GB-only fields still merge in…
        Assert.Equal("National Geographic Books", meta["Publisher"]);
        // …and the series start year wins over the edition publication year.
        Assert.Equal(2013, MetadataHelpers.ExtractYear(meta));
    }

    [Fact]
    public async Task Merge_SourceOrderConfigMatchesClassNamesByPrefix()
    {
        // Production sources are named AniListService/GoogleBooksService/ComicVineService,
        // while config uses short names (AniList/GoogleBooks/ComicVine).
        var service = CreateService(
            new IMetadataSource[]
            {
                new SourceA(new() { ["Title"] = "From A" }),
                new SourceB(new() { ["Title"] = "From B" })
            },
            new Dictionary<string, string?> { ["Tools:SourceOrder"] = "sourceb, SOURCEA" });

        var meta = await service.FetchMetadataAsync("Some Book", BookType.Book);

        Assert.Equal("From B", meta["Title"]);
    }

    [Fact]
    public async Task NormalizeTitles_FallsBackToSearchTitle()
    {
        var service = CreateService(new IMetadataSource[]
        {
            new SourceA(new() { ["TitleEnglish"] = "English Title" })
        });

        var meta = await service.FetchMetadataAsync("Search Title", BookType.Book);

        Assert.Equal("Search Title", meta["Title"]);
        Assert.Equal("English Title", meta["TitleEnglish"]);
        Assert.Equal("Search Title", meta["TitleRomaji"]);
        Assert.Equal("Search Title", meta["TitleNative"]);
    }

    [Fact]
    public async Task Merge_EmptyValuesAreSkipped()
    {
        var service = CreateService(new IMetadataSource[]
        {
            new SourceA(new() { ["Title"] = "  " }),
            new SourceB(new() { ["Title"] = "Real Title" })
        });

        var meta = await service.FetchMetadataAsync("Fallback", BookType.Book);

        Assert.Equal("Real Title", meta["Title"]);
    }

    [Fact]
    public async Task Cache_SecondFetchForSameTitleSkipsSources()
    {
        // Baking N volumes of one series must not fire N identical lookups.
        var source = new CountingSource(new() { ["Title"] = "My Manga" });
        var service = CreateService(new IMetadataSource[] { source });

        var first = await service.FetchMetadataAsync("My Manga", BookType.Manga);
        var second = await service.FetchMetadataAsync("My Manga", BookType.Manga);

        Assert.Equal(1, source.Calls);
        Assert.Equal("My Manga", second["Title"]);
    }

    [Fact]
    public async Task Cache_ReturnedDictionaryIsACopy_CallerMutationsDoNotPoisonIt()
    {
        var source = new CountingSource(new() { ["Title"] = "My Manga" });
        var service = CreateService(new IMetadataSource[] { source });

        var first = await service.FetchMetadataAsync("My Manga", BookType.Manga);
        first["Title"] = "Poisoned";

        var second = await service.FetchMetadataAsync("My Manga", BookType.Manga);

        Assert.Equal("My Manga", second["Title"]);
    }

    [Fact]
    public async Task Cache_DifferentTypesAreCachedSeparately()
    {
        var source = new CountingSource(new() { ["Title"] = "My Manga" });
        var service = CreateService(new IMetadataSource[] { source });

        await service.FetchMetadataAsync("My Manga", BookType.Manga);
        await service.FetchMetadataAsync("My Manga", BookType.Comic);

        Assert.Equal(2, source.Calls);
    }

    [Fact]
    public async Task Cache_EmptyResultsAreNotPinned()
    {
        // A lookup where every source came back empty must be retried on the
        // next file, not served from the cache for the whole TTL (the Title*
        // keys are normalization fallbacks, not real metadata).
        var source = new EmptyFirstSource();
        var service = CreateService(new IMetadataSource[] { source });

        var first = await service.FetchMetadataAsync("My Manga", BookType.Manga);
        var second = await service.FetchMetadataAsync("My Manga", BookType.Manga);

        // First (empty) lookup was not cached — the second went back to the source.
        Assert.Equal(2, source.Calls);
        Assert.Equal("My Manga", second["Title"]);
    }

    private sealed class EmptyFirstSource : IMetadataSource
    {
        public int Calls;
        public Task<Dictionary<string, string>> TryFetchAsync(string title, BookType type, CancellationToken ct)
        {
            Calls++;
            var result = Calls == 1 ? [] : new Dictionary<string, string> { ["Title"] = "My Manga" };
            return Task.FromResult(result);
        }
    }

    [Fact]
    public async Task Cache_DisabledByConfig_SourcesHitEveryTime()
    {
        var source = new CountingSource(new() { ["Title"] = "My Manga" });
        var service = CreateService(
            new IMetadataSource[] { source },
            new Dictionary<string, string?> { ["Tools:MetadataCacheSeconds"] = "0" });

        await service.FetchMetadataAsync("My Manga", BookType.Manga);
        await service.FetchMetadataAsync("My Manga", BookType.Manga);

        Assert.Equal(2, source.Calls);
    }
}
