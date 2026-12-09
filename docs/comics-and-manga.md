# Comics and manga

Comic archives get a `ComicInfo.xml` at the archive root, which Kavita reads. It contains only fields that are actually known. If the archive already has a `ComicInfo.xml`, the existing values win.

| Input | Saved as | How `ComicInfo.xml` is embedded |
|---|---|---|
| `.cbz` | `.cbz` | Edited in place; entry order and compression are kept |
| `.cb7` | `.cb7` | Through 7-Zip |
| `.cbt` | `.cbt` | Extracted and rebuilt |
| `.cbr` | `.cbr` | Needs WinRAR (`RAR_PATH`); without it the file is saved without `ComicInfo.xml` and reported as a partial success |
| raw `.zip` / `.7z` / `.tar` / `.rar` | `.cbz` / `.cb7` / `.cbt` / `.cbr` | Same container, so nothing is recompressed |
| a folder of images | `.cbz` | Packed into a new archive |

## Manga in every archive format, plus a special

**Example input** (title **One Piece**, type **Manga**):

```
One Piece v01.cbz
One Piece v02.cb7
One Piece v03.cbt
One Piece c004.zip        ← raw ZIP, chapter number only
One Piece c005.7z         ← raw 7z, chapter number only
One Piece Color Walk.cbz  ← no number: a special
```

As you add files, the hint under the title previews the saved name.

After **Bake all files**, the bottom bar shows the overall progress, and each row shows its saved name:

<p align="center"><img src="images/manga-archives-result-with-actionbar.webp" alt="One Piece files baked" width="720"></p>

Expand a row ("details") to see the metadata embedded in that archive.

**Result:**

```
Manga/One Piece/
├── One Piece - Volume 1.cbz
├── One Piece - Volume 2.cb7
├── One Piece - Volume 3.cbt
├── One Piece - Volume 4.cbz       ← c004.zip: chapter-only files are named as volumes
├── One Piece - Volume 5.cb7       ← c005.7z
├── Specials/
│   └── One Piece SP01.cbz         ← no volume or chapter marker
├── series.json
└── *.meta.json                    ← one per archive
```

**Naming rules:**

- **A volume marker** (`v01`, `Vol. 1`, `Volume 1`) gives `<Title> - Volume N`.
- **A chapter marker with no volume** (`c004`, `Ch. 4`) also gives `<Title> - Volume N`, so Kavita groups the files as volumes.
- **No marker, or an `SP##` marker**, gives `Specials/<Title> SP##`. Specials are numbered in order. Set `MANGA_COMICS_SPECIALS_SUBFOLDER=false` to keep them in the title folder.
- **Other details:** half chapters (`b`), zero padding and decimals are understood, and 4-digit years are ignored. With `MANGA_COMICS_USE_CURLY_BRACE_YEAR=true`, a `(2019)` year becomes `{2019}` in the series folder name.

The embedded `ComicInfo.xml` (summary shortened):

```xml
<ComicInfo>
  <Series>One Piece</Series>
  <Volume>1</Volume>
  <Summary>…</Summary>
  <Year>1997</Year>
  <Month>7</Month>
  <Day>22</Day>
  <Writer>Eiichirou Oda</Writer>
  <Genre>Action, Adventure, Comedy, Fantasy</Genre>
  <Tags>MANGA, RELEASING, AniList, Action, Adventure, Comedy, Fantasy</Tags>
  <Web>https://anilist.co/manga/30013</Web>
  <PageCount>3</PageCount>
</ComicInfo>
```

## A folder of images

**Example input:** a folder `Berserk Vol 01/` with `page_001.jpg` … `page_004.jpg`, title **Berserk**, type **Manga**.

For the Manga and Comic types, click **Choose an image folder** and pick the folder. Its images are packed into a CBZ in natural page order, and the volume number comes from the folder name.

<p align="center"><img src="images/image-folder-result.webp" alt="Berserk image folder baked into a CBZ" width="640"></p>

**Result:** `Manga/Berserk/Berserk - Volume 1.cbz`, with `ComicInfo.xml` and `PageCount` 4.

Image folders on the server can be baked the same way; see [Server volume](server-files.md).

## One archive with several volumes

**Example input:** `Vinland Saga vols 01-03.cbz`, which contains one folder per volume:

```
Vol 1/page_001.jpg  Vol 1/page_002.jpg
Vol 2/page_001.jpg  Vol 2/page_002.jpg
Vol 3/page_001.jpg  Vol 3/page_002.jpg
```

<p align="center"><img src="images/multi-volume-split-result.webp" alt="Vinland Saga split into three volumes" width="640"></p>

**Result:**

```
Manga/Vinland Saga/
├── Vinland Saga - Volume 1.cbz
├── Vinland Saga - Volume 2.cbz
├── Vinland Saga - Volume 3.cbz
└── series.json
```

The archive is split only when its layout is clear:

- every page sits in a volume folder;
- each folder name holds exactly one, distinct volume number;
- no folder is empty.

The volume folders can be at the top level or inside one root folder. Anything less clear, such as loose pages, ranges or chapter-named folders, is saved as a single archive.

## Western comics

**Example input:** `Saga v01.cbz`, with title **Saga** and type **Comic**.

**Result:** `Comics/Saga/Saga - Volume 1.cbz`. In this example no ComicVine key was set, so only the title and volume were written. With a ComicVine key on the [settings page](settings-page.md), ComicVine adds the credits, publisher and description too.

## CBR files

Reading a `.cbr` works through 7-Zip, but *writing* `ComicInfo.xml` into one needs WinRAR's `rar` tool, which isn't in the Docker image. Without it, a CBR is saved and organised, the row reports that embedding was skipped, and the result counts as a partial success. Set `RAR_PATH` if you have `rar` installed.

## Limits

- 500 MB per file, batch or image folder.
- Archives that would unpack to more than `MAX_UNPACKED_SIZE_MB` (default 4096) are refused before extraction.
- To accept only PDF and EPUB, set `MANGA_COMICS_ENABLED=false`. To narrow the accepted archive types, set `MANGA_COMICS_ALLOWED_EXTENSIONS`.

See [Using the output with Kavita](kavita.md) for library types and folder rules.
