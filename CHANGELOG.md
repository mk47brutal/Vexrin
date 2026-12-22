# Changelog

## 1.7.8 — 2026-12-22
- The main window now shows an in-app notice when a new version is available, with an "Update now" button, instead of a pop-up dialog interrupting you.

## 1.7.7 — 2026-12-22
- Experimental "Dynamic segmentation" option (Options > Behaviour): splits large files into many small chunks pulled by the connection pool, so fast connections do not idle waiting on the slowest piece. Off by default.

## 1.7.6 — Faster downloads by default
- Default connections per download raised from 4 to 8, so out-of-the-box downloads are faster on servers that allow it (still adjustable 1-16 in Options).

## 1.7.5 — Fixes
- YouTube: downloads no longer grind for minutes before failing. yt-dlp now requests the tv and web_safari player clients to get past YouTube's throttling and 403s, and failing downloads give up in about a minute instead of retrying ten times per fragment. The quality picker is faster for the same reason.
- Stream Clipper: fixed clip start/end times past 30 minutes being an hour off (the hour was rounded instead of truncated), so clips are now cut from the correct position and length.

## 1.7.3 — Stream Clipper
- Added local media inspection and time-range clipping with progress and cancellation.
- Added live recording for directly accessible HTTP(S) HLS/DASH streams, timestamp markers, graceful finalization and marker-based clip export.
- Added the Stream Clipper window and sidebar entry, reusing Vexrin's existing managed FFmpeg/FFprobe tools.
- Platform watch-page extraction and DRM/access-control bypass are not supported.

## 1.7.2 — Torrent performance modes
- Added **Smart Adaptive** and **Turbo** performance modes for torrent downloads. Smart Adaptive applies a CPU-aware connection ceiling within the configured limit; Turbo uses the configured connection limit.
- Added a performance-mode selector to Torrent Settings.

## 1.7.0 — Free, no trial
- Vexrin is now free for everyone. The trial, the license keys and the check-in streak are gone: every feature works with no time limit and nothing to activate.
- The sidebar trial card and the License window are removed.
- On first start, 1.7.0 deletes what the trial left behind (`trial.dat`, the saved license key, the trial record under `HKCU\Software\Vexrin\Licensing` and `%ProgramData%\Vexrin\license-state.dat`).
- Older Vexrin versions whose trial ended show a message in the browser extension asking to update.

## 1.6.3 — Movable page button, torrents from the browser
- The **Download with Vexrin** button over videos and images can be dragged. Its spot is remembered for each site (for example bottom left on every YouTube video). A plain click still downloads. **Reset button positions** in the extension settings puts it back.
- Fixed: downloading a .torrent file in the browser did not open it in Vexrin. The file usually finishes before the browser knows its name, and finished downloads were ignored. A .torrent that finished in the last few minutes is now handed over too (Vexrin fetches it again with the browser's cookies; the browser's copy stays in Downloads).
- Fixed: the sidebar license card cut off "Licensed"; it now reads LICENSE / Active when licensed.
- Fixed: the extension setup window still said "Fetchly".

## 1.6.2 — Themes
- Five themes under **Options > Appearance > Theme**: **Vexrin Dark** (default), **Vexrin Light**, **Midnight** (cool near-black, flat, no row lines), **Classic** (neutral grays, grid lines, striped rows, traditional progress bars) and **Terminal** (amber accent, monospace numbers). Picking one switches the whole app at once; Save keeps it, Cancel goes back. The chosen theme is restored at the next start.
- Every window follows the theme, including the torrent windows. Status colors keep their meaning in every theme (downloading, completed, paused, failed).
- The separate accent color setting is replaced by each theme's own accent. Older Light/Dark choices carry over to Vexrin Light/Vexrin Dark.
- Fixed: saving the Options window reset the torrent settings (port, limits, seeding) to their defaults.

## 1.6.1 — Update checks that keep working
- Fixed: "Could not check for updates: GitHub answered 403". GitHub allows only 60 anonymous API requests an hour per IP address, and everyone behind the same public address (common with mobile and home internet) shares them. Vexrin now reads a small `latest.json` from the newest release through an ordinary download link, which has no such limit; the API is only used for releases made before 1.6.1.
- If GitHub does limit a check, the message says so and suggests trying again later; automatic checks stay silent.
- Every release now carries `latest.json` (version, tag, installer name, size and SHA-256). The installer is still checked against its size and SHA-256 before it runs.

