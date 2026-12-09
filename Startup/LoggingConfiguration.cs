using Serilog;

namespace BooksMetadataBaker.Startup;

/// <summary>
/// Configures Serilog logging for the application.
/// </summary>
public static class LoggingConfiguration
{
    /// <summary>
    /// Configures Serilog as the logging provider.
    /// </summary>
    public static WebApplicationBuilder ConfigureSerilog(this WebApplicationBuilder builder)
    {
        // The Serilog section in appsettings.json already defines a Console (and
        // File) sink. Only add a fallback Console sink when none are configured,
        // otherwise every log line is written twice.
        var hasConfiguredSinks =
            builder.Configuration.GetSection("Serilog:WriteTo").GetChildren().Any();

        var config = new LoggerConfiguration()
            .ReadFrom.Configuration(builder.Configuration)
            .Enrich.FromLogContext()
            .Enrich.WithEnvironmentName()
            .Enrich.WithProcessId()
            .Enrich.WithThreadId();

        if (!hasConfiguredSinks)
            config = config.WriteTo.Console();

        Log.Logger = config.CreateLogger();
        WarnIfLogsInsideLibrary(builder.Configuration);

        builder.Host.UseSerilog();

        return builder;
    }

    // Log files inside the library are picked up by Kavita scans and listed
    // in the server-file browser; point the File sink (or LOG_DIR) elsewhere.
    private static void WarnIfLogsInsideLibrary(IConfiguration configuration)
    {
        var root = configuration["PdfLibrary:RootFolder"];
        var logPath = configuration.GetSection("Serilog:WriteTo").GetChildren()
            .Where(c => string.Equals(c["Name"], "File", StringComparison.OrdinalIgnoreCase))
            .Select(c => c["Args:path"])
            .FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));
        if (string.IsNullOrWhiteSpace(root) || logPath is null)
            return;
        try
        {
            var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (Path.GetFullPath(logPath).StartsWith(rootFull, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                Log.Warning("Log files are written inside the library folder ({LogPath}); set LOG_DIR or Serilog's File path outside {Root}", logPath, root);
        }
        catch (Exception)
        {
            // Malformed paths are reported by the sink itself.
        }
    }
}
