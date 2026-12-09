# API reference

All endpoints live under `/api`, apart from the [`/health`](#get-health) check. JSON responses use camelCase.

- **Authentication:** when an API key is configured (`API_KEY`, `<CONFIG_DIR>/appsettings.json`, or the settings page), every `/api/*` request except `GET /api/config` must send the `X-Api-Key: <key>` header. Without it the response is `401 Unauthorized`.
- **Settings endpoints** have extra access rules; see [Settings](#settings).
- **Rate limiting:** endpoints marked *rate-limited* share the per-client-IP upload limit (`UPLOAD_RATE_LIMIT` requests per `UPLOAD_RATE_WINDOW_SECONDS`). When the limit is reached they return `429` with a `Retry-After` header and the body `{"error":"Rate limit exceeded","retryAfterSeconds":N}`.
- **Size limit:** 500 MB per request (per file, per batch, per image folder).

| Method | Path | Purpose |
|---|---|---|
| `GET` | [`/api/config`](#get-apiconfig) | What the UI needs to know (auth required, server-volume root) |
| `POST` | [`/api/upload`](#post-apiupload) | Bake one uploaded file |
| `POST` | [`/api/upload/batch`](#post-apiuploadbatch) | Bake several files of one series |
| `POST` | [`/api/upload/image-folder`](#post-apiuploadimage-folder) | Pack a folder of images into a CBZ and bake it |
| `POST` | [`/api/upload/preview-names`](#post-apiuploadpreview-names) | Predict saved file names |
| `GET` | [`/api/files`](#get-apifiles) | Browse the server-volume folder |
| `POST` | [`/api/files/process`](#post-apifilesprocess) | Bake a file or image folder from the server volume |
| `GET` / `PUT` | [`/api/settings`](#settings) | Read or change settings-page values |
| `POST` | [`/api/settings/test/{source}`](#post-apisettingstestsource) | Run one sample lookup against a metadata source |
| `GET` | [`/health`](#get-health) | Health check for Docker and uptime monitors |

## Upload result

`/api/upload`, `/api/upload/batch`, `/api/upload/image-folder` and `/api/files/process` all return the same shape. `format` is a number: 0 = Pdf, 1 = Epub, 2 = Cbz, 3 = Cbr, 4 = Cb7, 5 = Cbt.

```json
{
  "files": [
    {
      "file": "My Series - Volume 1.cbz",
      "success": true,
      "errorMessage": null,
      "attempts": 1,
      "appliedMetadata": { "Title": "My Series", "Authors": "Author Name" },
      "directAttemptSuccess": false,
      "repairAttemptSuccess": false,
      "ghostscriptRan": false,
      "format": 2,
      "comicInfoWritten": true,
      "pageCount": 180
    }
  ],
  "metadata": { "Title": "My Series", "Authors": "Author Name" },
  "cancelled": false
}
```

- For comic archives, `comicInfoWritten` says whether `ComicInfo.xml` was embedded and `pageCount` is the detected page count. The Calibre flags (`directAttemptSuccess`, `repairAttemptSuccess`, `ghostscriptRan`) stay `false`, because archives never go through `ebook-meta`.
- A CBR without the WinRAR tool succeeds with `comicInfoWritten: false` and an `errorMessage` explaining that embedding was skipped.

## `GET /api/config`

Never needs an API key; the UI uses it to decide whether to show the API key field and the **Server volume** tab.

```json
{ "authRequired": false, "serverFiles": { "enabled": true, "root": "/srv/incoming" } }
```

## `POST /api/upload`

*Rate-limited.* `multipart/form-data`:

| Field | Required | Value |
|---|---|---|
| `Title` | yes | Book or series title |
| `Type` | yes | `Book` \| `Comic` \| `LightNovel` \| `Manga` |
| `file` | yes | `.pdf`, `.epub`, `.cbz`, `.cbr`, `.cb7`, `.cbt`, or raw `.zip`, `.rar`, `.7z`, `.tar` |

See [Ebooks](ebooks.md) and [Comics and manga](comics-and-manga.md) for how the saved name is chosen.

## `POST /api/upload/batch`

*Rate-limited, one permit per batch.* Same fields as `/api/upload`, but with `files` repeated once per file.

- At most 50 files; the 500 MB limit applies to the whole batch.
- Metadata is fetched once for the batch. Files are processed in request order, and one failed file does not stop the rest.
- `files` in the response has one entry per file, in request order.
- The web UI sends device-local files through this endpoint in chunks of up to 5 files.

## `POST /api/upload/image-folder`

*Rate-limited.* Packs a folder of page images into a CBZ, embeds `ComicInfo.xml` and saves it like a comic archive. Requires manga/comic uploads to be enabled. `multipart/form-data`:

| Field | Required | Value |
|---|---|---|
| `Title`, `Type` | yes | As for `/api/upload` |
| `files` | yes | The image files (repeat the field) |
| `folderName` | no | Folder name; used to parse volume/chapter numbers |
| `paths` | no | JSON array of each file's relative path inside the folder, in the same order as `files` |

Non-image files and paths that try to leave the folder are ignored. If no images remain, the request is rejected with `400`.

## `POST /api/upload/preview-names`

Predicts saved names; the UI's naming hint uses it. It doesn't touch the file system and isn't rate-limited.

```http
POST /api/upload/preview-names
Content-Type: application/json

{ "title": "My Series", "type": "Manga", "names": ["My Series v01.cbz", "My Series c53.cbz"] }
```

```json
{ "names": ["My Series - Volume 1.cbz", "My Series - Volume 53.cbz"] }
```

- Unmarked archives preview as `Specials/<Title> SP01.ext` (an explicit `SP##` marker is kept); the real special number is assigned when the file is saved.
- Numberless ebooks (`1984.pdf`) preview as `<Title>.ext`; a ` (2)` suffix is added at save time if a different book already uses that name.

## `GET /api/files`

Lists a folder under the server-files root (`SERVER_FILES_DIR`, or `ROOT_DIR` when that is empty).

```http
GET /api/files?path=sub
```

- `path` is optional and relative to the root, with `/` separators; omit it to list the root.
- Returns `404` when the feature is disabled or the folder doesn't exist, and `400` for a path (or link) that leads outside the root.

```json
{
  "path": "sub",
  "parent": "",
  "entries": [
    { "name": "Chapter 1", "path": "sub/Chapter 1", "isDir": true, "size": 0, "selectable": false },
    { "name": "My Series - Volume 1.cbz", "path": "sub/My Series - Volume 1.cbz", "isDir": false, "size": 184221, "selectable": true }
  ]
}
```

Subfolders come first, and dotfiles are hidden. `parent` is `null` at the root. `selectable` is `true` only for accepted ebook and comic extensions.

## `POST /api/files/process`

*Rate-limited.* Bakes a file, or a folder of images (packed into a CBZ), that is already on the server volume.

```json
{ "title": "My Series", "type": "Manga", "path": "sub/My Series - Volume 1.cbz", "moveOriginals": false }
```

- `title`, `type` and `path` are required; `path` is relative to the server-files root.
- `moveOriginals` defaults to `false`, which copies the file into the library. With `true`, the original is moved and removed from the volume. If a locked file blocks the move, the app copies it instead.
- An image folder that contains links pointing outside the root is refused.
- Same 500 MB limit as uploads.

## Settings

The settings page's API. Values saved here override environment variables and `appsettings.json` and apply without a restart.

**Access:**

- **When an API key is set**, the request needs a matching `X-Api-Key` header.
- **When no API key is set**, requests are allowed only from loopback and private-network addresses (`127.0.0.0/8`, `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`, `169.254.0.0/16`, `100.64.0.0/10`, `::1`, `fc00::/7`, `fe80::/10`). Other addresses get `403`. Behind a reverse proxy, set `TRUST_PROXY_HEADERS=true` so the real client address is checked.

### `GET /api/settings`

```json
{
  "access": "localNetwork",
  "configDatabase": "/config/settings.db",
  "settings": [
    {
      "key": "PdfLibrary:GoogleBooks:ApiKey", "group": "googleBooks", "kind": "Secret", "secret": true,
      "envVar": "GOOGLE_BOOKS_KEY", "saved": true, "isSet": true, "value": null, "masked": "••••••••abcd"
    }
  ]
}
```

- `access` is `apiKey` or `localNetwork`.
- `saved` says whether the value comes from the settings store.
- `isSet` says whether any source sets the value.
- Secrets are never returned in full: `value` is `null`, and `masked` is 8 dots plus the last 4 characters (2 for keys shorter than 12 characters, none below 8).

Keys you can set:

| Key | Env var | Kind |
|---|---|---|
| `Auth:ApiKey` | `API_KEY` | secret |
| `PdfLibrary:AniList:BaseUrl` | — | URL |
| `PdfLibrary:GoogleBooks:ApiKey` | `GOOGLE_BOOKS_KEY` | secret |
| `PdfLibrary:GoogleBooks:BaseUrl` | — | URL |
| `PdfLibrary:GoogleBooks:Lang` | — | text |
| `PdfLibrary:ComicVine:ApiKey` | `COMIC_VINE_KEY` | secret |
| `PdfLibrary:ComicVine:BaseUrl` | — | URL |
| `Tools:SourceOrder` | — | comma-separated `AniList`, `GoogleBooks`, `ComicVine` |
| `Tools:MetadataCacheSeconds` | `METADATA_CACHE_SECONDS` | number |

### `PUT /api/settings`

```json
{ "values": { "PdfLibrary:GoogleBooks:ApiKey": "new-key", "Tools:MetadataCacheSeconds": null } }
```

- A string sets the value.
- `null` or `""` removes the saved value, so the environment or `appsettings.json` value applies again.
- Keys you leave out are unchanged; leave a secret out to keep it.
- Returns the same view as `GET`. Unknown keys and invalid values return `400` with `{"errors": {"<key>": "<reason>"}}`, and nothing is saved.

### `POST /api/settings/test/{source}`

`source` is `AniList`, `GoogleBooks` or `ComicVine`. Runs one sample lookup ("Naruto", "Dune" or "Batman") with the current settings and a 30-second timeout.

```json
{ "ok": true, "sample": "Dune", "fields": 12 }
```

## `GET /health`

Health check for the Docker `HEALTHCHECK` and uptime monitors. It never needs an API key, is not rate limited, and shows no paths, keys or other settings.

```json
{
  "status": "Healthy",
  "checks": {
    "config": { "status": "Healthy", "description": "Writable, settings database OK" },
    "library": { "status": "Healthy", "description": "Writable" },
    "tools": { "status": "Healthy", "description": "ebook-meta and 7z found" }
  }
}
```

| Check | Unhealthy when | Degraded when |
|---|---|---|
| `config` | The config folder isn't writable or `settings.db` can't be opened | — |
| `library` | The library root (`ROOT_DIR`) doesn't exist or isn't writable | — |
| `tools` | — | `ebook-meta` (Calibre) or `7z` can't be found; PDF/EPUB metadata embedding or CB7/CBR handling is then unavailable |

`Healthy` and `Degraded` return `200`; `Unhealthy` returns `503`.
