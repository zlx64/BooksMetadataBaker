using System.Net;
using System.Text.Json;
using BooksMetadataBaker.Services.Settings;
using BooksMetadataBaker.Startup;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BooksMetadataBaker.Tests;

/// <summary>
/// GET /health through the real service and middleware setup (TestServer).
/// </summary>
public sealed class HealthCheckTests : IAsyncLifetime
{
    private const string ApiKey = "test-health-key";
    private readonly string dir = Path.Combine(Path.GetTempPath(), $"health_tests_{Guid.NewGuid():N}");
    private readonly List<WebApplication> apps = [];

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(Path.Combine(dir, "config"));
        Directory.CreateDirectory(Path.Combine(dir, "library"));
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        foreach (var app in apps)
            await app.DisposeAsync();
        try { Directory.Delete(dir, recursive: true); } catch { /* ignore */ }
    }

    private async Task<HttpClient> StartAsync(Dictionary<string, string?> settings)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = dir,
            EnvironmentName = "Production"
        });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Services.AddSingleton(SettingsStore.InConfigDir(Path.Combine(dir, "config")));
        builder.Services.ConfigureServices(builder.Configuration);
        var app = builder.Build();
        app.ConfigureMiddleware();
        await app.StartAsync();
        apps.Add(app);
        return app.GetTestClient();
    }

    private Dictionary<string, string?> Settings(string? root = null) => new()
    {
        ["PdfLibrary:RootFolder"] = root ?? Path.Combine(dir, "library"),
        ["Auth:ApiKey"] = ApiKey,
        // Absolute paths that do not exist: tools are reported missing on any machine.
        ["Tools:EbookMetaPath"] = Path.Combine(dir, "missing", "ebook-meta"),
        ["Tools:SevenZipPath"] = Path.Combine(dir, "missing", "7z"),
    };

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage resp) =>
        JsonDocument.Parse(await resp.Content.ReadAsStringAsync()).RootElement;

    [Fact]
    public async Task Health_NoApiKeyNeeded_WhileApiIsProtected()
    {
        var client = await StartAsync(Settings());

        var health = await client.GetAsync("/health");
        var api = await client.GetAsync("/api/settings");

        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, api.StatusCode);
    }

    [Fact]
    public async Task Health_MissingTools_IsDegradedWith200()
    {
        var client = await StartAsync(Settings());

        var resp = await client.GetAsync("/health");
        var json = await JsonAsync(resp);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("Degraded", json.GetProperty("status").GetString());
        var checks = json.GetProperty("checks");
        Assert.Equal("Healthy", checks.GetProperty("config").GetProperty("status").GetString());
        Assert.Equal("Healthy", checks.GetProperty("library").GetProperty("status").GetString());
        Assert.Equal("Degraded", checks.GetProperty("tools").GetProperty("status").GetString());
        Assert.Contains("ebook-meta", checks.GetProperty("tools").GetProperty("description").GetString());
    }

    [Fact]
    public async Task Health_MissingLibraryFolder_Is503()
    {
        var client = await StartAsync(Settings(root: Path.Combine(dir, "no-such-library")));

        var resp = await client.GetAsync("/health");
        var json = await JsonAsync(resp);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, resp.StatusCode);
        Assert.Equal("Unhealthy", json.GetProperty("status").GetString());
        Assert.Equal("Unhealthy", json.GetProperty("checks").GetProperty("library").GetProperty("status").GetString());
    }

    [Fact]
    public async Task Health_DoesNotExposePathsOrKeys()
    {
        var client = await StartAsync(Settings());

        var body = await (await client.GetAsync("/health")).Content.ReadAsStringAsync();

        Assert.DoesNotContain(dir, body);
        Assert.DoesNotContain(dir.Replace("\\", "\\\\"), body);
        Assert.DoesNotContain(ApiKey, body);
    }

    [Fact]
    public async Task Health_IsNotRateLimited()
    {
        var settings = Settings();
        settings["RateLimiting:UploadPermitLimit"] = "1";
        var client = await StartAsync(settings);

        for (var i = 0; i < 5; i++)
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
    }

    [Fact]
    public async Task Probe_ReturnsOneWhenNothingListens()
    {
        Assert.Equal(1, await HealthChecks.ProbeAsync("http://127.0.0.1:1/health"));
    }

    [Fact]
    public void IsWritable_FalseForMissingFolder_TrueForTempFolder()
    {
        Assert.False(HealthChecks.IsWritable(Path.Combine(dir, "nope")));
        Assert.True(HealthChecks.IsWritable(dir));
        Assert.Empty(Directory.GetFiles(dir)); // probe file is removed
    }
}
