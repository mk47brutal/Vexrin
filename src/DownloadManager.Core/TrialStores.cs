using System.Runtime.Versioning;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace DownloadManager.Core;

/// <summary>
/// One place where the trial record is kept. The license service keeps the same record in several stores so that
/// deleting a single file does not restart the trial; it always trusts the oldest start date and the latest
/// "last seen" time it can find. Implementations never throw: unreadable = null, unwritable = ignored.
/// </summary>
public interface ITrialStore
{
    byte[]? Read();
    void Write(byte[] plain);
}

/// <summary>DPAPI-protected file. CurrentUser scope for the per-user copy, LocalMachine for the shared copy.</summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiFileTrialStore : ITrialStore
{
    private readonly string _path;
    private readonly DataProtectionScope _scope;

    public DpapiFileTrialStore(string path, DataProtectionScope scope = DataProtectionScope.CurrentUser)
    {
        _path = path;
        _scope = scope;
    }

    public byte[]? Read()
    {
        try
        {
            return File.Exists(_path) ? ProtectedData.Unprotect(File.ReadAllBytes(_path), null, _scope) : null;
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Write(byte[] plain)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllBytes(temp, ProtectedData.Protect(plain, null, _scope));
            File.Move(temp, _path, true);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>DPAPI-protected copy under HKCU, outside the app's data folder.</summary>
[SupportedOSPlatform("windows")]
public sealed class RegistryTrialStore : ITrialStore
{
    private readonly string _subKey;
    private readonly string _valueName;

    public RegistryTrialStore(string subKey = @"Software\Vexrin\Licensing", string valueName = "Trial")
    {
        _subKey = subKey;
        _valueName = valueName;
    }

    public byte[]? Read()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(_subKey);
            return key?.GetValue(_valueName) is byte[] blob
                ? ProtectedData.Unprotect(blob, null, DataProtectionScope.CurrentUser)
                : null;
        }
        catch (Exception ex) when (ex is CryptographicException or UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    public void Write(byte[] plain)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(_subKey);
            key.SetValue(_valueName, ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser), RegistryValueKind.Binary);
        }
        catch (Exception ex) when (ex is CryptographicException or UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
    }
}
