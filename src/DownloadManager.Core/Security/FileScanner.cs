using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace DownloadManager.Core;

/// <summary>Outcome of an on-access scan of a finished download.</summary>
public enum ScanVerdict
{
    /// <summary>Not scanned (scanning is off, or the file was never a plain download).</summary>
    NotScanned = 0,
    /// <summary>A scan is running right now.</summary>
    Scanning = 1,
    /// <summary>The antivirus engine reported the file clean.</summary>
    Clean = 2,
    /// <summary>The antivirus engine flagged the file as malware. See <see cref="DownloadItem.ThreatName"/>.</summary>
    Threat = 3,
    /// <summary>No scanner was available (non-Windows, or no AV engine answered).</summary>
    Unsupported = 4,
    /// <summary>The scan could not be completed (engine error, timeout). The file is neither cleared nor flagged.</summary>
    Error = 5,
}

/// <param name="Verdict">What the engine concluded.</param>
/// <param name="ThreatName">The malware name when <paramref name="Verdict"/> is <see cref="ScanVerdict.Threat"/>.</param>
/// <param name="Engine">Which backend answered ("Windows Defender", "AMSI", or "").</param>
public readonly record struct ScanResult(ScanVerdict Verdict, string? ThreatName, string Engine)
{
    public static ScanResult Clean(string engine) => new(ScanVerdict.Clean, null, engine);
    public static ScanResult Threat(string? name, string engine) => new(ScanVerdict.Threat, name, engine);
    public static readonly ScanResult Unsupported = new(ScanVerdict.Unsupported, null, "");
    public static ScanResult Error(string engine) => new(ScanVerdict.Error, null, engine);
}

/// <summary>Scans a finished file with the machine's own antivirus. Never sends the file anywhere.</summary>
public interface IFileScanner
{
    /// <summary>True when a real engine is available on this machine (so the UI can hide the feature otherwise).</summary>
    bool IsAvailable { get; }

    Task<ScanResult> ScanAsync(string path, CancellationToken ct = default);
}

/// <summary>A scanner that always reports "unsupported" (used off Windows or when scanning is disabled).</summary>
public sealed class NullFileScanner : IFileScanner
{
    public bool IsAvailable => false;
    public Task<ScanResult> ScanAsync(string path, CancellationToken ct = default) => Task.FromResult(ScanResult.Unsupported);
}

/// <summary>
/// Scans files with the antivirus already installed on the machine. It asks AMSI (the Windows Antimalware Scan
/// Interface) first, which routes to whatever engine is registered — Microsoft Defender or a third-party suite — and
/// falls back to Defender's command-line scanner for files too large to hold in memory. Nothing leaves the computer.
/// </summary>
public sealed class WindowsAntivirusScanner : IFileScanner
{
    // AMSI loads the whole file into a buffer, so cap it; bigger files go to Defender's streaming file scan.
    private const long AmsiMaxBytes = 128L * 1024 * 1024;

    private readonly string? _mpCmdRun = FindDefender();
    private readonly bool _amsi = OperatingSystem.IsWindows();

    public bool IsAvailable => _amsi || _mpCmdRun is not null;

    public async Task<ScanResult> ScanAsync(string path, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(path)) return ScanResult.Unsupported;

        long size;
        try { size = new FileInfo(path).Length; }
        catch (IOException) { return ScanResult.Error(""); }

        // Small-to-medium files: AMSI, which reflects the user's active AV (Defender or third-party).
        if (_amsi && size <= AmsiMaxBytes)
        {
            var viaAmsi = await Task.Run(() => ScanWithAmsi(path), ct).ConfigureAwait(false);
            if (viaAmsi is { } r) return r;
        }

        // Large files, or AMSI unavailable: Microsoft Defender's command-line file scan.
        if (_mpCmdRun is not null)
        {
            var viaDefender = await ScanWithDefenderAsync(_mpCmdRun, path, ct).ConfigureAwait(false);
            if (viaDefender is { } r) return r;
        }

