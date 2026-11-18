# ---------------------------------------------------------------------------
# BooksMetadataBaker — end-to-end test suite (Docker)
#
# Runs the production image against real test data (real PDF/EPUB files),
# the live metadata APIs (AniList; GoogleBooks quota may be exhausted — the
# no-metadata path is asserted to succeed gracefully), and verifies results
# on the container's filesystem: folder layout, saved names, ComicInfo.xml,
# series.json, sidecars, and embedded PDF metadata (via the bundled Calibre).
#
# Usage:
#   powershell -ExecutionPolicy Bypass -File e2e\run-e2e.ps1 -BooksDir <folder>
#   powershell -File e2e\run-e2e.ps1 -BooksDir <folder> -Keep   # keep on failure
#   powershell -File e2e\run-e2e.ps1 -BooksDir <folder> -SkipBuild
# (or set the BMB_E2E_BOOKS_DIR environment variable instead of -BooksDir)
#
# Requirements: Docker Desktop running; the books folder's drive shared with
# Docker. Test books: a folder containing the 3 Grimgar PDFs and the Ukrainian
# EPUB (-BooksDir or BMB_E2E_BOOKS_DIR — no default, so no local path is baked
# into the repo).
# ---------------------------------------------------------------------------
param(
    [string]$BooksDir = $env:BMB_E2E_BOOKS_DIR,
    [string]$Port = "18081",
    # Google Books API key: pass via -GoogleBooksKey or the GOOGLE_BOOKS_KEY
    # environment variable. Never hardcode real keys in the repo; without a
    # key the suite runs keyless (T2b is skipped, Google Books 429 path).
    [string]$GoogleBooksKey = $env:GOOGLE_BOOKS_KEY,
    [switch]$Keep,
    [switch]$SkipBuild
)

$ErrorActionPreference = "Continue"   # native stderr (docker) must not kill the script; real failures throw below
$ProgressPreference = "SilentlyContinue"
# Decode docker exec output as UTF-8 (Cyrillic titles from the Google Books test).
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
Add-Type -AssemblyName System.Net.Http

$Image   = "bmb-e2e:latest"
$Cn      = "bmb-e2e"
$Here    = Split-Path -Parent $MyInvocation.MyCommand.Path
$Work    = Join-Path $Here ".tmp"
$Library = Join-Path $Work "library"
$Incoming = Join-Path $Work "incoming"
$Script:Failures = 0
$Script:Passes = 0

function Remove-TestContainer {
    # Guarded removal: 'docker rm -f' on a missing container writes to stderr,
    # which PowerShell can promote to an error record.
    $exists = docker ps -a --format "{{.Names}}" | Where-Object { $_ -eq $Cn }
    if ($exists) { docker rm -f $Cn | Out-Null }
}

# ---------------------------------------------------------------
# Tiny assertion helpers
# ---------------------------------------------------------------
function Pass($name) {
    $Script:Passes++
    Write-Host "  PASS  $name" -ForegroundColor Green
}
function Fail($name, $detail) {
    $Script:Failures++
    Write-Host "  FAIL  $name" -ForegroundColor Red
    Write-Host "        $detail" -ForegroundColor DarkRed
}
function Assert-True($cond, $name, $detail) {
    if ($cond) { Pass $name } else { Fail $name ($detail | Out-String) }
}
function Assert-Eq($actual, $expected, $name) {
    if ("$actual" -eq "$expected") { Pass $name }
    else { Fail $name "expected: '$expected'`n        actual:   '$actual'" }
}
function Assert-Contains($haystack, $needle, $name) {
    if ("$haystack".Contains($needle)) { Pass $name }
    else { Fail $name "'$needle' not found in:`n        $haystack" }
}

# ---------------------------------------------------------------
# HTTP helpers (PowerShell 5.1-compatible)
# ---------------------------------------------------------------
$Script:Http = New-Object System.Net.Http.HttpClient
$Script:Http.Timeout = [TimeSpan]::FromMinutes(10)

