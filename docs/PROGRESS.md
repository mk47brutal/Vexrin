# Vexrin — progress checklist

Legend: [x] written + has tests (verify with `dotnet test` on Windows) · [~] written, not yet covered by tests · [ ] not started

## Stage 1 — solution, logging, database
- [x] Solution layout (`Fetchly.slnx`), shared build props
- [x] Core: item model, status, URL validation, safe file names, manager service with ILogger
- [x] Storage: SQLite repository, forward-only migrations (PRAGMA user_version)
- [~] Dependency injection wiring (arrives with the WPF app host)

## Stage 2 — basic downloads, pause/resume, recovery
- [x] Streaming HTTP(S) download, redirects, Content-Disposition / URL file names
- [x] Pause, resume (Range + If-Range), cancel, retry, restart
- [x] Changed remote file => safe restart from byte 0
- [x] Server without ranges => single-stream restart
- [x] Persistent state; interrupted downloads recover as Paused
- [x] Never overwrites existing files; path traversal blocked
- [~] Disk-space check (implemented, no test)

## Stage 4 (minimal) — desktop app + exe
- [~] WPF window wired to the real manager: add URL (box, Enter, drag-and-drop), list with live progress/speed/ETA,
      search, resume/pause/stop/restart/delete, open file/folder, copy URL, executable-open warning, status bar
- [~] `scripts/build-exe.ps1` publishes a self-contained single-file `artifacts/Vexrin.exe`
- [ ] Not yet: categories/queue sidebar, options page, scheduler, dark theme, tray, notifications, keyboard shortcut set

## Stage 5-6 — extension, native host, integration
- [x] Extension logic tested with Node (24 tests: eligibility, exclusions, settings, protocol client, manifest/ID)
- [~] MV3 extension: popup, options, context menus, download hand-off with fallback, media/selection scan (needs a real browser to verify)
- [x] Protocol/framing/parser/validator + command handler + named-pipe server + host processor (C# tests written; run on Windows)
- [~] NativeHost exe, registration script (Chrome/Edge/Brave, HKCU), single-instance app, `--minimized` auto-launch
- [ ] Cookie-authenticated downloads (deliberately not done), Firefox, store packaging

## Stage 3 — segmented downloads, retries, queues, scheduler
- [~] Segmented downloads: probe (Range 0-0), N concurrent ranges into per-segment files, per-segment resume, boundary + size verification, merge, cleanup
- [~] Safe fallbacks: no range support / small file => single stream; wrong Content-Range, ignored Range, changed ETag/Last-Modified => discard and restart (max 3 attempts)
- [~] Retry with exponential backoff + jitter, Retry-After honoured; 403/404/410 not retried; in-engine segment retries for dropped connections
- [~] Shared speed limiter (one budget across all downloads and segments), live-adjustable
- [~] Multiple queues: per-queue concurrency, start/pause, automatic progression, move between queues
- [~] Scheduler: weekly start/stop windows (overnight + per-day), persisted in SQLite, edge-triggered
- [~] Options dialog (connections, simultaneous downloads, speed limit, retries) and Scheduler dialog, Queue column, status filter
- [~] SQLite migration v2 (segments, queue column, queues table, settings table); v1 databases upgrade in place
- [ ] Per-queue speed limits (limit is global), SHA-256 verification, categories/auto-folders

## Not started
Stage 3 segmented downloads, retry/backoff, speed limits, queues, scheduler, SHA-256 · Rest of Stage 4 UI ·
Stage 5–6 extension + native host · Stage 7 more integration tests · Stage 8 installer + docs

## Build status
Not yet compiled by the author (no .NET SDK in the authoring environment). First `dotnet build` may surface errors.

## Fix: 7 GB link saved as a 3 KB file
- Engine sends `Referer` on every request; the referrer is stored (migration v3) so resume keeps it.
- Engine refuses an HTML response for a non-HTML file name ("web page instead of the file") instead of showing Completed.
- Extension leaves `text/html` downloads to the browser, forwards the page as referrer, and the browser's file name.
- Not done: cookie/login-protected hosts still need the browser to download them.

## UI refresh + video/image buttons
- [~] App: shared theme (App.xaml), rounded buttons, coloured status text, taller rows, header. Dark theme still not done.
- [~] Extension 0.2.0: page button over video/image, media sniffer + popup list, badge, new settings. Node tests: 33.

## v0.2 batch: tray, notifications, dark theme, categories, SHA-256
- [~] Tray icon (drawn in code), minimise/close to tray, Exit in tray menu, `--minimized` starts hidden, start with Windows (HKCU Run)
- [~] Balloon notification on finished/failed downloads (Options: on by default)
- [~] Theme: System/Light/Dark (Options), brushes swapped at runtime; popups (combo/menus) stay light on purpose
- [~] Categories: auto-sort into Video/Music/Images/Documents/Archives/Programs/Other under Downloads (default folder only), Type column + filter
- [~] SHA-256: right-click "Calculate (copy)" and "Verify against clipboard"
- [ ] Not yet: clipboard URL detection, import/export, log export, installer, shortcuts, per-queue limits
