# Books Metadata Baker

[![CI](https://img.shields.io/github/actions/workflow/status/zlx64/BooksMetadataBaker/ci.yml?branch=main&label=CI)](https://github.com/zlx64/BooksMetadataBaker/actions/workflows/ci.yml?query=branch%3Amain)
[![Last commit](https://img.shields.io/github/last-commit/zlx64/BooksMetadataBaker/main)](https://github.com/zlx64/BooksMetadataBaker/commits/main)
[![.NET 11](https://img.shields.io/badge/.NET-11.0-512BD4)](https://dotnet.microsoft.com/download/dotnet/11.0)
[![License](https://img.shields.io/github/license/zlx64/BooksMetadataBaker)](LICENSE)

A self-hosted web app that prepares ebooks (PDF, EPUB) and comic archives (CBZ, CBR, CB7, CBT) for [Kavita](https://www.kavitareader.com/). It looks up metadata on AniList, Google Books and ComicVine, embeds it into the files, and saves them under Kavita-friendly names and folders.

<p align="center"><img src="docs/images/main-page.webp" alt="Books Metadata Baker" width="720"></p>

## Quick start

```yaml
# docker-compose.yml
services:
  books-metadata-baker:
    image: ghcr.io/zlx64/booksmetadatabaker:latest
    restart: unless-stopped
    user: "1000:1000"
    ports:
      - "8080:8080"
    volumes:
      - /host/books:/data/books        # your Kavita library (Novel/, Ranobe/, Manga/, Comics/)
      - /host/baker-config:/config     # settings.db, logs, optional appsettings.json
```

```bash
docker compose up -d
```

Open `http://<host>:8080`, enter a title, pick a type, drop your files and click **Bake all files**. AniList works without a key. To add Google Books and ComicVine keys, click the gear icon.

## What it does

| | |
|---|---|
| **Ebooks** | Calibre `ebook-meta` writes the title, series, volume, authors, tags and rating into PDF and EPUB. Broken PDFs are repaired with Ghostscript. Books with the same title get ` (2)` instead of overwriting each other. → [Ebooks](docs/ebooks.md) |
| **Comics and manga** | Embeds `ComicInfo.xml` into CBZ, CB7, CBT and CBR. Raw ZIP/7z/TAR files become comic archives, image folders become CBZ, and multi-volume archives are split. → [Comics and manga](docs/comics-and-manga.md) |
| **Kavita layout** | `Manga/One Piece/One Piece - Volume 1.cbz`, with specials in `Specials/One Piece SP01.cbz`. → [Kavita](docs/kavita.md) |
| **Server volume** | Bakes files already on the server, copying or moving them into the library. → [Server volume](docs/server-files.md) |
| **Settings page** | Set integration keys in the UI, stored in SQLite and applied without a restart. → [Settings page](docs/settings-page.md) |
| **Safe by default** | Atomic writes, per-IP rate limits, a size limit on unpacked archives, symlink-safe paths, and settings reachable only from your local network unless you set an API key. → [Security](docs/security.md) |
| **UI** | Self-hosted Vue 3 with no CDN, works offline, 6 languages, light and dark themes. |

<p align="center"><img src="docs/images/manga-archives-result-with-actionbar.webp" alt="Manga archives baked" width="720"></p>

## Documentation

- [Getting started](docs/getting-started.md): Docker, mounts, permissions, running without Docker
- [Configuration](docs/configuration.md): environment variables, `/config/appsettings.json`, order of precedence
- Scenarios:
  - [Ebooks](docs/ebooks.md)
  - [Comics and manga](docs/comics-and-manga.md)
  - [Server volume and Move originals](docs/server-files.md)
  - [Settings page](docs/settings-page.md)
- Reference:
  - [Security](docs/security.md)
  - [Kavita](docs/kavita.md)
  - [API](docs/api.md)
  - [How it works](docs/architecture.md)
  - [Testing and CI](docs/testing.md)

All guides are listed in the [documentation index](docs/README.md).

## Development

```bash
git clone https://github.com/zlx64/BooksMetadataBaker.git
cd BooksMetadataBaker
dotnet run       # http://localhost:5131, data in ./config
dotnet test
```

**Stack:**

- ASP.NET Core 10 / C# 14
- SQLite for settings
- Serilog for logging
- Vue 3 with vue-i18n for the UI
- A Debian-based Docker image with Calibre, Ghostscript and 7-Zip

Contributions are welcome; please open an issue or a pull request.

## License

MIT; see [LICENSE](LICENSE).

## Acknowledgments

- [AniList](https://anilist.co), [Google Books](https://developers.google.com/books) and [ComicVine](https://comicvine.gamespot.com) for metadata
- [Calibre](https://calibre-ebook.com) (`ebook-meta`) for embedding PDF and EPUB metadata
- [Ghostscript](https://www.ghostscript.com) for repairing broken PDFs
- [7-Zip](https://www.7-zip.org) for CB7 and CBR archives
- [Kavita](https://www.kavitareader.com), the reader this app prepares files for
