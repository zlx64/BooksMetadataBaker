# Getting started

## Run it with Docker Compose

```yaml
services:
  books-metadata-baker:
    image: ghcr.io/zlx64/booksmetadatabaker:latest
    restart: unless-stopped
    user: "1000:1000"
    ports:
      - "8080:8080"
    environment:
      SERVER_FILES_DIR: /srv/incoming      # optional: folder for the "Server volume" tab
    volumes:
      - /host/books:/data/books            # your Kavita library
      - /host/incoming:/srv/incoming       # optional: files to bake without uploading
      - /host/baker-config:/config         # settings.db, logs, optional appsettings.json
```

```bash
docker compose up -d
```

The image is published for `linux/amd64` and `linux/arm64`: `:latest` follows `main`, and release tags (`v*`) are published too. It includes Calibre, Ghostscript and 7-Zip.

The container has a built-in health check: `docker ps` shows `healthy` once the config folder and the library are writable. If it shows `unhealthy`, check the [permissions](#permissions) of your mounts, or open `http://<host>:8080/health` to see which check failed (see [`GET /health`](api.md#get-health)).

Open `http://<host>:8080`:

<p align="center"><img src="images/main-page.webp" alt="Main page" width="720"></p>

The page has three areas:

- **The top bar:** language, the [settings page](settings-page.md) (gear icon) and the light/dark theme.
- **Step 1, Book details:** the title and the type (Book, Light Novel, Manga or Comic).
- **Step 2, Ebook files:** files from your device or from the [server volume](server-files.md).

AniList needs no key. To use Google Books and ComicVine, add their keys on the [settings page](settings-page.md).

## Library layout

Each type has its own folder under `/data/books` (`ROOT_DIR`):

| Type | Folder | Metadata sources that fit best |
|---|---|---|
| Book | `Novel/` (`BOOK_DIR`) | Google Books |
| Light Novel | `Ranobe/` (`LN_DIR`) | AniList |
| Manga | `Manga/` (`MANGA_DIR`) | AniList |
| Comic | `Comics/` (`COMIC_DIR`) | ComicVine |

All sources are queried every time and merged; the type picks the folder and guides the lookup. Each type folder can be its own mount with an absolute path; see [Configuration](configuration.md).

The examples in these docs produced this library:

```
/data/books
├── Comics/Saga/                     Saga - Volume 1.cbz, series.json
├── Manga
│   ├── Berserk/                     Berserk - Volume 1.cbz          (image folder)
│   ├── Chainsaw Man/                Chainsaw Man - Volume 1.cbz     (server image folder)
│   ├── Frieren/                     Frieren - Volume 1.cbz, Frieren - Volume 2.cbz
│   ├── One Piece/
│   │   ├── One Piece - Volume 1.cbz
│   │   ├── One Piece - Volume 2.cb7
│   │   ├── One Piece - Volume 3.cbt
│   │   ├── One Piece - Volume 4.cbz  (from "One Piece c004.zip")
│   │   ├── One Piece - Volume 5.cb7  (from "One Piece c005.7z")
│   │   ├── Specials/One Piece SP01.cbz
│   │   └── series.json
│   └── Vinland Saga/                Vinland Saga - Volume 1.cbz … Volume 3.cbz (split)
├── Novel/Dune/                      Dune.pdf, Dune (2).pdf
└── Ranobe/Overlord/                 Overlord - Volume 1.epub, Overlord - Volume 2.epub
```

Every saved file also gets a `<file>.meta.json` sidecar (not shown above).

## Permissions

The container runs as UID/GID 1000. Every mounted folder, `/config` included, must be writable by that user. To use other IDs, build the image yourself:

```bash
docker build --build-arg APP_UID=$(id -u) --build-arg APP_GID=$(id -g) -t books-metadata-baker .
```

## Running without Docker

You need the .NET 10 SDK. Calibre (`ebook-meta`), Ghostscript and 7-Zip are optional; without them the app still saves and organises files, logs a warning at startup, and skips the steps that need them.

```bash
git clone https://github.com/zlx64/BooksMetadataBaker.git
cd BooksMetadataBaker
dotnet run
```

The app runs at `http://localhost:5131` and keeps its data in `./config`.

## Next

- [Ebooks (PDF and EPUB)](ebooks.md)
- [Comics and manga](comics-and-manga.md)
- [Server volume and Move originals](server-files.md)
- [Settings page](settings-page.md)
