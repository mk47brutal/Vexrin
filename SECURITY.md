# Security Policy

## Supported versions

Security fixes are applied to the current maintained release line.

## Reporting a vulnerability

Please do **not** publish exploitable details in a public issue.

Use the repository's GitHub Security / private vulnerability reporting feature when available. Include:

- affected Vexrin version or commit
- Windows version
- reproduction steps
- impact
- logs or proof-of-concept details that are safe to share privately

Allow time for investigation before public disclosure.

## Security principles

Vexrin is designed as a local-first desktop application. Browser integration uses a native messaging host. Downloads and local application data should be treated as untrusted input.

Do not include credentials, browser cookies, private download URLs, or personal information in bug reports.
