# Dropbox to Google Photos

A Windows desktop application (WPF / .NET 8) for migrating photos and videos directly from **Dropbox** to **Google Photos** — running entirely on your own machine with no third-party servers.

## Features

- **Direct Local Migration**: Downloads media from Dropbox and uploads it directly to Google Photos using your own OAuth credentials.
- **Three Migration Modes**:
  - **Copy (Safe)**: Uploads files to Google Photos and leaves originals untouched in Dropbox.
  - **Move (Destructive)**: Deletes each original from Dropbox *only* after the uploaded item is verified in Google Photos and confirmed unchanged in Dropbox (`parent_rev` check).
  - **Dry Run**: Calculates the full migration plan and target albums without downloading, uploading, or deleting anything.
- **Smart Album Organization**:
  - Preserves Dropbox folder names as Google Photos albums.
  - Groups loose files in `/Camera Uploads` (or Dropbox root) into year albums (e.g., `2023`, customizable via `{year}` format) using embedded EXIF/QuickTime metadata, filename date patterns, or Dropbox modified timestamps.
  - Combines year parent folders with child folder names (e.g., `/Camera Uploads/2021/Vacation` → `Vacation 2021`).
  - Automatically splits albums that exceed Google Photos' 20,000-item limit (`Album (2)`, `Album (3)`, etc.).
- **Resumable & Duplicate-Aware**:
  - Tracks migrated file hashes, album mappings, and states in a local SQLite database (`state.db`).
  - Skips previously migrated files on subsequent runs and reuses already-uploaded content when duplicate files exist across folders.
  - Gracefully handles Google Photos daily quota limits, rate limiting (exponential backoff retries), pause/resume, and soft cancellation.
- **Sleep Prevention**: Keeps Windows awake while the app is open during long migrations.
- **Encrypted Credential Storage**: OAuth tokens and secrets are stored locally and encrypted per Windows user via DPAPI.

## Requirements

- **Windows 10 / 11** (x64)
- **[.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)** (to build from source)
- A **Dropbox** account and a **Google** account

## Getting Started

### 1. Build and Run

```powershell
# Run in Debug mode
dotnet run --project src/DbxToGPhotos.App/DbxToGPhotos.App.csproj
```

To publish a single self-contained Windows `.exe`:

```powershell
dotnet publish src/DbxToGPhotos.App/DbxToGPhotos.App.csproj -c Release
```

The standalone executable (`DropboxToGooglePhotos.exe`) will be output to `src/DbxToGPhotos.App/bin/Release/net8.0-windows/win-x64/publish/`.

### 2. Set Up API Credentials

Because the app runs locally without a central backend, you need to create your own personal OAuth app credentials in Dropbox and Google Cloud. Step-by-step instructions are also built into the app's **Connect** screen.

