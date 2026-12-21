using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace WaterQuality.Utils
{
    internal enum UpdatePhase { Download, Parallel, Retry, Resume, Verify, Extract }

    internal readonly record struct UpdateProgress(UpdatePhase Phase, long Received = 0, long Total = 0,
        double BytesPerSecond = 0, int Attempt = 1);

    internal static partial class ApplicationUpdate
    {
        private const int Attempts = 3;
        private const int ParallelThreshold = 32 * 1024 * 1024;
        private const int SegmentCount = 3;
        private const int MinimumSingleStreamSpeed = 4 * 1024 * 1024;
        private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(30);
        private sealed class InterruptedDownload(string message, Exception? inner = null) : IOException(message, inner);

        public static Task<Release?> Latest(CancellationToken token) =>
            Latest(Client, Current, false, token);

        internal static async Task<Release?> Latest(HttpClient client, Version current, bool lite, CancellationToken token)
        {
            for (int attempt = 1; ; attempt++)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(IdleTimeout);
                try
                {
                    var release = await PublicRelease(client, current, timeout.Token).ConfigureAwait(false);
                    if (release == null)
                    {
                        // Releases published before the manifest was added still use GitHub's API.
                        using var request = Request(new Uri($"https://api.github.com/repos/{Repository}/releases/latest"));
                        request.Headers.Accept.ParseAdd("application/vnd.github+json");
                        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                        release = await ReadMetadata(response, timeout.Token).ConfigureAwait(false);
                    }
                    return Select(release, current, lite) ?? (lite ? Select(release, current, false) : null);
                }
                catch (Exception ex) when (attempt < Attempts && !token.IsCancellationRequested && CanRetryDownload(ex))
                {
                    await Task.Delay(TimeSpan.FromSeconds(attempt), token).ConfigureAwait(false);
                }
            }
        }

        private static async Task<JObject?> PublicRelease(HttpClient client, Version current, CancellationToken token)
        {
            var latest = new Uri($"https://github.com/{Repository}/releases/latest");
            using var request = Request(latest);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if ((int)response.StatusCode is not (>= 300 and < 400) || response.Headers.Location is not Uri location)
            {
                if (response.StatusCode == HttpStatusCode.NotFound) return null;
                response.EnsureSuccessStatusCode();
                throw new InvalidDataException("The latest release address did not contain a tag.");
            }

            var address = new Uri(latest, location);
            string prefix = $"/{Repository}/releases/tag/";
            if (!Https(address) || address.Host != "github.com" ||
                !address.AbsolutePath.StartsWith(prefix, StringComparison.Ordinal))
                throw new InvalidDataException("Unexpected latest release address.");
            string tag = address.AbsolutePath[prefix.Length..];
            if (ReadVersion(tag) is not Version version || tag != $"v{version}")
                throw new InvalidDataException("Unexpected latest release tag.");
            if (version <= current) return new JObject { ["tag_name"] = tag };

            using var manifest = await OpenAsset(client,
                new Uri($"https://github.com/{Repository}/releases/download/{tag}/water-quality-update.json"),
                null, token).ConfigureAwait(false);
            if (manifest.StatusCode == HttpStatusCode.NotFound) return null;
            var release = await ReadMetadata(manifest, token).ConfigureAwait(false);
            if ((string?)release["tag_name"] != tag)
                throw new InvalidDataException("The update manifest does not match its release tag.");
            return release;
        }

        private static async Task<JObject> ReadMetadata(HttpResponseMessage response, CancellationToken token)
        {
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(1_000_000, token).ConfigureAwait(false);
            var raw = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            return NativeStatistics.UpdateManifest(raw) ?? JObject.Parse(raw);
        }

        internal static async Task Download(Release release, string file, IProgress<UpdateProgress>? progress,
            CancellationToken token, HttpClient? transport = null)
        {
            var client = transport ?? Client;
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    long offset = File.Exists(file) ? new FileInfo(file).Length : 0;
                    if (offset > release.Bytes) throw new InvalidDataException("Unexpected asset size.");
                    if (offset < release.Bytes)
                        offset = await Transfer(client, release, file, offset, progress, attempt, token,
                            allowParallel: attempt == 1 && release.Bytes >= ParallelThreshold).ConfigureAwait(false);
                    if (offset < release.Bytes)
                    {
                        offset = await TryParallelTransfer(client, release, file, offset, progress, token).ConfigureAwait(false);
                        if (offset < release.Bytes)
                            await Transfer(client, release, file, offset, progress, attempt, token).ConfigureAwait(false);
                    }

                    progress?.Report(new(UpdatePhase.Verify, release.Bytes, release.Bytes));
                    byte[] digest;
                    await using (var source = File.OpenRead(file))
                        digest = await SHA256.HashDataAsync(source, token).ConfigureAwait(false);
                    if (string.Equals(Convert.ToHexString(digest), release.Digest, StringComparison.OrdinalIgnoreCase)) return;

                    if (attempt == Attempts) throw new InvalidDataException("The download did not match the release checksum.");
                    File.Delete(file);
                    throw new InterruptedDownload("The download did not match the release checksum.");
                }
                catch (Exception ex) when (attempt < Attempts && !token.IsCancellationRequested && CanRetryDownload(ex))
                {
                    long received = File.Exists(file) ? new FileInfo(file).Length : 0;
                    progress?.Report(new(UpdatePhase.Retry, received, release.Bytes, Attempt: attempt + 1));
                    await Task.Delay(TimeSpan.FromSeconds(attempt), token).ConfigureAwait(false);
                }
            }
        }

        private static async Task<long> TryParallelTransfer(HttpClient client, Release release, string file, long offset,
            IProgress<UpdateProgress>? progress, CancellationToken token)
        {
            long segmentSize = (release.Bytes - offset) / SegmentCount;
            var ranges = NativeStatistics.UpdateRanges(offset, release.Bytes, SegmentCount);
            var meter = new DownloadMeter(progress, offset, release.Bytes, 1, UpdatePhase.Parallel);
            using var segments = CancellationTokenSource.CreateLinkedTokenSource(token);
            using var output = File.OpenHandle(file, FileMode.Open, FileAccess.Write, FileShare.None, FileOptions.Asynchronous);
            // The file length will include unwritten ranges until all requests finish.
            RandomAccess.SetLength(output, release.Bytes);
            var sizes = new long[SegmentCount];
            var transfers = new Task[SegmentCount];
            for (int i = 0; i < SegmentCount; i++)
                transfers[i] = WriteSegment(i);

            var complete = Task.WhenAll(transfers);
            try
            {
                await complete.ConfigureAwait(false);
                return release.Bytes;
            }
            catch
            {
                // A single request can only resume from the contiguous prefix.
                long prefix = NativeStatistics.UpdatePrefix(offset, release.Bytes, segmentSize, sizes) ??
                    ContiguousPrefix(offset, segmentSize, sizes);
                RandomAccess.SetLength(output, prefix);
                token.ThrowIfCancellationRequested();
                if (complete.Exception is { } failures)
                {
                    foreach (var failure in failures.InnerExceptions)
                    {
                        if (failure is not (InterruptedDownload or HttpRequestException))
                            ExceptionDispatchInfo.Throw(failure);
                    }
                }
                progress?.Report(new(UpdatePhase.Resume, prefix, release.Bytes));
                return prefix;
            }

            async Task WriteSegment(int segment)
            {
                long start = ranges?[segment].Start ?? offset + segment * segmentSize;
                long end = ranges?[segment].End ?? (segment == SegmentCount - 1 ? release.Bytes - 1 : start + segmentSize - 1);
                try
                {
                    using var asset = await OpenAsset(client, release.Asset, new RangeHeaderValue(start, end),
                        segments.Token).ConfigureAwait(false);
                    if (!MatchesRange(asset, start, end, release.Bytes))
                        throw new InterruptedDownload("The server did not return the requested segment.");

                    await using var input = await asset.Content.ReadAsStreamAsync(segments.Token).ConfigureAwait(false);
                    byte[] buffer = new byte[128 * 1024];
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(segments.Token);
                    while (sizes[segment] < end - start + 1)
                    {
                        int count = (int)Math.Min(buffer.Length, end - start + 1 - sizes[segment]);
                        int read = await ReadChunk(input, buffer.AsMemory(0, count), idle).ConfigureAwait(false);
                        if (read == 0) throw new InterruptedDownload("The download segment is incomplete.");
                        await RandomAccess.WriteAsync(output, buffer.AsMemory(0, read), start + sizes[segment], segments.Token)
                            .ConfigureAwait(false);
                        sizes[segment] += read;
                        meter.Add(read);
                    }
                }
                catch
                {
                    segments.Cancel();
                    throw;
                }
            }
        }

        internal static long ContiguousPrefix(long offset, long segmentSize, long[] sizes)
        {
            long prefix = offset;
            foreach (long size in sizes)
            {
                prefix += size;
                if (size < segmentSize) break;
            }
            return prefix;
        }

        private static bool MatchesRange(HttpResponseMessage response, long start, long end, long size) =>
            response.StatusCode == HttpStatusCode.PartialContent &&
            response.Content.Headers.ContentRange is { Unit: "bytes", From: long from, To: long to, Length: long total } &&
            from == start && to == end && total == size &&
            (response.Content.Headers.ContentLength is not long length || length == end - start + 1);

        private static async Task<long> Transfer(HttpClient client, Release release, string file, long offset,
            IProgress<UpdateProgress>? progress, int attempt, CancellationToken token, bool allowParallel = false)
        {
            progress?.Report(new(UpdatePhase.Download, offset, release.Bytes, Attempt: attempt));
            var range = offset > 0 || allowParallel ? new RangeHeaderValue(offset, null) : null;
            using var response = await OpenAsset(client, release.Asset, range, token).ConfigureAwait(false);
            if (offset == 0 && allowParallel && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                response.Dispose();
                return await Transfer(client, release, file, 0, progress, attempt, token).ConfigureAwait(false);
            }
            if (offset > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                File.Delete(file);
                throw new InterruptedDownload("The server rejected the resume offset.");
            }
            response.EnsureSuccessStatusCode();

            if (response.StatusCode == HttpStatusCode.OK)
            {
                // Some CDNs ignore Range. Start a new file rather than append duplicate bytes.
                offset = 0;
            }
            else if (!MatchesRange(response, offset, release.Bytes - 1, release.Bytes))
            {
                File.Delete(file);
                throw new InterruptedDownload("The server returned an unexpected download range.");
            }

            if (response.Content.Headers.ContentLength is long length && length != release.Bytes - offset)
                throw new InterruptedDownload("The server reported an unexpected download length.");

            await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using var output = new FileStream(file, offset == 0 ? FileMode.Create : FileMode.Open,
                FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous);
            output.Position = offset;
            long received = offset;
            var meter = new DownloadMeter(progress, offset, release.Bytes, attempt);
            var sample = allowParallel && (response.StatusCode == HttpStatusCode.PartialContent ||
                response.Headers.AcceptRanges.Contains("bytes")) ? Stopwatch.StartNew() : null;
            long sampleStart = offset;
            byte[] buffer = new byte[128 * 1024];
            using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            while (true)
            {
                int read = await ReadChunk(input, buffer, readTimeout).ConfigureAwait(false);
                if (read == 0) break;
                if (received + read > release.Bytes) throw new InvalidDataException("Unexpected asset size.");
                await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                received += read;
                meter.Add(read);
                if (sample?.Elapsed.TotalSeconds >= 2)
                {
                    if (release.Bytes - received < ParallelThreshold)
                        sample = null;
                    else if ((received - sampleStart) / sample.Elapsed.TotalSeconds < MinimumSingleStreamSpeed)
                        return received;
                    else
                    {
                        sampleStart = received;
                        sample.Restart();
                    }
                }
            }
            if (received != release.Bytes) throw new InterruptedDownload("The downloaded file is incomplete.");
            return received;
        }

        private static async ValueTask<int> ReadChunk(Stream input, Memory<byte> buffer, CancellationTokenSource idle)
        {
            try
            {
                idle.CancelAfter(IdleTimeout);
                int read = await input.ReadAsync(buffer, idle.Token).ConfigureAwait(false);
                idle.CancelAfter(Timeout.InfiniteTimeSpan);
                return read;
            }
            catch (IOException ex)
            {
                throw new InterruptedDownload("The download connection closed before completion.", ex);
            }
        }

        private sealed class DownloadMeter
        {
            private readonly IProgress<UpdateProgress>? progress;
            private readonly long total;
            private readonly int attempt;
            private readonly UpdatePhase phase;
            private readonly object gate = new();
            private readonly Stopwatch clock = Stopwatch.StartNew();
            private long received;
            private long lastBytes;

            public DownloadMeter(IProgress<UpdateProgress>? progress, long offset, long total, int attempt,
                UpdatePhase phase = UpdatePhase.Download)
            {
                this.progress = progress;
                this.total = total;
                this.attempt = attempt;
                this.phase = phase;
                received = lastBytes = offset;
                progress?.Report(new(phase, received, total, Attempt: attempt));
            }

            public void Add(int bytes)
            {
                lock (gate)
                {
                    received += bytes;
                    var elapsed = clock.Elapsed;
                    if (elapsed.TotalMilliseconds < 300 && received < total) return;
                    double rate = (received - lastBytes) / Math.Max(0.01, elapsed.TotalSeconds);
                    progress?.Report(new(phase, received, total, rate, attempt));
                    lastBytes = received;
                    clock.Restart();
                }
            }
        }

        private static async Task<HttpResponseMessage> OpenAsset(HttpClient client, Uri uri, RangeHeaderValue? range,
            CancellationToken token)
        {
            for (int redirects = 0; redirects < 5; redirects++)
            {
                if (!Https(uri) || uri.Host is not ("github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                    throw new InvalidDataException("Unexpected asset host.");
                using var request = Request(uri);
                request.Headers.Range = range;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(IdleTimeout);
                var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if ((int)response.StatusCode is not (>= 300 and < 400) || response.Headers.Location is not Uri location)
                    return response;
                response.Dispose();
                uri = new Uri(uri, location);
            }
            throw new InvalidDataException("Too many asset redirects.");
        }

        private static bool CanRetryDownload(Exception error) => error is InterruptedDownload or OperationCanceledException ||
            error is HttpRequestException request &&
                (request.StatusCode is null or HttpStatusCode.RequestTimeout || (int)request.StatusCode >= 500);
    }
}
