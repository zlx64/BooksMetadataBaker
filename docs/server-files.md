# Server volume and Move originals

The **Server volume** tab bakes files that are already on the server, for example a download folder mounted into the container, so you don't have to upload them from your device.

## Setup

Mount the folder and point `SERVER_FILES_DIR` at it:

```yaml
    environment:
      SERVER_FILES_DIR: /srv/incoming
    volumes:
      - /host/incoming:/srv/incoming
```

If `SERVER_FILES_DIR` is empty, the tab browses the library root (`ROOT_DIR`). Set `SERVER_FILES_ENABLED=false` to hide the tab.

## Moving files into the library

**Example input:** the incoming folder holds `Frieren v01.cbz`, `Frieren v02.cbz`, an image folder `Chainsaw Man Vol 01/` and `Overlord v03.epub`.

1. Enter the title **Frieren**, pick **Manga** and open the **Server volume** tab.
2. Tick the files. Use the arrow to open a folder and the up arrow to go back. **Select all** ticks every file in the current folder.
3. Tick **Move originals into the library** if the source files should be removed from the incoming folder. This is off by default, and the app asks for confirmation.
4. Click **Add N files to queue**, then **Bake all files**.

<p align="center"><img src="images/server-volume-browser.webp" alt="Server volume browser with two files selected and Move originals ticked" width="640"></p>

**Result:**

```
Manga/Frieren/
├── Frieren - Volume 1.cbz
├── Frieren - Volume 2.cbz
└── series.json
```

The two `.cbz` files have been removed from `/srv/incoming`. Without **Move originals** they would have been copied and left in place. If a locked file blocks a move, the app copies it instead.

## Image folders on the server

A folder that contains images has a checkbox of its own. Tick it to pack the folder into a CBZ. Here `Chainsaw Man Vol 01/` was baked with the title **Chainsaw Man** (copy mode), so it is still in the incoming folder, while the moved Frieren files are gone.

**Result:** `Manga/Chainsaw Man/Chainsaw Man - Volume 1.cbz`.

## Safety

- Paths can't leave the configured folder, including through symlinks or junctions. A folder whose images link outside it is refused.
- Server files have the same 500 MB limit and rate limit as uploads.
- With an API key set, the browser and the processing endpoint need it too.

The API behind this tab is `GET /api/files` and `POST /api/files/process`; see the [API reference](api.md#get-apifiles).
