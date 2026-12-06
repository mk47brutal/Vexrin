# Vexrin licensing

Vexrin uses an offline license model: no account, no server, no telemetry.

## Trial

A fresh installation gets a **49-day trial**. Opening the app on consecutive days earns bonus days (3 days in a row: +1, 7: +2, 14: +3, 21: +5, 30: +7, 45: +10).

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

### Machine-bound keys (optional)

Every installation has a **Computer ID** (shown in the License window, for example `3F9A-12BC-77D0-A41E`). A key issued with `--machine-id` only works on that computer, so it cannot be passed around. Keys without a machine ID work on any computer, exactly as before. A rebuilt or replaced PC gets a new ID and needs a new key.

### Revoking a key

Offline apps cannot be told about a revocation at run time. Add the key's `keyId` to `RevokedKeyIds` in `LicenseService` and ship a release; that build refuses the key.

## Issuing keys

`tools/Fetchly.LicenseIssuer` is an offline console tool.

1. `Fetchly.LicenseIssuer --init-keys` on a trusted machine. Keep `fetchly-license-private.pem` offline and backed up; embed the generated public key in `LicenseService`.
2. 30-day key: `--customer "Customer Name" --days 30`
3. Perpetual key: `--days 0`
4. Machine-bound key: add `--machine-id 3F9A-12BC-77D0-A41E`
5. Check any key: `--verify KEY` (uses `fetchly-license-public.pem`) prints the signature result and the payload.

By default the issuer writes product `Fetchly`, so keys also work on builds from before the rename; use `--product Vexrin` once all customers are on 0.9 or later.

Do not ship or commit the private PEM.

## Enforcement

The license gate is in `DownloadManagerService.AddAsync`, so UI, tray, and browser/native-host download paths share one enforcement point. Native IPC returns `license_required` when a browser download is blocked, and the extension shows a readable message. Downloads that were already added can still be resumed after the license has lapsed.

The desktop app has a License button and opens the activation window automatically when it starts locked.
