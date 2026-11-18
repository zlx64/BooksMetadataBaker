using System.Net;
using System.Net.Http;
using System.Text;
using BooksMetadataBaker.Models;
using BooksMetadataBaker.Services.Integration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BooksMetadataBaker.Tests;

public class GoogleBooksServiceTests
{
    private sealed class SequenceHandler : HttpMessageHandler
    {
        private readonly (HttpStatusCode Status, string Json)[] responses;
        public int Calls;
        public List<Uri> Uris { get; } = [];

        public SequenceHandler(params (HttpStatusCode Status, string Json)[] responses) =>
            this.responses = responses;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var (status, json) = responses[Math.Min(Calls, responses.Length - 1)];
            Calls++;
            Uris.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }

    private static GoogleBooksService Create(HttpMessageHandler handler, string? apiKey = null, string? lang = null)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["PdfLibrary:GoogleBooks:ApiKey"] = apiKey,
                ["PdfLibrary:GoogleBooks:Lang"] = lang
            })
            .Build();
        return new GoogleBooksService(
            new HttpClient(handler) { BaseAddress = new Uri("https://www.googleapis.com/books/v1/volumes") },
            config, NullLogger<GoogleBooksService>.Instance);
    }

    private static string Volume(string title, string? description = null, string? publisher = null)
    {
        var desc = description is null ? "" : $"\"description\":\"{description}\",";
        var pub = publisher is null ? "" : $"\"publisher\":\"{publisher}\",";
        return $$"""
            {"items":[
              {"id":"v1",
               "volumeInfo":{
                 "title":"{{title}}",
                 "subtitle":"A Subtitle",
                 "authors":["Author A","Author B"],
                 {{desc}}
                 {{pub}}
                 "publishedDate":"2020-05-01",
                 "pageCount":215,
                 "categories":["Fiction","Fiction"],
                 "language":"en",
                 "industryIdentifiers":[{"type":"ISBN_13","identifier":"9781234567890"},{"type":"ISBN_10","identifier":"1234567890"}],
                 "infoLink":"https://books.google.com/books?id=v1"
               },
               "searchInfo":{"textSnippet":"A snippet."}
              }
            ]}
            """;
    }

    [Fact]
    public async Task BookType_MapsVolumeInfo()
    {
        var handler = new SequenceHandler((HttpStatusCode.OK, Volume("Some Book", "A <b>great</b> story.", "Acme Press")));
        var svc = Create(handler);

        var meta = await svc.TryFetchAsync("Some Book", BookType.Book, CancellationToken.None);

        Assert.Equal("Some Book", meta["Title"]);
        Assert.Equal("A Subtitle", meta["Subtitle"]);
        Assert.Equal("Author A, Author B", meta["Authors"]);
        Assert.Equal("A great story.", meta["Description"]);   // HTML stripped
        Assert.Equal("Acme Press", meta["Publisher"]);
        Assert.Equal("2020-05-01", meta["PublishedDate"]);
        Assert.Equal("215", meta["PageCount"]);
        Assert.Equal("Fiction, Fiction", meta["Categories"]);  // join does not dedupe (downstream GetGenres does)
        Assert.Equal("en", meta["Language"]);
        Assert.Equal("9781234567890", meta["ISBN13"]);
        Assert.Equal("1234567890", meta["ISBN10"]);
        Assert.Equal("A snippet.", meta["Snippet"]);
        Assert.Equal("https://books.google.com/books?id=v1", meta["SourceUrl"]);
        Assert.Equal("GoogleBooks", meta["Source"]);
    }

    [Fact]
    public async Task MangaType_SkipsGoogleBooksEntirely()
    {
        var handler = new SequenceHandler((HttpStatusCode.OK, "{}"));
        var svc = Create(handler);

        var meta = await svc.TryFetchAsync("Some Manga", BookType.Manga, CancellationToken.None);

        Assert.Empty(meta);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task PickBest_PrefersTitleMatchOverFirstWithDescription()
    {
        // items[0] has a description but an unrelated title; items[1] starts
        // with the searched title but has no description — the title match wins.
        var json = """
            {"items":[
              {"volumeInfo":{"title":"Completely Different","description":"Has a description."}},
              {"volumeInfo":{"title":"Some Book Vol. 1"}}
            ]}
            """;
        var handler = new SequenceHandler((HttpStatusCode.OK, json));
        var svc = Create(handler);

        var meta = await svc.TryFetchAsync("Some Book Vol. 1", BookType.Book, CancellationToken.None);

        Assert.Equal("Some Book Vol. 1", meta["Title"]);
    }

    [Fact]
    public async Task EmptyItems_ReturnsEmptyDict()
    {
        var handler = new SequenceHandler((HttpStatusCode.OK, "{\"totalItems\":0}"));
        var svc = Create(handler);

        var meta = await svc.TryFetchAsync("Unknown Book", BookType.Book, CancellationToken.None);

        Assert.Empty(meta);
    }

    [Fact]
    public async Task ApiKey_WhenConfigured_IsSentInUrl()
    {
        var withKey = new SequenceHandler((HttpStatusCode.OK, "{}"));
        var withoutKey = new SequenceHandler((HttpStatusCode.OK, "{}"));

        await Create(withKey, apiKey: "secret-key").TryFetchAsync("Some Book", BookType.Book, CancellationToken.None);
        await Create(withoutKey).TryFetchAsync("Some Book", BookType.Book, CancellationToken.None);

        Assert.Contains("key=secret-key", withKey.Uris[0].Query);
        Assert.DoesNotContain("key=", withoutKey.Uris[0].Query);
    }

    [Fact]
    public async Task VolumeMarker_CleanedFromQuery()
    {
        // "My Book Vol. 3" should widen the query with a cleaned variant
        // ("My Book" OR "My Book Vol. 3"), not strip the volume silently.
        var handler = new SequenceHandler((HttpStatusCode.OK, "{}"));
        var svc = Create(handler);

        await svc.TryFetchAsync("My Book Vol. 3", BookType.Book, CancellationToken.None);

        // The query is URL-encoded — compare against the encoded quoted term.
        Assert.Contains(Uri.EscapeDataString("\"My Book\""), handler.Uris[0].Query);
    }

    [Fact]
    public async Task Transient503_IsRetriedThenSucceeds()
    {
        // Google intermittently returns 503; one transient failure must be
        // retried (the second attempt succeeds).
        var handler = new SequenceHandler(
            (HttpStatusCode.ServiceUnavailable, "{}"),
            (HttpStatusCode.OK, Volume("Some Book")));
        var svc = Create(handler);

        var meta = await svc.TryFetchAsync("Some Book", BookType.Book, CancellationToken.None);

        Assert.Equal(2, handler.Calls);
        Assert.Equal("Some Book", meta["Title"]);
    }

    [Fact]
    public async Task NonTransient404_ReturnsEmptyWithoutRetry()
    {
        var handler = new SequenceHandler((HttpStatusCode.NotFound, "{}"));
        var svc = Create(handler);

        var meta = await svc.TryFetchAsync("Some Book", BookType.Book, CancellationToken.None);

        Assert.Empty(meta);
        Assert.Equal(1, handler.Calls);
    }
}
