using System.Windows;
using DownloadManager.Core;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace DownloadManager.UI;

/// <summary>Notification-area icon, "download finished/failed" balloons and show/exit commands.</summary>
internal sealed class TrayService : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Dictionary<Guid, DownloadStatus> _last = new();
    private readonly Action _show;
    private readonly Action _exit;
    private bool _hintShown;

    public TrayService(Action show, Action exit)
    {
        _show = show;
        _exit = exit;

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open Vexrin", null, (_, _) => _show());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => _exit());

        _icon = new Forms.NotifyIcon
        {
            Icon = LoadIcon(),
            Text = "Vexrin",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _icon.DoubleClick += (_, _) => _show();

        foreach (var item in App.Manager.Items) _last[item.Id] = item.Status;
        App.Manager.Changed += OnChanged;
        App.Manager.Removed += (_, id) => { lock (_last) _last.Remove(id); };
    }

    private static Drawing.Icon LoadIcon()
    {
        try
        {
            var info = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (info is not null)
            {
                using var stream = info.Stream;
                return new Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
            }
        }
        catch { /* fall back to the drawn icon below */ }
        return CreateIcon();
    }

    /// <summary>Fallback icon: small blue rounded square with a white "F", drawn in code so no icon file is needed.</summary>
    private static Drawing.Icon CreateIcon()
    {
        using var bmp = new Drawing.Bitmap(32, 32);
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using var back = new Drawing.SolidBrush(Drawing.Color.FromArgb(37, 99, 235));
            using var path = new Drawing.Drawing2D.GraphicsPath();
            const int r = 8;
            path.AddArc(0, 0, r * 2, r * 2, 180, 90);
            path.AddArc(32 - r * 2, 0, r * 2, r * 2, 270, 90);
            path.AddArc(32 - r * 2, 32 - r * 2, r * 2, r * 2, 0, 90);
            path.AddArc(0, 32 - r * 2, r * 2, r * 2, 90, 90);
            path.CloseFigure();
            g.FillPath(back, path);
            using var font = new Drawing.Font("Segoe UI", 17, Drawing.FontStyle.Bold, Drawing.GraphicsUnit.Pixel);
            using var fore = new Drawing.SolidBrush(Drawing.Color.White);
            var size = g.MeasureString("F", font);
            g.DrawString("F", font, fore, (32 - size.Width) / 2 + 1, (32 - size.Height) / 2);
        }
        var handle = bmp.GetHicon();
        using var temp = Drawing.Icon.FromHandle(handle);
        return (Drawing.Icon)temp.Clone(); // the clone owns its own copy; the temporary handle is released by GC
    }

    private void OnChanged(object? sender, DownloadChangedEventArgs e)
    {
        var item = e.Item;
        DownloadStatus? before;
        lock (_last)
        {
            before = _last.TryGetValue(item.Id, out var s) ? s : null;
            _last[item.Id] = item.Status;
        }

        if (before is null or DownloadStatus.Completed or DownloadStatus.Failed) return;
        if (item.Status is not (DownloadStatus.Completed or DownloadStatus.Failed)) return;
        if (!App.Settings.Current.NotifyOnComplete) return;

        var title = item.Status == DownloadStatus.Completed ? "Download complete" : "Download failed";
        var text = item.Status == DownloadStatus.Completed
            ? item.FileName
            : $"{item.FileName}\n{item.ErrorMessage}";
        var icon = item.Status == DownloadStatus.Completed ? Forms.ToolTipIcon.Info : Forms.ToolTipIcon.Error;
        _ = Application.Current.Dispatcher.InvokeAsync(() => _icon.ShowBalloonTip(5000, title, Truncate(text, 250), icon));
    }

    /// <summary>One-time hint the first time the window is hidden, so people know the app is still running.</summary>
    public void ShowHiddenHint()
    {
        if (_hintShown) return;
        _hintShown = true;
        _icon.ShowBalloonTip(3000, "Vexrin is still running", "Double-click the tray icon to open it. Use Exit in its menu to quit.", Forms.ToolTipIcon.Info);
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "...";

    public void Dispose()
    {
        App.Manager.Changed -= OnChanged;
        _icon.Visible = false;
        _icon.Dispose();
    }
}
