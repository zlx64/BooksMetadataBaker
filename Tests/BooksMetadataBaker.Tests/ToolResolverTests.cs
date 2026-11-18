using BooksMetadataBaker.Services.Helpers;
using Xunit;

namespace BooksMetadataBaker.Tests;

public class ToolResolverTests
{
    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"toolres_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void Resolve_ExistingPath_ReturnsIt()
    {
        var dir = CreateTempDir();
        try
        {
            var tool = Path.Combine(dir, "mytool");
            File.WriteAllText(tool, "");

            Assert.Equal(tool, ToolResolver.Resolve(tool, ["nonexistent-fallback"]));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Resolve_MissingPath_ReturnsNull()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"no_such_dir_{Guid.NewGuid():N}", "mytool");

        Assert.Null(ToolResolver.Resolve(missing, ["nonexistent-fallback"]));
    }

    [Fact]
    public void Resolve_BareName_FoundViaPathFallbacks()
    {
        // A configured bare name that is not a path is resolved from PATH,
        // trying the configured name first, then the fallbacks (7z -> 7zz).
        var dir = CreateTempDir();
        try
        {
            var toolName = $"bmb_fake_{Guid.NewGuid():N}";
            File.WriteAllText(Path.Combine(dir, toolName), "");

            var original = Environment.GetEnvironmentVariable("PATH");
            try
            {
                // Append (not replace) so parallel test classes keep resolving
                // their own tools (e.g. 7z in the Docker test container).
                Environment.SetEnvironmentVariable("PATH", dir + Path.PathSeparator + original);

                Assert.Null(ToolResolver.Resolve("nonexistent-configured", ["also-missing"]));
                Assert.Equal(
                    Path.Combine(dir, toolName),
                    ToolResolver.Resolve("nonexistent-configured", ["also-missing", toolName]));
            }
            finally
            {
                Environment.SetEnvironmentVariable("PATH", original);
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Which_MissingCommand_ReturnsNull()
    {
        Assert.Null(ToolResolver.Which($"definitely_missing_{Guid.NewGuid():N}"));
    }

    [Fact]
    public void Which_FindsCommandOnPath()
    {
        var dir = CreateTempDir();
        try
        {
            var toolName = $"bmb_fake_{Guid.NewGuid():N}";
            File.WriteAllText(Path.Combine(dir, toolName), "");

            var original = Environment.GetEnvironmentVariable("PATH");
            try
            {
                Environment.SetEnvironmentVariable("PATH", dir + Path.PathSeparator + original);
                Assert.Equal(Path.Combine(dir, toolName), ToolResolver.Which(toolName));
            }
            finally
            {
                Environment.SetEnvironmentVariable("PATH", original);
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
