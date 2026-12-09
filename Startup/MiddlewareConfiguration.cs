namespace BooksMetadataBaker.Startup;

using Microsoft.AspNetCore.HttpOverrides;

/// <summary>
/// Configures the HTTP request pipeline.
/// </summary>
public static class MiddlewareConfiguration
{
    /// <summary>
    /// Configures the HTTP request pipeline.
    /// </summary>
    public static WebApplication ConfigureMiddleware(this WebApplication app)
    {
        // Behind a reverse proxy (nginx/Traefik/Caddy in front of the
        // container), per-IP rate limiting would count the proxy as one
        // client and throttle everyone together. Opt in via
        // RateLimiting:TrustProxyHeaders to honor X-Forwarded-For /
        // X-Forwarded-Proto. Disabled by default: with no proxy in front,
        // trusting those headers would let clients spoof their IP and dodge
        // the rate limit. Must run before anything that reads the client IP.
        if (bool.TryParse(app.Configuration["RateLimiting:TrustProxyHeaders"], out var trustProxy) && trustProxy)
        {
            var forwarded = new ForwardedHeadersOptions
            {
                ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
            };
            // The loopback-only defaults don't cover Docker bridge networks —
            // trust any proxy that can reach the app (opt-in above).
            forwarded.KnownIPNetworks.Clear();
            forwarded.KnownProxies.Clear();
            app.UseForwardedHeaders(forwarded);
        }

        // Outermost handler: log unhandled exceptions and never leak internals to clients
        app.Use(async (ctx, next) =>
        {
            try
            {
                await next();
            }
            catch (OperationCanceledException)
            {
                if (!ctx.Response.HasStarted)
                    ctx.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
            }
            catch (Exception ex)
            {
                ctx.RequestServices.GetRequiredService<ILoggerFactory>()
                    .CreateLogger("UnhandledException")
                    .LogError(ex, "Unhandled exception for {Method} {Path}", ctx.Request.Method, ctx.Request.Path);
                if (!ctx.Response.HasStarted)
                {
                    ctx.Response.StatusCode = StatusCodes.Status500InternalServerError;
                    await ctx.Response.WriteAsJsonAsync(new { error = "Internal server error" });
                }
            }
        });

        if (app.Environment.IsDevelopment())
        {
            app.UseSwagger();
            app.UseSwaggerUI();
        }

        // Only redirect when an HTTPS port is actually configured
        var httpsPort = app.Configuration["ASPNETCORE_HTTPS_PORTS"] ?? Environment.GetEnvironmentVariable("ASPNETCORE_HTTPS_PORTS");
        if (!string.IsNullOrWhiteSpace(httpsPort))
            app.UseHttpsRedirection();

        // UI config probe (excluded from API-key auth; exposes no secrets)
        app.MapGet("/api/config", (IConfiguration cfg) =>
        {
            // Empty (not just missing) ServerFiles:RootFolder falls back to the
            // library root — appsettings.json ships with "" by default.
            var rawServerRoot = cfg["ServerFiles:RootFolder"];
            var serverRoot = string.IsNullOrWhiteSpace(rawServerRoot)
                ? (cfg["PdfLibrary:RootFolder"] ?? "")
                : rawServerRoot;
            var serverEnabled = bool.TryParse(cfg["ServerFiles:Enabled"], out var sfEnabled) && sfEnabled
                && !string.IsNullOrWhiteSpace(serverRoot)
                && Directory.Exists(serverRoot);
            return Results.Ok(new
            {
                authRequired = !string.IsNullOrWhiteSpace(cfg["Auth:ApiKey"]),
                serverFiles = new
                {
                    enabled = serverEnabled,
                    root = serverEnabled ? Path.GetFullPath(serverRoot) : null
                }
            });
        });

        // Optional API key protection for /api endpoints (active only when
        // Auth:ApiKey is set). Read per request: the key can be set or changed
        // on the settings page without a restart.
        app.Use(async (ctx, next) =>
        {
            var apiKey = app.Configuration["Auth:ApiKey"];
            if (!string.IsNullOrWhiteSpace(apiKey)
                && ctx.Request.Path.StartsWithSegments("/api") && ctx.Request.Path != "/api/config"
                && !BooksMetadataBaker.Controllers.SettingsAccessAttribute.ApiKeyMatches(apiKey, ctx.Request.Headers["X-Api-Key"].ToString()))
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await ctx.Response.WriteAsync("Unauthorized");
                return;
            }
            await next();
        });

        app.UseRateLimiter();

        // Serve static UI
        app.UseStaticFiles();

        app.MapControllers();

        // Health endpoint for Docker HEALTHCHECK and monitors: outside /api, so
        // never behind the API key, and excluded from rate limiting.
        app.MapAppHealthChecks();

        // Redirect root to UI page
        app.MapGet("/", () => Results.Redirect("/index.html"));

        return app;
    }
}
