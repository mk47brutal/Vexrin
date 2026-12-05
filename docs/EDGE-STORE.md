# Microsoft Edge Add-ons submission checklist

This document is prepared for the Fetchly Edge Add-ons submission.

## Package

Use the generated Vexrin-<version>-edge-extension.zip package from the release artifacts. The ZIP contains the extension files directly at its root, including manifest.json.

Before submission, verify that the package's manifest version matches the desktop release version.

## Store listing

**Name:** Fetchly Integration

**Short description:** Fast Windows download manager with multi-connection downloads, pause/resume, queues and browser integration.

**Purpose:** Fetchly Integration is the browser companion for Fetchly, a Windows download manager and download accelerator. It lets users send browser downloads, links, and supported direct media files to the Fetchly desktop app running locally on Windows.

**Key features:**
- Optional hand-off of browser downloads to Fetchly.
- Right-click actions for links and supported media.
- Toolbar popup with connection status and recent Fetchly downloads.
- Detection of directly downloadable audio and video resources.
- Local Native Messaging connection to the Fetchly desktop application.

**Important limitation:** Fetchly does not bypass DRM, paywalls, login controls, or other access restrictions. Downloads that require browser authentication should remain handled by the browser.

## Single purpose

Fetchly Integration is a companion extension whose single purpose is to hand browser download requests and supported direct media links to the Fetchly Windows download manager.

## Permission justifications

- nativeMessaging: communicates with the locally installed Fetchly desktop application.
- downloads: observes eligible browser downloads and, when the user enables interception, hands them to Fetchly.
- contextMenus: provides Fetchly actions in the browser context menu.
- cookies: reads the cookies the browser already holds for the exact download URL so Vexrin can repeat a logged-in request. They are sent only to the local Vexrin app through Native Messaging and are never stored by the extension or sent anywhere else.
- storage: stores user-controlled extension settings locally.
- notifications: tells the user when a download was sent, queued, or could not be handed off.
- scripting: runs the user-requested page scan used by the Find downloadable media and selected-links actions.
- activeTab: allows user-invoked page actions to operate on the active tab.
- webRequest: observes response metadata needed to identify directly downloadable media resources.
- webNavigation: clears temporary media detections when the top-level page changes.
- HTTP/HTTPS host access: supports the page media detection and optional download-button integration on ordinary web pages.

## Remote code

The extension does not execute remotely hosted JavaScript. All executable extension code is packaged with the extension.

## Data handling

Fetchly does not operate an analytics, advertising, or telemetry service for the extension. Download URLs and related metadata are sent only to the locally installed Fetchly desktop application through Native Messaging.

## Privacy policy

Privacy policy source: docs/PRIVACY.md

When submitting, provide an externally accessible URL for the published privacy policy. The policy must remain accessible after certification.

## Certification notes

The extension requires the Fetchly Windows desktop application for its primary functionality. Install Fetchly first, then install the extension from Microsoft Edge Add-ons. The extension's integration switch is off by default.

For testing, use a normal HTTP or HTTPS direct-download URL that does not require authentication. Verify that:
1. The extension installs successfully.
2. The toolbar popup reports the local Fetchly host/app status.
3. Enabling integration and starting a direct browser download sends it to Fetchly.
4. Disabling integration leaves browser downloads in Edge.
5. Right-click link and media actions work.
6. The extension falls back to Edge when that option is enabled and Fetchly is unavailable.
7. No remote code is loaded.