## 1.6.0 — Torrents
**BitTorrent downloads**
- Magnet links and .torrent files download in Vexrin. Paste a magnet link, click **Torrent** to open a .torrent file, drop one onto the window, or open it from Windows (the installer can register Vexrin for magnet links and .torrent files).
- The **Add torrent** window lists the files first: choose which to download and where. For a magnet link the list comes from other peers; **Download everything without waiting** starts at once instead.
- Torrents use the normal list and queues: pause, resume, restart, delete (optionally with the files), and they continue after a restart without checking everything again.
- **Torrent details** (right-click > Torrent details): files (change what to download while it runs), connected peers, trackers (add your own), upload total, share ratio and seeding time.
- Seeding: finished torrents keep sharing until a share ratio (default 1.0) or a time limit; **Start/Stop seeding** from the row menu. Private torrents only use their own trackers.
- **Torrents** in the sidebar: listening port (a random one is chosen once), DHT, peer exchange, local peers, UPnP/NAT-PMP, encryption (prefer, require, off), download and upload limits, maximum connections, seeding limits.
- Browser extension: clicking a magnet link or downloading a .torrent file opens it in Vexrin (new option **Open magnet links and .torrent downloads in Vexrin**). If Vexrin is not running, the browser handles it as before.
- Built on MonoTorrent 3.0.2 (MIT license).
- Also includes the YouTube button fix from 1.5.1.

## 1.5.1 — Download button on YouTube
- Fixed: the "Download with Vexrin" button did not appear over YouTube videos (and other players that cover the video with their own control layers or make it ignore the mouse). The button now also finds the video by its position on screen.

## 1.5.0 — Browser integration, streamed video, updates and licensing
**Browser extension**
- Fixed: files whose type is only known from the browser's file name (signed or extension-less URLs) were never recognised, so downloads that should have gone to Vexrin stayed in the browser.
- Fixed: the server's `Content-Disposition` file name now wins over the browser's local name (no more `get` or ` (1)` names); `attachment` without a file name is recognised too.
- Browser downloads made with POST (form exports) stay with the browser instead of being replayed as GET.
- A failed hand-off no longer retries on every download event: no repeated 20-second native-host waits or notification storms, and the decision survives a service-worker restart.
- The browser's download is cancelled only after Vexrin has accepted the request, and is left alone if the browser already finished it.
- Cookies, user agent and referrer are now also sent for context-menu, page-button, selection, page-scan and popup downloads, not only intercepted ones. Cookies that exceed the size limit are dropped whole instead of being cut in half.
- The extension now waits long enough (45 s) for the native host to start Vexrin, so a slow start no longer ends up as two downloads.
- Fixed: the "Download with Vexrin" button over videos and images never appeared because the master switch was off after installing. The extension now turns integration on by itself when the Vexrin app answers (only if settings were never saved; an explicit "off" is respected).
- Page button: videos inside open shadow-DOM players are found, the button is built without `innerHTML` (works on Trusted Types pages), and players inside `about:blank`/`srcdoc` iframes are covered.
- Fixed the YouTube button in the popup stopping after one failed click; popup polling no longer overlaps.
- Removed the unused `capture-context.js` and a stale `manifest.json.bak` from the extension package; the Edge ZIP no longer contains tests or `package.json`.

**Native host and downloads**
- Fixed: the native host looked for `Fetchly.exe`, so it could never start Vexrin when it was not running. It now starts `Vexrin.exe`.
- Security: browser cookies are no longer forwarded to other hosts when a download redirects (the .NET handler copied the Cookie header to every redirect target). Authorization is dropped on host changes as well.
- The installer registers the native host as the installing user (not as an elevated administrator account); `register-native-host.ps1` accepts several extension IDs and verifies what it wrote.

**Licensing and trial**
- Fixed: deleting `trial.dat` started a new 49-day trial. The trial record is now kept in three places (data folder, HKCU, ProgramData); the oldest start date and latest "last seen" time win, and missing copies are repaired.
- Fixed: clock rollback was only detected after the date changed, and rolling the clock back revived expired licenses. The latest time ever seen is now stored (written at most every 2 minutes) and used for every expiry check; licensed users are never locked for clock reasons.
- Optional machine-bound keys (`--machine-id`); the Computer ID is shown in the License window. Existing unbound keys keep working.
- Keys: signature verified before the payload is parsed; pasted keys with line breaks, quotes or labels are accepted; legacy `Fetchly` and new `Vexrin` products accepted; revoked-key list; clear messages (expired on a date, other computer, revoked); "days left" warning in the last 14 days; license file written atomically.
- Trial day counter no longer shows "0 days" with a day left; evaluation is thread-safe.
- Trial is now 40 days for new installations (daily check-in bonus days unchanged). Trials started before 1.5.0 keep their 49 days.
- IDM-style free-updates window: keys can carry an "updates until" date (default 3 years for lifetime keys). Builds released after it ask for a renewal; the release date comes from `<ReleaseDate>` in `Directory.Build.props`.
- License issuer: `--machine-id`, `--product`, `--updates-years` and `--verify`. `docs/LICENSING.md` rewritten (it described a 14-day trial; the code used 49 days plus streak bonuses).

**New in 1.5.0**
- Streamed video like IDM: players that use HLS/DASH or a `blob:` URL are downloaded from the page with yt-dlp (most video sites), from the page button, the right-click menu, "Find downloadable media" and the popup. A whole file the page already loaded is still preferred. The page's cookies are passed in a temporary cookie file limited to that site.
- Already downloaded: adding a link whose finished file still exists asks to download again, skip, or cancel. Browser hand-offs are still downloaded, and the notification says "downloaded before".
- Stalled connections no longer hang a download forever: 30 s without data (60 s for the first answer) counts as a dropped connection and is retried from where it stopped.

