# Configuration

## Where settings come from

Each setting is read from the first of these sources that sets it:

1. **[Settings page](settings-page.md)**: values stored in `<CONFIG_DIR>/settings.db`
2. **Environment variables**
3. **`<CONFIG_DIR>/appsettings.json`**, in the same format as the built-in file
4. **Built-in `appsettings.json`** defaults

Values saved on the settings page apply on the next request, with no restart. Everything else is read at startup.

## The config folder

`CONFIG_DIR` is `/config` in the Docker image, where it is declared as a volume, and `./config` next to the app when you run it locally.

| Path | Contents |
|---|---|
| `settings.db` | SQLite database holding the values saved on the settings page. Created on first start. |
| `logs/` | Rolling log files (`baker-YYYYMMDD.log`), unless `LOG_DIR` points somewhere else |
| `appsettings.json` | Optional overrides, in the same format as the built-in file |

Mount it as a named volume or a host folder so settings and logs survive container updates. The container user (UID 1000 by default) must be able to write to it.

## Environment variables

| Variable | Default | Description |
|---|---|---|
| `ROOT_DIR` | `/data/books` | Library root; relative type folders are resolved under it |
| `BOOK_DIR` | `Novel` | Folder for the **Book** type, relative to `ROOT_DIR` or absolute |
| `LN_DIR` | `Ranobe` | Folder for the **Light Novel** type |
| `MANGA_DIR` | `Manga` | Folder for the **Manga** type |
| `COMIC_DIR` | `Comics` | Folder for the **Comic** type |
| `GOOGLE_BOOKS_KEY` | *(empty)* | Google Books API key; can also be set on the settings page |
| `COMIC_VINE_KEY` | *(empty)* | ComicVine API key; can also be set on the settings page |
| `API_KEY` | *(empty)* | Requires an `X-Api-Key` header on `/api/*`; can also be set on the settings page. See [Security](security.md). |
| `CONFIG_DIR` | `/config` (Docker), `./config` (local) | Folder for `settings.db`, logs and an optional `appsettings.json` |
| `HEALTHCHECK_URL` | `http://127.0.0.1:<port>/health` | Address the container's health check probes; only needed if the app listens elsewhere |
| `LOG_DIR` | `<CONFIG_DIR>/logs` | Folder for log files. Keep it outside the library; the app warns at startup if it isn't. |
| `METADATA_CACHE_SECONDS` | `300` | How long fetched metadata is cached per title and type; `0` turns the cache off |
| `MANGA_COMICS_ENABLED` | `true` | Accept comic archives and image folders. PDF and EPUB always work. |
| `MANGA_COMICS_ALLOWED_EXTENSIONS` | `cbz,cbr,cb7,cbt,zip,rar,7z,tar` | Archive extensions that are accepted |
| `MANGA_COMICS_SPECIALS_SUBFOLDER` | `true` | Put specials in a `Specials/` subfolder |
| `MANGA_COMICS_USE_CURLY_BRACE_YEAR` | `false` | Write a parsed `(YYYY)` year as `{YYYY}` in the series folder name |
| `SERVER_FILES_ENABLED` | `true` | Show the [Server volume](server-files.md) tab |
| `SERVER_FILES_DIR` | *(empty, so `ROOT_DIR`)* | Folder the Server volume tab browses |
| `MAX_UNPACKED_SIZE_MB` | `4096` | Refuse archives whose contents add up to more than this |
| `SEVEN_ZIP_PATH` | `7z` | 7-Zip executable, by name or absolute path; `7zz` is also tried |
| `RAR_PATH` | *(empty)* | WinRAR `rar` executable, needed to embed metadata into CBR files |
| `UPLOAD_RATE_LIMIT` | `50` | Upload requests allowed per client IP in each time window |
| `UPLOAD_RATE_WINDOW_SECONDS` | `60` | Length of the rate-limit window, in seconds |
| `TRUST_PROXY_HEADERS` | `false` | Trust `X-Forwarded-For` and `X-Forwarded-Proto`. Turn it on only behind a reverse proxy. |

An invalid number (for example `UPLOAD_RATE_LIMIT=abc`) stops the app at startup with a message naming the setting.

Type folders can be **relative** (a subfolder of `ROOT_DIR`) or **absolute** (for example `/mnt/comics`). When every type folder is absolute, `ROOT_DIR` isn't needed.

## `appsettings.json` keys without an environment variable

Put these in `<CONFIG_DIR>/appsettings.json`:

```json
{
  "Tools": {
    "SidecarMetadataEnabled": true,
    "GhostscriptEnabled": true,
    "GhostscriptPath": "gs",
    "EbookMetaPath": "ebook-meta",
    "SourceOrder": "AniList,GoogleBooks,ComicVine"
  },
  "PdfLibrary": {
    "GoogleBooks": { "Lang": "en" }
  }
}
```

- `SidecarMetadataEnabled`: write the `.meta.json` file next to each ebook.
- `GhostscriptEnabled`: repair PDFs with Ghostscript when `ebook-meta` fails.
- `GhostscriptPath`, `EbookMetaPath`: executables, either a bare name found on `PATH` or an absolute path. The app logs a warning at startup if it can't find one.
- `SourceOrder`: priority of the metadata sources. A source whose title exactly matches the searched title always wins. You can also set this on the settings page.
- `GoogleBooks:Lang`: limit Google Books results to one language. You can also set this on the settings page.
