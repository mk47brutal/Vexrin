# Vexrin Privacy Policy

**Effective date: December 10, 2026**

Vexrin is a free, open-source download manager for Windows, with a companion browser extension. Vexrin has no accounts, no analytics, no advertising and no telemetry. It does not send information about you or your downloads to the Vexrin project or to anyone else.

## Network connections the desktop app makes

Vexrin only connects to other computers for these reasons:

- **Downloads you ask for.** Vexrin connects to the website or server of each link you add, from the app, the browser extension, a magnet link or a .torrent file.
- **Update checks.** Vexrin asks GitHub (github.com) whether a newer version of Vexrin has been released: shortly after Vexrin starts, then once a day while it runs, and when you click "Check for updates now". This request contains no personal information beyond what any web request contains, such as your IP address. You can turn it off in **Options > Check for new versions automatically**. GitHub's privacy statement applies: https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement
- **YouTube tools.** When you click **Set up / update tools** in Options, or add a YouTube link for the first time, Vexrin downloads the open-source tools yt-dlp, FFmpeg and Deno from their official GitHub releases. Video downloads then connect to the video site you chose.
- **Torrents.** While a torrent downloads or seeds, Vexrin connects to other people sharing the same torrent and to the torrent's trackers. They can see your IP address and which torrent you share. This is how BitTorrent works in every client. Vexrin does not send this information anywhere else. Stop seeding, or remove the torrent, to end these connections.

Vexrin stores its download history, settings and logs only on your PC, in `%LOCALAPPDATA%\Vexrin`. Uninstalling Vexrin removes the app; you can delete that folder to remove your history and settings too.

## The browser extension

The Vexrin browser extension is a local companion that sends download requests to the Vexrin app on the same PC, through the browser's Native Messaging connection. It may access:

- URLs of downloads that you choose to send to Vexrin.
- The URL of the current page when it is needed as a download referrer.
- Information about media loaded by the current page, when you enable media detection.
- Browser download metadata needed to decide whether an eligible download should be handed to Vexrin.
- Magnet links you click, and .torrent downloads, when the torrent option is on.
- Its own settings, stored in the browser's local extension storage.

The extension does not collect names, email addresses, passwords, payment information, browsing histories or other personal profiles, and does not send data to any server. Vexrin does not expose an HTTP or TCP listener for browser communication. You can turn the extension's integration off at any time, or remove the extension in your browser's extension settings.

## Data sharing and sale

Vexrin does not sell, rent or share data. There is no Vexrin cloud service.

## Changes

If Vexrin changes how it handles data, this policy is updated before the change is released.

## Contact

Use the project's public issue tracker: https://github.com/mk47brutal/Vexrin/issues
