# Testing

## Unit and integration tests

```bash
dotnet test
```

Tests that need an external tool or OS feature (7-Zip for CB7/CBR, Calibre and Ghostscript for the PDF/EPUB integration tests, symlink creation) do nothing when it isn't available, for example on Windows without Calibre.

To run the whole suite in a Linux container with the same tools as the production image (Calibre, Ghostscript and 7-Zip), so every one of those tests really runs:

```bash
docker build -f Dockerfile.test -t bmb-tests:linux .
```

The image sets `BMB_REQUIRE_TOOLS=1`, which turns a missing tool or symlink support into a test failure instead of a silent pass.

The build succeeds only if every test passes.

## Continuous integration and releases

The `CI` workflow (`.github/workflows/ci.yml`) builds and tests on every push and pull request; pull requests also check that the Docker image builds.

- **Publishing:** on pushes to `main` and `v*` tags (or a manual run), the `Publish container` job runs only after the tests pass, so a failing commit never becomes `:latest`.
- **Multi-arch builds:** the .NET compile runs natively on the runner and cross-publishes for `amd64` and `arm64`. Only the `arm64` runtime stage (installing Calibre, Ghostscript and 7-Zip) runs under QEMU emulation.
- **SBOM and provenance:** each published image carries an SPDX SBOM and SLSA provenance, plus a signed GitHub attestation. To inspect or verify them:

  ```bash
  docker buildx imagetools inspect ghcr.io/zlx64/booksmetadatabaker:latest --format '{{ json .SBOM }}'
  docker buildx imagetools inspect ghcr.io/zlx64/booksmetadatabaker:latest --format '{{ json .Provenance }}'
  gh attestation verify oci://ghcr.io/zlx64/booksmetadatabaker:latest --owner zlx64
  ```

- **Dependabot** (`.github/dependabot.yml`) opens weekly PRs for NuGet packages, GitHub Actions and Docker base images: one grouped PR per ecosystem for minor and patch updates, and a separate PR for each major update. Vue and vue-i18n in `wwwroot/js/vendor` are vendored files, so update them by hand from the npm release builds.

## End-to-end tests (Docker)

`e2e/run-e2e.ps1` runs the **production image** against real files and the live metadata APIs. It then checks the results on the container's file system: folder layout, saved names, embedded `ComicInfo.xml`, `series.json`, sidecars, and PDF/EPUB metadata (read back with the bundled Calibre).

```powershell
powershell -ExecutionPolicy Bypass -File e2e\run-e2e.ps1 -BooksDir <folder>             # full run, builds the image
powershell -ExecutionPolicy Bypass -File e2e\run-e2e.ps1 -BooksDir <folder> -SkipBuild  # reuse the existing image
```

- **Test data:** PDF and EPUB files come from `-BooksDir` (or the `BMB_E2E_BOOKS_DIR` environment variable): a folder with the 3 Grimgar PDFs and the Ukrainian EPUB. There is no default, so no local path is stored in the repo. Comic fixtures are generated during the run: CBZ, raw ZIP, a multi-volume split, specials, an image folder, and a CB7 built in the container with 7-Zip.
- **AniList:** live lookups are checked (authors, titles, release year).
- **Google Books:** uses a real API key from `-GoogleBooksKey` or the `GOOGLE_BOOKS_KEY` environment variable; it is never stored in the repo.
  - A keyed search that matches (the Ukrainian EPUB, type Book) must reach the saved file and its embedded metadata.
  - A keyed search with no results must still succeed.
  - Without a key, test T2b is skipped and the keyless path (quota 429) is tested instead.
- **API key:** phase 4 restarts the container with `API_KEY` set and checks the 401/200 behaviour.
- The script exits non-zero on any failure. `-Keep` leaves the container and workspace in place for inspection.
