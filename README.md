# Targeted Scan for Jellyfin

![Targeted Scan](images/logo.png)

New films and episodes appear in Jellyfin within seconds of Sonarr, Radarr or Lidarr importing them, without a library scan.

## The problem

When Sonarr or Radarr imports something, it tells Jellyfin which file changed (`POST /Library/Media/Updated`). Jellyfin then refreshes the nearest item it already knows. For a new episode of a known show that is the show, which is quick. For a **brand-new film or series** the nearest known item is the **whole library folder**, so Jellyfin re-validates every film in it. On a large library, or one on a network share, that takes many minutes. On one 1,600-film library over SMB it took about 17 minutes for a single new film to appear.

## What this plugin does

It accepts the same update calls and handles only the folder that changed:

| Change | What happens |
|---|---|
| New film or series folder | Resolved and added on its own, then its metadata and episodes are fetched. |
| New or changed file inside a known show, season or film | That item alone is refreshed (same as Jellyfin's own handling). |
| Upgraded file (new file name in an existing film folder) | The old entry is removed and the new file added. |
| Deleted film, series or episode | Its library entry is removed. Files are never deleted. |
| Path outside every library, or any error | Passed to Jellyfin's normal library monitor (can be turned off). |

Safety: if a library folder is missing or empty (for example an unmounted share), nothing is removed.

> **Watched state on upgrades.** When an upgrade gives a film or episode a new file name, Jellyfin treats it as a new item, so its watched state and resume position start fresh. Jellyfin's own library scan does exactly the same; this plugin just does it sooner. If you would rather leave replaced entries for the scheduled scan, turn off **Remove entries whose file is gone**. Each removal is logged with the item name, id and path.

Measured on a 300-film test library (Jellyfin 10.11 and 13.0 development builds): a new film appeared **5–6 seconds** after the report, 5 s of which is the configurable wait. With the built-in endpoint it took 60 seconds plus a whole-folder refresh.

## Install

1. In Jellyfin, open **Dashboard → Plugins → Repositories** and add
   `https://neilmanfredit.github.io/jellyfin-plugin-targeted-scan/manifest.json`
2. Install **Targeted Scan** from the catalogue and restart Jellyfin.

Or download the zip for your Jellyfin version from [Releases](https://github.com/neilmanfredit/jellyfin-plugin-targeted-scan/releases) and unzip it into a folder under `plugins/`.

| Zip | Jellyfin | .NET |
|---|---|---|
| `…-jellyfin10.zip` | 10.11 | net9.0 |
| `…-jellyfin12.zip` | 12.x and later development builds | net10.0 |

## Connect Sonarr, Radarr or Lidarr

In **Settings → Connect**, edit (or add) the **Emby / Jellyfin** connection for your server:

1. **URL Base:** `/TargetedScan`
2. **API Key:** a Jellyfin administrator API key (Dashboard → API Keys).
3. **Update Library:** ticked.
4. **Map Paths:** either fill these in as usual, or leave them empty and add mappings in the plugin instead (see below). The plugin's mappings let one connection cover several root folders.

Press **Test**; it should succeed. The app still calls the same routes, just under `/TargetedScan`.

### Security notes

- The routes need an **administrator** API key, exactly like Jellyfin's own `/Library/Media/Updated`. Create a dedicated key for each app (Dashboard → API Keys) so you can revoke one without affecting anything else.
- Over plain HTTP that key travels in clear text. Keep the connection on your LAN, or put Jellyfin behind a TLS reverse proxy.
- If you use a reverse proxy, forward `/TargetedScan` unchanged (do not strip the prefix), and don't expose it on public hostnames that don't need it.
- Paths with `.` or `..` segments, relative paths and paths outside every library folder are never acted on. The plugin never deletes files: removal only drops the library entry for a file that is already gone.

## Settings

**Dashboard → Plugins → Targeted Scan**

- **Wait before scanning** (default 5 s): lets files finish moving into place. Repeated reports for the same path inside this window are merged.
- **Path mappings:** one per line, `path the app sends => path Jellyfin sees`, for example
  ```
  /tv/ => /mnt/media/tv/
  /tv2/ => /mnt/archive/tv/
  /movies/ => /mnt/media/movies/
  ```
  Matching is on whole folder names and the longest match wins.
- **Hand unknown paths to Jellyfin's library monitor** (default on).
- **Remove entries whose file is gone** (default on): covers deletions and upgrades with a new file name. See the watched-state note above.
- **Test a path** and **Recent activity** show what happened to each report and how long it took.

## API

All routes need an administrator API key.

| Route | Purpose |
|---|---|
| `POST /TargetedScan/Library/Media/Updated` | Drop-in for the core endpoint. Body: `{"Updates":[{"Path":"…","UpdateType":"Created"}]}` |
| `POST /TargetedScan/Paths` | Queue paths directly: `{"paths":["…"]}` (scripts, tests). |
| `GET /TargetedScan/Status` | Queue length and the last 50 results. |
| `GET`/`POST /TargetedScan/Configuration` | Read or save settings. |
| `GET /TargetedScan/System/Configuration`, `GET /TargetedScan/Items`, `POST /TargetedScan/Notifications/Admin` | Answer the calls Sonarr/Radarr make when testing a connection, so **Test** works. `Items` returns an empty list, so the app sends its own (mapped) path. |

## Build

```bash
dotnet build -c Release                         # both targets
dotnet test Jellyfin.Plugin.TargetedScan.Tests  # needs the ASP.NET Core runtime (or run in mcr.microsoft.com/dotnet/sdk:10.0)
```

End-to-end check against a throwaway Jellyfin in Docker (new film, mapping, new episode, new series, upgrade, removals, offline share, fallback, auth):

```bash
scripts/smoke-test.sh jellyfin/jellyfin:10.11.11 net9.0
scripts/smoke-test.sh jellyfin/jellyfin:unstable net10.0
```

Releases are built by GitHub Actions when a `vX.Y.Z` tag on `main` is pushed. The workflow tests, builds both zips, creates the release, then updates `manifest.json` on the `gh-pages` branch (served by GitHub Pages as the plugin repository).

## Licence

[CC BY-NC-ND 4.0](LICENSE)
