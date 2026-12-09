using System.Net;
using System.Text.Json;
using BooksMetadataBaker.Controllers;
using BooksMetadataBaker.Services.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BooksMetadataBaker.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), $"settings_tests_{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // Ignore cleanup errors
        }
    }

    private SettingsStore NewStore() => SettingsStore.InConfigDir(dir);

    // Layers like Program.cs: appsettings < environment < saved settings.
    private static IConfigurationRoot BuildConfig(SettingsStore store, Dictionary<string, string?>? appsettings = null, Dictionary<string, string?>? env = null)
    {
        var builder = new ConfigurationBuilder()
            .AddInMemoryCollection(appsettings ?? [])
            .AddInMemoryCollection(env ?? []);
        builder.Add(new SettingsConfigurationSource(store));
        return builder.Build();
    }

    // --- Store ---------------------------------------------------------------

    [Fact]
    public void Store_CreatesDatabaseAndSchema_OnFirstUse()
    {
        var store = NewStore();

        Assert.True(File.Exists(Path.Combine(dir, SettingsStore.DatabaseFileName)));
        Assert.Empty(store.GetAll());
    }

    [Fact]
    public void Store_SetUpdateAndRemove_PersistAcrossInstances()
    {
        var store = NewStore();
        store.Set("PdfLibrary:GoogleBooks:ApiKey", "first");
        store.Set("PdfLibrary:GoogleBooks:ApiKey", "second");
        store.Set("Tools:SourceOrder", "AniList");

        var reopened = NewStore();
        Assert.Equal("second", reopened.Get("pdflibrary:googlebooks:apikey")); // keys are case-insensitive
        Assert.Equal(2, reopened.GetAll().Count);

        reopened.Set("Tools:SourceOrder", null);
        Assert.Null(NewStore().Get("Tools:SourceOrder"));
    }

    [Fact]
    public void Store_RaisesChanged_OnSave()
    {
        var store = NewStore();
        var raised = 0;
        store.Changed += () => raised++;

        store.SetMany([new("A", "1"), new("B", "2")]);

        Assert.Equal(1, raised);
    }

    // --- Precedence and live reload -----------------------------------------------

    [Fact]
    public void Precedence_SavedOverridesEnv_WhichOverridesAppsettings()
    {
        var store = NewStore();
        var config = BuildConfig(store,
            appsettings: new() { ["Tools:SourceOrder"] = "AniList", ["Tools:MetadataCacheSeconds"] = "300", ["X"] = "file" },
            env: new() { ["Tools:SourceOrder"] = "GoogleBooks", ["X"] = "env" });

        Assert.Equal("GoogleBooks", config["Tools:SourceOrder"]); // env beats appsettings
        Assert.Equal("300", config["Tools:MetadataCacheSeconds"]);

        store.Set("Tools:SourceOrder", "ComicVine");
        Assert.Equal("ComicVine", config["Tools:SourceOrder"]); // saved beats env, no rebuild needed

        store.Set("Tools:SourceOrder", null);
        Assert.Equal("GoogleBooks", config["Tools:SourceOrder"]); // cleared → env applies again
    }

    [Fact]
    public void LiveReload_FiresConfigurationChangeToken()
    {
        var store = NewStore();
        var config = BuildConfig(store);
        var fired = false;
        config.GetReloadToken().RegisterChangeCallback(_ => fired = true, null);

        store.Set("PdfLibrary:ComicVine:ApiKey", "abc");

        Assert.True(fired);
        Assert.Equal("abc", config["PdfLibrary:ComicVine:ApiKey"]);
    }

    // --- Catalog: masking and validation ----------------------------------------

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("short", "••••••••")]
    [InlineData("12345678", "••••••••78")]
    [InlineData("abcdefghijkl1234", "••••••••1234")]
    public void Mask_NeverRevealsMoreThanLastFour(string? secret, string? expected)
    {
        Assert.Equal(expected, SettingsCatalog.Mask(secret));
    }

    [Theory]
    [InlineData("PdfLibrary:AniList:BaseUrl", "https://graphql.anilist.co", true)]
    [InlineData("PdfLibrary:AniList:BaseUrl", "ftp://x", false)]
    [InlineData("PdfLibrary:AniList:BaseUrl", "not a url", false)]
    [InlineData("Tools:MetadataCacheSeconds", "0", true)]
    [InlineData("Tools:MetadataCacheSeconds", "-1", false)]
    [InlineData("Tools:SourceOrder", "comicvine, anilist", true)]
    [InlineData("Tools:SourceOrder", "AniList,Amazon", false)]
    public void Validate_ChecksKinds(string key, string value, bool valid)
    {
        var error = SettingsCatalog.Validate(SettingsCatalog.Find(key)!, value, out _);

        Assert.Equal(valid, error is null);
    }

    [Fact]
    public void Validate_NormalizesSourceOrder()
    {
        SettingsCatalog.Validate(SettingsCatalog.Find("Tools:SourceOrder")!, " comicvine , anilist ", out var normalized);

        Assert.Equal("ComicVine,AniList", normalized);
    }

    // --- Controller ------------------------------------------------------------

    private (SettingsController Controller, SettingsStore Store) CreateController(Dictionary<string, string?>? env = null)
    {
        var store = NewStore();
        var config = BuildConfig(store, env: env);
        return (new SettingsController(store, config, [], NullLogger<SettingsController>.Instance), store);
    }

    [Fact]
    public void Get_MasksSecrets_AndNeverReturnsThemInFull()
    {
        var (controller, store) = CreateController(new() { ["PdfLibrary:ComicVine:ApiKey"] = "env-comicvine-key-9876" });
        store.Set("PdfLibrary:GoogleBooks:ApiKey", "saved-google-key-1234");

        var ok = Assert.IsType<OkObjectResult>(controller.Get());
        var json = JsonSerializer.Serialize(ok.Value);

        Assert.DoesNotContain("saved-google-key-1234", json);
        Assert.DoesNotContain("env-comicvine-key-9876", json);
        var view = (SettingsController.SettingsView)ok.Value!;
        var google = view.Settings.Single(s => s.Key == "PdfLibrary:GoogleBooks:ApiKey");
        Assert.True(google.Saved);
        Assert.Null(google.Value);
        Assert.Equal("••••••••1234", google.Masked);
        var comicVine = view.Settings.Single(s => s.Key == "PdfLibrary:ComicVine:ApiKey");
        Assert.False(comicVine.Saved);
        Assert.True(comicVine.IsSet);
        Assert.EndsWith("9876", comicVine.Masked);
    }

    [Fact]
    public void Put_SavesValues_ClearsNulls_AndKeepsOmittedSecrets()
    {
        var (controller, store) = CreateController();
        store.Set("PdfLibrary:GoogleBooks:ApiKey", "keep-me-please");
        store.Set("Tools:SourceOrder", "AniList");

        var result = controller.Save(new SettingsController.SettingsUpdate(new()
        {
            ["PdfLibrary:ComicVine:ApiKey"] = "new-comicvine-key",
            ["Tools:MetadataCacheSeconds"] = "60",
            ["Tools:SourceOrder"] = null
        }));

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal("keep-me-please", store.Get("PdfLibrary:GoogleBooks:ApiKey"));
        Assert.Equal("new-comicvine-key", store.Get("PdfLibrary:ComicVine:ApiKey"));
        Assert.Equal("60", store.Get("Tools:MetadataCacheSeconds"));
        Assert.Null(store.Get("Tools:SourceOrder"));
    }

    [Fact]
    public void Put_InvalidOrUnknown_Returns400_AndSavesNothing()
    {
        var (controller, store) = CreateController();

        var result = controller.Save(new SettingsController.SettingsUpdate(new()
        {
            ["Tools:MetadataCacheSeconds"] = "soon",
            ["Tools:GhostscriptPath"] = "/bin/sh",
            ["PdfLibrary:ComicVine:ApiKey"] = "valid"
        }));

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Empty(store.GetAll());
    }

    // --- Access protection -------------------------------------------------------

    private static AuthorizationFilterContext FilterContext(string? apiKey, string remoteIp, string? header)
    {
        var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Auth:ApiKey"] = apiKey })
                .Build())
            .BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        http.Connection.RemoteIpAddress = IPAddress.Parse(remoteIp);
        if (header is not null)
            http.Request.Headers["X-Api-Key"] = header;
        return new AuthorizationFilterContext(
            new ActionContext(http, new RouteData(), new ActionDescriptor()), []);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("192.168.1.20")]
    [InlineData("10.0.0.5")]
    [InlineData("172.20.0.3")]
    [InlineData("::1")]
    [InlineData("::ffff:192.168.1.20")]
    public void Access_NoApiKey_LocalNetworkAllowed(string ip)
    {
        var ctx = FilterContext(null, ip, null);
        new SettingsAccessAttribute().OnAuthorization(ctx);
        Assert.Null(ctx.Result);
    }

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("172.32.0.1")]
    [InlineData("2001:4860:4860::8888")]
    public void Access_NoApiKey_PublicAddressForbidden(string ip)
    {
        var ctx = FilterContext(null, ip, null);
        new SettingsAccessAttribute().OnAuthorization(ctx);
        var result = Assert.IsType<ObjectResult>(ctx.Result);
        Assert.Equal(StatusCodes.Status403Forbidden, result.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong")]
    public void Access_WithApiKey_RequiresMatchingHeader_EvenOnLocalNetwork(string? header)
    {
        var ctx = FilterContext("secret-key", "192.168.1.20", header);
        new SettingsAccessAttribute().OnAuthorization(ctx);
        Assert.IsType<UnauthorizedObjectResult>(ctx.Result);
    }

    [Fact]
    public void Access_WithApiKey_CorrectHeader_AllowedFromAnywhere()
    {
        var ctx = FilterContext("secret-key", "8.8.8.8", "secret-key");
        new SettingsAccessAttribute().OnAuthorization(ctx);
        Assert.Null(ctx.Result);
    }

    // --- Paths -----------------------------------------------------------------------

    [Fact]
    public void ConfigDir_DefaultsToConfigUnderContentRoot_AndLogsUnderIt()
    {
        var root = Path.GetTempPath();
        var configDir = AppPaths.ResolveConfigDir(null, root);

        Assert.Equal(Path.GetFullPath(Path.Combine(root, "config")), configDir);
        Assert.Equal(Path.Combine(configDir, "logs"), AppPaths.ResolveLogDir(null, configDir));
        Assert.Equal(Path.GetFullPath(Path.Combine(root, "elsewhere")), AppPaths.ResolveLogDir(Path.Combine(root, "elsewhere"), configDir));
    }

    [Fact]
    public void ConfigDir_AbsolutePathIsKept()
    {
        var abs = Path.Combine(Path.GetTempPath(), "cfg-abs");
        Assert.Equal(Path.GetFullPath(abs), AppPaths.ResolveConfigDir(abs, "/somewhere/else"));
    }
}
