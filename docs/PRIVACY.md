# Vexrin Browser Extension Privacy Policy

**Effective date: December 3, 2026**

Vexrin is a Windows download manager. The Vexrin browser extension is a local companion that sends download requests to the Vexrin desktop application running on the same Windows PC.

## Data the extension accesses

The extension may access:
- URLs of downloads that the user chooses to send to Vexrin.
- The URL of the current page when it is needed as a download referrer.
- Information about media resources loaded by the current page when the user enables media detection.
- Browser download metadata needed to decide whether an eligible download should be handed to Vexrin.
- Magnet links you click, and .torrent downloads, when the torrent option is on (they are handed to the Vexrin app, which shows the torrent's files).
- Extension settings stored in the browser's local extension storage.

The extension does not collect names, email addresses, passwords, payment information, browsing histories, or other personal profiles.

## How data is used

Data is used only to provide Vexrin's download-management features. Download requests and related metadata are sent through the browser's native-messaging connection to the Vexrin desktop application on the same Windows PC.

The extension does not operate a Vexrin cloud service, analytics service, advertising network, or remote telemetry system.

BitTorrent works differently from a normal download: while a torrent downloads or seeds, the Vexrin app connects to other people sharing the same torrent and to the torrent's trackers, and they can see your IP address and which torrent you share. This is how BitTorrent works for every client; Vexrin does not send this information anywhere else.

## Data sharing and sale

Vexrin does not sell, rent, or broker extension data. The extension does not send user data to third-party analytics, advertising, or tracking services.

## Storage and control

Extension settings are stored in the browser's local extension storage. Media detections are temporary and are cleared as pages change or the browser session is closed.

The Vexrin desktop application stores its own download history, settings, and logs locally on the user's Windows PC.

Users can disable the extension's integration switch at any time. They can also remove the extension through Microsoft Edge's extension settings.

## Security

Communication between the extension and the Vexrin desktop application uses browser Native Messaging. The desktop application validates incoming commands before processing them. Vexrin does not expose an HTTP or TCP listener for browser communication.

## Changes

If Vexrin changes the extension's data handling practices, this policy will be updated before the changed practices are introduced.

## Contact

For support or privacy questions, use the Vexrin project's public issue tracker or the contact method published with the Fetchly project.

This policy applies specifically to the Vexrin browser extension and its use with Microsoft Edge.
