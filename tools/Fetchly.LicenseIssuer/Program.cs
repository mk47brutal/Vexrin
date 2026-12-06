using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

const string prefix = "FCL1";
const string privateKeyDefault = "fetchly-license-private.pem";

var map = ParseArgs(args);
if (args.Length == 0 || map.ContainsKey("help"))
{
    Console.WriteLine("Fetchly license issuer");
    Console.WriteLine("  --init-keys [--private-key FILE] [--public-key FILE]");
    Console.WriteLine("  --customer NAME --days DAYS [--machine-id ID] [--product NAME] [--key-id ID] [--private-key FILE]");
    Console.WriteLine("  --updates-years N  free-updates window (default 3 for lifetime keys; 0 = updates forever). Builds released later need a new key.");
    Console.WriteLine("  --verify KEY [--public-key FILE]     check a key and print what it contains");
    Console.WriteLine("  DAYS=0 creates a perpetual license.");
    Console.WriteLine("  --machine-id ID binds the key to one computer (the customer reads the ID in the app's License window).");
    Console.WriteLine("  --product defaults to Fetchly so keys also work in builds from before the rename; the app accepts Fetchly and Vexrin.");
    return;
}

var privatePath = Get(map, "private-key", privateKeyDefault);
if (map.ContainsKey("init-keys"))
{
    using var rsa = RSA.Create(2048);
    File.WriteAllText(privatePath, rsa.ExportRSAPrivateKeyPem(), new UTF8Encoding(false));
    var publicPath = Get(map, "public-key", "fetchly-license-public.pem");
    File.WriteAllText(publicPath, rsa.ExportSubjectPublicKeyInfoPem(), new UTF8Encoding(false));
    Console.WriteLine($"Created private key: {Path.GetFullPath(privatePath)}");
    Console.WriteLine($"Created public key:  {Path.GetFullPath(publicPath)}");
    return;
}

if (map.ContainsKey("verify"))
{
    var publicPath = Get(map, "public-key", "fetchly-license-public.pem");
    if (!File.Exists(publicPath)) throw new FileNotFoundException($"Public key not found: {publicPath}.", publicPath);
    var parts = Regex.Replace(Get(map, "verify", ""), @"\s+", "").Split('.');
    if (parts.Length != 3 || parts[0] != prefix) { Console.WriteLine("NOT VALID: not an FCL1 key."); Environment.Exit(1); }
    var body = Unb64(parts[1]);
    using var verifier = RSA.Create();
    verifier.ImportFromPem(File.ReadAllText(publicPath));
    var ok = verifier.VerifyData(body, Unb64(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
    Console.WriteLine(ok ? "SIGNATURE OK" : "NOT VALID: signature does not match this public key.");
    if (ok) Console.WriteLine(Encoding.UTF8.GetString(body));
    Environment.Exit(ok ? 0 : 1);
}

var customer = Get(map, "customer", "").Trim();
if (customer.Length == 0) throw new ArgumentException("--customer is required.");
if (!int.TryParse(Get(map, "days", "0"), out var days) || days < 0)
    throw new ArgumentException("--days must be 0 or a positive integer.");
if (!File.Exists(privatePath))
    throw new FileNotFoundException($"Private signing key not found: {privatePath}. Run --init-keys first.", privatePath);

var issuedAt = DateTimeOffset.UtcNow;
DateTimeOffset? expiresAt = days == 0 ? null : issuedAt.AddDays(days);
if (!int.TryParse(Get(map, "updates-years", days == 0 ? "3" : "0"), out var updatesYears) || updatesYears < 0)
    throw new ArgumentException("--updates-years must be 0 or a positive integer.");
DateTimeOffset? updatesUntil = updatesYears == 0 ? null : issuedAt.AddYears(updatesYears);
var machineId = Get(map, "machine-id", "").Trim();
var payload = new Payload(Get(map, "product", "Fetchly"), customer, issuedAt, expiresAt,
    Get(map, "key-id", Guid.NewGuid().ToString("N")), machineId.Length == 0 ? null : machineId, updatesUntil);

var json = JsonSerializer.SerializeToUtf8Bytes(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));
using var signer = RSA.Create();
signer.ImportFromPem(File.ReadAllText(privatePath));
var signature = signer.SignData(json, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
Console.WriteLine($"{prefix}.{B64(json)}.{B64(signature)}");

static string B64(byte[] value) => Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
static byte[] Unb64(string text) =>
    Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/') + new string('=', (4 - text.Length % 4) % 4));
static string Get(Dictionary<string,string?> map, string key, string fallback) =>
    map.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value! : fallback;

static Dictionary<string,string?> ParseArgs(string[] values)
{
    var result = new Dictionary<string,string?>(StringComparer.OrdinalIgnoreCase);
    for (var i = 0; i < values.Length; i++)
    {
        if (!values[i].StartsWith("--", StringComparison.Ordinal)) continue;
        var key = values[i][2..];
        if (key is "help" or "init-keys") { result[key] = "true"; continue; }
        result[key] = i + 1 < values.Length && !values[i + 1].StartsWith("--") ? values[++i] : "";
    }
    return result;
}

record Payload(
    [property: JsonPropertyName("product")] string Product,
    [property: JsonPropertyName("customer")] string Customer,
    [property: JsonPropertyName("issuedAt")] DateTimeOffset IssuedAt,
    [property: JsonPropertyName("expiresAt")] DateTimeOffset? ExpiresAt,
    [property: JsonPropertyName("keyId")] string KeyId,
    [property: JsonPropertyName("machineId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MachineId = null,
    [property: JsonPropertyName("updatesUntil"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? UpdatesUntil = null);