- In-app updates: Vexrin checks its GitHub releases after start-up and once a day (Options can turn this off or check now), asks before downloading, verifies the installer's size and SHA-256, installs silently and starts again. "Skip this version" is remembered. The version is read from the installer name, so mislabelled release tags cannot cause an update loop.
- Quality picker for any video page: the popup shows the qualities a video really has (now including 4K, 2K and 360p) with estimated sizes, for YouTube and for streamed video on other sites.
- Refresh download address: when a link expires, give the download a new link (paste it, or click the link again in the browser within 10 minutes). The new link must be the same file (same size); the part already downloaded is kept.

**Fixes from the review**
- Installer registers the browser host machine-wide; uninstall removes it whichever administrator account runs it.
- Partial files go to `%LocalAppData%\Vexrin\Temp`; "Start with Windows" uses the name the uninstaller removes.
- Everything users see says Vexrin (tray, license window, options, extension setup, store and privacy texts, website links).
- The popup keeps one native-host process open instead of starting one every 2 seconds; license checks are cached for 5 seconds.
- Every PR now builds the installer, portable zip and Edge package and runs a real native-host ping and registration test on Windows. Releases take their release date from the tagged commit.

**Release**
- Version 1.5.0 (was planned as 0.9): higher than the 1.3.x builds shipped in releases 0.5–0.8 and the mislabelled 1.4.0 release, so installers and the in-app updater move forward.
- One version (1.5.0) for the app, native host, extension manifest, installer, portable ZIP, Edge ZIP and artifact names (`Directory.Build.props` is the single source). Stale 1.x defaults removed.
- `scripts/validate-release.mjs` checks versions, the `com.fetchly.nativehost` name and the extension ID; it runs in the build and release workflows together with the extension tests. The release workflow checks out the tag it releases and fails if the installer cannot be built.

## 0.8 — Browser-session download reliability
- Preserve the browser's final download URL, referrer, MIME and transient session cookies when handing downloads to Fetchly.
- Do not cancel the browser's original download until the native host has accepted the Fetchly request.
- Detect HTML landing/login responses before writing them as completed files, while honoring explicit file attachments.
- Reuse browser-compatible headers for redirects, resume requests and segmented ranges.
- Added regression coverage for browser cookie/user-agent propagation and web-page responses.

## 0.7 — Browser integration fix
- Fixed the Edge extension manifest public key so the packaged extension keeps the existing stable ID.
- Release packaging now verifies that `manifest.json` produces the checked-in extension ID before creating the Edge ZIP.
- Release workflow hardened to build and publish the corrected extension package.
- 0.7 is built from this validated release branch.
- Improved browser download interception and redirect-aware download detection.
- Added intelligent page-wide download-link discovery.

## 1.2.0
- New interface: a left navigation sidebar (library views with live counts), a quieter table with file-type icons, a single add-link bar, slim progress bars and an empty state. Warm paper and graphite palettes, four accent colors (Options > Appearance), Inter typography and Fluent icons. The sidebar collapses to icons and the table drops columns on narrow windows. Every dialog uses the same design system.
- YouTube: fixed downloads that appeared to run forever when a tool download stalled. Transfers now time out after 30 seconds without data, retry, and report MB and percent; a log (Options > Open log) records what yt-dlp did.
- YouTube playlists: paste a playlist link, or tick "Download the whole playlist" for a video that came from one (up to 200 videos).
- YouTube files carry their title, chapters and cover art (switchable in Options).
- Ctrl+V anywhere adds the links on the clipboard. "When all downloads finish" can close Fetchly, sleep or shut down (with a 30-second cancel). Taskbar icon shows overall progress.
- The earlier Modern theme is replaced by Light, Dark and the accent choices.

## 1.1.0
- YouTube downloads built in: paste a YouTube link (or send it from the browser) and pick Best, 1080p, 720p, 480p, MP3 or M4A. Videos use the normal queue, pause/resume, speed limit, retries and folder sorting.
- Powered by yt-dlp, ffmpeg and deno, which Fetchly downloads once from their official releases (checksum-verified) and keeps up to date. Options has an "Update YouTube tools" button.
- Browser extension: right-click a YouTube page or link for a quality menu, a YouTube section in the toolbar popup, the video button on YouTube pages now saves the video properly, and a default-quality setting.
- Protocol: `add_download` accepts an optional `media` format for YouTube links. Database migration adds a media_format column (older databases upgrade automatically).

## 1.0.0
- New logo and app icon (window, taskbar, tray, extension).
- Installer (per-user, no admin) and portable zip via `release.bat`; uninstall removes browser registration and start-with-Windows.
- Modern theme; dark mode now covers text boxes, drop-downs, menus, check boxes and scroll bars.
- Redesigned toolbar with a Save to folder picker, search placeholder text and wrapping buttons.
- Partial files are stored next to the destination, fixing false "not enough disk space" errors on big files; the message now names the drive.
- Fixed: build script closes a running copy before publishing.
