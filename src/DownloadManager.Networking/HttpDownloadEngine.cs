using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using DownloadManager.Core;

namespace DownloadManager.Networking;

/// <summary>
/// HTTP(S) download engine.
/// * Single stream with resume (Range + If-Range) for servers without range support or small files.
/// * Segmented download: N concurrent Range requests, each writing its own temp file, verified and merged.
/// If the server ignores a Range, answers with the wrong range, or the resource changed, partial data is
/// discarded and the download restarts - incompatible bytes are never combined.
/// </summary>
public sealed class HttpDownloadEngine : IDownloadEngine, IAddressProbe
{
    private const int BufferSize = 81920;
    private static readonly TimeSpan ReportInterval = TimeSpan.FromMilliseconds(200);

    private sealed class ResourceChangedException : Exception
    {
        public ResourceChangedException(string message) : base(message) { }
    }

    /// <summary>
    /// The server stopped sending (or never started answering). An IOException, so it counts as a dropped connection:
    /// segments retry in place and the download manager's retry policy resumes the rest.
    /// </summary>
    public sealed class StalledConnectionException : IOException
    {
        public StalledConnectionException(string message) : base(message) { }
    }

    private sealed class ProgressCounter
    {
        private long _value;
        public long Value => Interlocked.Read(ref _value);
        public void Add(long bytes) => Interlocked.Add(ref _value, bytes);
    }

    private readonly HttpClient _http;
    private readonly EngineOptions _options;
    private readonly SpeedLimiter? _limiter;

    public HttpDownloadEngine(HttpClient http, EngineOptions? options = null, SpeedLimiter? limiter = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _options = options ?? new EngineOptions();
        _limiter = limiter;
    }

    public async Task RunAsync(DownloadItem item, IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(progress);

        if (!UrlValidator.TryParse(item.Url, out var uri, out var urlError))
            throw new DownloadException(urlError);

        var tempDir = Path.GetDirectoryName(Path.GetFullPath(item.TempPath))!;
        var tempDirIsNew = !Directory.Exists(tempDir);
        Directory.CreateDirectory(tempDir);
        if (tempDirIsNew && Path.GetFileName(tempDir).StartsWith(".fetchly", StringComparison.OrdinalIgnoreCase))
        {
            try { File.SetAttributes(tempDir, File.GetAttributes(tempDir) | FileAttributes.Hidden); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* cosmetic only */ }
        }

        for (var attempt = 0; attempt < 3; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (item.SegmentCount < 2)
                {
                    var plannedSegments = await SingleStreamAsync(item, uri, progress, ct).ConfigureAwait(false);
                    if (!plannedSegments) return; // finished as a single stream
                }

                await RunSegmentedAsync(item, uri, progress, ct).ConfigureAwait(false);
                FinalizeFile(item);
                return;
            }
            catch (ResourceChangedException)
            {
                ResetForRestart(item);
            }
        }

