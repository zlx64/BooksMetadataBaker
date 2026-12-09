# Using the output with Kavita

## What Kavita reads

Kavita does **not** read the `series.json` sidecar; support for it is an open feature request (Kavita discussion #3812). It gets metadata from three places:

1. **File names.** This app saves files as `<Title> - Volume <N>.<ext>` (for volume files and chapter-only files alike) and `<Title> SP##.ext` for specials, which Kavita's filename parsers understand.
2. **`ComicInfo.xml`** inside cb* archives. This app embeds it at the archive root.
3. **The embedded OPF** inside EPUBs. `ebook-meta` rewrites it, so processed EPUBs carry their series metadata into Kavita.

`series.json` is kept for custom tooling and a possible future Kavita feature. For PDFs, Kavita takes the series from the file name. Ghostscript repair also makes damaged PDFs readable and indexable.

## Choosing a library type

| Your collection | Kavita library type | Why |
|---|---|---|
| Comics with complete `ComicInfo.xml` (Series + Volume) and ComicVine/Mylar issue numbering | **Comic** (strict) | Kavita builds the series name as `Series (Volume)` from the metadata; folders like `Series (Vol Year) #01.cbz` are the convention |
| Comic-style files with partial or missing metadata | **Comic (Flexible)** | Uses the legacy comic regex instead of requiring metadata |
| Manga, webtoons, general volume/chapter naming | **Manga** | Matches this app's `<Series>/<Series> - Volume 1.cbz` output directly |

This app writes `Series` (and `Volume` when it is known) into `ComicInfo.xml`. **Manga** is the safe default for manga and light novels. **Comic (Flexible)** works for comics even before the strict requirements are met. For the strict **Comic** type, every file needs both `Series` and `Volume`; this app writes both when the metadata source provides them.

## Structural rules

- Every series lives in its own folder. Nesting under publisher or genre folders is fine, but never put archives directly at the library root.
- Never split one series across two sibling folders with the same name.
- A year in a series folder name must use braces, not parentheses. `Series {2019}` keeps the year in the parsed name; `Series (2019)` loses it. Set `MANGA_COMICS_USE_CURLY_BRACE_YEAR=true` to get `{YYYY}` when a year is parsed from an upload's file name.
- Keep extras without volume or chapter numbers in a `Specials/` subfolder of the series folder. This app creates it automatically; turn that off with `MANGA_COMICS_SPECIALS_SUBFOLDER=false`.

## Checklist after a bulk upload or reorganisation

- [ ] No archives sit directly under the library root
- [ ] No series folder appears twice as sibling folders
- [ ] Every `ComicInfo.xml` is named exactly that and sits at the archive root, not nested
- [ ] Files meant as specials have no volume or chapter marker (or an explicit `SP##` marker)
- [ ] Series names that must keep a visible year use `{ }`, not `( )`
- [ ] For the strict Comic type, every file has both `Series` and `Volume`

Kavita skips folders whose last-write time (to the minute) hasn't changed since the last scan. If a move or rename doesn't show up, touch a file inside the folder and scan again.

## Keep app files out of the library

Logs, `settings.db` and other app files belong in the `/config` volume, not inside the library, or Kavita will see them. The app logs a warning at startup if `LOG_DIR` points inside the library.
