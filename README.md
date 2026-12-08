<p align="center"><img src="assets/logo.png" width="96" alt="Vexrin logo" /></p>

# Vexrin — Free Download Manager for Windows

> **Vexrin** was previously called **Fetchly**. Old Fetchly license keys keep working, and some internal names (the solution file, the native messaging host ID `com.fetchly.nativehost`) still use the old name.

[![Build](https://github.com/mk47brutal/Vexrin/actions/workflows/build.yml/badge.svg)](https://github.com/mk47brutal/Vexrin/actions/workflows/build.yml) [![Pages](https://github.com/mk47brutal/Vexrin/actions/workflows/pages.yml/badge.svg)](https://github.com/mk47brutal/Vexrin/actions/workflows/pages.yml)

**Vexrin is a free Windows download manager and download accelerator with multi-connection downloads, pause/resume, queues, scheduling, automatic retries, and browser integration for Edge, Chrome and Brave.**

Built for people who want more control than a browser's built-in downloader: Vexrin keeps downloads organized, can use multiple connections when the server supports them, and keeps your download history and settings on your PC.

**Private by design:** no account and no telemetry service. A fresh installation includes a **14-day offline trial**; a license is required after the trial.

## Why Vexrin

- ⚡ **Faster downloads** — segmented, multi-connection transfers can use several connections to the same file when the server allows it.
- 🔁 **Pause and resume** — continue interrupted downloads instead of starting large files over.
- 🌐 **Browser integration** — send browser downloads and supported direct links from Edge, Chrome or Brave to Vexrin.
- 📋 **Clipboard and drag & drop** — paste or drop one or many links directly into Vexrin.
- 📦 **Queues and scheduler** — organize downloads and schedule when they start.
- 🎯 **Automatic retries** — recover from transient network failures without babysitting downloads.
- 🎬 **Video and audio downloads** — choose quality for supported YouTube links and playlists through Vexrin's built-in tools.
- 🖥️ **Clean Windows interface** — search, filter, progress, speed, remaining time and status in one place.
- 🔒 **Local-first** — download history, settings, logs and browser communication stay local to your Windows PC.

> **How much faster is it?** Multi-connection downloading can be faster than a single browser connection on servers that throttle individual connections, but the actual speed depends on the server, network and file. Vexrin does not promise a fixed speed multiplier.


## Why Vexrin is worth trying

Vexrin is built for the same problem space as other modern open-source download managers: make large downloads easier to control than a browser's built-in downloader. The project differentiates itself with a Windows-native desktop workflow, a local-first browser bridge, persistent queues and scheduling, automatic retries, and a deliberately transparent development roadmap.

### Search terms this project covers

- free download manager for Windows
- Windows download manager
- download accelerator
- multi-connection downloader
- pause and resume download manager
- Chrome and Edge download manager
- free IDM alternative
- open-source download manager

Vexrin does not promise a fixed "X times faster" result. Multi-connection speed depends on the server, network and file being downloaded.

## Install
1. Run `Vexrin-Setup-<version>.exe`. The installer registers the Edge browser integration and native messaging host. It may request administrator permission so Edge can install the extension automatically.
   (Prefer no installer? Unzip `Vexrin-<version>-portable.zip` anywhere and run `Vexrin.exe`.)
2. For **Edge**, the installer registers Vexrin as an external Edge extension. Once the Vexrin extension is published in Microsoft Edge Add-ons, Edge installs it automatically on startup; no **Load unpacked** step is required. Native messaging is registered at the same time.
3. Windows may show a SmartScreen warning because the installer is not code-signed yet. Choose **More info > Run anyway**.
4. If you skipped browser setup during installation, use the Start menu shortcut **Vexrin browser extension folder** or Vexrin's **Browser extension** setup screen.

## Using it
- Paste a link and press Enter, or drag a link onto the window.
- **Change...** next to *Save to* picks the folder for new downloads. Partial files are kept in a hidden
  `.fetchly-partial` folder there, so big files never fill your system drive.
- **Options** has connections per download, speed limit, retries, theme (match Windows, light or dark) and accent color, tray, start-with-Windows and the YouTube tools. The left sidebar switches between All, Downloading, Queued, Paused, Completed and Failed.
- Ctrl+V adds links from the clipboard. **When all downloads finish** (bottom right) can close Vexrin, sleep or shut down.
- Closing the window keeps Vexrin running in the tray. Use **Exit** in the tray menu to quit.
- **YouTube:** paste a YouTube link and choose a quality (video up to the best available, or MP3/M4A audio). One video per link, or a whole playlist (up to 200 videos) when you paste a playlist link or tick the playlist box. The first time, Vexrin downloads yt-dlp, ffmpeg and deno (roughly 200 MB, about 500 MB on disk) into `%LocalAppData%\Vexrin\tools` after checking their published checksums, and it refreshes yt-dlp every few days because YouTube changes often. Use **Options > Update YouTube tools** if downloads start failing. Only download videos you have the right to save; this is your responsibility under YouTube's terms and local law. Age-restricted, private and members-only videos cannot be downloaded.
- **Updates:** Vexrin looks for new versions on its GitHub releases page and asks before installing (Options > Check for new versions automatically).
- **Expired links:** right-click a failed download > **Refresh download address...** to continue it with a new link.
- **Torrents:** paste a magnet link, click **Torrent** to open a .torrent file, or drop one onto the window. Vexrin shows the files first so you can pick what to download. Right-click a torrent > **Torrent details** for files, peers and trackers. Finished torrents keep sharing (seeding) until a share ratio of 1.0 by default; change that, the port and speed limits under **Torrents** in the sidebar. Other peers can see your IP address while a torrent runs, and you are responsible for only downloading and sharing what you have the right to.
- Vexrin does not scan files for malware. Scan programs and scripts before running them.

## Your data
Settings, the download list, logs, the YouTube tools and torrent data (fast-resume and DHT cache, copies of .torrent files) live in `%LocalAppData%\Vexrin`. Uninstalling keeps this folder; delete it for a clean slate.

## Edge Add-ons submission
The Edge extension package is built with `scripts\\package-edge-extension.ps1` and attached to releases as `Vexrin-<version>-edge-extension.zip`. Store submission notes and the prepared privacy policy are in `docs/EDGE-STORE.md` and `docs/PRIVACY.md`.

## Build from source (Windows, .NET 10 SDK)
    setup.bat          restore, build, test, publish artifacts\Vexrin.exe and register the browser host
    release.bat        build the installer and portable zip into artifacts\installer (installs Inno Setup via winget if needed)
    dotnet test Fetchly.slnx

JS tests for the extension: `node --test src/DownloadManager.Extension/test/*.test.mjs` (Node 20+).

## Project documentation

- [Contribution guide](CONTRIBUTING.md)
- [Security policy](SECURITY.md)
- [Capability comparison](docs/COMPARISON.md)
- [GitHub discovery strategy](docs/GITHUB-DISCOVERY.md)
- [Changelog](CHANGELOG.md)

## GitHub discovery

If you are comparing download-manager projects on GitHub, Vexrin is intended to be easy to find and evaluate from the repository itself. Relevant project categories include `download-manager`, `download-accelerator`, `windows-download-manager`, `browser-extension`, `chrome-extension`, `edge-extension`, `pause-resume`, `download-scheduler`, and `idm-alternative`.

The website contains dedicated pages for the **free download manager** and **IDM alternative** search intents, while this repository remains the source of truth for implementation details, tests, releases and development progress.

## Layout
- `src/DownloadManager.Core`        models, manager, queues, scheduler, URL and file-name safety, IPC
- `src/DownloadManager.Networking`  HTTP client factory and the segmented, resumable download engine
- `src/DownloadManager.Storage`     SQLite repository and migrations
- `src/DownloadManager.App`         WPF app, tray, themes
- `src/DownloadManager.NativeHost`  browser native-messaging host
- `src/DownloadManager.Extension`   Chromium MV3 extension (see `docs/EXTENSION.md`)
- `installer`                       Inno Setup script
- `tests`                           unit and integration tests

See `docs/PROGRESS.md` for what is verified and `CHANGELOG.md` for release notes.
