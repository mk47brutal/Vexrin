using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using DownloadManager.Core;

namespace DownloadManager.Tests;

[SupportedOSPlatform("windows")]
public class LicenseServiceTests : IDisposable
{
    // TryActivate checks keys against the real clock, so the scenarios are anchored to it.
    private static readonly DateTimeOffset T0 = DateTimeOffset.UtcNow;
    private const string ThisPc = "AAAA-BBBB-CCCC-DDDD";

    private sealed class MemoryTrialStore : ITrialStore
    {
        public byte[]? Data;
        public byte[]? Read() => Data;
        public void Write(byte[] plain) => Data = plain.ToArray();
    }

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vexrin-license-tests", Guid.NewGuid().ToString("N"));
    private readonly RSA _rsa = RSA.Create(2048);
    private readonly MemoryTrialStore[] _stores = { new(), new(), new() };

    public void Dispose()
    {
        _rsa.Dispose();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private LicenseService NewService(DateTimeOffset? releaseDate = null) =>
        new(_dir, _stores, ThisPc, _rsa.ExportSubjectPublicKeyInfoPem(), releaseDate ?? T0);

    private string Issue(DateTimeOffset? expires, string product = "Vexrin", string? machineId = null, DateTimeOffset? issued = null, DateTimeOffset? updatesUntil = null)
    {
        var payload = new LicensePayload(product, "Test Customer", issued ?? T0.AddDays(-1), expires, Guid.NewGuid().ToString("N"), machineId, updatesUntil);
        var json = JsonSerializer.SerializeToUtf8Bytes(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var signature = _rsa.SignData(json, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        return $"FCL1.{B64(json)}.{B64(signature)}";
    }

    private static string B64(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    // ---- keys -----------------------------------------------------------------------------------------

    [Fact]
    public void InvalidKey_IsRejected()
    {
        var service = NewService();
        Assert.False(service.TryActivate("FCL1.invalid.invalid", out var message));
        Assert.Contains("signature", message);
        Assert.False(service.Evaluate(T0).IsLicensed);
    }

    [Fact]
    public void ValidKey_Activates_AndPerpetualKeyHasNoExpiry()
    {
        var service = NewService();
        Assert.True(service.TryActivate(Issue(null), out _));
        var state = service.Evaluate(T0);
        Assert.True(state.IsLicensed);
        Assert.True(state.LicenseExpiresAt is null);
        Assert.Equal("Licensed", state.Message);
    }

    [Fact]
    public void PastedKeys_WithLineBreaksQuotesAndLabels_AreAccepted()
    {
        var key = Issue(null);
        var wrapped = "License key:\r\n\"" + string.Join("\r\n", Enumerable.Range(0, (key.Length + 39) / 40).Select(i => key.Substring(i * 40, Math.Min(40, key.Length - i * 40)))) + "\"\r\n";
        Assert.Equal(key, LicenseService.NormalizeKey(wrapped));
        Assert.True(NewService().TryActivate(wrapped, out _));
    }

    [Fact]
    public void TamperedPayload_IsRejected()
    {
        var parts = Issue(T0.AddDays(5)).Split('.');
        var forged = JsonSerializer.SerializeToUtf8Bytes(
            new LicensePayload("Vexrin", "Mallory", T0.AddDays(-1), null, "forged"), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.False(NewService().TryActivate($"{parts[0]}.{B64(forged)}.{parts[2]}", out var message));
        Assert.Contains("signature", message);
    }

    [Fact]
    public void KeyFromAnotherSigner_IsRejected()
    {
        using var other = RSA.Create(2048);
        var json = JsonSerializer.SerializeToUtf8Bytes(
            new LicensePayload("Vexrin", "X", T0.AddDays(-1), null, "k1"), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var key = $"FCL1.{B64(json)}.{B64(other.SignData(json, HashAlgorithmName.SHA256, RSASignaturePadding.Pss))}";
        Assert.False(NewService().TryActivate(key, out _));
    }

    [Fact]
    public void LegacyFetchlyKeys_Work_ButOtherProductsDoNot()
    {
        Assert.True(NewService().TryActivate(Issue(null, product: "Fetchly"), out _));
        Assert.False(NewService().TryActivate(Issue(null, product: "SomethingElse"), out var message));
        Assert.Contains("not a Vexrin license", message);
    }

    [Fact]
    public void MachineBoundKey_WorksOnlyOnThatComputer()
    {
        Assert.True(NewService().TryActivate(Issue(null, machineId: "aaaa bbbb-cccc dddd"), out _));

        Assert.False(NewService().TryActivate(Issue(null, machineId: "1111-2222-3333-4444"), out var message));
        Assert.Contains("different computer", message);
        Assert.Contains(ThisPc, message);
    }

    [Fact]
    public void ExpiredKey_SaysWhenItExpired()
    {
        var service = NewService();
        Assert.False(service.TryActivate(Issue(T0.AddDays(-2), issued: T0.AddDays(-30)), out var message));
        Assert.Contains($"expired on {T0.AddDays(-2):yyyy-MM-dd}", message);
    }

    [Fact]
    public void ExpiringKey_WarnsInTheLastTwoWeeks()
    {
        var service = NewService();
        Assert.True(service.TryActivate(Issue(T0.AddDays(10)), out _));
        var state = service.Evaluate(T0);
        Assert.Equal(10, state.DaysRemaining);
        Assert.Contains("10 days left", state.Message);
    }

    [Fact]
    public void ExpiredInstalledLicense_ExplainsWhy_AndRollingTheClockBackDoesNotRevive()
    {
        var service = NewService();
        Assert.True(service.TryActivate(Issue(T0.AddDays(10)), out _));
        Assert.True(service.Evaluate(T0.AddDays(9)).IsLicensed);

        var after = service.Evaluate(T0.AddDays(11));
        Assert.False(after.IsLicensed);
        Assert.Contains("expired on", after.Notice);

        var rolledBack = service.Evaluate(T0.AddDays(5));
        Assert.False(rolledBack.IsLicensed);
        Assert.False(rolledBack.CanDownload);
    }

    // ---- trial ----------------------------------------------------------------------------------------

    [Fact]
    public void FreshInstall_GetsTheFullTrial()
    {
        var state = NewService().Evaluate(T0);
        Assert.True(state.IsTrial);
        Assert.True(state.CanDownload);
        Assert.Equal(LicenseService.TrialDays, state.DaysRemaining);
    }

    [Fact]
    public void Trial_EndsAfterTheTrialPeriod()
    {
        var service = NewService();
        service.Evaluate(T0);
        var state = service.Evaluate(T0.AddDays(LicenseService.TrialDays + 1));
        Assert.False(state.CanDownload);
        Assert.Contains("trial has ended", state.Message);
    }

    [Fact]
    public void DeletingOneTrialCopy_DoesNotRestartTheTrial()
    {
        NewService().Evaluate(T0);

        _stores[0].Data = null;          // trial.dat deleted
        var restored = NewService().Evaluate(T0.AddDays(10));
        Assert.Equal(LicenseService.TrialDays - 10, restored.DaysRemaining);

        _stores[1].Data = null;          // registry copy too
        _stores[0].Data = null;
        var again = NewService().Evaluate(T0.AddDays(20));
        Assert.Equal(LicenseService.TrialDays - 20, again.DaysRemaining);
    }

    [Fact]
    public void CorruptTrialCopy_IsIgnored_AndHealedFromTheOthers()
    {
        NewService().Evaluate(T0);
        _stores[0].Data = new byte[] { 1, 2, 3 };
        Assert.Equal(LicenseService.TrialDays - 3, NewService().Evaluate(T0.AddDays(3)).DaysRemaining);
        Assert.True(_stores[0].Data!.Length > 3);
    }

    [Fact]
    public void AllCopiesGone_StartsAFreshTrial()
    {
        NewService().Evaluate(T0);
        foreach (var store in _stores) store.Data = null;
        Assert.Equal(LicenseService.TrialDays, NewService().Evaluate(T0.AddDays(30)).DaysRemaining);
    }

    [Fact]
    public void ClockRollback_IsDetected_EvenWithinTheSameDay()
    {
        var service = NewService();
        Assert.True(service.Evaluate(T0).IsTrial);
        service.Evaluate(T0.AddHours(3));                    // seen at 15:00 (written: more than 2 minutes later)

        var rolledBack = service.Evaluate(T0.AddHours(1));   // clock set back two hours
        Assert.False(rolledBack.CanDownload);
        Assert.Contains("clock", rolledBack.Message);
        Assert.True(service.Evaluate(T0.AddHours(3)).CanDownload);   // correcting the clock unlocks again
    }

    [Fact]
    public void SmallClockAdjustments_AreTolerated()
    {
        var service = NewService();
        service.Evaluate(T0.AddMinutes(30));
        Assert.True(service.Evaluate(T0.AddMinutes(27)).CanDownload);
    }

    [Fact]
    public void ClockRollback_DoesNotLockALicensedUser()
    {
        var service = NewService();
        Assert.True(service.TryActivate(Issue(null), out _));
        service.Evaluate(T0.AddDays(2));
        Assert.True(service.Evaluate(T0).IsLicensed);
    }

    [Fact]
    public void DailyStreak_ExtendsTheTrial()
    {
        var service = NewService();
        for (var day = 0; day < 3; day++) service.Evaluate(T0.AddDays(day));
        var state = service.Evaluate(T0.AddDays(2));
        Assert.Equal(3, state.TrialStreak);
        Assert.Equal(1, state.TrialBonusDays);
    }

    // ---- 1.5.0: 40-day trial, grandfathered legacy trials, IDM-style updates window -----------------------

    [Fact]
    public void NewInstallations_GetFortyDays()
    {
        Assert.Equal(40, LicenseService.TrialDays);
        var service = NewService();
        Assert.Equal(40, service.Evaluate(T0).DaysRemaining);
        Assert.False(service.Evaluate(T0.AddDays(41)).CanDownload);
    }

    [Fact]
    public void TrialsStartedBefore09_KeepTheir49Days()
    {
        // A record exactly as 0.8 wrote it: no trial length field.
        var legacy = new LegacyRecord(Guid.NewGuid(), T0.AddDays(-30), T0.AddDays(-1), 1, T0.ToLocalTime().Date.AddDays(-1), 0, 0);
        var plain = JsonSerializer.SerializeToUtf8Bytes(legacy, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        foreach (var store in _stores) store.Data = plain;

        var state = NewService().Evaluate(T0);
        Assert.True(state.IsTrial);
        Assert.Equal(49 - 30, state.DaysRemaining);           // 49 days from the original start, not 40
        Assert.False(NewService().Evaluate(T0.AddDays(20)).CanDownload);
    }

    private sealed record LegacyRecord(Guid InstallId, DateTimeOffset FirstSeenAt, DateTimeOffset LastSeenAt,
        int CurrentStreak, DateTime LastStreakDate, int BonusDays, int LastRewardMilestone);

    [Fact]
    public void KeyWithinItsUpdatesWindow_WorksAndShowsTheDate()
    {
        var service = NewService(releaseDate: T0);
        Assert.True(service.TryActivate(Issue(null, updatesUntil: T0.AddYears(3)), out _));
        var state = service.Evaluate(T0);
        Assert.True(state.IsLicensed);
        Assert.Contains($"free updates until {T0.AddYears(3):yyyy-MM-dd}", state.Message);
    }

    [Fact]
    public void NewerBuildThanTheUpdatesWindow_NeedsANewKey_ButOlderBuildsStillWork()
    {
        var key = Issue(null, updatesUntil: T0.AddYears(3));

        Assert.True(NewService(releaseDate: T0.AddYears(3).AddDays(-1)).TryActivate(key, out _));

        var newer = NewService(releaseDate: T0.AddYears(3).AddDays(1));
        Assert.False(newer.TryActivate(key, out var message));
        Assert.Contains("free updates until", message);
        Assert.Contains("Install an older version or renew", message);
    }

    [Fact]
    public void KeysWithoutAnUpdatesDate_WorkOnEveryBuild()
    {
        var service = NewService(releaseDate: T0.AddYears(20));
        Assert.True(service.TryActivate(Issue(null), out _));
    }

    [Fact]
    public void Current_IsCached_ButActivationShowsImmediately()
    {
        var service = NewService();
        var first = service.Current;
        Assert.True(first.IsTrial);
        Assert.True(ReferenceEquals(first, service.Current));      // cached: no second evaluation

        Assert.True(service.TryActivate(Issue(null), out _));
        Assert.True(service.Current.IsLicensed);                    // not stale after activating
    }
}
