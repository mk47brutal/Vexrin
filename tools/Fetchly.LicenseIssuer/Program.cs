using System.Text;
using Vexrin.Licensing;

// Command-line license issuer. The License Generator window (tools/Vexrin.LicenseGenerator) does the same with a form.
const string privateKeyDefault = "fetchly-license-private.pem";
const string publicKeyDefault = "fetchly-license-public.pem";

var map = ParseArgs(args);
if (args.Length == 0 || map.ContainsKey("help"))
{
    Console.WriteLine("Vexrin license issuer");
    Console.WriteLine("  --init-keys [--private-key FILE] [--public-key FILE]   create a NEW key pair (old keys stop working once its public key ships)");
    Console.WriteLine("  --customer NAME --days DAYS [--machine-id ID] [--updates-years N] [--product NAME] [--key-id ID] [--private-key FILE]");
    Console.WriteLine("  --verify KEY [--public-key FILE]                        check a key and print what it contains");
    Console.WriteLine("  DAYS=0 creates a key that never expires.");
    Console.WriteLine("  --updates-years: free-updates window (default 3 for keys that never expire, otherwise none; 0 = updates forever).");
    Console.WriteLine("  --machine-id binds the key to one computer (the customer reads the ID in Vexrin's License window).");
    Console.WriteLine("  --product defaults to Vexrin.");
    return;
}

var privatePath = Get(map, "private-key", privateKeyDefault);
if (map.ContainsKey("init-keys"))
{
    var (privatePem, publicPem) = LicenseFactory.CreateKeyPair();
    File.WriteAllText(privatePath, privatePem, new UTF8Encoding(false));
    var publicPath = Get(map, "public-key", publicKeyDefault);
    File.WriteAllText(publicPath, publicPem, new UTF8Encoding(false));
    Console.WriteLine($"Created private key: {Path.GetFullPath(privatePath)}");
    Console.WriteLine($"Created public key:  {Path.GetFullPath(publicPath)} (fingerprint {LicenseFactory.Fingerprint(publicPem)})");
    return;
}

if (map.ContainsKey("verify"))
{
    var publicPath = Get(map, "public-key", publicKeyDefault);
    if (!File.Exists(publicPath)) throw new FileNotFoundException($"Public key not found: {publicPath}.", publicPath);
    var ok = LicenseFactory.Verify(Get(map, "verify", ""), File.ReadAllText(publicPath), out var payload);
    Console.WriteLine(ok ? "SIGNATURE OK" : "NOT VALID: the key is malformed or was not signed with this key pair.");
    if (ok) Console.WriteLine(payload);
    Environment.Exit(ok ? 0 : 1);
}

if (!int.TryParse(Get(map, "days", "0"), out var days) || days < 0)
    throw new ArgumentException("--days must be 0 or a positive integer.");
if (!int.TryParse(Get(map, "updates-years", days == 0 ? "3" : "0"), out var updatesYears) || updatesYears < 0)
    throw new ArgumentException("--updates-years must be 0 or a positive integer.");
if (!File.Exists(privatePath))
    throw new FileNotFoundException($"Private signing key not found: {privatePath}. Run --init-keys first.", privatePath);

var machine = Get(map, "machine-id", "");
var issued = LicenseFactory.Issue(
    new LicenseRequest(Get(map, "customer", ""), days, updatesYears, machine.Length == 0 ? null : machine,
        Get(map, "product", "Vexrin"), map.TryGetValue("key-id", out var keyId) ? keyId : null),
    File.ReadAllText(privatePath));
Console.WriteLine(issued.Key);

static string Get(Dictionary<string, string?> map, string key, string fallback) =>
    map.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value! : fallback;

static Dictionary<string, string?> ParseArgs(string[] values)
{
    var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
    for (var i = 0; i < values.Length; i++)
    {
        if (!values[i].StartsWith("--", StringComparison.Ordinal)) continue;
        var key = values[i][2..];
        if (key is "help" or "init-keys") { result[key] = "true"; continue; }
        result[key] = i + 1 < values.Length && !values[i + 1].StartsWith("--") ? values[++i] : "";
    }
    return result;
}
