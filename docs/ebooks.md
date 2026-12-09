# Ebooks (PDF and EPUB)

Ebooks go through Calibre's `ebook-meta`, which writes the title, series and volume number, authors, tags, publication date, description and rating into the file. If a PDF can't be written, Ghostscript repairs it and `ebook-meta` runs again.

## Books without a volume number

**Example input:** `Dune.pdf` and `Dune - Deluxe Edition.pdf`, with title **Dune** and type **Book**.

1. Enter the title and pick **Book**.
2. Drag the files onto the page, or click **browse from device**.
3. Click **Bake all files** or press Ctrl+Enter.

<p align="center"><img src="images/ebook-pdf-result.webp" alt="Dune PDFs baked; the second becomes &quot;Dune (2).pdf&quot;" width="640"></p>

**Result:**

```
Novel/Dune/
├── Dune.pdf
├── Dune.pdf.meta.json
├── Dune (2).pdf               ← a different book with the same title
├── Dune (2).pdf.meta.json
└── series.json
```

- A file without a volume number is saved as `<Title>.ext`.
- A *different* source file with the same title gets ` (2)`, ` (3)` and so on, so nothing is overwritten.
- Uploading the *same* source file again (matched by the `SourceFileName` recorded in its sidecar) replaces the earlier result.

In this example no source found "Dune" without a Google Books key, so only the title was written. With a key, Google Books fills in the author, publisher, description and more.

## Light novels with volume numbers

**Example input:** `Overlord v01.epub` and `Overlord v02.epub`, with title **Overlord** and type **Light Novel**.

<p align="center"><img src="images/light-novel-epub-result.webp" alt="Overlord EPUBs baked with AniList metadata" width="640"></p>

**Result:**

```
Ranobe/Overlord/
├── Overlord - Volume 1.epub
├── Overlord - Volume 1.epub.meta.json
├── Overlord - Volume 2.epub
├── Overlord - Volume 2.epub.meta.json
└── series.json
```

The volume number is taken from the file name (`v01`, `Vol. 1`, `Volume 1` and similar markers). Expand a row ("details") to see what was written:

- the attempts (the direct embed, plus a Ghostscript repair if one was needed);
- the titles in every language;
- authors, dates, genres and the score;
- the source link.

The embedded metadata as Calibre reads it back (description shortened):

```
Title               : Overlord - Volume 1
Author(s)           : Kugane Maruyama [Maruyama, Kugane]
Tags                : NOVEL, RELEASING, AniList, Action, Adventure, Comedy, Fantasy, Horror, Supernatural
Series              : Overlord #1
Rating              : 4.5
Published           : 2012-06-30T00:00:00+00:00
```

The rating comes from AniList's 0–100 score, converted to stars (85 becomes 4.5).

## Sidecar files

`<file>.meta.json` records what was applied and where it came from:

```json
{
  "AppliedTitle": "Overlord",
  "Success": true,
  "MetadataApplied": true,
  "GhostscriptRan": false,
  "Errors": "",
  "SourceFileName": "Overlord v01.epub",
  "Title": "Overlord",
  "TitleNative": "オーバーロード",
  "Authors": "Kugane Maruyama",
  "StartDate": "2012-06-30",
  "AverageScore": "85",
  "Source": "AniList",
  "SourceUrl": "https://anilist.co/manga/85976"
}
```

`series.json` in the title folder holds the series-level metadata, merged across volumes. To turn sidecars off, set `Tools:SidecarMetadataEnabled` to `false` (see [Configuration](configuration.md)).

## When something fails

- **`ebook-meta` fails on a PDF:** Ghostscript rewrites the PDF and the embed is retried. The row then shows "PDF repair pass", and `GhostscriptRan` is `true` in the sidecar.
- **No metadata found:** the file is still saved under the right name; only the title is written.
- **Calibre isn't installed** (local runs only): files are saved and organised, and embedding is skipped.
