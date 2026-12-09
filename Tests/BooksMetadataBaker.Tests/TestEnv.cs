using System.Diagnostics.CodeAnalysis;

namespace BooksMetadataBaker.Tests;

/// <summary>
/// Tests that need an external tool (7-Zip, Calibre, Ghostscript) or OS
/// feature (symlinks) return early when it is missing: xunit v2 has no
/// runtime skip. With BMB_REQUIRE_TOOLS=1 (set in Dockerfile.test) a missing
/// prerequisite fails the test instead, so those tests can never silently
/// pass without running.
/// </summary>
internal static class TestEnv
{
    public static bool RequireTools =>
        Environment.GetEnvironmentVariable("BMB_REQUIRE_TOOLS") == "1";

    /// <summary>
    /// True when <paramref name="available"/>; otherwise false (the caller
    /// returns early), or throws when BMB_REQUIRE_TOOLS=1.
    /// </summary>
    public static bool Has(bool available, string what)
    {
        if (!available && RequireTools)
            throw new InvalidOperationException($"BMB_REQUIRE_TOOLS=1 but {what} is not available in this environment.");
        return available;
    }

    /// <summary>Like <see cref="Has"/> for a resolved tool path.</summary>
    public static bool Found([NotNullWhen(true)] string? path, string what) => Has(path is not null, what);
}