function Get-Json($url, $headers) {
    $req = New-Object System.Net.Http.HttpRequestMessage("GET", $url)
    if ($headers) { foreach ($k in $headers.Keys) { $req.Headers.TryAddWithoutValidation($k, $headers[$k]) | Out-Null } }
    $resp = $Script:Http.SendAsync($req).Result
    [pscustomobject]@{ Status = [int]$resp.StatusCode; Body = $resp.Content.ReadAsStringAsync().Result }
}
function Post-Json($url, $bodyObj, $headers) {
    $json = if ($bodyObj -is [string]) { $bodyObj } else { $bodyObj | ConvertTo-Json -Compress -Depth 5 }
    $content = New-Object System.Net.Http.StringContent($json, [Text.Encoding]::UTF8, "application/json")
    $req = New-Object System.Net.Http.HttpRequestMessage("POST", $url)
    $req.Content = $content
    if ($headers) { foreach ($k in $headers.Keys) { $req.Headers.TryAddWithoutValidation($k, $headers[$k]) | Out-Null } }
    $resp = $Script:Http.SendAsync($req).Result
    [pscustomobject]@{ Status = [int]$resp.StatusCode; Body = $resp.Content.ReadAsStringAsync().Result }
}
function Post-Multipart($url, $fields, $filePaths, $fileFieldName, $headers) {
    # $filePaths: list of local paths; the multipart filename is the file's own name.
    $content = New-Object System.Net.Http.MultipartFormDataContent
    foreach ($k in $fields.Keys) {
        $content.Add([System.Net.Http.StringContent]::new([string]$fields[$k]), $k)
    }
    foreach ($p in $filePaths) {
        $fs = [System.IO.File]::OpenRead($p)
        try {
            $fc = New-Object System.Net.Http.StreamContent($fs)
            $fc.Headers.ContentType = [System.Net.Http.Headers.MediaTypeHeaderValue]::Parse("application/octet-stream")
            $content.Add($fc, $fileFieldName, [System.IO.Path]::GetFileName($p))
        } finally { }  # stream disposed when content is disposed below
    }
    try {
        $req = New-Object System.Net.Http.HttpRequestMessage("POST", $url)
        $req.Content = $content
        if ($headers) { foreach ($k in $headers.Keys) { $req.Headers.TryAddWithoutValidation($k, $headers[$k]) | Out-Null } }
        $resp = $Script:Http.SendAsync($req).Result
        [pscustomobject]@{ Status = [int]$resp.StatusCode; Body = $resp.Content.ReadAsStringAsync().Result }
    }
    finally {
        # Disposing the multipart content disposes each StreamContent and its FileStream.
        $content.Dispose()
    }
}

# ---------------------------------------------------------------
# Fixture creation
# ---------------------------------------------------------------
function New-Page($dir, $name) {
    # Fake image page: page counting only looks at entry names/extension, the
    # bytes are never decoded.
    [System.IO.File]::WriteAllBytes((Join-Path $dir $name), [byte[]](1, 2, 3))
}
function Compress-ToCbz {
    # Compress-Archive insists on .zip destinations; build the .zip then rename
    # (a CBZ is a zip with a different extension).
    param($SourceDir, $DestinationCbz)
    $tmpZip = [System.IO.Path]::ChangeExtension($DestinationCbz, ".zip")
    Compress-Archive -Path "$SourceDir\*" -DestinationPath $tmpZip -Force
    Move-Item $tmpZip $DestinationCbz -Force
}

