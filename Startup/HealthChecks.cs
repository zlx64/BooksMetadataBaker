using BooksMetadataBaker.Services.Helpers;
using BooksMetadataBaker.Services.Settings;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace BooksMetadataBaker.Startup;

/// <summary>
/// GET /health: cheap liveness/readiness checks for Docker HEALTHCHECK and
/// uptime monitors. Unauthenticated and not rate limited, so it never
/// reports paths, keys or other configuration values.
/// Healthy/Degraded answer 200, Unhealthy answers 503.
/// </summary>
public static class HealthChecks
{
    public const string Path = "/health";

    public static IServiceCollection AddAppHealthChecks(this IServiceCollection services)
    {
        services.AddHealthChecks()
            .AddCheck<ConfigHealthCheck>("config")
            .AddCheck<LibraryHealthCheck>("library")
            .AddCheck<ToolsHealthCheck>("tools");
        return services;
    }

    public static IEndpointRouteBuilder MapAppHealthChecks(this IEndpointRouteBuilder app)
    {
        app.MapHealthChecks(Path, new HealthCheckOptions
        {
            ResponseWriter = WriteJsonAsync,
            ResultStatusCodes =
            {
                [HealthStatus.Healthy] = StatusCodes.Status200OK,
                [HealthStatus.Degraded] = StatusCodes.Status200OK,
                [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable
            }
        }).DisableRateLimiting();
        return app;
    }

    private static Task WriteJsonAsync(HttpContext ctx, HealthReport report)
    {
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-store";
        var body = new
        {
            status = report.Status.ToString(),
            checks = report.Entries.ToDictionary(
                e => e.Key,
                e => new { status = e.Value.Status.ToString(), description = e.Value.Description })
        };
        return ctx.Response.WriteAsync(JsonSerializer.Serialize(body, JsonOptions));
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>True when a probe file can be created and deleted in <paramref name="dir"/>.</summary>
    public static bool IsWritable(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return false;
            var probe = System.IO.Path.Combine(dir, $".baker-health-{Guid.NewGuid():N}.tmp");
            using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Runs inside the container as <c>dotnet BooksMetadataBaker.dll --healthcheck</c>:
    /// the aspnet base image has no curl or wget, so the app probes itself.
    /// Exit code 0 when /health answers 2xx, otherwise 1.
    /// </summary>
    public static async Task<int> ProbeAsync(string? url = null)
    {
        url ??= Environment.GetEnvironmentVariable("HEALTHCHECK_URL");
        if (string.IsNullOrWhiteSpace(url))
            url = $"http://127.0.0.1:{LocalPort()}{Path}";
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
            using var resp = await http.GetAsync(url);
            return resp.IsSuccessStatusCode ? 0 : 1;
        }
        catch
        {
            return 1;
        }
    }

    // First http port from ASPNETCORE_HTTP_PORTS or ASPNETCORE_URLS (http://+:8080); default 8080.
    private static string LocalPort()
    {
        var ports = Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS");
        if (!string.IsNullOrWhiteSpace(ports))
            return ports.Split(';', ',')[0].Trim();
        var urls = Environment.GetEnvironmentVariable("ASPNETCORE_URLS") ?? "";
        foreach (var u in urls.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!u.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) continue;
            var colon = u.LastIndexOf(':');
            var port = u[(colon + 1)..].TrimEnd('/');
            if (colon > "http://".Length && int.TryParse(port, out _)) return port;
        }
        return "8080";
    }
}

/// <summary>Config folder is writable and the settings database opens.</summary>
public sealed class ConfigHealthCheck(SettingsStore store) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        if (!HealthChecks.IsWritable(Path.GetDirectoryName(store.DatabasePath)!))
            return Task.FromResult(HealthCheckResult.Unhealthy("Config folder is not writable"));
        try
        {
            store.Get("__health");
        }
        catch (Exception)
        {
            return Task.FromResult(HealthCheckResult.Unhealthy("Settings database cannot be opened"));
        }
        return Task.FromResult(HealthCheckResult.Healthy("Writable, settings database OK"));
    }
}

/// <summary>Library root (PdfLibrary:RootFolder) exists and is writable, when set.</summary>
public sealed class LibraryHealthCheck(IConfiguration config) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        var root = config["PdfLibrary:RootFolder"];
        if (string.IsNullOrWhiteSpace(root))
            return Task.FromResult(HealthCheckResult.Healthy("No library root set (absolute type folders)"));
        if (!Directory.Exists(root))
            return Task.FromResult(HealthCheckResult.Unhealthy("Library folder does not exist"));
        return Task.FromResult(HealthChecks.IsWritable(root)
            ? HealthCheckResult.Healthy("Writable")
            : HealthCheckResult.Unhealthy("Library folder is not writable"));
    }
}

/// <summary>
/// ebook-meta (Calibre) and 7-Zip can be found. Missing tools only switch
/// off some features (PDF/EPUB metadata embedding, CB7/CBR), so they report
/// Degraded instead of Unhealthy and never restart the container.
/// </summary>
public sealed class ToolsHealthCheck(IConfiguration config) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        var missing = new List<string>();
        if (CalibreMetadataUpdater.ResolveEbookMeta(Configured("Tools:EbookMetaPath", "ebook-meta")) is null)
            missing.Add("ebook-meta");
        var sevenZip = Configured("Tools:SevenZipPath", "7z");
        if (ToolResolver.Resolve(sevenZip, [sevenZip, "7z", "7zz"]) is null)
            missing.Add("7z");
        return Task.FromResult(missing.Count == 0
            ? HealthCheckResult.Healthy("ebook-meta and 7z found")
            : HealthCheckResult.Degraded("Not found: " + string.Join(", ", missing)));
    }

    private string Configured(string key, string fallback) =>
        string.IsNullOrWhiteSpace(config[key]) ? fallback : config[key]!;
}
