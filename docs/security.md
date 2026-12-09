# Security

The app is meant for a home network or to sit behind a reverse proxy. These are its protections and the settings that control them.

## API key

When an API key is set (with `API_KEY`, in `<CONFIG_DIR>/appsettings.json`, or on the [settings page](settings-page.md)):

- every `/api/*` request except `GET /api/config` needs the `X-Api-Key` header, and gets `401` without it;
- the static UI stays open. The UI shows an **API key** field, which the browser remembers.

The key is read on every request, so a key set or changed on the settings page takes effect at once. The browser that saves it switches to the new key automatically; other browsers need it typed into the **API key** field.

## Who can open the settings page

The settings page stores integration keys and can redirect the metadata sources, so access to it is limited:

- **When an API key is set**, the settings API needs it, like the rest of `/api`.
- **When no API key is set**, the settings page works only from loopback and private-network addresses: `127.0.0.0/8`, `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`, `169.254.0.0/16`, `100.64.0.0/10`, `::1`, `fc00::/7` and `fe80::/10`. Other addresses get `403`.

So a fresh install on a home network needs no setup, while an instance exposed to the internet won't show its settings. This reuses the existing API key instead of adding a separate admin password.

Saved keys are stored **unencrypted** in `settings.db`. Protect the config folder like any other secret store: file permissions, and care with backups.

## Reverse proxies

Behind nginx, Traefik or Caddy, set `TRUST_PROXY_HEADERS=true`. The app then reads the real client address from `X-Forwarded-For`, both for rate limiting and for the private-network check above. Leave it **off** when the app is exposed directly, or clients could fake their address.

## Rate limiting

Upload endpoints are limited per client IP: by default 50 requests per 60 seconds (`UPLOAD_RATE_LIMIT`, `UPLOAD_RATE_WINDOW_SECONDS`). Over the limit, the app returns `429` with a `Retry-After` header, and the web UI waits and retries with a countdown.

## File-system safety

- **Server volume:** every path is kept inside the configured root, including through symlinks and junctions. A link pointing outside the root is refused, and so is an image folder that contains one.
- **Move originals:** the checkbox is off by default, and the UI asks for confirmation before moving. If a locked file blocks the move, the app copies it instead.
- **Archive size:** before extraction, the app adds up an archive's entry sizes and refuses it if the total is over `MAX_UNPACKED_SIZE_MB` (default 4096), which protects the temp disk from "zip bombs".
- **Atomic writes:** files are written to a hidden temp file and renamed into place, so a failed upload never leaves a half-written file or destroys the file it would replace.
- **Request size:** at most 500 MB per file, batch or image folder.

## Container

The image runs as a non-root user (UID/GID 1000, changeable with the `APP_UID` and `APP_GID` build arguments). Logs and the database live in `/config`, outside the library that Kavita and the server-volume browser can see.
