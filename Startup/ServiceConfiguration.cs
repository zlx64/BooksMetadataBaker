using System.Globalization;
using System.Text.Json.Serialization;
using BooksMetadataBaker.Services.Comic;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.RateLimiting;

namespace BooksMetadataBaker.Startup;

/// <summary>
/// Configures application services and dependency injection.
/// </summary>
public static class ServiceConfiguration
{
    /// <summary>
    /// Registers all application services.
    /// </summary>
    public static IServiceCollection ConfigureServices(this IServiceCollection services, IConfiguration configuration)
    {
        // API Services
        // JsonStringEnumConverter: the JSON API (POST /api/files/process) sends
        // enums as their names (e.g. "type": "Manga"), matching the frontend.
        // System.Text.Json's default would only bind numeric enum values.
        services.AddControllers()
            .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen();

        // The default multipart body limit is 128MB, which rejects larger uploads
        // with a generic "One or more validation errors occurred" even though the
        // endpoint's [RequestSizeLimit] allows up to 500MB. Raise it to match.
        services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = 536870912); // 512MB

        // Caching
        services.AddMemoryCache();

        // Metadata sources (external API integrations).
        // Each service must be its own named typed client: AddHttpClient<TClient, TImpl>
        // keys the HttpClient config by TClient, so registering all three under
        // IMetadataSource would make the last BaseAddress win for every source.
        // AddStandardResilienceHandler adds a total timeout, per-attempt timeout,
        // retry with backoff, and a circuit breaker, so one flaky upstream
        // response no longer fails the whole file.
        services.AddHttpClient<AniListService>(c =>
            c.BaseAddress = new Uri(GetBaseUrl(configuration, "PdfLibrary:AniList:BaseUrl", "https://graphql.anilist.co")))
            .AddStandardResilienceHandler();
        services.AddHttpClient<GoogleBooksService>(c =>
            c.BaseAddress = new Uri(GetBaseUrl(configuration, "PdfLibrary:GoogleBooks:BaseUrl", "https://www.googleapis.com/books/v1/volumes")))
            .AddStandardResilienceHandler();
        services.AddHttpClient<ComicVineService>(c =>
            c.BaseAddress = new Uri(GetBaseUrl(configuration, "PdfLibrary:ComicVine:BaseUrl", "https://comicvine.gamespot.com/api")))
            .AddStandardResilienceHandler();
        services.AddScoped<IMetadataSource>(sp => sp.GetRequiredService<AniListService>());
        services.AddScoped<IMetadataSource>(sp => sp.GetRequiredService<GoogleBooksService>());
        services.AddScoped<IMetadataSource>(sp => sp.GetRequiredService<ComicVineService>());

        // Rate limiting
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            var windowSeconds = int.Parse(configuration["RateLimiting:UploadWindowSeconds"] ?? "60", NumberStyles.Integer, CultureInfo.InvariantCulture);

            // Rejections carry Retry-After (seconds until the fixed window resets)
            // plus a JSON body so clients can back off and retry automatically.
            options.OnRejected = async (ctx, ct) =>
            {
                var response = ctx.HttpContext.Response;
                response.StatusCode = StatusCodes.Status429TooManyRequests;
                var remaining = windowSeconds - (int)(DateTimeOffset.UtcNow.ToUnixTimeSeconds() % windowSeconds);
                response.Headers.RetryAfter = remaining.ToString(CultureInfo.InvariantCulture);
                await response.WriteAsJsonAsync(new { error = "Rate limit exceeded", retryAfterSeconds = remaining }, ct);
            };

            options.AddFixedWindowLimiter("upload", o =>
            {
                o.PermitLimit = int.Parse(configuration["RateLimiting:UploadPermitLimit"] ?? "50", NumberStyles.Integer, CultureInfo.InvariantCulture);
                o.Window = TimeSpan.FromSeconds(windowSeconds);
                o.QueueLimit = 0;
            });
        });

        // Application Services
        services.AddScoped<IAggregatedMetadataService, AggregatedMetadataService>();
        services.AddSingleton<IEBookMetadataUpdater, EBookMetadataUpdater>();
        services.AddSingleton<IKavitaMetadataWriter, KavitaMetadataWriter>();
        services.AddScoped<IUploadProcessingService, UploadProcessingService>();
        services.AddSingleton<IArchiveComicInfoWriter, ArchiveComicInfoWriter>();
        services.AddSingleton<IComicMetadataUpdater, ComicMetadataUpdater>();

        return services;

        static string GetBaseUrl(IConfiguration config, string key, string fallback)
        {
            var value = config[key];
            return string.IsNullOrWhiteSpace(value) ? fallback : value;
        }
    }
}
