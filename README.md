<p align="center"><img src="assets/logo.png" width="96" alt="Vexrin logo" /></p>

<h1 align="center">Vexrin — download manager for Windows</h1>

<p align="center">
Multi-connection downloads, pause and resume, torrents and magnet links, video downloads, and Chrome, Edge and Brave integration.
</p>

<p align="center">
<a href="https://github.com/mk47brutal/Vexrin/releases/latest"><img src="https://img.shields.io/github/v/release/mk47brutal/Vexrin?label=download&amp;color=6644D6" alt="Latest release" /></a>
<a href="https://github.com/mk47brutal/Vexrin/releases"><img src="https://img.shields.io/github/downloads/mk47brutal/Vexrin/total?color=2E8653" alt="Downloads" /></a>
<a href="https://github.com/mk47brutal/Vexrin/actions/workflows/build.yml"><img src="https://github.com/mk47brutal/Vexrin/actions/workflows/build.yml/badge.svg" alt="Build" /></a>
</p>

<p align="center">
<a href="https://github.com/mk47brutal/Vexrin/releases/latest"><b>Download for Windows</b></a> ·
<a href="https://mk47brutal.github.io/Vexrin/">Website</a> ·
<a href="CHANGELOG.md">What's new</a>
</p>

> **Vexrin** was previously called **Fetchly**. Some internal names (the solution file, the native messaging host ID `com.fetchly.nativehost`) still use the old name.

<p align="center"><img src="docs/screenshots/main.png" width="820" alt="The Vexrin window: download list with finished downloads, a seeding torrent and a video downloading (Vexrin Light theme)" /></p>

<p align="center"><a href="https://mk47brutal.github.io/Vexrin/#demo"><img src="docs/media/vexrin-demo-thumb.jpg" width="240" alt="Play the 60-second Vexrin demo video" /></a><br /><sub><a href="https://mk47brutal.github.io/Vexrin/#demo">Watch the 60-second demo</a> (or <a href="docs/media/vexrin-demo.mp4">download the video</a>)</sub></p>

Vexrin is for people who download big files and want more control than the browser's download bar: it splits files over several connections when the server allows it, continues after a dropped connection or a restart, takes over downloads from your browser, and also handles torrents and video.

**Free**, with every feature: no trial, no license key, no account, no tracking: your downloads, settings and history stay on your PC.

## Features

- **Several connections per file**: large files download in parts at the same time when the server allows it. Speed depends on the server and your connection; no fixed speed-up is promised.
- **Pause and resume**: stop and continue later, even after a restart. Stalled connections are retried from where they stopped.
- **Torrents**: magnet links and .torrent files, with the file list shown first so you pick what to download. Peers, trackers, seeding ratio and time limits, DHT, encryption and speed limits.
- **Browser integration**: the extension for Chrome, Edge and Brave hands file downloads, magnet links and .torrent files to Vexrin. If Vexrin is not running, the browser keeps the download.
- **Video**: YouTube and most video sites (including HLS/DASH players) in the quality you choose, or audio only. DRM-protected video cannot be saved.
- **Queues and schedules**: line downloads up and choose when they run.
- **Expired links**: give an unfinished download a new address and keep what was already downloaded.
- **Five themes**: Vexrin Dark, Vexrin Light, Midnight, Classic and Terminal, switched instantly in Options.
- **Updates you approve**: checks GitHub releases, asks first, verifies the installer's size and SHA-256.

<p align="center">
<img src="docs/screenshots/torrent-settings.png" width="270" alt="Torrent settings" />
<img src="docs/screenshots/options.png" width="270" alt="Options with the theme picker" />
<img src="docs/screenshots/pulse.png" width="360" alt="Vexrin Pulse" />
</p>

<p align="center"><img src="docs/themes-preview.png" width="720" alt="Illustration of Vexrin's five themes: Vexrin Dark, Vexrin Light, Midnight, Classic and Terminal" /><br /><sub>The five themes (illustration made from the theme colors).</sub></p>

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

## Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/). Vexrin has applied to the program; until it is approved, releases are unsigned. Committer, reviewer and approver: [mk47brutal](https://github.com/mk47brutal). Vexrin does not transfer information to other networked systems unless you or the installer ask for it; see the [privacy policy](docs/PRIVACY.md). Full policy: [Code signing policy](https://mk47brutal.github.io/Vexrin/code-signing-policy.html).

## License

Vexrin is open source under the [MIT License](LICENSE). Bundled third-party components keep their own licenses (for example the Inter font, under `src/DownloadManager.App/Assets/Fonts/Inter-LICENSE.txt`).
