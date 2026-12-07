# Browser extension (Chrome, Edge, Brave)

## How it fits together
```
Browser extension (MV3)  --Native Messaging (stdin/stdout)-->  Vexrin.NativeHost.exe  --named pipe (current user only)-->  Vexrin.exe
```
* The extension never talks to the network or the app directly; it can only send the JSON commands listed below.
* The host validates every message (size, version, command name, URL scheme, payload shape) and refuses
  destination paths and unknown fields. The app validates again. There is **no HTTP/TCP listener**.
* The pipe is created with `PipeOptions.CurrentUserOnly`, so other Windows accounts cannot connect.
* Registration is per-user (HKCU) and removable. The host manifest allows exactly one extension ID
  (`src/DownloadManager.Extension/extension-id.txt`, pinned by the `key` in the extension manifest).

## Install
1. For end users, run `Vexrin-Setup-<version>.exe`. It registers the native messaging host and registers the Edge extension for automatic installation from Microsoft Edge Add-ons.
2. Edge installs Vexrin automatically once the extension is published in the Edge Add-ons store; no Load unpacked step is required:

| Browser | Page | Steps |
|---|---|---|
| Chrome | `chrome://extensions` | Developer mode -> Load unpacked -> `artifacts\extension` |
| Edge   | `edge://extensions`   | End users: install the published Edge Add-ons listing. Developers/testing: Developer mode -> Load unpacked -> `artifacts\extension` |
| Brave  | `brave://extensions`  | Developer mode -> Load unpacked -> `artifacts\extension` |

3. The extension ID shown on that page must be `cbafdifjimnbobpngmfljjlhnaklfkpe`. If it differs, run
   `scripts\register-native-host.ps1 -ExtensionId <id shown>`.
4. Open the Vexrin toolbar popup. The settings page opens on first install. **Nothing is sent to Vexrin until you
   tick "Enable Vexrin integration".**

Uninstall: `scripts\register-native-host.ps1 -Uninstall`, then remove the extension in the browser.

## What it does
* **Download hand-off** (opt-in): when the browser starts an eligible http(s) download the extension cancels the
  browser's copy, erases it from the browser's list, and sends the URL to Vexrin. If Vexrin cannot be reached it
  restarts the download in the browser (setting: "fall back to browser") so nothing is lost.
* **Right-click menus**: download link, download media (video/audio element), download links in selection,
  find downloadable media on the page.
* **Popup**: connection status, enable switch, manual add, recent downloads with pause/resume/cancel, open folder.
* **Settings**: master switch, send-to-Vexrin vs leave-to-browser, fallback, notifications, minimum size, excluded sites.
* Vexrin starts itself (minimised) when you send it a download while it is not running.

## Protocol v1 (JSON)
Request `{ "v":1, "id":"abc", "command":"add_download", "payload":{"url":"https://..."} }`
Reply `{ "v":1, "id":"abc", "ok":true, "data":{...} }` or `{ ..., "ok":false, "error":{"code":"invalid_url","message":"..."} }`

| Command | Payload | Notes |
|---|---|---|
| `ping` | - | host-level; reports `appConnected` |
| `get_status` | - | active/queued/paused/failed/completed counts, aggregate speed |
| `add_download` | `url`, optional `fileName`, `referrer`, `source`, `media` | http/https only; same URL already active -> `duplicate:true`. `media` (`best`, `1080`, `720`, `480`, `audio-mp3`, `audio-m4a`) is only accepted for YouTube video links, which are downloaded with yt-dlp; the app normalises the link to `watch?v=<id>` |
| `pause_download` / `resume_download` / `cancel_download` | `id` | |
| `get_recent_downloads` | optional `limit` (1-50) | never includes URLs |
| `open_downloads_folder` | - | opens the configured downloads folder only |

Limits: 64 KB per request, 1 MB per reply. Error codes: `invalid_json`, `bad_request`, `unsupported_version`,
`unknown_command`, `message_too_large`, `invalid_url`, `field_not_allowed`, `invalid_id`, `not_found`,
`invalid_state`, `app_unavailable`, `internal_error`.

## Known limitations (be aware)
* **Logged-in downloads.** The extension passes the browser's cookies for the exact download URL, the user agent and the
  referrer to the local Vexrin app (over Native Messaging only). Cookies are kept in memory, never written to disk, and are
  sent only to the host they belong to (not to other hosts a redirect leads to). They are gone after Vexrin restarts, so a
  download that is resumed after a restart may need to be started again from the page. Downloads that authenticate with
  headers (Bearer tokens) cannot be repeated: add those sites to the excluded list.
* **POST/form downloads** stay with the browser: the extension sees the request method and does not intercept them.
* **Media**: direct http(s) media files download as normal files. Players that stream (HLS/DASH) or play from a `blob:`
  URL are downloaded from the page with yt-dlp, which supports most video sites; the page's cookies (for that site only)
  and user agent go along so signed-in videos work. DRM-protected video cannot be downloaded: Vexrin does not bypass
  DRM, paywalls or access controls.
* Chrome shows a brief "download started" flash before the extension cancels its copy.
* Files sent by the extension use Vexrin's normal settings (connections per download, speed limit, queue).
* Edge Add-ons publication is required for automatic Edge installation. Chrome/Brave remain unpacked until their store distribution is added.

## Troubleshooting
| Popup says | Meaning / fix |
|---|---|
| Host missing | Registration not done or browser not restarted. Run `scripts\register-native-host.ps1`, restart the browser. |
| "not allowed" / forbidden | Extension ID differs from the registered one. Re-run registration with `-ExtensionId`. |
| App not running | Start Vexrin (or send a download: it auto-starts). Check `Vexrin.exe` sits next to `Vexrin.NativeHost.exe`. |

## Videos and images (v0.2.0)
* **Page button**: hovering a video or a larger image shows "Download with Vexrin". For `blob:` and HLS/DASH players
  it uses a whole file the page loaded if one was detected, and otherwise sends the page to Vexrin, which saves the
  stream as one file with yt-dlp (in the quality chosen in Settings). Setting: "Show a download button over videos and images".
* **Media detection**: the extension notes video/audio files a page loads (by response type, never by reading content) and
  lists them in the popup, with a badge count on the toolbar icon. The list lives in session storage and is cleared on navigation.
  Setting: "Detect video and audio files that pages load".
* **Permissions added**: `webRequest`, `webNavigation`, and http(s) host access (needed to see responses and to place the button).
  All of it is inert until you tick "Enable Vexrin integration". Nothing is sent anywhere except to the local Vexrin app, and only when you click.
* **Streamed video**: when the popup sees HLS/DASH (`.m3u8`/`.mpd`) traffic it offers "Streamed video on this page".
  Right-click "Download media with Vexrin" on a streamed player does the same. DRM video cannot be saved.
* Reload the extension in `chrome://extensions` after updating, then reload open pages.


## YouTube
- Right-click a YouTube page or link: **Download ... with Vexrin** has a quality sub-menu.
- The toolbar popup shows a YouTube section on watch pages, and the hover button over the player saves the video at the quality chosen in the extension settings.
- The browser never sees the video data: the desktop app runs yt-dlp itself. The extension ignores `googlevideo.com` media chunks, because they are signed partial pieces.
