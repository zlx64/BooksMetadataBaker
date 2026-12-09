using BooksMetadataBaker.Services.Settings;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Json;
using Serilog;

// Docker HEALTHCHECK: `dotnet BooksMetadataBaker.dll --healthcheck` probes the
// running app's /health and exits 0/1 (the base image has no curl/wget).
if (args.Contains("--healthcheck"))
{
    Environment.ExitCode = await BooksMetadataBaker.Startup.HealthChecks.ProbeAsync();
    return;
}

try
{
    var builder = WebApplication.CreateBuilder(args);

    // Map short env vars to config keys (only if set)
    var envMap = new[]
    {
        ("ROOT_DIR", "PdfLibrary:RootFolder"),
        ("BOOK_DIR", "PdfLibrary:TypeFolders:Book"),
        ("LN_DIR", "PdfLibrary:TypeFolders:LightNovel"),
        ("MANGA_DIR", "PdfLibrary:TypeFolders:Manga"),
        ("COMIC_DIR", "PdfLibrary:TypeFolders:Comic"),
        ("GOOGLE_BOOKS_KEY", "PdfLibrary:GoogleBooks:ApiKey"),
        ("COMIC_VINE_KEY", "PdfLibrary:ComicVine:ApiKey"),
        ("API_KEY", "Auth:ApiKey"),
        ("MANGA_COMICS_ENABLED", "MangaComics:Enabled"),
        ("MANGA_COMICS_ALLOWED_EXTENSIONS", "MangaComics:AllowedExtensions"),
        ("MANGA_COMICS_SPECIALS_SUBFOLDER", "MangaComics:SpecialsSubfolder"),
        ("MANGA_COMICS_USE_CURLY_BRACE_YEAR", "MangaComics:UseCurlyBraceYear"),
        ("SERVER_FILES_ENABLED", "ServerFiles:Enabled"),
        ("SERVER_FILES_DIR", "ServerFiles:RootFolder"),
        ("SEVEN_ZIP_PATH", "Tools:SevenZipPath"),
        ("RAR_PATH", "Tools:RarPath"),
        ("METADATA_CACHE_SECONDS", "Tools:MetadataCacheSeconds"),
        ("UPLOAD_RATE_LIMIT", "RateLimiting:UploadPermitLimit"),
        ("UPLOAD_RATE_WINDOW_SECONDS", "RateLimiting:UploadWindowSeconds"),
        ("TRUST_PROXY_HEADERS", "RateLimiting:TrustProxyHeaders"),
        ("MAX_UNPACKED_SIZE_MB", "Tools:MaxUnpackedSizeMb"),
    };
    var overrides = envMap
        .Where(e => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(e.Item1)))
        .Select(e => new KeyValuePair<string, string?>(e.Item2, Environment.GetEnvironmentVariable(e.Item1)))
        .ToList();
    if (overrides.Count > 0)
        builder.Configuration.AddInMemoryCollection(overrides);

    // CONFIG_DIR: one mountable folder for the settings database, an
    // optional appsettings.json override and (unless LOG_DIR is set) logs.
    var configDir = AppPaths.ResolveConfigDir(
        Environment.GetEnvironmentVariable("CONFIG_DIR") ?? builder.Configuration[AppPaths.ConfigDirKey],
        builder.Environment.ContentRootPath);
    Directory.CreateDirectory(configDir);

    // <CONFIG_DIR>/appsettings.json overrides the built-in appsettings.json
    // but not environment variables (inserted just before them).
    var overrideJson = new JsonConfigurationSource
    {
        Path = Path.Combine(configDir, "appsettings.json"),
        Optional = true,
        ReloadOnChange = true
    };
    overrideJson.ResolveFileProvider();
    var sources = builder.Configuration.Sources;
    var envIndex = sources.ToList().FindIndex(s => s is EnvironmentVariablesConfigurationSource);
    if (envIndex < 0) sources.Add(overrideJson); else sources.Insert(envIndex, overrideJson);

    // Settings saved on the settings page (SQLite) win over everything above.
    var settingsStore = SettingsStore.InConfigDir(configDir);
    ((IConfigurationBuilder)builder.Configuration).Add(new SettingsConfigurationSource(settingsStore));
    builder.Services.AddSingleton(settingsStore);

    // Rolling log file: LOG_DIR, else <CONFIG_DIR>/logs — outside the library,
    // so Kavita and the server-file browser never see it. An explicit File
    // sink path in configuration is kept unless LOG_DIR is set.
    var fileSink = builder.Configuration.GetSection("Serilog:WriteTo").GetChildren()
        .FirstOrDefault(c => string.Equals(c["Name"], "File", StringComparison.OrdinalIgnoreCase));
    var logDirEnv = Environment.GetEnvironmentVariable("LOG_DIR");
    if (fileSink is not null && (!string.IsNullOrWhiteSpace(logDirEnv) || string.IsNullOrWhiteSpace(fileSink["Args:path"])))
        builder.Configuration.AddInMemoryCollection(
            [new KeyValuePair<string, string?>($"{fileSink.Path}:Args:path",
                Path.Combine(AppPaths.ResolveLogDir(logDirEnv, configDir), "baker-.log"))]);

    builder.ConfigureSerilog();
    builder.Services
        .ConfigureServices(builder.Configuration);

    var app = builder.Build();
    app.ConfigureMiddleware();
    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Application terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}
