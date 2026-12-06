using System.Text.Json.Serialization;

namespace DownloadManager.Core;

public sealed record LicensePayload(
    [property: JsonPropertyName("product")] string Product,
    [property: JsonPropertyName("customer")] string Customer,
    [property: JsonPropertyName("issuedAt")] DateTimeOffset IssuedAt,
    [property: JsonPropertyName("expiresAt")] DateTimeOffset? ExpiresAt,
    [property: JsonPropertyName("keyId")] string KeyId,
    // Optional: when present the key only works on the computer with this ID (see LicenseService.MachineId).
    [property: JsonPropertyName("machineId")] string? MachineId = null,
    // Optional: the key only works on builds released on or before this date (free-updates window, like IDM's 3 years).
    [property: JsonPropertyName("updatesUntil")] DateTimeOffset? UpdatesUntil = null);

public sealed record LicenseState(
    bool IsLicensed,
    bool IsTrial,
    bool CanDownload,
    DateTimeOffset? TrialEndsAt,
    DateTimeOffset? LicenseExpiresAt,
    string Customer,
    string Message)
{
    public int TrialStreak { get; init; }
    public int TrialBonusDays { get; init; }
    public int NextTrialRewardDays { get; init; }

    /// <summary>Whole days left in the trial or on a time-limited license; null for perpetual licenses and locked states.</summary>
    public int? DaysRemaining { get; init; }

    /// <summary>Why a saved license key is not being used (expired, wrong computer, revoked...). Empty when there is nothing to say.</summary>
    public string Notice { get; init; } = "";

    /// <summary>End of the free-updates window of a license, when it has one.</summary>
    public DateTimeOffset? UpdatesUntil { get; init; }

    private static int WholeDaysLeft(DateTimeOffset end, DateTimeOffset now) => Math.Max(0, (int)Math.Ceiling((end - now).TotalDays));

    public static LicenseState Trial(DateTimeOffset endsAt, DateTimeOffset? now = null)
    {
        var days = WholeDaysLeft(endsAt, now ?? DateTimeOffset.UtcNow);
        return new(false, true, true, endsAt, null, "", $"Trial · {days} {(days == 1 ? "day" : "days")} remaining") { DaysRemaining = days };
    }

    public static LicenseState Licensed(string customer, DateTimeOffset? expiresAt, DateTimeOffset? now = null, DateTimeOffset? updatesUntil = null)
    {
        var updates = updatesUntil is null ? "" : $" · free updates until {updatesUntil:yyyy-MM-dd}";
        if (expiresAt is null) return new(true, false, true, null, null, customer, "Licensed" + updates) { UpdatesUntil = updatesUntil };
        var days = WholeDaysLeft(expiresAt.Value, now ?? DateTimeOffset.UtcNow);
        var message = days <= 14
            ? $"Licensed · expires {expiresAt:yyyy-MM-dd} ({days} {(days == 1 ? "day" : "days")} left)"
            : $"Licensed · expires {expiresAt:yyyy-MM-dd}";
        return new(true, false, true, null, expiresAt, customer, message + updates) { DaysRemaining = days, UpdatesUntil = updatesUntil };
    }

    public static LicenseState Locked(string message) =>
        new(false, false, false, null, null, "", message);
}

public sealed class LicenseRequiredException : InvalidOperationException
{
    public LicenseRequiredException(string message) : base(message) { }
}
