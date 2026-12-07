using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vexrin.Licensing;

/// <summary>What to put in a license key.</summary>
/// <param name="Days">0 = never expires.</param>
/// <param name="UpdatesYears">Free-updates window in years; 0 = updates forever.</param>
/// <param name="MachineId">Optional: the key only works on the computer with this ID (shown in Vexrin's License window).</param>
public sealed record LicenseRequest(
    string Customer, int Days, int UpdatesYears, string? MachineId = null, string Product = "Vexrin", string? KeyId = null);

/// <summary>An issued key and what it contains, for the issue log.</summary>
public sealed record IssuedLicense(string Key, string KeyId, string Customer, DateTimeOffset IssuedAt,
    DateTimeOffset? ExpiresAt, DateTimeOffset? UpdatesUntil, string? MachineId);

/// <summary>
/// Creates and checks Vexrin license keys: FCL1.&lt;base64url payload&gt;.&lt;base64url RSA-PSS/SHA-256 signature&gt;.
/// Shared by the command-line issuer and the License Generator window, so both make identical keys.
/// </summary>
public static class LicenseFactory
{
    public const string Prefix = "FCL1";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Payload(
        [property: JsonPropertyName("product")] string Product,
        [property: JsonPropertyName("customer")] string Customer,
        [property: JsonPropertyName("issuedAt")] DateTimeOffset IssuedAt,
        [property: JsonPropertyName("expiresAt")] DateTimeOffset? ExpiresAt,
        [property: JsonPropertyName("keyId")] string KeyId,
        [property: JsonPropertyName("machineId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MachineId = null,
        [property: JsonPropertyName("updatesUntil"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? UpdatesUntil = null);

    /// <summary>A new 2048-bit key pair: (private PEM, public PEM).</summary>
    public static (string PrivatePem, string PublicPem) CreateKeyPair()
    {
        using var rsa = RSA.Create(2048);
        return (rsa.ExportRSAPrivateKeyPem(), rsa.ExportSubjectPublicKeyInfoPem());
    }

    /// <summary>The public half of a private key. Throws <see cref="ArgumentException"/> for a public key or anything else.</summary>
    public static string PublicKeyFromPrivate(string privatePem)
    {
        using var rsa = RSA.Create();
        try
        {
            rsa.ImportFromPem(privatePem);
            rsa.ExportRSAPrivateKey();   // throws when the file holds only a public key
        }
        catch (CryptographicException)
        {
            throw new ArgumentException(privatePem.Contains("PUBLIC KEY", StringComparison.Ordinal)
                ? "This is the public key. Choose fetchly-license-private.pem instead."
                : "This file is not an RSA private key.");
        }
        return rsa.ExportSubjectPublicKeyInfoPem();
    }

    /// <summary>Short fingerprint of a public key, to tell key pairs apart (e.g. "3F9A12BC").</summary>
    public static string Fingerprint(string publicPem)
    {
        using var rsa = RSA.Create();
        rsa.ImportFromPem(publicPem);
        return Convert.ToHexString(SHA256.HashData(rsa.ExportSubjectPublicKeyInfo()))[..8];
    }

    public static IssuedLicense Issue(LicenseRequest request, string privatePem, DateTimeOffset? now = null)
    {
        var customer = request.Customer?.Trim() ?? "";
        if (customer.Length == 0) throw new ArgumentException("A customer name is required.");
        if (customer.Length > 200) throw new ArgumentException("The customer name is too long.");
        if (request.Days < 0) throw new ArgumentException("Days must be 0 (never expires) or more.");
        if (request.UpdatesYears < 0) throw new ArgumentException("Update years must be 0 (forever) or more.");

        var machineId = string.IsNullOrWhiteSpace(request.MachineId) ? null : NormalizeMachineId(request.MachineId);
        var issuedAt = now ?? DateTimeOffset.UtcNow;
        DateTimeOffset? expiresAt = request.Days == 0 ? null : issuedAt.AddDays(request.Days);
        DateTimeOffset? updatesUntil = request.UpdatesYears == 0 ? null : issuedAt.AddYears(request.UpdatesYears);
        var keyId = string.IsNullOrWhiteSpace(request.KeyId) ? Guid.NewGuid().ToString("N") : request.KeyId.Trim();

        var json = JsonSerializer.SerializeToUtf8Bytes(
            new Payload(request.Product, customer, issuedAt, expiresAt, keyId, machineId, updatesUntil), Json);
        PublicKeyFromPrivate(privatePem);   // clear error for a public key or a damaged file
        using var rsa = RSA.Create();
        rsa.ImportFromPem(privatePem);
        var signature = rsa.SignData(json, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        return new IssuedLicense($"{Prefix}.{B64(json)}.{B64(signature)}", keyId, customer, issuedAt, expiresAt, updatesUntil, machineId);
    }

    /// <summary>True when the key's signature matches the public key; <paramref name="payloadJson"/> is the decoded payload.</summary>
    public static bool Verify(string key, string publicPem, out string payloadJson)
    {
        payloadJson = "";
        var parts = new string((key ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray()).Split('.');
        if (parts.Length != 3 || parts[0] != Prefix) return false;
        try
        {
            var body = Unb64(parts[1]);
            using var rsa = RSA.Create();
            rsa.ImportFromPem(publicPem);
            if (!rsa.VerifyData(body, Unb64(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pss)) return false;
            payloadJson = Encoding.UTF8.GetString(body);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>"3f9a 12bc-77d0a41e" -> "3F9A-12BC-77D0-A41E" (16 hex digits); throws on anything else.</summary>
    public static string NormalizeMachineId(string id)
    {
        var hex = new string(id.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        if (hex.Length != 16 || !hex.All(Uri.IsHexDigit))
            throw new ArgumentException("A computer ID has 16 letters/digits, like 3F9A-12BC-77D0-A41E.");
        return $"{hex[..4]}-{hex[4..8]}-{hex[8..12]}-{hex[12..]}";
    }

    /// <summary>One CSV line for the issue log (keeps the key ID needed to revoke a key later).</summary>
    public static string CsvLine(IssuedLicense l) => string.Join(',',
        l.IssuedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), Csv(l.Customer),
        l.ExpiresAt?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "never",
        l.UpdatesUntil?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "forever",
        l.MachineId ?? "any computer", l.KeyId);

    public const string CsvHeader = "issued,customer,expires,free updates until,computer,key id";

    private static string Csv(string s) => s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    private static string B64(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static byte[] Unb64(string text) =>
        Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/') + new string('=', (4 - text.Length % 4) % 4));
}
