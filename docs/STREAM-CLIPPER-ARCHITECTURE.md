# Stream Clipper Architecture

## Scope

Implement both local-file clipping and live-stream recording/clipping. Keep the existing download, torrent, browser integration, YouTube extraction, queue, and settings behavior unchanged.

## Existing architecture (main at f90b3664c86fbdef360c616bd024b38f66244b08)

- `DownloadManager.App` is the WPF presentation and composition-root project. `App.xaml.cs` constructs the shared services and owns application lifetime; `MainWindow.xaml(.cs)` owns the current sidebar and download library.
- `DownloadManager.Core` contains domain records, interfaces, validation, media metadata, and download contracts. `IDownloadEngine` is intentionally the contract for queued downloads, not a general-purpose media-editing abstraction.
- `DownloadManager.Networking` contains the HTTP/media engines and `ToolManager`. `YtDlpEngine` invokes yt-dlp for page extraction, HLS/DASH downloads, metadata probing, and audio/video downloads.
- `ToolManager` already provisions yt-dlp, FFmpeg/ffprobe, and Deno under the per-user Vexrin data directory. FFmpeg is therefore the natural local processing backend; avoid introducing another binary dependency.
- `DownloadManager.Storage` persists download records. Clipping jobs should not be forced into `DownloadItem` or the download queue because they have different lifecycle and progress semantics.

## Proposed separation

1. Add a dedicated clip domain contract in Core (clip request, clip progress/state, live recording state, marker, and `IMediaClipService`). Keep it separate from `IDownloadEngine`.
2. Implement the service in Networking using the existing `ToolManager.FfmpegPath` and `FfprobePath`. Invoke FFmpeg with `ProcessStartInfo.ArgumentList` (never shell-concatenate user paths), cancellation, bounded stderr capture, and explicit exit-code handling.
3. Local-file flow: validate the selected input file; probe duration/streams with ffprobe; expose start/end times; export a clip to a user-selected output path. Default to stream-copy for fast lossless cuts where compatible, with a re-encode fallback for frame-accurate cuts or incompatible containers.
4. Live flow: capture a user-provided supported stream URL with yt-dlp/FFmpeg into a dedicated recording workspace; expose elapsed time and timestamp markers; after stop, let the user choose marked ranges and export clips through the same FFmpeg clip service. Preserve the original recording unless the user explicitly deletes it.
5. Add a dedicated WPF Stream Clipper window/page, opened from a new sidebar entry. Keep its view model/state independent of the downloads grid. Reuse existing theme resources and dialogs rather than changing global styling.
6. Initialize the clip service in `App.xaml.cs` beside (not inside) the existing download engine. Do not change `RoutingDownloadEngine`, torrent engine, browser IPC, or existing YouTube download options.

## Safety, reliability, and UX constraints

- Operate only on local files the user can access and streams they are authorized to record. Do not bypass DRM, authentication, private-account restrictions, or platform access controls.
- Live stream support is extractor/protocol-dependent; show a clear unsupported-source error rather than claiming universal compatibility.
- Use a unique workspace per recording, write to a temporary output, and atomically finalize on success. Cancellation or failure must leave recoverable recording data and must not overwrite an existing file.
- Validate output paths, prevent accidental input/output path equality, and never pass user-controlled strings through a command shell.
- Keep all long-running process work asynchronous and cancellable; UI remains responsive. Progress must distinguish recording elapsed time from export progress.
- Preserve all existing download/torrent functionality and database schema. Any new persistence must be additive and independently migratable.

## Delivery sequence

1. Core contracts and focused tests.
2. FFmpeg/ffprobe clip service and process tests.
3. WPF local-file clip flow.
4. Live recording session, markers, stop/recovery, and export flow.
5. CI/build verification and regression checks for existing download, torrent, and extension tests.


## Implemented on `feature/stream-clipper`

- Added Core contracts for media probing/clipping and live recording sessions.
- Added `FfmpegMediaClipService` for local media inspection, clip-range validation, FFmpeg export, progress reporting, cancellation, and staged output finalization.
- Added `FfmpegLiveStreamRecorder` for direct HTTP(S) live stream recording, marker timestamps, graceful stop/finalization, and recoverable partial recording files.
- Added a themed WPF Stream Clipper window with local-file inspect/export and live-record/start/marker/stop/clip-export workflows.
- Registered the local clip service in the app composition root and added a sidebar entry.
- Added unit tests for source overwrite protection, invalid ranges, missing media tools, and rejected non-HTTP live URLs.

## Current compatibility boundary

Live recording currently accepts direct HTTP(S) stream URLs (such as accessible HLS/DASH manifests) supported by the installed FFmpeg build. It does not yet extract platform watch-page URLs; that requires a separate authorized extractor integration and platform-specific testing. DRM and access-control bypass are explicitly not supported.

The application still provisions media tools through the existing first-use `ToolManager` path. Installer-time tool provisioning is a separate installer change and is not part of this Stream Clipper implementation yet.