        return ScanResult.Unsupported;
    }

    // ---------------- AMSI ----------------

    private static ScanResult? ScanWithAmsi(string path)
    {
        if (AmsiInitialize("Vexrin", out var context) != 0) return null;
        try
        {
            byte[] bytes;
            try { bytes = File.ReadAllBytes(path); }
            catch (IOException) { return ScanResult.Error("AMSI"); }
            if (bytes.Length == 0) return ScanResult.Clean("AMSI");

            if (AmsiOpenSession(context, out var session) != 0) session = IntPtr.Zero;
            try
            {
                if (AmsiScanBuffer(context, bytes, (uint)bytes.Length, Path.GetFileName(path), session, out var result) != 0)
                    return null;
                // AMSI_RESULT_DETECTED == 32768; anything at or above that is malware.
                return result >= 32768 ? ScanResult.Threat(null, "AMSI") : ScanResult.Clean("AMSI");
            }
            finally
            {
                if (session != IntPtr.Zero) AmsiCloseSession(context, session);
            }
        }
        finally
        {
            AmsiUninitialize(context);
        }
    }

    [DllImport("amsi.dll", CharSet = CharSet.Unicode)]
    private static extern int AmsiInitialize(string appName, out IntPtr amsiContext);

    [DllImport("amsi.dll")]
    private static extern void AmsiUninitialize(IntPtr amsiContext);

    [DllImport("amsi.dll")]
    private static extern int AmsiOpenSession(IntPtr amsiContext, out IntPtr session);

    [DllImport("amsi.dll")]
    private static extern void AmsiCloseSession(IntPtr amsiContext, IntPtr session);

    [DllImport("amsi.dll", CharSet = CharSet.Unicode)]
    private static extern int AmsiScanBuffer(IntPtr amsiContext, byte[] buffer, uint length, string contentName, IntPtr session, out int result);

    // ---------------- Microsoft Defender ----------------

    private static readonly Regex ThreatLine = new(@"Threat\s+(?:name\s*)?[:=]\s*(?<name>.+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static async Task<ScanResult?> ScanWithDefenderAsync(string mpCmdRun, string path, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(mpCmdRun)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-Scan");
        psi.ArgumentList.Add("-ScanType");
        psi.ArgumentList.Add("3");            // custom scan of a single path
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(path);

        using var proc = new Process { StartInfo = psi };
        var stdout = new StringBuilder();
        proc.OutputDataReceived += (_, e) => { if (e.Data is not null) stdout.AppendLine(e.Data); };

        try
        {
            if (!proc.Start()) return null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }

        proc.BeginOutputReadLine();
        // A full-file scan of a large download can take a while; give it room but stay cancellable.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        try
        {
            await proc.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { /* best effort */ }
            return ct.IsCancellationRequested ? null : ScanResult.Error("Windows Defender");
        }

        // MpCmdRun exit codes: 0 = no threat found, 2 = threat found (and acted on).
        if (proc.ExitCode == 0) return ScanResult.Clean("Windows Defender");
        if (proc.ExitCode == 2)
        {
            var match = ThreatLine.Match(stdout.ToString());
            var name = match.Success ? match.Groups["name"].Value.Trim() : null;
            return ScanResult.Threat(string.IsNullOrWhiteSpace(name) ? null : name, "Windows Defender");
        }
        return null; // other codes (e.g. engine busy): inconclusive, let the caller decide
    }

    private static string? FindDefender()
    {
        if (!OperatingSystem.IsWindows()) return null;
        foreach (var root in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     Environment.GetEnvironmentVariable("ProgramW6432") ?? "",
                 })
        {
            if (string.IsNullOrEmpty(root)) continue;
            var exe = Path.Combine(root, "Windows Defender", "MpCmdRun.exe");
            if (File.Exists(exe)) return exe;
        }
        return null;
    }
}
