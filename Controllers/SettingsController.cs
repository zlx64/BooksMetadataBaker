using BooksMetadataBaker.Services.Settings;
using Microsoft.AspNetCore.Mvc.Filters;

namespace BooksMetadataBaker.Controllers;

/// <summary>
/// Settings page API: integration keys and options saved in the SQLite
/// settings store. Saved values override environment variables and
/// appsettings.json and apply without a restart. Stored secrets are never
/// returned in full, only masked. Access: see <see cref="SettingsAccessAttribute"/>.
/// </summary>
[ApiController]
[Route("api/settings")]
[SettingsAccess]
public class SettingsController(
    SettingsStore store,
    IConfiguration config,
    IEnumerable<IMetadataSource> sources,
    ILogger<SettingsController> logger) : ControllerBase
{
    public sealed record SettingView(
        string Key,
        string Group,
        string Kind,
        bool Secret,
        string? EnvVar,
        bool Saved,
        bool IsSet,
        string? Value,
        string? Masked);

    public sealed record SettingsView(string Access, string ConfigDatabase, IReadOnlyList<SettingView> Settings);

    /// <summary>
    /// Values to change. A string sets the value; null (or "") removes the
    /// saved value so the setting falls back to the environment/appsettings.
    /// Keys that are not present are left unchanged — for secrets that is how
    /// the masked value is kept.
    /// </summary>
    public sealed record SettingsUpdate(Dictionary<string, string?>? Values);

    [HttpGet]
    public IActionResult Get() => Ok(BuildView());

    [HttpPut]
    public IActionResult Save([FromBody] SettingsUpdate update)
    {
        if (update.Values is null || update.Values.Count == 0)
            return BadRequest("Nothing to save");

        var errors = new Dictionary<string, string>();
        var changes = new List<KeyValuePair<string, string?>>();
        foreach (var (key, raw) in update.Values)
        {
            var def = SettingsCatalog.Find(key);
            if (def is null)
            {
                errors[key] = "Unknown setting";
                continue;
            }
            if (string.IsNullOrWhiteSpace(raw))
            {
                changes.Add(new(def.Key, null));
                continue;
            }
            var error = SettingsCatalog.Validate(def, raw, out var normalized);
            if (error is not null)
                errors[def.Key] = error;
            else
                changes.Add(new(def.Key, normalized));
        }
        if (errors.Count > 0)
            return BadRequest(new { errors });

        store.SetMany(changes);
        logger.LogInformation("Settings saved: {Keys}", string.Join(", ", changes.Select(c => c.Value is null ? c.Key + " (cleared)" : c.Key)));
        return Ok(BuildView());
    }

    private static readonly Dictionary<string, (string Title, BookType Type)> TestQueries = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AniList"] = ("Naruto", BookType.Manga),
        ["GoogleBooks"] = ("Dune", BookType.Book),
        ["ComicVine"] = ("Batman", BookType.Comic),
    };

    /// <summary>
    /// Runs one sample lookup against a metadata source with the current
    /// settings, so a newly entered key can be checked right away.
    /// </summary>
    [HttpPost("test/{source}")]
    public async Task<IActionResult> Test(string source, CancellationToken ct)
    {
        if (!TestQueries.TryGetValue(source, out var query))
            return NotFound("Unknown source");
        var service = sources.FirstOrDefault(s => s.GetType().Name.StartsWith(source, StringComparison.OrdinalIgnoreCase));
        if (service is null)
            return NotFound("Source not registered");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var result = await service.TryFetchAsync(query.Title, query.Type, timeout.Token);
            return Ok(new { ok = result.Count > 0, sample = query.Title, fields = result.Count });
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Settings connection test failed for {Source}", source);
            return Ok(new { ok = false, sample = query.Title, fields = 0 });
        }
    }

    private SettingsView BuildView()
    {
        var saved = store.GetAll();
        var items = SettingsCatalog.All.Select(def =>
        {
            var effective = config[def.Key];
            var isSet = !string.IsNullOrWhiteSpace(effective);
            return new SettingView(
                def.Key,
                def.Group,
                def.Kind.ToString(),
                def.IsSecret,
                def.EnvVar,
                saved.ContainsKey(def.Key),
                isSet,
                def.IsSecret ? null : effective,
                def.IsSecret && isSet ? SettingsCatalog.Mask(effective) : null);
        }).ToList();
        var access = string.IsNullOrWhiteSpace(config["Auth:ApiKey"]) ? "localNetwork" : "apiKey";
        return new SettingsView(access, store.DatabasePath, items);
    }
}

/// <summary>
/// Protects the settings endpoints. With an API key configured (env, file or
/// saved on the settings page) the X-Api-Key header is required, as for the
/// rest of the API. Without one, settings are only reachable from loopback or
/// private-network addresses, so a fresh install on a home network works
/// without setup but an instance exposed to the internet does not hand out
/// its integration keys.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class SettingsAccessAttribute : Attribute, IAuthorizationFilter
{
    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var http = context.HttpContext;
        var config = http.RequestServices.GetRequiredService<IConfiguration>();
        var apiKey = config["Auth:ApiKey"];
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            if (!ApiKeyMatches(apiKey, http.Request.Headers["X-Api-Key"].ToString()))
                context.Result = new UnauthorizedObjectResult("API key required");
            return;
        }
        if (!NetworkAccess.IsLocalOrPrivate(http.Connection.RemoteIpAddress))
            context.Result = new ObjectResult(
                "Settings can only be changed from the local network until an API key is set")
            { StatusCode = StatusCodes.Status403Forbidden };
    }

    public static bool ApiKeyMatches(string expected, string? provided)
    {
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var providedBytes = Encoding.UTF8.GetBytes(provided ?? string.Empty);
        return providedBytes.Length == expectedBytes.Length
               && CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes);
    }
}