#### Dropbox App Setup
1. Open the [Dropbox App Console](https://www.dropbox.com/developers/apps) and click **Create app**.
2. Choose **Scoped access** and **Full Dropbox**.
3. Under the **Permissions** tab, enable:
   - `account_info.read`
   - `files.metadata.read`
   - `files.content.read`
   - `files.content.write` *(required if using Move mode)*
   
   Click **Submit** to save permissions.
4. Under the **Settings** tab, add the exact OAuth 2 Redirect URI:
   ```
   http://127.0.0.1:53682/dropbox-auth/
   ```
5. Copy the **App key** into the app (OAuth 2 PKCE is used, so no App Secret is needed).

#### Google Photos API Setup
1. Open the [Google Cloud Console](https://console.cloud.google.com/apis/credentials) and create a new project.
2. Go to **APIs & Services → Library**, search for **Photos Library API**, and click **Enable**.
3. Go to **APIs & Services → OAuth consent screen**, choose **External**, fill in the required fields, and add your Google account under **Test users**.
4. Go to **APIs & Services → Credentials → Create Credentials → OAuth client ID**.
5. Select **Desktop app** as the application type.
6. Copy the **Client ID** and **Client Secret** into the app.

> **Note on Google Photos API Scopes (March 2025+):** Due to Google Photos Library API restrictions, the app can only list and manage albums and media items that it created (`appendonly`, `readonly.appcreateddata`, `edit.appcreateddata`).

## Workflow

1. **Connect**: Enter your Dropbox App Key and Google OAuth Client ID/Secret, then sign in to both accounts via your browser. On subsequent launches, if both connections are still valid, this screen is skipped automatically (accessible anytime via the **Accounts** button on the Scan screen).
2. **Scan**: Scan your Dropbox account to inventory photos and videos by folder, then select which folders to migrate. Scan results and folder selections are cached locally (`scan-cache.json`) so restarts don't require rescanning; click **Rescan Dropbox** anytime to refresh. If an earlier run was interrupted, a **Resume Previous Migration** card appears so you can pick up right where you left off.
3. **Options**: Choose **Copy**, **Move**, or **Dry Run**, configure concurrency (1–8 parallel uploads), duplicate skipping, and year album naming. Displays remaining vs. already-uploaded counts.
4. **Migrate**: Monitor real-time file/byte progress and live logs, with **Pause/Resume** and **Cancel** controls. Previously uploaded files are skipped automatically without reprocessing.
5. **Summary**: Review migrated, deduplicated, skipped, and failed items, albums created, and open the local logs folder.

## Album Naming & Date Resolution

| Dropbox Folder | Target Google Photos Album |
| --- | --- |
| `/Camera Uploads` or `/` (root) | Year album (default `{year}`, e.g. `2023`) |
| `/Photos/2019` | `2019` |
| `/Camera Uploads/2021/Vacation` | `Vacation 2021` |
| `/Camera Uploads/Screenshots` | `Screenshots` |

For files routed to year albums, capture dates are resolved in order:
1. Embedded EXIF (`DateTimeOriginal`, `DateTimeDigitized`, `DateTime`) or QuickTime creation metadata
2. Date parsed from the filename (e.g., `2019-05-03 12.34.56.jpg`, `IMG_20190503_123456.jpg`)
3. Dropbox `ClientModified` timestamp
4. Dropbox `ServerModified` timestamp

For JPEG/PNG/TIFF photos with **no embedded EXIF date**, the **Options** screen includes a lossless EXIF fallback (enabled by default) with an optional **Created-date cutoff (`YYYY-MM-DD`)**: files modified on or before the cutoff preserve their organic file date, while files modified after the cutoff fall back to a matching filename date or Jan 1 of the year in the folder/album name (so Google Photos doesn't assign today's upload date).

## Supported Media & Limits

- **Photos** (up to 200 MB): `jpg`, `jpeg`, `jpe`, `png`, `gif`, `bmp`, `heic`, `heif`, `avif`, `webp`, `tif`, `tiff`, `ico`, plus common RAW formats (`dng`, `cr2`, `cr3`, `nef`, `arw`, `orf`, `rw2`, `raf`, `srw`, `pef`).
- **Videos** (up to 20 GB): `mp4`, `m4v`, `mov`, `avi`, `wmv`, `asf`, `mkv`, `3gp`, `3g2`, `mpg`, `mpeg`, `mts`, `m2ts`, `m2t`, `mod`, `tod`, `divx`, `mmv`.
- Unsupported formats (such as `psd`, `svg`, `webm`, `flv`, etc.), empty files, and oversized files are safely skipped and reported.

## Local Data & Logs

All application data is stored locally under `%LOCALAPPDATA%\DbxToGPhotos\`:

- `settings.json` — Preferences and DPAPI-encrypted credentials
- `google-token/` — DPAPI-encrypted Google OAuth token cache
- `scan-cache.json` — Cached Dropbox scan inventory and folder selection
- `state.db` — SQLite database tracking migrated files, albums, and resumable jobs
- `temp/` — Temporary staging directory (files are deleted immediately after upload)
- `logs/` — Daily rolling Serilog log files

## Project Structure

```text
src/
├── DbxToGPhotos.App/    # WPF desktop UI (WPF-UI, CommunityToolkit.Mvvm)
│   ├── Views/           # Connect, Scan, Options, Migrate, and Summary pages
│   └── ViewModels/      # MVVM view models for each workflow step
└── DbxToGPhotos.Core/   # Core migration library
    ├── Inventory/       # Dropbox folder tree builder & media stats
    ├── Metadata/        # EXIF/QuickTime & filename date resolver
    ├── Migration/       # Migration engine, verification, progress & pause control
    ├── Models/          # Dropbox file models & supported media rules
    ├── Naming/          # Album naming & 20,000-item overflow handling
    ├── Services/        # Dropbox & Google Photos API clients, OAuth, retry logic
    ├── Settings/        # App paths, settings persistence & DPAPI encryption
    └── State/           # SQLite state store for deduplication & resumability
```
