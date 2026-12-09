using System.Globalization;

namespace BooksMetadataBaker.Services.Helpers;

public static class MetadataHelpers
{
    public static string GetFirst(IDictionary<string, string> dict, string fallback, params string[] keys)
    {
        foreach (var k in keys)
        {
            if (dict.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v)) return v;
        }
        return fallback;
    }

    public static string Combine(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a)) return b ?? string.Empty;
        if (string.IsNullOrWhiteSpace(b)) return a;
        return a + "; " + b;
    }

    public static List<string> CollectAlternateTitles(IDictionary<string, string> meta, string mainTitle)
    {
        var list = new List<string>();
        Add("TitleEnglish");
        Add("TitleRomaji");
        Add("TitleNative");
        return list;

        void Add(string key)
        {
            if (meta.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) && !v.Equals(mainTitle, StringComparison.OrdinalIgnoreCase) && !list.Contains(v)) list.Add(v);
        }
    }

    public static List<string> SplitAuthors(IDictionary<string, string> meta, string key)
    {
        if (!meta.TryGetValue(key, out var raw) || string.IsNullOrWhiteSpace(raw)) return [];
        return SplitAuthorNames(raw);
    }

    private static readonly HashSet<string> NameSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Jr", "Jr.", "Sr", "Sr.", "II", "III", "IV", "PhD", "Ph.D."
    };

    // Given names written as initials: "J. R. R.", "J.K.", "J.-P."
    private static readonly Regex InitialsPattern = new(@"^(?:\p{Lu}\.[\s-]*)+$", RegexOptions.Compiled);

    /// <summary>
    /// Splits an author list into names. ';', '|' and '&amp;' always separate
    /// authors; ',' does too, except where it is part of one name: a
    /// "Last, Initials" pair ("Tolkien, J. R. R.") is kept together and turned
    /// into "J. R. R. Tolkien", and a suffix ("King, Jr.") stays with the name
    /// before it. A plain "A, B" pair of full names is still two authors.
    /// </summary>
    public static List<string> SplitAuthorNames(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];
        var result = new List<string>();
        foreach (var group in raw.Split([';', '|', '&'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pieces = group.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            for (var i = 0; i < pieces.Length; i++)
            {
                var piece = pieces[i];
                if (result.Count > 0 && i > 0 && NameSuffixes.Contains(piece))
                {
                    result[^1] = result[^1] + " " + piece;
                    continue;
                }
                if (i + 1 < pieces.Length && !piece.Contains(' ') && InitialsPattern.IsMatch(pieces[i + 1]))
                {
                    result.Add(pieces[i + 1] + " " + piece);
                    i++;
                    continue;
                }
                result.Add(piece);
            }
        }
        return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Star rating (0–5, half-star steps, invariant culture) for ebook
    /// metadata, or "" when unknown. AniList's AverageScore is 0–100; a numeric
    /// UserRating is taken as stars. ComicVine's "Rating" is an age rating
    /// ("Teen", "Mature"), not a score, so it is never used here.
    /// </summary>
    public static string GetStarRating(IDictionary<string, string> meta)
    {
        double stars;
        if (meta.TryGetValue("AverageScore", out var score)
            && double.TryParse(score, NumberStyles.Float, CultureInfo.InvariantCulture, out var s100)
            && s100 > 0)
            stars = s100 / 20.0;
        else if (meta.TryGetValue("UserRating", out var user)
                 && double.TryParse(user, NumberStyles.Float, CultureInfo.InvariantCulture, out var s5)
                 && s5 > 0)
            stars = s5;
        else
            return string.Empty;

        stars = Math.Round(Math.Clamp(stars, 0, 5) * 2, MidpointRounding.AwayFromZero) / 2;
        return stars.ToString("0.#", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Rating for Calibre's <c>ebook-meta --rating</c>, which counts half
    /// stars (0–10: 9 is shown as 4.5 stars), or "" when unknown.
    /// </summary>
    public static string GetCalibreRating(IDictionary<string, string> meta)
    {
        var stars = GetStarRating(meta);
        return stars.Length == 0
            ? string.Empty
            : (double.Parse(stars, CultureInfo.InvariantCulture) * 2).ToString("0", CultureInfo.InvariantCulture);
    }

    public static List<string> GetGenres(IDictionary<string, string> meta)
    {
        var genres = new List<string>();
        AddCsv("Genres");
        AddCsv("Categories");
        return genres.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        void AddCsv(string key)
        {
            if (!meta.TryGetValue(key, out var v) || string.IsNullOrWhiteSpace(v)) return;
            genres.AddRange(v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }
    }

    public static List<string> GetTags(IDictionary<string, string> meta)
    {
        var tags = new List<string>();
        Add("Format");
        Add("Status");
        Add("Source");
        Add("Language");
        if (meta.TryGetValue("Genres", out var g)) tags.AddRange(g.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (meta.TryGetValue("Categories", out var c)) tags.AddRange(c.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return tags.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        void Add(string key)
        {
            if (meta.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v)) tags.Add(v);
        }
    }

    public static int InferAgeRating(IDictionary<string, string> meta, IEnumerable<string> genres, IEnumerable<string> tags)
    {
        var tokens = new List<string>();
        foreach (var g in genres) Collect(g);
        foreach (var t in tags) Collect(t);
        if (meta.TryGetValue("Description", out var desc)) Collect(desc);
        var lowered = tokens.Select(x => x.ToLowerInvariant()).ToList();
        string[] adult = ["adult", "hentai", "mature", "18", "erotic", "nsfw", "porn", "smut"];
        if (lowered.Any(l => adult.Contains(l))) return 18;
        string[] teenPlus = ["seinen", "violence", "gore", "horror", "dark"];
        if (lowered.Any(l => teenPlus.Contains(l))) return 16;
        string[] teen = ["shounen", "romance", "ya", "teen"];
        if (lowered.Any(l => teen.Contains(l))) return 13;
        return 0;

        void Collect(string? v)
        {
            if (!string.IsNullOrWhiteSpace(v)) tokens.AddRange(v.Split([' ', ',', ';', '.', '/', '\\', '|'], StringSplitOptions.RemoveEmptyEntries));
        }
    }

    public static int ExtractYear(IDictionary<string, string> meta)
    {
        // Series start dates (AniList/ComicVine) outrank edition publication
        // dates (Google Books): for a series, "ReleaseYear" is when the series
        // started, not when one English edition was printed (e2e finding —
        // a keyed Google Books hit was pinning "2018" over AniList's 2013).
        string? pick = null;
        foreach (var key in new[] { "StartDate", "StartYear", "PublishedDate", "EndDate" })
        {
            if (meta.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v)) { pick = v; break; }
        }
        if (pick == null) return 0;
        foreach (var part in pick.Split('-', ' ', '/', '.'))
        {
            if (part.Length == 4 && int.TryParse(part, out var yr) && yr > 0) return yr;
        }
        var digits = new string(pick.Where(char.IsDigit).ToArray());
        if (digits.Length >= 4 && int.TryParse(digits[..4], out var y2)) return y2;
        return 0;
    }

    public static string NormDate(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        if (DateTime.TryParse(raw, out var dt)) return dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var digits = new string(raw.Where(char.IsDigit).ToArray());
        if (digits.Length >= 8) return digits[..4] + "-" + digits.Substring(4, 2) + "-" + digits.Substring(6, 2);
        if (digits.Length >= 6) return digits[..4] + "-" + digits.Substring(4, 2) + "-01";
        if (digits.Length >= 4) return digits[..4];
        return raw;
    }

    public static double? ParseVolumeNumber(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        var m = Regex.Match(title, @"(?:^|[\s._-])(?:vol(?:ume)?|v|issue|ch(?:apter)?|part)\s*(\d+(?:\.\d+)?)", RegexOptions.IgnoreCase);
        if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var d)) return d;
        var trailing = Regex.Match(title, @"(\d+(?:\.\d+)?)\s*$");
        if (trailing.Success && double.TryParse(trailing.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out d)) return d;
        return null;
    }
}