function New-ComicFixtures {
    # Berserk Vol. 01.cbz — pages at archive root (single volume)
    $d  = New-Item -ItemType Directory -Force -Path (Join-Path $Work "berserk")
    New-Page $d.FullName "page_001.jpg"; New-Page $d.FullName "page_002.jpg"; New-Page $d.FullName "page_003.jpg"
    Compress-ToCbz "$($d.FullName)" (Join-Path $Incoming "Berserk Vol. 01.cbz")

    # Berserk Artbook.cbz — no markers -> Special
    $d2 = New-Item -ItemType Directory -Force -Path (Join-Path $Work "artbook")
    New-Page $d2.FullName "art_001.jpg"; New-Page $d2.FullName "art_002.jpg"
    Compress-ToCbz "$($d2.FullName)" (Join-Path $Incoming "Berserk Artbook.cbz")

    # One Punch Man c012.zip — raw container + chapter marker (stays .zip on purpose)
    $d3 = New-Item -ItemType Directory -Force -Path (Join-Path $Work "opm")
    New-Page $d3.FullName "page_001.jpg"; New-Page $d3.FullName "page_002.jpg"
    Compress-Archive -Path "$($d3.FullName)\*" -DestinationPath (Join-Path $Incoming "One Punch Man c012.zip") -Force

    # Vinland Saga vols 01-03.cbz — verifiable multi-volume layout (Case A)
    $d4 = New-Item -ItemType Directory -Force -Path (Join-Path $Work "vinland")
    foreach ($v in 1..3) {
        $vol = New-Item -ItemType Directory -Force -Path (Join-Path $d4.FullName "Vol $v")
        New-Page $vol.FullName "page_001.jpg"; New-Page $vol.FullName "page_002.jpg"
    }
    Compress-ToCbz "$($d4.FullName)" (Join-Path $Incoming "Vinland Saga vols 01-03.cbz")

    # Photos Story/ — loose image folder on the server volume (folder archiving)
    $d5 = New-Item -ItemType Directory -Force -Path (Join-Path $Incoming "Photos Story")
    New-Page $d5.FullName "img_001.jpg"; New-Page $d5.FullName "img_002.jpg"
    $d5b = New-Item -ItemType Directory -Force -Path (Join-Path $d5.FullName "extras")
    New-Page $d5b.FullName "img_003.jpg"
}

function Exec-InContainer($shellCmd) {
    docker exec $Cn sh -c $shellCmd
}
function Test-InContainer($path) {
    # Inner single quotes survive PS->native argument passing (double quotes do not).
    $out = Exec-InContainer "test -f '$path' && echo FOUND || echo MISSING"
    "$out".Trim() -eq "FOUND"
}
function Read-ComicInfoInContainer($cbzPath) {
    $out = Exec-InContainer "7z e -so '$cbzPath' ComicInfo.xml 2>/dev/null"
    ($out | Out-String)
}

