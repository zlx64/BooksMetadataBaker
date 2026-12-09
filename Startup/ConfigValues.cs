using System.Globalization;

namespace BooksMetadataBaker.Startup;

/// <summary>
/// Reads numeric settings with a clear startup error instead of a bare
/// FormatException when a value (or its environment variable) is invalid.
/// </summary>
public static class ConfigValues
{
    public static int ReadPositiveInt(IConfiguration config, string key, int defaultValue)
    {
        var raw = config[key];
        if (string.IsNullOrWhiteSpace(raw))
            return defaultValue;
        if (int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0)
            return value;
        throw new InvalidOperationException(
            $"Invalid configuration: {key} must be a positive whole number, but is '{raw}'. " +
            $"Fix the setting (or its environment variable), or remove it to use the default ({defaultValue}).");
    }

    public static long ReadPositiveLong(IConfiguration config, string key, long defaultValue)
    {
        var raw = config[key];
        if (string.IsNullOrWhiteSpace(raw))
            return defaultValue;
        if (long.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0)
            return value;
        throw new InvalidOperationException(
            $"Invalid configuration: {key} must be a positive whole number, but is '{raw}'. " +
            $"Fix the setting (or its environment variable), or remove it to use the default ({defaultValue}).");
    }
}
