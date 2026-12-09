using System.Globalization;

namespace BooksMetadataBaker.Services.Settings;

public enum SettingKind
{
    Secret,
    Text,
    Url,
    Number,
    SourceOrder
}

/// <summary>A setting that can be edited on the settings page.</summary>
/// <param name="Key">Configuration key (same key as appsettings.json / env var mapping).</param>
/// <param name="Group">UI group: security, anilist, googleBooks, comicVine, metadata.</param>
/// <param name="EnvVar">The environment variable that also sets it, if any.</param>
public sealed record SettingDefinition(string Key, string Group, SettingKind Kind, string? EnvVar = null)
{
    public bool IsSecret => Kind == SettingKind.Secret;
}

/// <summary>
/// The settings the UI may change. Only settings that the app reads at use
/// time are listed, so a saved change applies without a restart.
/// </summary>
public static class SettingsCatalog
{
    public static readonly IReadOnlyList<SettingDefinition> All =
    [
        new("Auth:ApiKey", "security", SettingKind.Secret, "API_KEY"),
        new("PdfLibrary:AniList:BaseUrl", "anilist", SettingKind.Url),
        new("PdfLibrary:GoogleBooks:ApiKey", "googleBooks", SettingKind.Secret, "GOOGLE_BOOKS_KEY"),
        new("PdfLibrary:GoogleBooks:BaseUrl", "googleBooks", SettingKind.Url),
        new("PdfLibrary:GoogleBooks:Lang", "googleBooks", SettingKind.Text),
        new("PdfLibrary:ComicVine:ApiKey", "comicVine", SettingKind.Secret, "COMIC_VINE_KEY"),
        new("PdfLibrary:ComicVine:BaseUrl", "comicVine", SettingKind.Url),
        new("Tools:SourceOrder", "metadata", SettingKind.SourceOrder),
        new("Tools:MetadataCacheSeconds", "metadata", SettingKind.Number, "METADATA_CACHE_SECONDS"),
    ];

    public static readonly IReadOnlyList<string> SourceNames = ["AniList", "GoogleBooks", "ComicVine"];

    public static SettingDefinition? Find(string key) =>
        All.FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Shows only the last 4 characters of a secret (fewer for short values),
    /// so the browser never receives a stored key in full.
    /// </summary>
    public static string? Mask(string? secret)
    {
        if (string.IsNullOrEmpty(secret))
            return null;
        var visible = secret.Length >= 12 ? 4 : secret.Length >= 8 ? 2 : 0;
        return new string('•', 8) + secret[^visible..];
    }

    /// <summary>Validates and normalizes a value; returns an error message or null.</summary>
    public static string? Validate(SettingDefinition def, string value, out string normalized)
    {
        normalized = value.Trim();
        switch (def.Kind)
        {
            case SettingKind.Url:
                if (!Uri.TryCreate(normalized, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                    return "Must be an http(s) URL";
                return null;
            case SettingKind.Number:
                if (!int.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) || n < 0)
                    return "Must be a whole number of 0 or more";
                normalized = n.ToString(CultureInfo.InvariantCulture);
                return null;
            case SettingKind.SourceOrder:
                var parts = normalized.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (parts.Length == 0)
                    return "List at least one source";
                var unknown = parts.Where(p => !SourceNames.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList();
                if (unknown.Count > 0)
                    return $"Unknown source: {string.Join(", ", unknown)} (use {string.Join(", ", SourceNames)})";
                normalized = string.Join(",", parts.Select(p => SourceNames.First(s => s.Equals(p, StringComparison.OrdinalIgnoreCase))).Distinct());
                return null;
            case SettingKind.Secret:
                if (normalized.Length > 512)
                    return "Too long";
                return null;
            default:
                if (normalized.Length > 512)
                    return "Too long";
                return null;
        }
    }
}
