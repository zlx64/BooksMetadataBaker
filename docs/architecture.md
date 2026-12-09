# How it works

## Metadata pipeline

```
Upload, server-volume file, or image folder
  -> Fetch metadata from AniList / Google Books / ComicVine (in parallel, merged by priority)
  -> Normalise and merge metadata
  -> PDF / EPUB:
       -> Embed with Calibre ebook-meta (title, series, index, authors, tags, rating, ...)
       -> If that fails on a PDF: repair it with Ghostscript, then run ebook-meta again
  -> Comic archives (cbz/cbr/cb7/cbt, or raw zip/rar/7z/tar saved as their Kavita equivalent):
       -> Parse volume / chapter / special from the file name
       -> Merge with any ComicInfo.xml already in the archive (the existing one wins)
       -> Split a clear multi-volume archive into one archive per volume
       -> Embed ComicInfo.xml at the archive root
  -> Write series.json (title folder) and a .meta.json sidecar per saved file
  -> Save under the type folder with Kavita-compatible names
```

## Metadata sources

- **AniList** for manga and light novels, with English, Romaji and native titles.
- **Google Books** for general book information and descriptions.
- **ComicVine** for comics.

Sources are queried in parallel and merged in `Tools:SourceOrder` priority. A source whose returned title exactly matches the searched title is always preferred. The merged result includes:

- normalised titles, genres and tags, and authors (split into individual names);
- publication date and volume number;
- an inferred age rating and a cleaned-up description;
- a star rating: AniList's 0–100 score is converted to stars in half steps (85 becomes 4.5). `ebook-meta --rating` counts half stars, so it is given 9.

Each HTTP call goes through a standard resilience handler: total and per-attempt timeouts, retries with backoff, and a circuit breaker. One flaky upstream response doesn't fail the file.

**Caching.** Results are cached per (title, type) for `Tools:MetadataCacheSeconds` (default 300; `0` turns the cache off), so baking 20 volumes of a series makes one round of lookups, not 20. A lookup where every source came back empty is not cached and is retried on the next file.

## Ebooks

`ebook-meta` works on a temporary copy, so a failed attempt never damages the file being processed. If a PDF still fails, Ghostscript rewrites it and `ebook-meta` runs again. The `.meta.json` sidecar records every attempt.

## Comic archives

- `ComicInfo.xml` follows the ComicInfo v2.1 schema and contains only fields that are actually known; nothing is made up. A `ComicInfo.xml` already in the archive always wins over fetched metadata.
- How each format is handled:

  | Format | How `ComicInfo.xml` is embedded |
  |---|---|
  | **CBZ** | Edited in place by the app; entry order and stored/deflated compression are kept |
  | **CBT** | The archive is extracted and rebuilt |
  | **CB7** | Through 7-Zip (`Tools:SevenZipPath`; tries the configured name, then `7z`, then `7zz`) |
  | **CBR** | Read through 7-Zip; embedding needs WinRAR (`Tools:RarPath`). Without it, the file is still saved and organised, and the result is reported as a partial success |

- **Raw containers.** `.zip`, `.7z`, `.rar` and `.tar` are saved as `.cbz`, `.cb7`, `.cbr` and `.cbt`. It is the same container format, so nothing is recompressed.
- **Image folders** are packed into a CBZ, with pages in natural order (`page_2` before `page_10`).
- **Multi-volume archives.** An archive is split into one archive per volume only when every page sits in a volume folder, each folder name parses to a single, distinct volume number, and no folder is empty. The volume folders can be at the top level or inside one root folder. Anything else is kept as one archive.
- **Page count.** Cover images at the archive root (`cover`, `!cover`, `folder`) are not counted as pages.
- **File-name parsing** handles volume and chapter markers, half chapters (`b`), zero-padded and decimal numbers, and ignores 4-digit years.
- **Unpack limit.** Before anything is extracted, the app adds up the archive's entry sizes and refuses the archive if the total is over `Tools:MaxUnpackedSizeMb` (default 4096). This protects the temp disk from "zip bombs".

## Safe writes

- **Atomic writes.** Every library file is first written to a hidden `.<name>.part-<id>` file next to its target and renamed into place when complete. A failed or cancelled upload never leaves a half-written file and never destroys the file it would have replaced. `series.json` is merged and written the same way.
- **Locking.** Concurrent uploads of the same target file are serialised. Saves that need a free name (auto-numbered specials, numberless ebooks) also lock their folder, so two parallel uploads can't claim the same number.
- **Name collisions.** Each saved file's sidecar records its source file name (`SourceFileName`). Uploading the same source again replaces the earlier file; a different book with the same title gets a ` (2)` suffix instead.

- **`series.json` location.** It is always written to the title folder, also for specials saved in `Specials/`.
