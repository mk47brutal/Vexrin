# Vexrin licensing

Vexrin uses an offline license model: no account, no server, no telemetry.

## Trial

A fresh installation gets a **40-day trial** (fully functional, like IDM). Installations that started their trial before 1.5.0 keep the 49 days they were promised. Opening the app on consecutive days (the check-in system) earns bonus days (3 days in a row: +1, 7: +2, 14: +3, 21: +5, 30: +7, 45: +10).

The trial record is a small DPAPI-protected record that is kept in three places:

- `trial.dat` in the app data folder (unchanged format, so existing installations continue their trial)
- a DPAPI-protected value under `HKCU\Software\Vexrin\Licensing`
- `%ProgramData%\Vexrin\license-state.dat` (machine-scoped, so a new Windows account does not start a new trial)

When the app starts it reads all copies and trusts the **oldest start date** and the **latest "last seen" time** it finds, then repairs the missing or damaged copies. Deleting `trial.dat`, or one of the other copies, does not restart the trial.

Expiry (of the trial and of time-limited licenses) is judged against the latest time the installation has ever seen. Setting the Windows clock back therefore does not extend a trial or revive an expired license; the app locks until the clock is correct or a valid key is entered. A licensed user is never locked because of the clock. Small adjustments (up to 5 minutes) are tolerated.

**Limits.** An offline check cannot stop a determined local administrator who removes all copies, edits the registry and the clock, or patches the program. The goal is to make casual resets and sharing impractical, not to be unbreakable.

## License keys

Keys are signed with RSA-PSS/SHA-256 and look like `FCL1.<payload>.<signature>`. The app contains only the public verification key; the private signing key stays offline and must never be committed to Git.

- The signature is verified **before** the payload is read.
- Pasted keys may contain line breaks, spaces, quotes or a leading label such as "License key:"; they are cleaned up automatically.
- Keys issued for product `Fetchly` (before the rename) and `Vexrin` are accepted.
- Error messages say what is wrong: invalid signature, expired on a given date, issued for a different computer, revoked.
- A license expiring within 14 days shows the number of days left.

### License types and free updates

| Type | Issue with | Behaviour |
|---|---|---|
| Lifetime | `--days 0` | Never expires. By default includes **3 years of free updates** (`--updates-years`). |
| 1-year | `--days 365` | Stops working after a year. |
| Lifetime, updates forever | `--days 0 --updates-years 0` | Works on every build. |

A key with an "updates until" date works on every build **released on or before that date**. A newer build refuses it with a message that names the date, and the customer can keep using the older build or buy a renewal. The build's release date is `<ReleaseDate>` in `Directory.Build.props`; **update it on every release** (`scripts/validate-release.mjs` checks that it exists). Keys without an updates date keep working on all builds, and older Vexrin versions ignore the field.

### Machine-bound keys (optional)

Every installation has a **Computer ID** (shown in the License window, for example `3F9A-12BC-77D0-A41E`). A key issued with `--machine-id` only works on that computer, so it cannot be passed around. Keys without a machine ID work on any computer, exactly as before. A rebuilt or replaced PC gets a new ID and needs a new key.

### Revoking a key

Offline apps cannot be told about a revocation at run time. Add the key's `keyId` to `RevokedKeyIds` in `LicenseService` and ship a release; that build refuses the key.

## Issuing keys

### License Generator (window)

`tools/Vexrin.LicenseGenerator` is a small Windows app for issuing keys. Build it once with
`scripts\build-license-generator.ps1` (creates `artifacts\tools\Vexrin.LicenseGenerator.exe`), or run it with
`dotnet run --project tools\Vexrin.LicenseGenerator`.

1. **Private key:** choose `fetchly-license-private.pem`. The window remembers it and shows whether it matches the key
   built into Vexrin (same fingerprint). Keys made with a key that does not match are refused and not saved.
2. **Customer:** name or e-mail (shown in the customer's License window).
3. **License:** lifetime, 1 year, 30 days or a custom number of days.
4. **Free updates:** 3 years (default for lifetime keys), 1 year, forever or custom.
5. **Computer ID** (optional): locks the key to one PC.
6. **Generate key:** the key is checked against Vexrin's built-in key, copied to the clipboard and logged in
   `issued-licenses.csv` next to the private key. The log keeps each key's ID, which is what you need to revoke it.

### Command line

`tools/Fetchly.LicenseIssuer` makes the same keys (both use `LicenseFactory.cs`).

1. `--init-keys` creates a **new** key pair. Keep `fetchly-license-private.pem` offline and backed up; put the new
   public key into `LicenseService.PublicKeyPem` and release. Keys made with the old pair stop working in that release.
2. Lifetime key with 3 years of updates: `--customer "Name" --days 0` (`--updates-years N` to change, `0` = forever)
3. One-year key: `--customer "Name" --days 365`
4. Locked to one PC: add `--machine-id 3F9A-12BC-77D0-A41E`
5. Check any key: `--verify KEY` (uses `fetchly-license-public.pem`)

Keys are issued for product `Vexrin`; the app also accepts older keys issued as `Fetchly`.

Do not ship or commit the private PEM, the generator's issue log, or the generator itself to customers.

## Enforcement

The license gate is in `DownloadManagerService.AddAsync`, so UI, tray, and browser/native-host download paths share one enforcement point. Native IPC returns `license_required` when a browser download is blocked, and the extension shows a readable message. Downloads that were already added can still be resumed after the license has lapsed.

The desktop app has a License button and opens the activation window automatically when it starts locked.
