using System.Globalization;
using System.Reflection;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace DownloadManager.Core;

/// <summary>
/// Offline licensing: signed keys (RSA-PSS) and a local trial. No account, no server, no telemetry.
/// The trial record is kept in several places and the clock is checked against the latest time ever seen; both make
/// casual resets harder, but an offline check can never stop a determined local administrator (see docs/LICENSING.md).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class LicenseService
{
    /// <summary>Trial length for new installations (days, before check-in bonus days).</summary>
    public const int TrialDays = 40;

    /// <summary>Installations that started their trial before 1.5.0 keep the 49 days they were promised.</summary>
    public const int LegacyTrialDays = 49;

    private static readonly (int Day, int Bonus)[] StreakRewards = { (3, 1), (7, 2), (14, 3), (21, 5), (30, 7), (45, 10) };

    // Keys issued while the product was called Fetchly stay valid.
    private static readonly string[] AcceptedProducts = { "Vexrin", "Fetchly" };
    private const string LicensePrefix = "FCL1";

    private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SeenWriteInterval = TimeSpan.FromMinutes(2);

    /// <summary>Key IDs that must stop working (refunds, leaked keys). Offline apps learn about them from a new release.</summary>
    private static readonly HashSet<string> RevokedKeyIds = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The verification key built into this version (public by nature; the license generator checks its private key against it).</summary>
    public const string PublicKeyPem = """
-----BEGIN PUBLIC KEY-----
MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEAqghrPzHsv73LN2izmrOA
LJZ2ZSO1mLICDSN1ViDeU8bCBHNnfPyR4Wi3bpdLKobQG3/ks1ITWtZon9/JnZq4
7UlpHZYOcHGLfF80IgUQnmc4U69ZPGmocQc2MgDBd2FvUIVFfMcs/sa3MLAWuUgK
CqguDtQoNJHJCe/5cTiEHGQAYYGYvemQST6+YHgffNPEVPR1iSrbMJTrgfajJeRb
lbs+PyABbnTRnLA/LhMwv0FAnltkRCGKmKNY+DHRqyXzOdOvtNxYxoRyrr4P5Vfq
Wrt8aoz7F7PyGcT+UyQb7P3BMzXTLoQYc0E8meCE4VocXUrZCqBVDUBMUsEIjceR
YwIDAQAB
-----END PUBLIC KEY-----
""";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly object _gate = new();
    private readonly string _licensePath;
    private readonly IReadOnlyList<ITrialStore> _stores;
    private readonly string _publicKeyPem;
    private readonly Lazy<string> _machineId;
    private readonly DateTimeOffset? _releaseDate;
    private bool _healed;

    public LicenseService(string dataDirectory) : this(dataDirectory, null, null, null, null) { }

    /// <param name="stores">Where the trial record lives; the default is the data folder, HKCU and ProgramData.</param>
    /// <param name="machineId">Overrides the computer ID (tests).</param>
    /// <param name="publicKeyPem">Overrides the embedded verification key (tests).</param>
    /// <param name="releaseDate">Overrides this build's release date (tests); default: the ReleaseDate in Directory.Build.props.</param>
    public LicenseService(string dataDirectory, IReadOnlyList<ITrialStore>? stores, string? machineId, string? publicKeyPem, DateTimeOffset? releaseDate = null)
    {
        _releaseDate = releaseDate ?? ReadReleaseDate();
        var directory = Path.GetFullPath(dataDirectory);
        Directory.CreateDirectory(directory);
        _licensePath = Path.Combine(directory, "license.key");
        _publicKeyPem = publicKeyPem ?? PublicKeyPem;
        _machineId = new Lazy<string>(() => machineId ?? ComputeMachineId());
        _stores = stores ?? new ITrialStore[]
        {
            // trial.dat keeps its old format and location, so existing installations continue their trial.
            new DpapiFileTrialStore(Path.Combine(directory, "trial.dat")),
            new RegistryTrialStore(),
            // Shared across Windows accounts: a new user account does not start a new trial.
            new DpapiFileTrialStore(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Vexrin", "license-state.dat"),
                DataProtectionScope.LocalMachine),
        };
    }

    public string LicensePath => _licensePath;

    /// <summary>
    /// Identifies this computer for machine-bound licenses (e.g. "3F9A-12BC-77D0-A41E"). Customers send it to the
    /// vendor, who issues a key with --machine-id; that key then works on this computer only.
    /// </summary>
    public string MachineId => _machineId.Value;

    /// <summary>
    /// The state now. Cached for a few seconds: it is asked for on every add, status poll and UI refresh, and each
    /// evaluation reads three trial copies and verifies the key signature. Activating a key refreshes it at once.
    /// </summary>
    public LicenseState Current
    {
        get
        {
            lock (_gate)
            {
                var now = DateTimeOffset.UtcNow;
                if (_cached is not null && now >= _cachedAt && now - _cachedAt < CacheFor) return _cached;
                _cached = Evaluate(now);
                _cachedAt = now;
                return _cached;
            }
        }
    }

    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(5);
    private LicenseState? _cached;
    private DateTimeOffset _cachedAt;

    public LicenseState Evaluate(DateTimeOffset now)
    {
        lock (_gate)
        {
            var record = LoadRecord(now);

            // Expiry is judged against the latest time this installation has ever seen, so rolling the clock back
            // revives neither an expired license nor an expired trial.
            var clockWentBack = record.LastSeenAt - now > ClockTolerance;
            var effectiveNow = clockWentBack ? record.LastSeenAt : now;

            var licensed = ReadInstalledLicense(effectiveNow, out var licenseProblem);
            if (licensed is not null)
            {
                if (!clockWentBack) Advance(record, now);
                return licensed;
            }

            var notice = licenseProblem ?? "";
            if (clockWentBack)
            {
                return LicenseState.Locked("The system clock is set earlier than a time this app has already seen. Set the correct Windows date/time or enter a license key.")
                    with { Notice = notice };
            }

            record = Advance(record, now);
            var trialLength = record.TrialLength ?? LegacyTrialDays;
            var ends = record.FirstSeenAt.AddDays(trialLength + record.BonusDays);
            if (now <= ends)
            {
                return LicenseState.Trial(ends, now) with
                {
                    TrialStreak = record.CurrentStreak,
                    TrialBonusDays = record.BonusDays,
                    NextTrialRewardDays = StreakRewards.FirstOrDefault(r => r.Day > record.CurrentStreak).Bonus,
                    Notice = notice,
                };
            }

            var prefix = notice.Length > 0 ? notice + " " : "";
            return LicenseState.Locked($"{prefix}Your {trialLength}-day trial has ended. Enter a license key to continue downloading.")
                with { Notice = notice };
        }
    }

    public void EnsureCanDownload()
    {
        var state = Current;
        if (!state.CanDownload) throw new LicenseRequiredException(state.Message);
    }

    public bool TryActivate(string licenseText, out string message)
    {
        lock (_gate)
        {
            try
            {
                if (!TryParseAndVerify(licenseText, DateTimeOffset.UtcNow, out var payload, out var error))
                {
                    message = error;
                    return false;
                }

                var temp = _licensePath + ".tmp";
                File.WriteAllText(temp, NormalizeKey(licenseText) + Environment.NewLine, new UTF8Encoding(false));
                File.Move(temp, _licensePath, true);
                _cached = null;
                message = payload!.ExpiresAt is null ? "License activated." : $"License activated until {payload.ExpiresAt:yyyy-MM-dd}.";
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                message = "Could not save the license: " + ex.Message;
                return false;
            }
        }
    }

    public LicenseState EvaluateForLicenseText(string text, DateTimeOffset now) =>
        TryParseAndVerify(text, now, out var payload, out var error) && payload is not null
            ? LicenseState.Licensed(payload.Customer, payload.ExpiresAt, now, payload.UpdatesUntil)
            : LicenseState.Locked(error);

    private LicenseState? ReadInstalledLicense(DateTimeOffset now, out string? problem)
    {
        problem = null;
        if (!File.Exists(_licensePath)) return null;
        try
        {
            var text = File.ReadAllText(_licensePath);
            if (TryParseAndVerify(text, now, out var payload, out var error))
                return LicenseState.Licensed(payload!.Customer, payload.ExpiresAt, now, payload.UpdatesUntil);
            problem = error;
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = "The saved license file could not be read.";
            return null;
        }
    }

    private bool TryParseAndVerify(string? text, DateTimeOffset now, out LicensePayload? payload, out string error)
    {
        payload = null;
        error = "Invalid license key.";
        var parts = NormalizeKey(text).Split('.');
        if (parts.Length != 3 || !string.Equals(parts[0], LicensePrefix, StringComparison.Ordinal)) return false;

        try
        {
            var payloadBytes = Base64UrlDecode(parts[1]);
            var signature = Base64UrlDecode(parts[2]);

            // Verify the signature before looking at anything inside the payload.
            using var rsa = RSA.Create();
            rsa.ImportFromPem(_publicKeyPem);
            if (!rsa.VerifyData(payloadBytes, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
            {
                error = "The license signature is invalid.";
                return false;
            }

            var parsed = JsonSerializer.Deserialize<LicensePayload>(payloadBytes, JsonOptions);
            if (parsed is null || string.IsNullOrWhiteSpace(parsed.Customer) || string.IsNullOrWhiteSpace(parsed.KeyId))
            {
                error = "The license is incomplete.";
                return false;
            }

            if (!AcceptedProducts.Contains(parsed.Product, StringComparer.Ordinal))
            {
                error = "This key is not a Vexrin license.";
                return false;
            }

            if (RevokedKeyIds.Contains(parsed.KeyId))
            {
                error = "This license has been revoked. Contact the seller for a new key.";
                return false;
            }

            if (!string.IsNullOrWhiteSpace(parsed.MachineId) && NormalizeId(parsed.MachineId) != NormalizeId(MachineId))
            {
                error = $"This license was issued for a different computer. This computer's ID is {MachineId}.";
                return false;
            }

            if (parsed.IssuedAt > now.AddMinutes(10))
            {
                error = "The license was issued in the future. Check the Windows date and time.";
                return false;
            }

            if (parsed.ExpiresAt is not null && now > parsed.ExpiresAt.Value)
            {
                error = $"This license expired on {parsed.ExpiresAt:yyyy-MM-dd}.";
                return false;
            }

            if (parsed.UpdatesUntil is { } updatesUntil && _releaseDate is { } released && released > updatesUntil)
            {
                error = $"This license includes free updates until {updatesUntil:yyyy-MM-dd}, but this version of Vexrin was released on {released:yyyy-MM-dd}. " +
                        "Install an older version or renew your updates.";
                return false;
            }

            payload = parsed;
            return true;
        }
        catch (FormatException)
        {
            error = "The license key is malformed.";
            return false;
        }
        catch (JsonException)
        {
            error = "The license payload is malformed.";
            return false;
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            error = "The license could not be verified.";
            return false;
        }
    }

    /// <summary>
    /// Makes pasted keys forgiving: removes line breaks, spaces and invisible characters that mail clients add, and
    /// finds the key inside text such as 'License key: FCL1.…' or a quoted string.
    /// </summary>
    public static string NormalizeKey(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var compact = new string(text.Where(c => !char.IsWhiteSpace(c) && !char.IsControl(c)
            && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format).ToArray());
        var start = compact.IndexOf(LicensePrefix + ".", StringComparison.Ordinal);
        if (start < 0) return compact;
        var end = start;
        while (end < compact.Length && (char.IsAsciiLetterOrDigit(compact[end]) || compact[end] is '.' or '-' or '_')) end++;
        return compact[start..end];
    }

    private static DateTimeOffset? ReadReleaseDate()
    {
        var text = typeof(LicenseService).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "ReleaseDate")?.Value;
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date)
            ? date
            : null;
    }

    private static string NormalizeId(string id) =>
        new string(id.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

    private static string ComputeMachineId()
    {
        string? guid = null;
        try { guid = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Cryptography", "MachineGuid", null) as string; }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException or PlatformNotSupportedException) { }

        guid = string.IsNullOrWhiteSpace(guid) ? Environment.MachineName : guid.Trim();
        var hex = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("Vexrin|machine|" + guid.ToLowerInvariant())), 0, 8);
        return $"{hex[..4]}-{hex[4..8]}-{hex[8..12]}-{hex[12..]}";
    }

    // ---- trial record -------------------------------------------------------------------------------------

    private TrialRecord LoadRecord(DateTimeOffset now)
    {
        var found = new List<TrialRecord>();
        foreach (var store in _stores)
        {
            var record = Decode(store.Read());
            if (record is not null) found.Add(record);
        }

        if (found.Count == 0)
        {
            var fresh = new TrialRecord(Guid.NewGuid(), now, now, 1, now.ToLocalTime().Date, 0, 0, TrialDays);
            WriteAll(fresh);
            _healed = true;
            return fresh;
        }

        // Oldest start, latest sighting, most generous progress: deleting or rolling back one copy changes nothing.
        var latest = found.OrderByDescending(r => r.LastSeenAt).First();
        var earliest = found.OrderBy(r => r.FirstSeenAt).First();
        var merged = latest with
        {
            InstallId = earliest.InstallId,
            FirstSeenAt = earliest.FirstSeenAt,
            TrialLength = earliest.TrialLength,
            BonusDays = found.Max(r => r.BonusDays),
            LastRewardMilestone = found.Max(r => r.LastRewardMilestone),
        };

        if (!_healed || found.Any(r => r != merged))
        {
            WriteAll(merged);
            _healed = true;
        }

        return merged;
    }

    private TrialRecord Advance(TrialRecord record, DateTimeOffset now)
    {
        var updated = record;
        var changed = false;
        var today = now.ToLocalTime().Date;

        if (record.LastStreakDate != today)
        {
            var streak = record.LastStreakDate == today.AddDays(-1) ? record.CurrentStreak + 1 : 1;
            var bonus = record.BonusDays;
            var lastReward = record.LastRewardMilestone;
            foreach (var reward in StreakRewards)
            {
                if (streak >= reward.Day && lastReward < reward.Day)
                {
                    bonus += reward.Bonus;
                    lastReward = reward.Day;
                }
            }

            updated = record with { CurrentStreak = streak, LastStreakDate = today, BonusDays = bonus, LastRewardMilestone = lastReward };
            changed = true;
        }

        // Remember the latest time seen (not on every call: three stores per evaluation would be wasteful).
        if (changed || now - updated.LastSeenAt >= SeenWriteInterval)
        {
            if (now > updated.LastSeenAt) updated = updated with { LastSeenAt = now };
            changed = true;
        }

        if (changed) WriteAll(updated);
        return updated;
    }

    private void WriteAll(TrialRecord record)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(record, JsonOptions);
        foreach (var store in _stores) store.Write(plain);
    }

    private static TrialRecord? Decode(byte[]? plain)
    {
        if (plain is null) return null;
        try
        {
            var record = JsonSerializer.Deserialize<TrialRecord>(plain, JsonOptions);
            return record is not null && record.FirstSeenAt <= record.LastSeenAt ? record : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static byte[] Base64UrlDecode(string text) =>
        Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/') + new string('=', (4 - text.Length % 4) % 4));

    private sealed record TrialRecord(
        Guid InstallId,
        DateTimeOffset FirstSeenAt,
        DateTimeOffset LastSeenAt,
        int CurrentStreak = 0,
        DateTime? LastStreakDate = null,
        int BonusDays = 0,
        int LastRewardMilestone = 0,
        int? TrialLength = null);   // null = record written before 1.5.0, which had a 49-day trial
}
