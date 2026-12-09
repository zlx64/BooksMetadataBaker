namespace BooksMetadataBaker.Services.Helpers;

/// <summary>
/// Helpers for replacing library files atomically: content is written to a
/// hidden sibling temp file first and then renamed over the target, so a
/// failed or cancelled write never leaves a truncated file where Kavita
/// would scan it, and never destroys the file it was meant to replace.
/// </summary>
public static class AtomicFile
{
    /// <summary>
    /// A hidden temp path next to <paramref name="destination"/> (same
    /// directory, so the final rename stays on one volume). The leading dot
    /// hides it from the server-file browser and from Kavita, and the
    /// ".part-*" extension is not a supported book format.
    /// </summary>
    public static string TempPathFor(string destination)
    {
        var full = Path.GetFullPath(destination);
        return Path.Combine(
            Path.GetDirectoryName(full)!,
            "." + Path.GetFileName(full) + ".part-" + Guid.NewGuid().ToString("N"));
    }

    /// <summary>
    /// Copies <paramref name="source"/> over <paramref name="destination"/>
    /// via a sibling temp file and a rename. The destination is untouched if
    /// the copy fails.
    /// </summary>
    public static void ReplaceWithCopy(string source, string destination)
    {
        var tmp = TempPathFor(destination);
        try
        {
            File.Copy(source, tmp, overwrite: true);
            File.Move(tmp, destination, overwrite: true);
        }
        catch
        {
            TryDelete(tmp);
            throw;
        }
    }

    public static void TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }
}
