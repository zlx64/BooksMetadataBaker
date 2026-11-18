using BooksMetadataBaker.Services.Comic;
using BooksMetadataBaker.Services.Helpers;

namespace BooksMetadataBaker.Controllers;

[ApiController]
[Route("api/[controller]")]
public class UploadController(IUploadProcessingService processor, IConfiguration config, ILogger<UploadController> logger) : ControllerBase
{
    // 512MB: headroom over the 500MB client limit so a max-size file plus the
    // multipart/form overhead still fits under the per-request body limit.
    private const int MaxFileSize = 536870912;

    private readonly bool mangaComicsEnabled = UploadExtensions.IsMangaComicsEnabled(config);

    private readonly string[] allowedExtensions = UploadExtensions.BuildAllowedExtensions(config);

    private string AllowedExtensionsText =>
        string.Join(", ", allowedExtensions.Select(e => e.TrimStart('.').ToUpperInvariant()));

    [HttpPost]
    [RequestSizeLimit(MaxFileSize)]
    [EnableRateLimiting("upload")]
    public async Task<IActionResult> Upload([FromForm] UploadRequest info, IFormFile? file, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(info.Title)) 
            return BadRequest("Title required");

        if (file is null) 
            return BadRequest($"Ebook or comic file required ({AllowedExtensionsText})");

        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!allowedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            return BadRequest($"Ebook or comic file required ({AllowedExtensionsText})");

        // Everything that is not PDF/EPUB is a comic archive; reject it when the
        // feature is disabled.
        if (!mangaComicsEnabled && extension is not (".pdf" or ".epub"))
            return BadRequest("Manga/comics uploads are disabled");

        var (result, metadata, cancelled, error) = await processor.ProcessSingleAsync(info, file, ct);
        if (error != null && string.IsNullOrWhiteSpace(result.File))
        {
            logger.LogWarning("Upload rejected: {Error}", error);
            return StatusCode(500, "Internal server error");
        }

        return Ok(new { Files = new[] { result }, Metadata = metadata, Cancelled = cancelled });
    }

    // Cap on files per batch request: keeps one request from monopolizing the
    // sequential processing loop (and the 512MB body limit bounds the bytes).
    private const int MaxBatchFiles = 50;

    /// <summary>
    /// Bakes several files of one series in a single request. Metadata is
    /// fetched once (the per-title metadata cache dedupes the lookups) and the
    /// whole batch consumes a single rate-limit permit. Files are processed
    /// sequentially in order; a per-file failure does not abort the rest.
    /// The 512MB request-body limit applies to the batch as a whole.
    /// </summary>
    [HttpPost("batch")]
    [RequestSizeLimit(MaxFileSize)]
    [EnableRateLimiting("upload")]
    public async Task<IActionResult> UploadBatch([FromForm] UploadRequest info, IFormFileCollection? files, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(info.Title))
            return BadRequest("Title required");

        if (files is null || files.Count == 0)
            return BadRequest($"At least one ebook or comic file is required ({AllowedExtensionsText})");

        if (files.Count > MaxBatchFiles)
            return BadRequest($"Too many files in one batch (max {MaxBatchFiles})");

        if (files.Sum(f => f.Length) > MaxFileSize)
            return BadRequest("Batch is too large (max 500 MB)");

        var invalid = files
            .Where(f => !allowedExtensions.Contains(Path.GetExtension(f.FileName).ToLowerInvariant(), StringComparer.OrdinalIgnoreCase))
            .Select(f => f.FileName)
            .ToList();
        if (invalid.Count > 0)
            return BadRequest($"Unsupported file type: {string.Join(", ", invalid)} ({AllowedExtensionsText})");

        if (!mangaComicsEnabled && files.Any(f => Path.GetExtension(f.FileName).ToLowerInvariant() is not (".pdf" or ".epub")))
            return BadRequest("Manga/comics uploads are disabled");

        var results = new List<EBookUploadProcessResult>(files.Count);
        IDictionary<string, string>? metadata = null;
        var anyCancelled = false;
        foreach (var file in files)
        {
            var (result, meta, cancelled, error) = await processor.ProcessSingleAsync(info, file, ct);
            results.Add(result);
            if (meta.Count > 0) metadata = meta;
            anyCancelled |= cancelled;
            if (error != null && string.IsNullOrWhiteSpace(result.File))
                logger.LogWarning("Batch upload rejected file {Name}: {Error}", file.FileName, error);
        }

        return Ok(new { Files = results, Metadata = metadata ?? new Dictionary<string, string>(), Cancelled = anyCancelled });
    }

    public sealed record PreviewNamesRequest(string? Title, string? Type, IList<string>? Names);

    /// <summary>
    /// Predicts the saved file names for a set of upload filenames (the UI's
    /// naming hint uses this, so the naming rules live only on the server).
    /// No filesystem access; specials preview as SP01 (the real number is
    /// assigned at save time). Not rate-limited — it is a pure computation.
    /// </summary>
    [HttpPost("preview-names")]
    public IActionResult PreviewNames([FromBody] PreviewNamesRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Title))
            return BadRequest("Title required");

        if (!Enum.TryParse<BookType>(request.Type, ignoreCase: true, out var type))
            return BadRequest("Type required (Book | Comic | LightNovel | Manga)");

        if (request.Names is null || request.Names.Count == 0)
            return BadRequest("Names required");

        if (request.Names.Count > 100)
            return BadRequest("Too many names (max 100)");

        var specialsSubfolder = !bool.TryParse(config["MangaComics:SpecialsSubfolder"], out var ss) || ss;
        var names = request.Names
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => UploadProcessingService.PreviewSavedName(request.Title.Trim(), n, specialsSubfolder))
            .ToList();
        return Ok(new { names });
    }

    [HttpPost("image-folder")]
    [RequestSizeLimit(MaxFileSize)]
    [EnableRateLimiting("upload")]
    public async Task<IActionResult> UploadImageFolder(
        [FromForm] UploadRequest info,
        [FromForm] string? folderName,
        [FromForm] string? paths,
        IFormFileCollection? files,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(info.Title))
            return BadRequest("Title required");

        if (!mangaComicsEnabled)
            return BadRequest("Manga/comics uploads are disabled");

        if (files is null || files.Count == 0)
            return BadRequest("Image folder required");

        if (!files.Any(file => ArchiveComicInfoWriter.IsImageFile(file.FileName)))
            return BadRequest("No image files found in folder");

        if (files.Sum(file => file.Length) > MaxFileSize)
            return BadRequest("Folder is too large (max 500 MB)");

        var (result, metadata, cancelled, error) = await processor.ProcessImageFolderUploadAsync(info, files, folderName, paths, ct);
        if (error != null && string.IsNullOrWhiteSpace(result.File))
        {
            logger.LogWarning("Image folder upload rejected: {Error}", error);
            return StatusCode(500, "Internal server error");
        }

        return Ok(new { Files = new[] { result }, Metadata = metadata, Cancelled = cancelled });
    }
}
