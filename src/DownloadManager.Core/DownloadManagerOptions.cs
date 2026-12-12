namespace DownloadManager.Core;

public sealed class DownloadManagerOptions
{
    public string DefaultDirectory { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    public string TempDirectory { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vexrin", "Temp");

    /// <summary>
    /// Keep partial files in a hidden folder inside each download's destination instead of <see cref="TempDirectory"/>.
    /// This avoids needing free space on the system drive for big files and makes finishing a download an instant rename.
    /// </summary>
    public bool PartialFilesInDestination { get; set; }

    /// <summary>Scan each finished file with the machine's antivirus before handing it to the user.</summary>
    public bool ScanDownloads { get; set; } = true;

    public RetryPolicy Retry { get; } = new();
}

public sealed class DownloadChangedEventArgs : EventArgs
{
    public DownloadChangedEventArgs(DownloadItem item) => Item = item;
    public DownloadItem Item { get; }
}
