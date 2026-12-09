# Settings page

Click the gear icon in the top bar to set integration keys and options. You don't need environment variables or a restart.

## What you can set

| Section | Settings |
|---|---|
| Security | The app's own API key (see [Security](security.md)) |
| AniList | API URL |
| Google Books | API key, API URL, language filter (for example `en`) |
| ComicVine | API key, API URL |
| Metadata lookup | Source order (`AniList,GoogleBooks,ComicVine`), metadata cache in seconds (`0` turns it off) |

Under each field, a line says where its current value comes from:

- **Saved on this page.**
- **From the environment (`VARIABLE`) or appsettings.json.**
- **From appsettings.json (default).**
- **Not set.**

## Saving keys

1. Type the key into its field and click **Save settings**.
2. Click **Test** next to the source's API URL. The app runs one sample lookup ("Naruto" on AniList, "Dune" on Google Books, "Batman" on ComicVine) and shows **Connection works** or an error.

After saving, a key is never sent back to the browser. The field shows only its last few characters, for example `Saved: ••••••••1234 — type to replace`:

<p align="center"><img src="images/settings-saved.webp" alt="Settings page with saved (fake) keys and a successful AniList test" width="420"></p>

The keys in this screenshot are fake placeholders.

- **To replace a key**, type a new one and save.
- **To remove a saved value**, click **Clear** (for keys) or **Use default** (for other fields), then save. The environment variable or `appsettings.json` value applies again.

## Where values are stored

Values are stored in `<CONFIG_DIR>/settings.db`, a SQLite database; the page shows the path at the bottom. They override environment variables and `appsettings.json`; see [Configuration](configuration.md#where-settings-come-from) for the full order.

Keys in `settings.db` are **not encrypted**. Protect the config folder like any other secret store.

## Who can open it

- **When no API key is set**, the page works only from your local network, meaning loopback and private addresses. A browser on the internet gets `403`.
- **When an API key is set**, the page needs it, like the rest of the API.

Details are in [Security](security.md#who-can-open-the-settings-page).
