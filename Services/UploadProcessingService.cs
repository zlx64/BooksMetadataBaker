using System.Globalization;
using System.Text.Json;
using BooksMetadataBaker.Services.Comic;
using BooksMetadataBaker.Services.Helpers;
using BooksMetadataBaker.Services.Types;
using Microsoft.Extensions.Caching.Memory;

namespace BooksMetadataBaker.Services;

public class UploadProcessingService(
    IConfiguration config,
    IAggregatedMetadataService metadataService,
    IEBookMetadataUpdater metadataUpdater,
    IComicMetadataUpdater comicMetadataUpdater,
    IKavitaMetadataWriter kavitaWriter,
    IMemoryCache cache,
    ILogger<UploadProcessingService> logger) : IUploadProcessingService
{
    public Task<(EBookUploadProcessResult Result, IDictionary<string,string> Metadata, bool Cancelled, string? Error)> ProcessSingleAsync(UploadRequest info, IFormFile file, CancellationToken ct)
    {
        return ProcessCoreAsync(info, file.FileName, null, async (_, tmpPath, token) =>
        {
            await using var fs = File.Create(tmpPath);
            await file.CopyToAsync(fs, token);
            return SourceWrite.Written;
        }, ct);
    }

    /// <summary>
    /// Outcome of writing the source into the library. <see cref="InPlace"/>:
    /// the source already is the save path (nothing written). Otherwise the
    /// content was written to the temp path and is committed by a rename;
    /// <see cref="AfterCommit"/> runs once the rename succeeded (e.g. deleting
    /// moved originals) and <see cref="Rollback"/> restores the source when the
    /// commit fails after the source itself was moved into the temp path.
    /// </summary>
    private sealed record SourceWrite(bool InPlace, Action? AfterCommit = null, Action? Rollback = null)
    {
        public static readonly SourceWrite Written = new(false);
        public static readonly SourceWrite Unchanged = new(true);
    }

    /// <summary>
    /// Processes a file that already lives on the server (e.g. a Docker volume
    /// mount). The source is copied to the organized save path, or moved when
    /// <paramref name="moveOriginals"/> is set. When the source already sits at
    /// the save path, no copy is performed (re-processing in place).
    /// </summary>
    public Task<(EBookUploadProcessResult Result, IDictionary<string,string> Metadata, bool Cancelled, string? Error)> ProcessServerFileAsync(UploadRequest info, string sourcePath, bool moveOriginals, CancellationToken ct)
    {
        var sourceFull = Path.GetFullPath(sourcePath);
        if (!File.Exists(sourceFull))
        {
            logger.LogWarning("Server file not found: {Path}", sourceFull);
            var error = "File not found";
            (EBookUploadProcessResult Result, IDictionary<string,string> Metadata, bool Cancelled, string? Error) result =
                (CreateErrorResult(Path.GetFileName(sourceFull), error, EBookFormat.Pdf, new Dictionary<string,string>()), new Dictionary<string,string>(), false, error);
            return Task.FromResult(result);
        }

        return ProcessCoreAsync(info, Path.GetFileName(sourceFull), sourceFull, async (savePath, tmpPath, token) =>
        {
            if (IsSameFile(sourceFull, savePath))
                return SourceWrite.Unchanged;
            if (moveOriginals)
            {
                try
                {
                    // Rename into the hidden temp path; the commit renames it onto
                    // the save path. If the commit fails it is moved back.
                    File.Move(sourceFull, tmpPath);
                    return new SourceWrite(false, Rollback: () => File.Move(tmpPath, sourceFull));
                }
                catch (IOException)
                {
                    // Cross-device move or locked file — fall back to copy + delete.
                }
            }
            await using (var src = File.OpenRead(sourceFull))
            await using (var dst = File.Create(tmpPath))
            {
                await src.CopyToAsync(dst, token);
            }
            // The original is only deleted once the copy is safely in place.
            return new SourceWrite(false, AfterCommit: moveOriginals ? () => File.Delete(sourceFull) : null);
        }, ct);

        static bool IsSameFile(string a, string b) =>
            string.Equals(a, Path.GetFullPath(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    public Task<(EBookUploadProcessResult Result, IDictionary<string,string> Metadata, bool Cancelled, string? Error)> ProcessServerImageFolderAsync(UploadRequest info, string sourceFolder, bool moveOriginals, CancellationToken ct)
    {
        var sourceFull = Path.GetFullPath(sourceFolder);
        if (!Directory.Exists(sourceFull))
        {
            logger.LogWarning("Server image folder not found: {Path}", sourceFull);
            return Task.FromResult(CreateImageFolderError(GetFolderDisplayName(sourceFull), "Folder not found"));
        }

        return ProcessImageFolderCoreAsync(info, sourceFull, GetFolderDisplayName(sourceFull), moveOriginals, ct);
    }

    public async Task<(EBookUploadProcessResult Result, IDictionary<string,string> Metadata, bool Cancelled, string? Error)> ProcessImageFolderUploadAsync(UploadRequest info, IFormFileCollection files, string? folderName, string? relativePathsJson, CancellationToken ct)
    {
        if (files is null || files.Count == 0)
            return CreateImageFolderError(GetFolderDisplayName(folderName, info.Title), "No image files found in folder");

        var workDir = Path.Combine(Path.GetTempPath(), $"temp_meta_imagefolder_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(workDir);
            var providedPaths = ParseRelativePaths(relativePathsJson, files.Count);
            for (var i = 0; i < files.Count; i++)
            {
                var file = files[i];
                var relative = i < providedPaths.Length ? providedPaths[i] : file.FileName;
                if (!ArchiveComicInfoWriter.IsImageFile(relative))
                    continue;
                if (!TrySafeRelativePath(relative, out var safeRelative))
                    continue;

                var target = Path.Combine(workDir, safeRelative.Replace('/', Path.DirectorySeparatorChar));
                var targetDir = Path.GetDirectoryName(target)!;
                Directory.CreateDirectory(targetDir);
                await using var dst = File.Create(target);
                await file.CopyToAsync(dst, ct);
            }

            var displayName = GetFolderDisplayName(folderName, info.Title);
            if (ImageFolderArchiver.GetImageFiles(workDir).Count == 0)
                return CreateImageFolderError(displayName, "No image files found in folder");

            return await ProcessImageFolderCoreAsync(info, workDir, displayName, moveOriginals: false, ct);
        }
        finally
        {
            MetadataTemp.Cleanup(workDir);
        }
    }

    private async Task<(EBookUploadProcessResult Result, IDictionary<string,string> Metadata, bool Cancelled, string? Error)> ProcessImageFolderCoreAsync(
        UploadRequest info,
        string sourceFolder,
        string folderDisplayName,
        bool moveOriginals,
        CancellationToken ct)
    {
        var images = ImageFolderArchiver.GetImageFiles(sourceFolder);
        if (images.Count == 0)
            return CreateImageFolderError(folderDisplayName, "No image files found in folder");

        var displayName = GetFolderDisplayName(folderDisplayName, info.Title);
        var fileName = Sanitize(displayName) + ".cbz";
        return await ProcessCoreAsync(info, fileName, null, async (savePath, tmpPath, token) =>
        {
            var written = await ImageFolderArchiver.CreateCbzFromDirectoryAsync(sourceFolder, tmpPath, images, token);
            if (written == 0)
                throw new InvalidOperationException("No image files found in folder");
            return new SourceWrite(false, AfterCommit: moveOriginals
                ? () => ImageFolderArchiver.DeleteSourceFiles(sourceFolder, images, savePath)
                : null);
        }, ct);
    }

    private static string[] ParseRelativePaths(string? json, int expectedCount)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return [];
            var paths = doc.RootElement.EnumerateArray().Select(e => e.GetString() ?? string.Empty).ToArray();
            return paths.Length == expectedCount ? paths : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static bool TrySafeRelativePath(string? relative, out string safePath)
    {
        safePath = string.Empty;
        if (string.IsNullOrWhiteSpace(relative))
            return false;
        if (relative.Contains('\0'))
            return false;

        var normalized = relative.Replace('\\', '/').Trim().TrimStart('/');
        if (normalized.Length == 0 || Path.IsPathRooted(normalized))
            return false;

        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return false;

        var safe = new List<string>(segments.Length);
        foreach (var segment in segments)
        {
            if (segment is "." or "..")
                return false;
            var cleaned = Sanitize(segment).Trim();
            if (cleaned.Length == 0 || cleaned is "." or ".." || cleaned.StartsWith('.') || cleaned.EndsWith('.'))
                return false;
            safe.Add(cleaned);
        }

        safePath = string.Join('/', safe);
        return true;
    }

    private static string GetFolderDisplayName(string folderPath)
    {
        var trimmed = folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(name) ? trimmed : name;
    }

    private static string GetFolderDisplayName(string? folderName, string fallback)
    {
        var cleaned = Sanitize((folderName ?? string.Empty).Trim());
        if (cleaned.Length == 0 || cleaned is "." or ".." || cleaned.StartsWith('.') || cleaned.EndsWith('.'))
            return fallback;
        return cleaned;
    }

    private static (EBookUploadProcessResult Result, IDictionary<string,string> Metadata, bool Cancelled, string? Error) CreateImageFolderError(string displayName, string error)
    {
        var fileName = Sanitize(string.IsNullOrWhiteSpace(displayName) ? "folder" : displayName) + ".cbz";
        return (CreateErrorResult(fileName, error, EBookFormat.Cbz, new Dictionary<string,string>()), new Dictionary<string,string>(), false, error);
    }

    private async Task<(EBookUploadProcessResult Result, IDictionary<string,string> Metadata, bool Cancelled, string? Error)> ProcessCoreAsync(
        UploadRequest info,
        string fileName,
        string? sourceFullPath,
        Func<string, string, CancellationToken, Task<SourceWrite>> writeSource,
        CancellationToken ct)
    {
        var root = config["PdfLibrary:RootFolder"];
        var typeFolderSection = config.GetSection("PdfLibrary:TypeFolders");
        var typeFolderRaw = info.Type switch
        {
            BookType.Book => typeFolderSection["Book"] ?? "Novel",
            BookType.LightNovel => typeFolderSection["LightNovel"] ?? "Ranobe",
            BookType.Manga => typeFolderSection["Manga"] ?? "Manga",
            BookType.Comic => typeFolderSection["Comic"] ?? "Comic",
            _ => "Other"
        };

        var isAbsolute = Path.IsPathRooted(typeFolderRaw);
        if (string.IsNullOrWhiteSpace(root) && !isAbsolute)
        {
            logger.LogWarning("Upload rejected: ROOT_DIR not configured and type folder '{TypeFolder}' is not absolute", typeFolderRaw);
            return (CreateErrorResult("", "ROOT_DIR not configured and type folder is not absolute", EBookFormat.Pdf, new Dictionary<string,string>()), new Dictionary<string,string>(), false, "ROOT_DIR not configured and type folder is not absolute");
        }

        var baseFolder = isAbsolute
            ? typeFolderRaw
            : Path.Combine(root!, Sanitize(typeFolderRaw));
        var format = DetectFormat(fileName);
        var isArchive = format.IsArchive();
        var specialsSubfolder = !bool.TryParse(config["MangaComics:SpecialsSubfolder"], out var ss) || ss;
        var useCurlyBraceYear = bool.TryParse(config["MangaComics:UseCurlyBraceYear"], out var cby) && cby;
        var sidecarEnabled = !bool.TryParse(config["Tools:SidecarMetadataEnabled"], out var sce) || sce;

        // Opt-in conversion of a trailing "(YYYY)" in the folder name to
        // "{YYYY}" (parentheses are stripped by Kavita's filename parser,
        // braces are kept).
        // Archives only; the user-supplied title used for metadata lookup stays as-is.
        var folderTitle = isArchive && useCurlyBraceYear
            ? Regex.Replace(info.Title, @"\((\d{4})\)\s*$", "{$1}")
            : info.Title;

        var titleFolder = ResolveTitleFolder(baseFolder, folderTitle, out var pathError);
        if (titleFolder is null)
        {
            logger.LogError("Rejected title that escapes library folder: {Title}", folderTitle);
            return (CreateErrorResult("", pathError ?? "Invalid title", format, new Dictionary<string,string>()), new Dictionary<string,string>(), false, pathError ?? "Invalid title");
        }

        var parsed = ComicFilenameParser.Parse(fileName);

        // Save paths that depend on what is already in the folder (the next
        // free SP## for an unnumbered special, a free "<Title> (n)" name for a
        // numberless ebook) are chosen and committed under a per-title-folder
        // lock, so concurrent uploads cannot both pick the same name and
        // overwrite each other. Deterministic paths only need the per-file lock.
        var numberlessEbook = !isArchive && (parsed.Volume ?? parsed.Chapter) is null;
        var needsFolderLock = isArchive ? IsAutoNumberedSpecial(parsed) : numberlessEbook;
        var folderLock = needsFolderLock ? FolderLocks.For(Path.GetFullPath(titleFolder)) : null;
        var folderLockHeld = false;
        if (folderLock is not null)
        {
            try
            {
                await folderLock.WaitAsync(ct);
                folderLockHeld = true;
            }
            catch (OperationCanceledException)
            {
                return (CreateCancelledResult(fileName, format, new Dictionary<string,string>()), new Dictionary<string,string>(), true, null);
            }
        }

        void ReleaseFolderLock()
        {
            if (!folderLockHeld) return;
            folderLockHeld = false;
            folderLock!.Release();
        }

        try
        {
            string savePath;
            try
            {
                savePath = isArchive
                    ? GetArchiveSavePath(titleFolder, folderTitle, format.ToExtension(), parsed, specialsSubfolder)
                    : GetUniqueEBookPath(titleFolder, info.Title, fileName, sourceFullPath);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to compute save path for {Name} (title={Title}, type={Type})", fileName, info.Title, info.Type);
                return (CreateErrorResult("", $"Save path resolution failed: {ex.GetType().Name}: {ex.Message}", format, new Dictionary<string,string>()), new Dictionary<string,string>(), false, ex.Message);
            }

            return await ProcessAtSavePathAsync(info, fileName, savePath, format, isArchive, parsed, folderTitle,
                specialsSubfolder, sidecarEnabled && numberlessEbook, writeSource, ReleaseFolderLock, ct);
        }
        finally
        {
            ReleaseFolderLock();
        }
    }

    private static bool IsAutoNumberedSpecial(ParsedComicFilename parsed) =>
        parsed.Volume is null
        && parsed.Chapter is null
        && !(parsed.SpNumber is not null
             && int.TryParse(parsed.SpNumber, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sp)
             && sp > 0);

    private async Task<(EBookUploadProcessResult Result, IDictionary<string,string> Metadata, bool Cancelled, string? Error)> ProcessAtSavePathAsync(
        UploadRequest info,
        string fileName,
        string savePath,
        EBookFormat format,
        bool isArchive,
        ParsedComicFilename parsed,
        string folderTitle,
        bool specialsSubfolder,
        bool writeSourceMarker,
        Func<string, string, CancellationToken, Task<SourceWrite>> writeSource,
        Action onCommitted,
        CancellationToken ct)
    {
        var saveDir = Path.GetDirectoryName(savePath)!;
        var fileLock = FileLocks.For(Path.GetFullPath(savePath));
        try
        {
            await fileLock.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return (CreateCancelledResult(Path.GetFileName(savePath), format, new Dictionary<string,string>()), new Dictionary<string,string>(), true, null);
        }
        try
        {
            try
            {
                Directory.CreateDirectory(saveDir);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to create directory {Dir}", saveDir);
                return (CreateErrorResult("", $"Create directory failed: {ex.GetType().Name}: {ex.Message}", format, new Dictionary<string,string>()), new Dictionary<string,string>(), false, ex.Message);
            }

            if (!IsWritableDirectory(saveDir))
            {
                logger.LogError("Directory not writable: {Dir}", saveDir);
                return (CreateErrorResult("", $"Directory not writable: {saveDir}", format, new Dictionary<string,string>()), new Dictionary<string,string>(), false, $"Directory not writable: {saveDir}");
            }

            // Write to a hidden sibling temp file and rename it over the save
            // path only once complete: a failed or cancelled write leaves the
            // library (and any existing file at the save path) untouched.
            var tmpPath = AtomicFile.TempPathFor(savePath);
            SourceWrite? write = null;
            try
            {
                write = await writeSource(savePath, tmpPath, ct);
                if (!write.InPlace)
                {
                    if (File.Exists(savePath))
                        logger.LogInformation("Overwriting existing file {Path}", savePath);
                    File.Move(tmpPath, savePath, overwrite: true);
                }
            }
            catch (Exception ex)
            {
                RollBackSourceWrite(write, tmpPath);
                if (ex is OperationCanceledException)
                    return (CreateCancelledResult(Path.GetFileName(savePath), format, new Dictionary<string,string>()), new Dictionary<string,string>(), true, null);
                logger.LogError(ex, "Failed writing source file to {Path}", savePath);
                return (CreateErrorResult(Path.GetFileName(savePath), $"Save file failed: {ex.GetType().Name}: {ex.Message}", format, new Dictionary<string,string>()), new Dictionary<string,string>(), false, ex.Message);
            }

            if (write.AfterCommit is not null)
            {
                try
                {
                    write.AfterCommit();
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Saved {Path}, but cleaning up the original failed", savePath);
                }
            }

            // Claim the name for this source before other uploads may pick a
            // path in the same folder (the full sidecar is written later).
            if (writeSourceMarker)
                EBookSidecarWriter.WriteSourceMarker(savePath, fileName, logger);
            onCommitted();

            var meta = await metadataService.FetchMetadataAsync(info.Title, info.Type, ct);
            if (ct.IsCancellationRequested)
                return (CreateCancelledResult(Path.GetFileName(savePath), format, meta), meta, true, null);

            EBookUploadProcessResult result;
            try
            {
                if (isArchive)
                {
                    // Comic/manga pipeline: ComicInfo.xml embedding only —
                    // no Calibre/Ghostscript. CBR without a RAR tool is a partial
                    // success: the file was saved and organized, embedding skipped.
                    // A verifiable multi-volume archive is split into one archive per
                    // volume (named by the same convention as single archives).
                    Func<string, string> splitName = vol =>
                        Path.GetFileName(GetArchiveSavePath(
                            saveDir, folderTitle, ".cbz",
                            new ParsedComicFilename(vol, null, false, null, null), specialsSubfolder));
                    var attempts = await comicMetadataUpdater.RunPipelineAsync(savePath, meta, info.Title, parsed!, info.Type, ct, splitName);
                    var comicAttempt = attempts.FirstOrDefault(a => a.Stage == EBookMetadataAttemptStage.ComicInfo);
                    // The pipeline may have converted the archive to a .cbz (e.g. no RAR tool
                    // for .cbr, or an in-place write failure) or split it into several; use
                    // the (possibly new) paths for all downstream bookkeeping.
                    var finalPath = comicAttempt?.FilePath ?? savePath;
                    var outputPaths = new List<string> { finalPath };
                    if (comicAttempt is { Success: true, AdditionalFilePaths.Count: > 0 })
                        outputPaths.AddRange(comicAttempt.AdditionalFilePaths);
                    // If the pipeline repackaged the archive as a .cbz, reflect the new format.
                    // Any other (unchanged) path keeps its original format.
                    var finalFormat = finalPath.EndsWith(".cbz", StringComparison.OrdinalIgnoreCase)
                        ? EBookFormat.Cbz
                        : format;
                    var comicOk = comicAttempt is { Success: true };
                    var rarPartial = comicAttempt is
                    {
                        Success: false,
                        ErrorMessage: ComicMetadataUpdater.RarToolMissingError
                    };
                    var success = comicOk || rarPartial;
                    var errorMessage = CombineErrors(attempts);
                    // Every output file gets its own sidecar (a split produces several).
                    foreach (var outputPath in outputPaths)
                        metadataUpdater.WriteSidecarSummary(outputPath, meta, info.Title, success, errorMessage, comicOk, false, fileName);
                    if (success) await kavitaWriter.WriteAsync(finalPath, meta, info.Title);
                    var splitFileNames = outputPaths.Count > 1
                        ? outputPaths.Select(p => Path.GetFileName(p)!).ToList()
                        : new List<string>();
                    result = new(
                        File: Path.GetFileName(finalPath),
                        Success: success,
                        ErrorMessage: string.IsNullOrWhiteSpace(errorMessage) ? null : errorMessage,
                        Attempts: attempts.Count,
                        AppliedMetadata: meta,
                        DirectAttemptSuccess: false,
                        RepairAttemptSuccess: false,
                        GhostscriptRan: false,
                        Format: finalFormat,
                        ComicInfoWritten: comicOk,
                        PageCount: comicAttempt?.PageCount ?? GetMetaPageCount(meta),
                        SplitFiles: splitFileNames);
                    if (splitFileNames.Count > 0)
                        logger.LogInformation("Split {File} into {Count} volume archives in {Dir}", finalPath, splitFileNames.Count, saveDir);
                    if (rarPartial)
                        logger.LogWarning("ComicInfo.xml not embedded for {File}: {Error}", finalPath, errorMessage);
                }
                else
                {
                    var attempts = await metadataUpdater.RunPipelineAsync(savePath, meta, info.Title, ct);
                    var success = attempts.Any(a => a.Success);
                    var directOk = attempts.Any(a => a is { Stage: EBookMetadataAttemptStage.Direct, Success: true });
                    var repairOk = attempts.Any(a => a is { Stage: EBookMetadataAttemptStage.Repair, Success: true });
                    var ghostscriptRan = attempts.Any(a => a.GhostscriptRan);
                    var errorMessage = CombineErrors(attempts);
                    metadataUpdater.WriteSidecarSummary(savePath, meta, info.Title, success, errorMessage, success, ghostscriptRan, fileName);
                    if (success) await kavitaWriter.WriteAsync(savePath, meta, info.Title);
                    result = new(
                        File: Path.GetFileName(savePath),
                        Success: success,
                        ErrorMessage: string.IsNullOrWhiteSpace(errorMessage) ? null : errorMessage,
                        Attempts: attempts.Count,
                        AppliedMetadata: meta,
                        DirectAttemptSuccess: directOk,
                        RepairAttemptSuccess: repairOk,
                        GhostscriptRan: ghostscriptRan,
                        Format: format,
                        ComicInfoWritten: false,
                        PageCount: 0,
                        SplitFiles: []);
                    if (!success && !string.IsNullOrWhiteSpace(errorMessage)) 
                        logger.LogWarning("Metadata update failed for {File}: {Errors}", savePath, errorMessage);
                }
            }
            catch (OperationCanceledException)
            {
                result = CreateCancelledResult(Path.GetFileName(savePath), format, meta);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed updating metadata for {File}", savePath);
                result = CreateErrorResult(Path.GetFileName(savePath), ex.Message, format, meta);
            }

            return (result, meta, ct.IsCancellationRequested, null);
        }
        finally
        {
            fileLock.Release();
        }
    }

    // Raw archive containers map to their Kavita format: a .zip of pages is
    // a .cbz, a .7z is a .cb7, a .rar is a .cbr, a .tar is a .cbt — same container
    // technology, so the file is saved under the Kavita extension and the existing
    // in-place ComicInfo embedding applies without recompression.
    private static EBookFormat DetectFormat(string fileName)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ext switch
        {
            ".epub" => EBookFormat.Epub,
            ".pdf" => EBookFormat.Pdf,
            ".cbz" or ".zip" => EBookFormat.Cbz,
            ".cbr" or ".rar" => EBookFormat.Cbr,
            ".cb7" or ".7z" => EBookFormat.Cb7,
            ".cbt" or ".tar" => EBookFormat.Cbt,
            _ => EBookFormat.Pdf
        };
    }

    private static EBookUploadProcessResult CreateErrorResult(string fileName, string errorMessage, EBookFormat format, IDictionary<string, string> meta) =>
        new(fileName, false, errorMessage, 0, meta, false, false, false, format, false, 0, []);

    private static EBookUploadProcessResult CreateCancelledResult(string fileName, EBookFormat format, IDictionary<string, string> meta) =>
        new(fileName, false, "Cancelled", 0, meta, false, false, false, format, false, 0, []);

    private static bool ProbeWritableDirectory(string path)
    {
        try
        {
            var testFile = Path.Combine(path, ".perm_test_" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(testFile, "test");
            File.Delete(testFile);
            return true;
        }
        catch
        {
            return false;
        }
    }

    // Write-probing on every upload is wasteful (create + delete per file);
    // positive results are cached briefly per directory. Failures are not
    // cached — permissions may be fixed, and the probe is cheap on the rare
    // error path.
    private static readonly TimeSpan WritableCacheTtl = TimeSpan.FromMinutes(5);

    private bool IsWritableDirectory(string path)
    {
        var key = "writable:" + path;
        if (cache.TryGetValue(key, out bool cached) && cached)
            return true;
        if (!ProbeWritableDirectory(path))
            return false;
        cache.Set(key, true, WritableCacheTtl);
        return true;
    }

    // Ebook save path reuses the comic filename parser so both pipelines apply
    // the same rules: explicit volume markers (v/vol/tome/locale variants) win,
    // a chapter marker or bare trailing number becomes the volume (volume-only
    // model), and 4-digit years (1900-2099) are not numbers — "1984.pdf" stays
    // "<Title>.pdf" instead of becoming "Volume 1984". A number that is not a
    // trailing/marker number ("Dune 2 Part One.pdf") is ignored too.
    //
    // A numbered ebook always maps to "<Title> - Volume N" (re-uploading a
    // volume replaces it, like archives). A numberless ebook maps to
    // "<Title>.ext", but it only replaces an existing file there when that file
    // came from the same source file name (per its sidecar), was made before
    // source names were recorded, or is the source itself (re-processing in
    // place). A different book gets the next free "<Title> (n).ext" instead of
    // silently overwriting the first one.
    public static string GetUniqueEBookPath(string folder, string title, string originalFileName, string? sourceFullPath = null)
    {
        var extension = Path.GetExtension(originalFileName);
        var parsed = ComicFilenameParser.Parse(originalFileName);
        var number = parsed.Volume ?? parsed.Chapter;
        if (number is not null)
            return Path.Combine(folder, Sanitize(BuildVolumeName(title, number)) + extension);

        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        for (var n = 1; n < 1000; n++)
        {
            var candidate = Path.Combine(folder, Sanitize(n == 1 ? title : $"{title} ({n})") + extension);
            if (!File.Exists(candidate))
                return candidate;
            if (sourceFullPath is not null && string.Equals(Path.GetFullPath(candidate), sourceFullPath, comparison))
                return candidate;
            var owner = EBookSidecarWriter.ReadSourceFileName(candidate);
            if (owner is null || string.Equals(owner, Path.GetFileName(originalFileName), StringComparison.OrdinalIgnoreCase))
                return candidate;
        }
        throw new IOException($"No free file name for '{title}{extension}'");
    }

    /// <summary>
    /// Predicts the saved file name for an upload without touching the
    /// filesystem (no directories created, no SP counter scan). Raw containers
    /// (.zip/.7z/.rar/.tar) preview under their converted Kavita extension.
    /// An explicit SP## marker is preserved; unmarked specials preview as
    /// SP01 and get their real number at save time. Ebooks never become
    /// specials — a numberless ebook is saved under the title alone.
    /// Used by the UI's naming hint so the naming rules live only on the server.
    /// </summary>
    public static string PreviewSavedName(string title, string fileName, bool specialsSubfolder)
    {
        var format = DetectFormat(fileName);
        var parsed = ComicFilenameParser.Parse(fileName);
        var extension = format.IsArchive() ? format.ToExtension() : Path.GetExtension(fileName);
        var number = parsed.Volume ?? parsed.Chapter;
        if (number is not null)
            return Sanitize(BuildVolumeName(title, number)) + extension;
        if (!format.IsArchive())
            return Sanitize(title) + extension;
        var prefix = specialsSubfolder ? "Specials/" : string.Empty;
        var sp = parsed.SpNumber is not null ? $" SP{parsed.SpNumber.PadLeft(2, '0')}" : " SP01";
        return prefix + Sanitize(title) + sp + extension;
    }

    /// <summary>
    /// Archive save path: volume → `<Title> - Volume N.ext`;
    /// chapter (no volume) → `<Title> - Volume N.ext` (chapter-only files default
    /// to volume naming — Kavita's manga parser groups them as volumes); special →
    /// `<Title> SP##.ext` inside `<Title>/Specials/` (or the title folder when the
    /// specials subfolder is disabled). SP## = highest existing `<Title> SP\d+` file
    /// (title folder and Specials/) plus one; the first special gets SP01. Creates
    /// the target directory when needed. <paramref name="extension"/> is the
    /// *output* (Kavita) extension — raw containers like .zip/.7z/.rar are saved
    /// under their converted .cbz/.cb7/.cbr extension.
    /// </summary>
    public static string GetArchiveSavePath(string folder, string title, string extension, ParsedComicFilename parsed, bool specialsSubfolder)
    {
        if (parsed.Volume is not null)
            return Path.Combine(folder, Sanitize(BuildVolumeName(title, parsed.Volume)) + extension);
        if (parsed.Chapter is not null)
            return Path.Combine(folder, Sanitize(BuildVolumeName(title, parsed.Chapter)) + extension);

        var specialsDir = specialsSubfolder ? Path.Combine(folder, "Specials") : folder;
        Directory.CreateDirectory(specialsDir);
        // An explicit SP## marker in the filename is kept (re-uploading the
        // same special replaces it, exactly like a volume); unmarked specials
        // get the next free number.
        var sp = parsed.SpNumber is not null
                 && int.TryParse(parsed.SpNumber, NumberStyles.Integer, CultureInfo.InvariantCulture, out var explicitSp)
                 && explicitSp > 0
            ? explicitSp
            : NextSpecialNumber(folder, specialsDir, title);
        return Path.Combine(specialsDir, Sanitize($"{title} SP{sp:D2}") + extension);
    }

    private static int NextSpecialNumber(string folder, string specialsDir, string title)
    {
        var pattern = $"^{Regex.Escape(Sanitize(title))}\\s+SP(\\d+)$";
        var max = 0;
        foreach (var dir in new[] { folder, specialsDir }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                var match = Regex.Match(Path.GetFileNameWithoutExtension(file), pattern, RegexOptions.IgnoreCase);
                if (match.Success && int.TryParse(match.Groups[1].Value, out var n) && n > max)
                    max = n;
            }
        }
        return max + 1;
    }

    private static string BuildVolumeName(string title, string numStr) =>
        $"{title} - Volume {NormalizeNumber(numStr)}";

    private static string NormalizeNumber(string numStr)
    {
        if (numStr.Contains('.') && decimal.TryParse(numStr, NumberStyles.Any, CultureInfo.InvariantCulture, out var dec))
            return dec.ToString(CultureInfo.InvariantCulture);
        if (int.TryParse(numStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var num))
            return num.ToString(CultureInfo.InvariantCulture);
        return numStr;
    }

    // Fetched PageCount (e.g. ComicVine page_count) for the result; 0 when absent.
    private static int GetMetaPageCount(IDictionary<string, string> meta)
    {
        return meta.TryGetValue("PageCount", out var v) && int.TryParse(v, out var n) && n > 0 ? n : 0;
    }

    // Fixed pool of semaphores: same path -> same lock (write races are still
    // prevented), but the pool never grows with the number of unique paths.
    private static readonly StripedLock FileLocks = new();

    // Separate pool for title folders (taken before a file lock, never after),
    // guarding save paths chosen from the folder's current contents.
    private static readonly StripedLock FolderLocks = new();

    private void RollBackSourceWrite(SourceWrite? write, string tmpPath)
    {
        if (write?.Rollback is not null && File.Exists(tmpPath))
        {
            try
            {
                write.Rollback();
                return;
            }
            catch (Exception ex)
            {
                // Never delete the only copy of a moved original.
                logger.LogError(ex, "Failed to restore moved original; it remains at {Path}", tmpPath);
                return;
            }
        }
        AtomicFile.TryDelete(tmpPath);
    }

    /// <summary>
    /// Resolves a user-supplied title into a folder inside baseFolder, rejecting
    /// any result that would escape the library folder (path traversal).
    /// </summary>
    public static string? ResolveTitleFolder(string baseFolder, string title, out string? error)
    {
        error = null;
        var baseFull = Path.GetFullPath(baseFolder);
        var titleFolder = Path.GetFullPath(Path.Combine(baseFull, Sanitize(title)));
        var prefix = baseFull.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!titleFolder.StartsWith(prefix, comparison))
        {
            error = "Invalid title: resolves outside the library folder";
            return null;
        }
        return titleFolder;
    }

    public static string Sanitize(string name)
    {
        // Platform-native invalid chars (keeps Linux titles like "Dune: Part Two"
        // intact). Path traversal is still blocked by ResolveTitleFolder's
        // containment check.
        foreach (var c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');
        return name;
    }

    private static string CombineErrors(IEnumerable<EBookMetadataAttemptResult> attempts)
    {
        var parts = attempts.Where(a => !a.Success && !string.IsNullOrWhiteSpace(a.ErrorMessage))
                             .Select(a => $"{a.Stage}: {a.ErrorMessage}").ToList();
        return parts.Count == 0 ? string.Empty : string.Join("; ", parts);
    }
}
