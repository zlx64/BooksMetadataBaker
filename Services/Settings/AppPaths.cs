namespace BooksMetadataBaker.Services.Settings;

/// <summary>
/// The configuration folder (CONFIG_DIR): one mountable folder holding the
/// settings database, an optional appsettings.json override and, unless
/// LOG_DIR says otherwise, the logs. Docker image default: /config.
/// Elsewhere: "config" next to the app's content root.
/// </summary>
public static class AppPaths
{
    public const string ConfigDirKey = "App:ConfigDir";

    public static string ResolveConfigDir(string? configured, string contentRoot) =>
        Path.GetFullPath(string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(contentRoot, "config")
            : Path.Combine(contentRoot, configured)); // Combine keeps an absolute path as-is

    public static string ResolveLogDir(string? logDir, string configDir) =>
        string.IsNullOrWhiteSpace(logDir) ? Path.Combine(configDir, "logs") : Path.GetFullPath(logDir);
}