        throw new DownloadException("The server returned inconsistent data for this file, so the download was stopped.");
    }

    // ==================================================================
    // Single stream
    // ==================================================================

    /// <returns>True when a segmented download was planned (nothing downloaded yet); false when the file was fully downloaded.</returns>
    private async Task<bool> SingleStreamAsync(DownloadItem item, Uri uri, IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        if (_options.MaxConnections > 1 && GetLength(item.TempPath) == 0 &&
            await TryPlanSegmentsAsync(item, uri, ct).ConfigureAwait(false))
            return true;

        var allowResume = true;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            ct.ThrowIfCancellationRequested();

            long offset = allowResume && item.AcceptsRanges ? GetLength(item.TempPath) : 0;
            if (offset == 0) TempFiles.DeleteAll(item.TempPath);

            using var request = BuildRequest(uri, item, offset);
            using var response = await SendWithTimeoutAsync(request, ct).ConfigureAwait(false);

            if (offset > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                allowResume = false; // our partial data does not match the server's idea of the file
                continue;
            }

            if (!response.IsSuccessStatusCode) throw HttpFailure(response);

            var resuming = false;
            if (response.StatusCode == HttpStatusCode.PartialContent)
            {
                var range = response.Content.Headers.ContentRange;
                if (offset == 0)
                    throw new DownloadException("Server sent a partial response to a request without a Range header.");

                if (range?.From != offset ||
                    (item.TotalBytes >= 0 && range.Length is long length && length != item.TotalBytes))
                {
                    allowResume = false; // different start or different size: start over
                    continue;
                }
                resuming = true;
            }

            if (resuming)
            {
                EnsureNotWebPage(response, item);
                if (item.TotalBytes < 0 && response.Content.Headers.ContentRange?.Length is long total)
                    item.TotalBytes = total;
            }
            else
            {
                // Fresh download: also the path taken when the server answered 200 to our Range request.
                offset = 0;
                ApplyFreshMetadata(item, response, uri);
                EnsureNotWebPage(response, item);
            }

            item.DownloadedBytes = offset;
            EnsureDiskSpace(item.TempPath, item.TotalBytes < 0 ? 0 : item.TotalBytes - offset);

            await CopyToFileAsync(response, item, append: resuming, progress, ct).ConfigureAwait(false);

            if (item.TotalBytes >= 0 && item.DownloadedBytes != item.TotalBytes)
                throw new DownloadException(
                    $"Download incomplete: received {item.DownloadedBytes} of {item.TotalBytes} bytes.")
                { IsTransient = true };

            FinalizeFile(item);
            return false;
        }

        throw new DownloadException("Could not obtain a consistent response from the server.");
    }

    private async Task CopyToFileAsync(
        HttpResponseMessage response, DownloadItem item, bool append,
        IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var file = new FileStream(
            item.TempPath,
            append ? FileMode.Append : FileMode.Create,
            FileAccess.Write, FileShare.Read, BufferSize, FileOptions.Asynchronous);

        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            var clock = Stopwatch.StartNew();
            var windowStart = clock.Elapsed;
            long windowBytes = 0;
            double speed = 0;

            while (true)
            {
                var read = await ReadWithStallTimeoutAsync(body, buffer.AsMemory(0, BufferSize), ct).ConfigureAwait(false);
                if (read == 0) break;

                await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                item.DownloadedBytes += read;
                windowBytes += read;

                if (_limiter is not null) await _limiter.WaitAsync(read, ct).ConfigureAwait(false);

                var elapsed = clock.Elapsed - windowStart;
                if (elapsed >= ReportInterval)
                {
                    var instant = windowBytes / elapsed.TotalSeconds;
                    speed = speed == 0 ? instant : speed * 0.6 + instant * 0.4; // smoothed
                    progress.Report(new DownloadProgress(item.DownloadedBytes, item.TotalBytes, speed));
                    windowStart = clock.Elapsed;
                    windowBytes = 0;
                }
            }

            await file.FlushAsync(ct).ConfigureAwait(false);
            progress.Report(new DownloadProgress(item.DownloadedBytes, item.TotalBytes, speed));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    // ==================================================================
    // Segmented
    // ==================================================================

    /// <summary>
    /// Probes with "Range: bytes=0-0". Only a 206 with a Content-Range that reveals the total size proves the
    /// server really supports ranges; anything else falls back to a plain single stream.
    /// </summary>
    private async Task<bool> TryPlanSegmentsAsync(DownloadItem item, Uri uri, CancellationToken ct)
    {
        using var probe = new HttpRequestMessage(HttpMethod.Get, uri);
        ApplyBrowserContext(probe, item);
        probe.Headers.Range = new RangeHeaderValue(0, 0);
        using var response = await SendWithTimeoutAsync(probe, ct).ConfigureAwait(false);

        if (response.StatusCode != HttpStatusCode.PartialContent) return false;
        var range = response.Content.Headers.ContentRange;
        if (range is null || range.From != 0 || range.To != 0 || range.Length is not long total) return false;

        var minSegment = Math.Max(1, _options.MinSegmentBytes);
        if (total < 2 * minSegment) return false;

        var connections = (int)Math.Min(Math.Clamp(_options.MaxConnections, 1, 16), total / minSegment);
        if (connections < 2) return false;

        // How many pieces to cut the file into. Normally one per connection. With dynamic segmentation on, cut it
        // into many small chunks (capped), so a connection that finishes early picks up the next piece instead of
        // idling while the slowest piece drags the whole download out. Parallelism stays at `connections`.
        var segments = connections;
        if (_options.DynamicSegmentation)
        {
            const long targetChunkBytes = 8L * 1024 * 1024;
            const int maxChunks = 256;
            var byTarget = (int)Math.Min(maxChunks, (total + targetChunkBytes - 1) / targetChunkBytes);
            segments = (int)Math.Min(Math.Max(connections, byTarget), total / minSegment);
        }

        TempFiles.DeleteAll(item.TempPath);
        item.TotalBytes = total;
        item.AcceptsRanges = true;
        item.ETag = response.Headers.ETag?.ToString();
        item.LastModified = response.Content.Headers.LastModified?.ToString("R", CultureInfo.InvariantCulture);
        if (!item.FileNameLocked) item.FileName = FileNameResolver.Resolve(response, uri);
        item.DownloadedBytes = 0;
        item.SegmentCount = segments;
        return true;
    }

    private async Task RunSegmentedAsync(DownloadItem item, Uri uri, IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        var total = item.TotalBytes;
        if (total <= 0 || item.SegmentCount < 2) throw new ResourceChangedException("Segment plan is not usable.");

        var plan = SegmentPlan.Create(total, item.SegmentCount);
        var counter = new ProgressCounter();

        // Per-segment progress is the length of that segment's file: it survives crashes and restarts.
        foreach (var seg in plan)
        {
            var path = TempFiles.SegmentPath(item.TempPath, seg.Index);
            var length = GetLength(path);
            if (length > seg.Length) { File.Delete(path); length = 0; }
            counter.Add(length);
        }
        item.DownloadedBytes = counter.Value;
        EnsureDiskSpace(item.TempPath, total - counter.Value);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var reportCts = new CancellationTokenSource();
        var reporter = ReportLoopAsync(item, counter, progress, reportCts.Token);

        // A pool of `parallelism` workers pulls segments from a shared cursor. When there is one segment per
        // connection this starts them all at once (the classic behaviour); with many small chunks, a worker that
        // finishes early immediately claims the next chunk instead of idling.
        var parallelism = Math.Min(Math.Clamp(_options.MaxConnections, 1, 16), plan.Count);
        var cursor = 0;
        async Task WorkerAsync()
        {
            while (true)
            {
                var index = Interlocked.Increment(ref cursor) - 1;
                if (index >= plan.Count) return;
                await DownloadSegmentAsync(item, uri, plan[index], counter, linked.Token).ConfigureAwait(false);
            }
        }
        var tasks = Enumerable.Range(0, parallelism).Select(_ => WorkerAsync()).ToList();
        try
        {
            var pending = new HashSet<Task>(tasks);
            while (pending.Count > 0)
            {
                var finished = await Task.WhenAny(pending).ConfigureAwait(false);
                pending.Remove(finished);
                await finished.ConfigureAwait(false); // first failure surfaces here and stops the siblings below
            }

            item.DownloadedBytes = counter.Value;
            await MergeSegmentsAsync(item, plan, ct).ConfigureAwait(false);
        }
        catch
        {
            linked.Cancel();
            try { await Task.WhenAll(tasks).ConfigureAwait(false); } catch { /* already reported by the first failure */ }
            throw;
        }
        finally
        {
            reportCts.Cancel();
            await reporter.ConfigureAwait(false);
            item.DownloadedBytes = Math.Max(item.DownloadedBytes, counter.Value);
            progress.Report(new DownloadProgress(item.DownloadedBytes, total, 0));
        }
    }

    private async Task ReportLoopAsync(DownloadItem item, ProgressCounter counter, IProgress<DownloadProgress> progress, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(ReportInterval);
        var clock = Stopwatch.StartNew();
        var lastValue = counter.Value;
        var lastTime = clock.Elapsed;
        double speed = 0;
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                var value = counter.Value;
                var now = clock.Elapsed;
                var seconds = (now - lastTime).TotalSeconds;
                if (seconds <= 0) continue;

                var instant = (value - lastValue) / seconds;
                speed = speed == 0 ? instant : speed * 0.6 + instant * 0.4;
                lastValue = value;
                lastTime = now;

                item.DownloadedBytes = value;
                progress.Report(new DownloadProgress(value, item.TotalBytes, speed));
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task DownloadSegmentAsync(DownloadItem item, Uri uri, Segment seg, ProgressCounter counter, CancellationToken ct)
    {
        var path = TempFiles.SegmentPath(item.TempPath, seg.Index);
        var retries = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var have = GetLength(path);
            if (have > seg.Length) throw new ResourceChangedException($"Segment {seg.Index} is larger than planned.");
            if (have == seg.Length) return;

            try
            {
                await DownloadSegmentOnceAsync(item, uri, seg, path, have, counter, ct).ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (IsDroppedConnection(ex) && !ct.IsCancellationRequested && ++retries <= _options.SegmentRetries)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250 * retries), ct).ConfigureAwait(false);
            }
        }
    }

    private async Task DownloadSegmentOnceAsync(
        DownloadItem item, Uri uri, Segment seg, string path, long have, ProgressCounter counter, CancellationToken ct)
    {
        var from = seg.Start + have;
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        ApplyBrowserContext(request, item);
        request.Headers.Range = new RangeHeaderValue(from, seg.End);
        var validator = BuildIfRange(item);
        if (validator is not null) request.Headers.IfRange = validator;

        using var response = await SendWithTimeoutAsync(request, ct).ConfigureAwait(false);

        // 200 = the server ignored the Range or the validator no longer matches; 416 = our offsets are wrong.
        if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.RequestedRangeNotSatisfiable)
            throw new ResourceChangedException($"Server answered {(int)response.StatusCode} to a range request.");
        if (response.StatusCode != HttpStatusCode.PartialContent) throw HttpFailure(response); // includes 403 for expired URLs

        var cr = response.Content.Headers.ContentRange;
        if (cr is null || cr.From != from || cr.To != seg.End ||
            (cr.Length is long length && length != item.TotalBytes))
            throw new ResourceChangedException($"Segment {seg.Index} came back with an unexpected byte range.");

        await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var file = new FileStream(path, have > 0 ? FileMode.Append : FileMode.Create,
            FileAccess.Write, FileShare.Read, BufferSize, FileOptions.Asynchronous);

        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            var remaining = seg.Length - have;
            while (remaining > 0)
            {
                // Never read past the segment boundary, even if a server sends extra bytes.
                var want = (int)Math.Min(BufferSize, remaining);
                var read = await ReadWithStallTimeoutAsync(body, buffer.AsMemory(0, want), ct).ConfigureAwait(false);
                if (read == 0) break;

                await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                counter.Add(read);
                remaining -= read;

                if (_limiter is not null) await _limiter.WaitAsync(read, ct).ConfigureAwait(false);
            }
            await file.FlushAsync(ct).ConfigureAwait(false);

            if (remaining > 0)
                throw new IOException($"Segment {seg.Index} ended early ({remaining} bytes missing).");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Verifies every segment's size, then concatenates them into the final temp file.</summary>
    private static async Task MergeSegmentsAsync(DownloadItem item, IReadOnlyList<Segment> plan, CancellationToken ct)
    {
        long sum = 0;
        foreach (var seg in plan)
        {
            var length = GetLength(TempFiles.SegmentPath(item.TempPath, seg.Index));
            if (length != seg.Length)
                throw new DownloadException($"Segment {seg.Index} is incomplete ({length} of {seg.Length} bytes).") { IsTransient = true };
            sum += length;
        }
        if (sum != item.TotalBytes)
            throw new DownloadException($"Segments add up to {sum} bytes, expected {item.TotalBytes}.");

        EnsureDiskSpace(item.TempPath, item.TotalBytes);

        var scratch = TempFiles.MergePath(item.TempPath);
        File.Delete(scratch);
        await using (var output = new FileStream(scratch, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, FileOptions.Asynchronous))
        {
            foreach (var seg in plan)
            {
                await using var input = new FileStream(TempFiles.SegmentPath(item.TempPath, seg.Index),
                    FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
                await input.CopyToAsync(output, BufferSize, ct).ConfigureAwait(false);
            }
            await output.FlushAsync(ct).ConfigureAwait(false);
        }

        if (GetLength(scratch) != item.TotalBytes)
            throw new DownloadException("The merged file has the wrong size.");

        File.Move(scratch, item.TempPath, overwrite: true);
        foreach (var seg in plan) File.Delete(TempFiles.SegmentPath(item.TempPath, seg.Index));
        item.DownloadedBytes = item.TotalBytes;
    }

    private static bool IsDroppedConnection(Exception ex) =>
        ex is IOException or HttpRequestException && ex is not DownloadException;

    private static void ResetForRestart(DownloadItem item)
    {
        TempFiles.DeleteAll(item.TempPath);
        item.DownloadedBytes = 0;
        item.TotalBytes = -1;
        item.AcceptsRanges = false;
        item.ETag = null;
        item.LastModified = null;
        item.SegmentCount = 0;
    }

    // ==================================================================
    // Shared helpers
    // ==================================================================

    public async Task<long?> GetTotalSizeAsync(DownloadItem context, Uri url, CancellationToken ct)
    {
        using var probe = new HttpRequestMessage(HttpMethod.Get, url);
        ApplyBrowserContext(probe, context);
        probe.Headers.Range = new RangeHeaderValue(0, 0);
        using var response = await SendWithTimeoutAsync(probe, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw HttpFailure(response);
        EnsureNotWebPage(response, context);
        if (response.StatusCode == HttpStatusCode.PartialContent)
            return response.Content.Headers.ContentRange?.Length;
        return response.Content.Headers.ContentLength;   // server ignored Range: the whole length is the size
    }

    private async Task<HttpResponseMessage> SendWithTimeoutAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_options.HeaderTimeout);
        try
        {
            return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new StalledConnectionException(
                $"The server did not answer within {_options.HeaderTimeout.TotalSeconds:0} seconds.");
        }
    }

    private async Task<int> ReadWithStallTimeoutAsync(Stream body, Memory<byte> buffer, CancellationToken ct)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        idle.CancelAfter(_options.StallTimeout);
        try
        {
            return await body.ReadAsync(buffer, idle.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new StalledConnectionException(
                $"No data was received for {_options.StallTimeout.TotalSeconds:0} seconds; the connection stalled.");
        }
    }

    private static HttpRequestMessage BuildRequest(Uri uri, DownloadItem item, long offset)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        ApplyBrowserContext(request, item);
        if (offset > 0)
        {
            request.Headers.Range = new RangeHeaderValue(offset, null);
            var validator = BuildIfRange(item);
            if (validator is not null) request.Headers.IfRange = validator;
        }
        return request;
    }

    private static void ApplyBrowserContext(HttpRequestMessage request, DownloadItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.BrowserUserAgent))
        {
            request.Headers.UserAgent.Clear();
            request.Headers.UserAgent.ParseAdd(item.BrowserUserAgent);
        }

        if (!string.IsNullOrWhiteSpace(item.BrowserCookieHeader))
            request.Headers.TryAddWithoutValidation("Cookie", item.BrowserCookieHeader);

        if (!string.IsNullOrEmpty(item.Referrer) &&
            Uri.TryCreate(item.Referrer, UriKind.Absolute, out var referrer))
            request.Headers.Referrer = referrer;
    }

    /// <summary>
    /// A 200 answer that is an HTML page, for a file that is not itself a web page, means the host sent a landing,
    /// login or "access denied" page. Saving it would show a tiny "Completed" file instead of the real download.
    /// </summary>
    private static void EnsureNotWebPage(HttpResponseMessage response, DownloadItem item)
    {
        var type = response.Content.Headers.ContentType?.MediaType;
        if (!string.Equals(type, "text/html", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(type, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase))
            return;

        if (string.Equals(response.Content.Headers.ContentDisposition?.DispositionType, "attachment", StringComparison.OrdinalIgnoreCase))
            return;


        var ext = Path.GetExtension(item.FileName);
        if (ext.Equals(".html", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".htm", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".xhtml", StringComparison.OrdinalIgnoreCase))
            return; // the file really is a web page

        throw new DownloadException(
            "The server sent a web page instead of the file. The link may need you to be signed in, " +
            "or to be opened from its original page. Try downloading it in the browser.");
    }

    /// <summary>Strong ETag if we have one, else Last-Modified. Weak ETags are not valid for If-Range.</summary>
    private static RangeConditionHeaderValue? BuildIfRange(DownloadItem item)
    {
        if (item.ETag is not null &&
            EntityTagHeaderValue.TryParse(item.ETag, out var tag) && !tag.IsWeak)
            return new RangeConditionHeaderValue(tag);

        if (item.LastModified is not null &&
            DateTimeOffset.TryParse(item.LastModified, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var date))
            return new RangeConditionHeaderValue(date);

        return null;
    }

    private static void ApplyFreshMetadata(DownloadItem item, HttpResponseMessage response, Uri requestUri)
    {
        item.TotalBytes = response.Content.Headers.ContentLength ?? -1;
        item.AcceptsRanges = response.Headers.AcceptRanges
            .Any(v => v.Equals("bytes", StringComparison.OrdinalIgnoreCase));
        item.ETag = response.Headers.ETag?.ToString();
        item.LastModified = response.Content.Headers.LastModified?
            .ToString("R", CultureInfo.InvariantCulture);
        item.SegmentCount = 0;

        if (!item.FileNameLocked)
            item.FileName = FileNameResolver.Resolve(response, requestUri);
    }

    /// <summary>Turns a failed HTTP response into an exception that says whether and when to retry.</summary>
    private static DownloadException HttpFailure(HttpResponseMessage response)
    {
        TimeSpan? retryAfter = null;
        var header = response.Headers.RetryAfter;
        if (header?.Delta is TimeSpan delta) retryAfter = delta;
        else if (header?.Date is DateTimeOffset date)
        {
            var wait = date - DateTimeOffset.UtcNow;
            retryAfter = wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }

        return new DownloadException(
            $"Server returned {(int)response.StatusCode} {response.ReasonPhrase}.", response.StatusCode)
        {
            IsTransient = RetryPolicy.IsTransientStatus(response.StatusCode),
            RetryAfter = retryAfter,
        };
    }

    /// <summary>Moves the finished temp file into the destination without ever overwriting existing files.</summary>
    private void FinalizeFile(DownloadItem item) =>
        FileFinalizer.MoveIntoPlace(item, item.TempPath, _options.CategoryRoot);

    private static long GetLength(string path) =>
        File.Exists(path) ? new FileInfo(path).Length : 0;

    private static void EnsureDiskSpace(string path, long requiredBytes)
    {
        if (requiredBytes <= 0) return;
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root)) return;
            var drive = new DriveInfo(root);
            if (drive.AvailableFreeSpace < requiredBytes)
                throw new DownloadException(
                    $"Not enough free space on drive {drive.Name.TrimEnd('\\')}: " +
                    $"{requiredBytes / 1073741824.0:0.##} GB needed, {drive.AvailableFreeSpace / 1073741824.0:0.##} GB free.");
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            // Free space cannot be determined (e.g. unusual volume); write errors will surface later.
        }
    }
}
