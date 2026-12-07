# Contributing to Vexrin

Thanks for helping improve Vexrin, a Windows-first download manager.

## Before opening an issue

- Search existing issues first.
- For a bug, include the Vexrin version, Windows version, steps to reproduce, expected behavior, actual behavior, and relevant logs.
- Never post private URLs, tokens, cookies, credentials, personal data, or copyrighted files you do not have permission to share.

## Development

Requirements:

- Windows
- .NET 10 SDK
- Node.js 20+ for extension tests

Useful commands:

```text
setup.bat
dotnet test Fetchly.slnx
node --test src/DownloadManager.Extension/test/*.test.mjs
```

Keep changes focused. Add or update tests for behavior changes and keep documentation aligned with the current implementation.

## Pull requests

A good PR should explain:

1. What changed.
2. Why it changed.
3. How it was tested.
4. Any user-facing behavior or compatibility implications.

Please do not claim benchmark results unless they are reproducible and the test conditions are documented.
