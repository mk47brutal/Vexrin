using System.Runtime.Versioning;
using DownloadManager.Core;
using Vexrin.Licensing;

namespace DownloadManager.Tests;

/// <summary>Keys from the License Generator / issuer are accepted by the app's real license check.</summary>
[SupportedOSPlatform("windows")]
public class LicenseFactoryTests : IDisposable
{
    private sealed class MemoryStore : ITrialStore
    {
        private byte[]? _data;
        public byte[]? Read() => _data;
        public void Write(byte[] plain) => _data = plain;
    }

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vexrin-licfactory", Guid.NewGuid().ToString("N"));
    private readonly (string PrivatePem, string PublicPem) _pair = LicenseFactory.CreateKeyPair();

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private LicenseService App(string machineId = "AAAA-BBBB-CCCC-DDDD", DateTimeOffset? released = null) =>
        new(_dir, [new MemoryStore(), new MemoryStore(), new MemoryStore()], machineId, _pair.PublicPem, released ?? DateTimeOffset.UtcNow);

    [Fact]
    public void Lifetime_key_activates_in_the_app_with_three_years_of_updates()
    {
        var issued = LicenseFactory.Issue(new LicenseRequest("Ali", Days: 0, UpdatesYears: 3), _pair.PrivatePem);
        var app = App();
        Assert.True(app.TryActivate(issued.Key, out var message), message);
        var state = app.Current;
        Assert.True(state.IsLicensed);
        Assert.Equal("Ali", state.Customer);
        Assert.True(state.LicenseExpiresAt is null);
        Assert.Equal(issued.UpdatesUntil, state.UpdatesUntil);
        Assert.True(LicenseFactory.Verify(issued.Key, _pair.PublicPem, out var payload));
        Assert.Contains("\"product\":\"Vexrin\"", payload);
    }

    [Fact]
    public void Time_limited_and_machine_locked_keys_behave_like_the_app_expects()
    {
        var year = LicenseFactory.Issue(new LicenseRequest("Sara", 365, 0), _pair.PrivatePem);
        Assert.True(App().EvaluateForLicenseText(year.Key, DateTimeOffset.UtcNow.AddDays(364)).IsLicensed);
        Assert.False(App().EvaluateForLicenseText(year.Key, DateTimeOffset.UtcNow.AddDays(366)).IsLicensed);

        var locked = LicenseFactory.Issue(new LicenseRequest("Omar", 0, 0, "aaaa bbbb cccc dddd"), _pair.PrivatePem);
        Assert.Equal("AAAA-BBBB-CCCC-DDDD", locked.MachineId);
        Assert.True(App("AAAA-BBBB-CCCC-DDDD").TryActivate(locked.Key, out _));
        Assert.False(App("1111-2222-3333-4444").TryActivate(locked.Key, out var why));
        Assert.Contains("different computer", why);
    }

    [Fact]
    public void Keys_from_another_key_pair_and_bad_input_are_refused()
    {
        var other = LicenseFactory.CreateKeyPair();
        var foreign = LicenseFactory.Issue(new LicenseRequest("X", 0, 0), other.PrivatePem);
        Assert.False(App().TryActivate(foreign.Key, out _));
        Assert.False(LicenseFactory.Verify(foreign.Key, _pair.PublicPem, out _));
        Assert.NotEqual(LicenseFactory.Fingerprint(other.PublicPem), LicenseFactory.Fingerprint(_pair.PublicPem));
        Assert.Equal(LicenseFactory.Fingerprint(_pair.PublicPem), LicenseFactory.Fingerprint(LicenseFactory.PublicKeyFromPrivate(_pair.PrivatePem)));

        Assert.Throws<ArgumentException>(() => LicenseFactory.Issue(new LicenseRequest("  ", 0, 0), _pair.PrivatePem));
        Assert.Throws<ArgumentException>(() => LicenseFactory.Issue(new LicenseRequest("A", 0, 0, "123"), _pair.PrivatePem));
    }

    [Fact]
    public void Issue_log_line_keeps_the_key_id_and_quotes_commas()
    {
        var issued = LicenseFactory.Issue(new LicenseRequest("Smith, John", 30, 0, null, KeyId: "k-1"), _pair.PrivatePem,
            new DateTimeOffset(2026, 12, 8, 1, 0, 0, TimeSpan.Zero));
        Assert.Equal("2026-12-08 01:00,\"Smith, John\",2027-01-07,forever,any computer,k-1", LicenseFactory.CsvLine(issued));
    }

    [Fact]
    public void The_app_exposes_its_built_in_public_key_for_the_generator_check()
    {
        Assert.Contains("BEGIN PUBLIC KEY", LicenseService.PublicKeyPem);
        Assert.Equal(8, LicenseFactory.Fingerprint(LicenseService.PublicKeyPem).Length);
    }

    [Fact]
    public void Choosing_the_public_key_file_gives_a_clear_error_not_a_crash()
    {
        var ex = Assert.Throws<ArgumentException>(() => LicenseFactory.PublicKeyFromPrivate(_pair.PublicPem));
        Assert.Contains("public key", ex.Message);
        Assert.Throws<ArgumentException>(() => LicenseFactory.Issue(new LicenseRequest("A", 0, 0), _pair.PublicPem));
        Assert.Throws<ArgumentException>(() => LicenseFactory.PublicKeyFromPrivate("not a key"));
    }
}