# ---------------------------------------------------------------
# Main
# ---------------------------------------------------------------
try {
    Write-Host "== Books Metadata Baker e2e (Docker) ==" -ForegroundColor Cyan

    if (-not $BooksDir) {
        throw "No test-books folder: pass -BooksDir <folder> or set the BMB_E2E_BOOKS_DIR environment variable (a folder containing the Grimgar PDFs and the Ukrainian EPUB)"
    }
    if (-not (Test-Path (Join-Path $BooksDir "Grimgar of Fantasy and Ash - Volume 1.pdf"))) {
        throw "Test data not found in: $BooksDir"
    }

    # Remove a leftover container first — it holds bind-mount locks into $Work.
    Remove-TestContainer

    Write-Host "-- preparing workspace: $Work"
    if (Test-Path $Work) { Remove-Item -Recurse -Force $Work }
    New-Item -ItemType Directory -Force -Path $Library | Out-Null
    New-Item -ItemType Directory -Force -Path $Incoming | Out-Null
    New-ComicFixtures
    # Server-volume file (for the move test): the ranobe EPUB
    Copy-Item (Join-Path $BooksDir "Pisnia-pro-Nibielunghiv-u-proz-Nievidomii.epub") $Incoming

    if (-not $SkipBuild) {
        Write-Host "-- building image $Image"
        docker build -t $Image . | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "docker build failed" }
    }
    Write-Host "-- starting container on port $Port"
    # Note: UPLOAD_RATE_LIMIT is raised because this suite fires many requests
    # in quick succession; rate limiting itself is unit-tested.
    docker run -d --name $Cn -p "${Port}:8080" `
        -e UPLOAD_RATE_LIMIT=100 `
        -e GOOGLE_BOOKS_KEY="$GoogleBooksKey" `
        -e ROOT_DIR=/data/books `
        -e SERVER_FILES_DIR=/srv/incoming `
        -v "$($Library -replace '\\','/'):/data/books" `
        -v "$($Incoming -replace '\\','/'):/srv/incoming" `
        $Image | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "docker run failed" }

    $api = "http://localhost:$Port"
    Write-Host "-- waiting for /api/config"
    $ready = $false
    for ($i = 0; $i -lt 30; $i++) {
        try {
            $probe = Get-Json "$api/api/config"
            if ($probe.Status -eq 200) { $ready = $true; break }
        } catch { }
        Start-Sleep -Seconds 1
    }
    if (-not $ready) { throw "app did not become ready; logs follow`n$(docker logs $Cn)" }

    # ==========================================================
    Write-Host "`n== Phase 1: uploads & metadata =="
    # ==========================================================

    # ---- T1: batch upload of the three real Grimgar PDFs (LightNovel) ----
    Write-Host "`n[T1] Batch upload: Grimgar vols 1-3 (PDF, LightNovel, live AniList)"
    $grimgarFiles = 1..3 | ForEach-Object { Join-Path $BooksDir "Grimgar of Fantasy and Ash - Volume $_.pdf" }
    $r = Post-Multipart "$api/api/upload/batch" @{ Title = "Grimgar of Fantasy and Ash"; Type = "LightNovel" } $grimgarFiles "files" $null
    Assert-Eq $r.Status 200 "T1: HTTP 200"
    $batch = $r.Body | ConvertFrom-Json
    Assert-Eq ($batch.files.Count) 3 "T1: 3 results"
    $failedCount = @($batch.files | Where-Object { -not $_.success }).Count
    Assert-True ($failedCount -eq 0) "T1: all succeeded" ($batch.files | ConvertTo-Json -Depth 4)
    # Calibre is in the image: real PDFs must embed metadata directly.
    $directCount = @($batch.files | Where-Object { $_.directAttemptSuccess }).Count
    Assert-True ($directCount -eq 3) "T1: direct ebook-meta embed (x3)" ($batch.files | ConvertTo-Json -Depth 4)
    Assert-Eq ($batch.files[0].file) "Grimgar of Fantasy and Ash - Volume 1.pdf" "T1: volume naming"
    Assert-Contains $batch.metadata.Authors "Ao Juumonji" "T1: AniList authors (Ao Juumonji)"
    Assert-Contains $batch.metadata.TitleEnglish "Grimgar of Fantasy and Ash" "T1: AniList English title"
    Assert-Contains $batch.metadata.TitleRomaji "Hai to Gensou no Grimgar" "T1: AniList romaji title"
    Assert-Contains $batch.metadata.Genres "Fantasy" "T1: AniList genres"
    # Merge regression (keyed Google Books run): the plain series title must
    # stay AniList's — not a GB volume-specific edition title ("… Vol. 8").
    Assert-Eq $batch.metadata.Title "Grimgar of Fantasy and Ash" "T1: series title beats GB volume title"
    if ($GoogleBooksKey) {
        Assert-True (-not [string]::IsNullOrWhiteSpace($batch.metadata.Publisher)) "T1: GB Publisher merged in (key active)"
    }

    # ---- T2: ranobe EPUB (LightNovel) — graceful when no metadata found ----
    Write-Host "`n[T2] EPUB upload: Pisnia-pro-Nibielunghiv (LightNovel; GoogleBooks quota may be exhausted)"
    $r = Post-Multipart "$api/api/upload/batch" @{ Title = "Pisnia-pro-Nibielunghiv-u-proz-Nievidomii"; Type = "LightNovel" } @((Join-Path $BooksDir "Pisnia-pro-Nibielunghiv-u-proz-Nievidomii.epub")) "files" $null
    Assert-Eq $r.Status 200 "T2: HTTP 200"
    $epub = ($r.Body | ConvertFrom-Json).files[0]
    Assert-True $epub.success "T2: succeeds even with no metadata match" ($epub | ConvertTo-Json -Depth 4)
    Assert-Eq $epub.file "Pisnia-pro-Nibielunghiv-u-proz-Nievidomii.epub" "T2: numberless name kept"
    # With a live key this is a genuine 0-result search (romanized title is
    # not in the Google Books index), not a quota failure.
    Assert-True ([string]$epub.appliedMetadata.Source -ne "GoogleBooks") "T2: no GB match for romanized title" ($epub.appliedMetadata | ConvertTo-Json -Depth 4)

    # ---- T2b: real Google Books hit (keyed) — Ukrainian title, Book type ----
    if ($GoogleBooksKey) {
        Write-Host "`n[T2b] EPUB upload: real Ukrainian title (Book, live Google Books with key)"
        $ukrTitle = "Пісня про Нібелунгів у прозі Невідомого"
        $r = Post-Multipart "$api/api/upload/batch" @{ Title = $ukrTitle; Type = "Book" } @((Join-Path $BooksDir "Pisnia-pro-Nibielunghiv-u-proz-Nievidomii.epub")) "files" $null
        $ukr = ($r.Body | ConvertFrom-Json).files[0]
        Assert-True $ukr.success "T2b: success" ($ukr | ConvertTo-Json -Depth 4)
        Assert-Eq $ukr.appliedMetadata.Source "GoogleBooks" "T2b: metadata source is GoogleBooks" ($ukr.appliedMetadata | ConvertTo-Json -Depth 4)
        Assert-Eq $ukr.appliedMetadata.Title "Шлях невідомого" "T2b: GB matched title" ($ukr.appliedMetadata | ConvertTo-Json -Depth 4)
        Assert-Contains $ukr.appliedMetadata.Authors "Ігор Качуровський" "T2b: GB matched author"
        Assert-Eq $ukr.file "$ukrTitle.epub" "T2b: saved under upload title"
        # On disk: exactly one EPUB in the Novel (Book) folder, with the GB
        # author embedded (read back via the bundled Calibre; find -exec avoids
        # putting the Cyrillic name on the docker exec command line).
        $epubCount = (Exec-InContainer "find /data/books/Novel -name '*.epub' | wc -l" | Out-String).Trim()
        Assert-Eq $epubCount "1" "T2b: one EPUB in Novel folder"
        $embedded = Exec-InContainer "find /data/books/Novel -name '*.epub' -exec ebook-meta {} +"
        Assert-Contains ($embedded | Out-String) "Ігор Качуровський" "T2b: GB author embedded in EPUB"
    }
    else {
        Write-Host "`n[T2b] SKIPPED — no Google Books key (set GOOGLE_BOOKS_KEY or -GoogleBooksKey)" -ForegroundColor Yellow
    }

    # ---- T3: manga CBZ with volume marker (live AniList: Berserk) ----
    Write-Host "`n[T3] CBZ upload: Berserk Vol. 01 (Manga, live AniList)"
    $r = Post-Multipart "$api/api/upload/batch" @{ Title = "Berserk"; Type = "Manga" } @((Join-Path $Incoming "Berserk Vol. 01.cbz")) "files" $null
    Assert-Eq $r.Status 200 "T3: HTTP 200"
    $berserk = ($r.Body | ConvertFrom-Json).files[0]
    Assert-True $berserk.success "T3: success" ($berserk | ConvertTo-Json -Depth 4)
    Assert-True $berserk.comicInfoWritten "T3: ComicInfo.xml embedded"
    Assert-Eq $berserk.pageCount 3 "T3: page count (3 pages)"
    Assert-Eq $berserk.file "Berserk - Volume 1.cbz" "T3: volume naming"
    $ci = Read-ComicInfoInContainer "/data/books/Manga/Berserk/Berserk - Volume 1.cbz"
    Assert-Contains $ci "<Series>Berserk</Series>" "T3: ComicInfo Series"
    Assert-Contains $ci "<Volume>1</Volume>" "T3: ComicInfo Volume"
    Assert-Contains $ci "Kentarou Miura" "T3: ComicInfo Writer (AniList staff)"

    # ---- T4: special (no markers) -> Specials/, SP numbering ----
    Write-Host "`n[T4] CBZ upload: Berserk Artbook (special)"
    $r = Post-Multipart "$api/api/upload/batch" @{ Title = "Berserk"; Type = "Manga" } @((Join-Path $Incoming "Berserk Artbook.cbz")) "files" $null
    $artbook = ($r.Body | ConvertFrom-Json).files[0]
    Assert-True $artbook.success "T4: success" ($artbook | ConvertTo-Json -Depth 4)
    Assert-True (Test-InContainer "/data/books/Manga/Berserk/Specials/Berserk SP01.cbz") "T4: Specials/Berserk SP01.cbz exists"

    # ---- T5: raw .zip container with chapter marker -> .cbz + volume name ----
    Write-Host "`n[T5] Raw ZIP upload: One Punch Man c012.zip"
    $r = Post-Multipart "$api/api/upload/batch" @{ Title = "One Punch Man"; Type = "Manga" } @((Join-Path $Incoming "One Punch Man c012.zip")) "files" $null
    $opm = ($r.Body | ConvertFrom-Json).files[0]
    Assert-True $opm.success "T5: success" ($opm | ConvertTo-Json -Depth 4)
    Assert-True ($opm.format -eq "Cbz") "T5: raw container converted to CBZ"
    Assert-Eq $opm.file "One Punch Man - Volume 12.cbz" "T5: chapter-promoted-to-volume naming"
    Assert-True (Test-InContainer "/data/books/Manga/One Punch Man/One Punch Man - Volume 12.cbz") "T5: saved file exists"

    # ---- T6: multi-volume split ----
    Write-Host "`n[T6] Multi-volume split: Vinland Saga vols 01-03.cbz"
    $r = Post-Multipart "$api/api/upload/batch" @{ Title = "Vinland Saga"; Type = "Manga" } @((Join-Path $Incoming "Vinland Saga vols 01-03.cbz")) "files" $null
    $vs = ($r.Body | ConvertFrom-Json).files[0]
    Assert-True $vs.success "T6: success" ($vs | ConvertTo-Json -Depth 4)
    Assert-Eq ($vs.splitFiles.Count) 3 "T6: split into 3 archives"
    Assert-True (Test-InContainer "/data/books/Manga/Vinland Saga/Vinland Saga - Volume 1.cbz") "T6: Volume 1 file"
    Assert-True (Test-InContainer "/data/books/Manga/Vinland Saga/Vinland Saga - Volume 2.cbz") "T6: Volume 2 file"
    Assert-True (Test-InContainer "/data/books/Manga/Vinland Saga/Vinland Saga - Volume 3.cbz") "T6: Volume 3 file"

    # ==========================================================
    Write-Host "`n== Phase 2: server-volume endpoints =="
    # ==========================================================

    # ---- T7: browse ----
    Write-Host "`n[T7] GET /api/files (browse incoming volume)"
    $r = Get-Json "$api/api/files"
    Assert-Eq $r.Status 200 "T7: HTTP 200"
    $list = $r.Body | ConvertFrom-Json
    $names = @($list.entries | ForEach-Object { $_.name })
    Assert-Contains ($names -join "; ") "Pisnia-pro-Nibielunghiv-u-proz-Nievidomii.epub" "T7: incoming EPUB listed"
    Assert-Contains ($names -join "; ") "Photos Story" "T7: image folder listed"
    $epubEntry = $list.entries | Where-Object { $_.name -eq "Pisnia-pro-Nibielunghiv-u-proz-Nievidomii.epub" }
    Assert-True $epubEntry.selectable "T7: EPUB marked selectable"

    # ---- T8: process server file with move ----
    Write-Host "`n[T8] POST /api/files/process (move EPUB into library)"
    $r = Post-Json "$api/api/files/process" @{ title = "Pisnia-pro-Nibielunghiv-u-proz-Nievidomii"; type = "LightNovel"; path = "Pisnia-pro-Nibielunghiv-u-proz-Nievidomii.epub"; moveOriginals = $true } $null
    Assert-Eq $r.Status 200 "T8: HTTP 200"
    $moved = ($r.Body | ConvertFrom-Json).files[0]
    Assert-True $moved.success "T8: success" ($moved | ConvertTo-Json -Depth 4)
    Assert-True (Test-InContainer "/data/books/Ranobe/Pisnia-pro-Nibielunghiv-u-proz-Nievidomii/Pisnia-pro-Nibielunghiv-u-proz-Nievidomii.epub") "T8: saved in library"
    Assert-True (-not (Test-InContainer "/srv/incoming/Pisnia-pro-Nibielunghiv-u-proz-Nievidomii.epub")) "T8: source removed from incoming"

    # ---- T9: image folder -> CBZ ----
    Write-Host "`n[T9] POST /api/files/process (image folder -> CBZ special)"
    $r = Post-Json "$api/api/files/process" @{ title = "Photos Story"; type = "Manga"; path = "Photos Story"; moveOriginals = $false } $null
    Assert-Eq $r.Status 200 "T9: HTTP 200"
    $folder = ($r.Body | ConvertFrom-Json).files[0]
    Assert-True $folder.success "T9: success" ($folder | ConvertTo-Json -Depth 4)
    Assert-Eq $folder.pageCount 3 "T9: 3 images archived"
    Assert-True (Test-InContainer "/data/books/Manga/Photos Story/Specials/Photos Story SP01.cbz") "T9: Photos Story SP01.cbz exists"

    # ---- T10: CB7 (real 7z archive, created in-container) ----
    Write-Host "`n[T10] CB7 processing: Nausicaa vol 01.cb7"
    Exec-InContainer "mkdir -p /srv/incoming/nausicaa_pages && echo x > '/srv/incoming/nausicaa_pages/page_001.jpg' && echo x > '/srv/incoming/nausicaa_pages/page_002.jpg' && cd /srv/incoming && 7z a 'Nausicaa vol 01.cb7' ./nausicaa_pages >/dev/null" | Out-Null
    $r = Post-Json "$api/api/files/process" @{ title = "Nausicaa"; type = "Manga"; path = "Nausicaa vol 01.cb7"; moveOriginals = $true } $null
    Assert-Eq $r.Status 200 "T10: HTTP 200"
    $cb7 = ($r.Body | ConvertFrom-Json).files[0]
    Assert-True $cb7.success "T10: success" ($cb7 | ConvertTo-Json -Depth 4)
    Assert-True $cb7.comicInfoWritten "T10: ComicInfo.xml embedded in CB7"
    Assert-True (Test-InContainer "/data/books/Manga/Nausicaa/Nausicaa - Volume 1.cb7") "T10: Nausicaa - Volume 1.cb7 exists"

    # ==========================================================
    Write-Host "`n== Phase 3: on-disk artifacts =="
    # ==========================================================

    # ---- T11: series.json (Grimgar, from AniList metadata) ----
    Write-Host "`n[T11] series.json for Grimgar"
    $seriesJson = Exec-InContainer "cat '/data/books/Ranobe/Grimgar of Fantasy and Ash/series.json'"
    $series = ($seriesJson | Out-String) | ConvertFrom-Json
    Assert-Eq $series.Title "Grimgar of Fantasy and Ash" "T11: series title"
    Assert-Eq $series.ReleaseYear 2013 "T11: release year (AniList 2013)"
    Assert-Contains ($series.Authors -join "; ") "Ao Juumonji" "T11: authors"

    # ---- T12: sidecar .meta.json next to a saved file ----
    Write-Host "`n[T12] .meta.json sidecar"
    Assert-True (Test-InContainer "/data/books/Manga/Berserk/Berserk - Volume 1.cbz.meta.json") "T12: sidecar exists"

    # ---- T13: embedded PDF metadata read back via bundled Calibre ----
    Write-Host "`n[T13] PDF embedded metadata (ebook-meta readback)"
    $meta = Exec-InContainer "ebook-meta '/data/books/Ranobe/Grimgar of Fantasy and Ash/Grimgar of Fantasy and Ash - Volume 1.pdf'"
    $metaText = $meta | Out-String
    Assert-Contains $metaText "Grimgar of Fantasy and Ash" "T13: embedded title"
    Assert-Contains $metaText "Ao Juumonji" "T13: embedded author"

    # ---- T14: EPUB metadata read back ----
    Write-Host "`n[T14] EPUB embedded metadata (ebook-meta readback)"
    $meta = Exec-InContainer "ebook-meta '/data/books/Ranobe/Pisnia-pro-Nibielunghiv-u-proz-Nievidomii/Pisnia-pro-Nibielunghiv-u-proz-Nievidomii.epub'"
    Assert-Contains ($meta | Out-String) "Pisnia-pro-Nibielunghiv-u-proz-Nievidomii" "T14: embedded fallback title"

    # ==========================================================
    Write-Host "`n== Phase 4: API key auth =="
    # ==========================================================
    Write-Host "`n[T15] API_KEY enforcement (container restart)"
    Remove-TestContainer
    docker run -d --name $Cn -p "${Port}:8080" `
        -e UPLOAD_RATE_LIMIT=100 `
        -e GOOGLE_BOOKS_KEY="$GoogleBooksKey" `
        -e ROOT_DIR=/data/books `
        -e SERVER_FILES_DIR=/srv/incoming `
        -e API_KEY=e2e-secret-123 `
        -v "$($Library -replace '\\','/'):/data/books" `
        -v "$($Incoming -replace '\\','/'):/srv/incoming" `
        $Image | Out-Null
    $ready = $false
    for ($i = 0; $i -lt 30; $i++) {
        try { $probe = Get-Json "$api/api/config"; if ($probe.Status -eq 200) { $ready = $true; break } } catch { }
        Start-Sleep -Seconds 1
    }
    if (-not $ready) { throw "app did not become ready (phase 4)" }
    Assert-True ((Get-Json "$api/api/config").Body | ConvertFrom-Json).authRequired "T15: /api/config reports authRequired"

    $r = Post-Json "$api/api/files/process" @{ title = "X"; type = "Manga"; path = "nope.cbz" } $null
    Assert-Eq $r.Status 401 "T15: rejected without key (401)"

    $r = Post-Json "$api/api/files/process" @{ title = "X"; type = "Manga"; path = "nope.cbz" } @{ "X-Api-Key" = "e2e-secret-123" }
    Assert-True ($r.Status -ne 401) "T15: accepted with key (not 401; got $($r.Status))"

    # ==========================================================
    # Summary
    # ==========================================================
    Write-Host "`n=============================================="
    Write-Host "e2e results: $Script:Passes passed, $Script:Failures failed"
    Write-Host "=============================================="
    if ($Script:Failures -gt 0) { Write-Host "container logs (tail):"; docker logs --tail 40 $Cn }
}
finally {
    if ($Keep -and $Script:Failures -gt 0) {
        Write-Host "Keeping container '$Cn' and workspace '$Work' for inspection" -ForegroundColor Yellow
    } else {
        Remove-TestContainer
        if (Test-Path $Work) { Remove-Item -Recurse -Force $Work -ErrorAction SilentlyContinue }
    }
}

if ($Script:Failures -gt 0) { exit 1 } else { exit 0 }
