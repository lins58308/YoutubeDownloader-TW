using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using YoutubeDownloader.Core.Utils;

namespace YoutubeDownloader.Core.Downloading;

// Downloads a single remote file using several parallel connections. The file is split into
// equally sized segments; each segment is fetched in small chunks (YouTube throttles large
// single requests) and written straight to its offset in a pre-allocated output file.
public static class SegmentedDownloader
{
    // YouTube serves chunks of up to ~10 MB at full speed
    private const long ChunkSize = 9_898_989;

    private const int MaxRetries = 4;

    public static async Task DownloadAsync(
        string url,
        long contentLength,
        string filePath,
        int segmentCount,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default
    )
    {
        segmentCount = Math.Clamp(segmentCount, 1, 32);

        if (contentLength <= 0)
            contentLength = await TryGetContentLengthAsync(url, cancellationToken) ?? 0;

        // Unknown size: fall back to a plain sequential download
        if (contentLength <= 0)
        {
            await DownloadSequentialAsync(url, filePath, progress, cancellationToken);
            return;
        }

        // Small files don't benefit from more connections than chunks
        segmentCount = (int)Math.Min(segmentCount, Math.Max(1, contentLength / (1024 * 1024)));

        using var handle = File.OpenHandle(
            filePath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            FileOptions.Asynchronous,
            contentLength
        );

        long downloaded = 0;
        void Report(long bytes)
        {
            var total = Interlocked.Add(ref downloaded, bytes);
            progress?.Report(Math.Clamp((double)total / contentLength, 0, 1));
        }

        var segmentSize = (long)Math.Ceiling((double)contentLength / segmentCount);

        var tasks = Enumerable
            .Range(0, segmentCount)
            .Select(i =>
            {
                var start = i * segmentSize;
                var end = Math.Min(contentLength, start + segmentSize) - 1;
                return start <= end
                    ? DownloadSegmentAsync(url, handle, start, end, Report, cancellationToken)
                    : Task.CompletedTask;
            })
            .ToArray();

        await Task.WhenAll(tasks);
        progress?.Report(1);
    }

    private static bool UsesRangeQuery(string url) =>
        url.Contains("googlevideo.com", StringComparison.OrdinalIgnoreCase);

    private static HttpRequestMessage CreateRangeRequest(string url, long start, long end)
    {
        // googlevideo.com expects the range as a query parameter; everything else gets a header
        if (UsesRangeQuery(url))
        {
            var separator = url.Contains('?') ? '&' : '?';
            return new HttpRequestMessage(HttpMethod.Get, $"{url}{separator}range={start}-{end}");
        }

        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new RangeHeaderValue(start, end);
        return request;
    }

    private static async Task DownloadSegmentAsync(
        string url,
        SafeFileHandle handle,
        long start,
        long end,
        Action<long> report,
        CancellationToken cancellationToken
    )
    {
        var buffer = new byte[81920];
        var position = start;

        while (position <= end)
        {
            var chunkEnd = Math.Min(end, position + ChunkSize - 1);

            for (var attempt = 1; ; attempt++)
            {
                var chunkPosition = position;
                long chunkReported = 0;

                try
                {
                    using var request = CreateRangeRequest(url, chunkPosition, chunkEnd);
                    using var response = await Http.Client.SendAsync(
                        request,
                        HttpCompletionOption.ResponseHeadersRead,
                        cancellationToken
                    );

                    response.EnsureSuccessStatusCode();

                    await using var stream = await response.Content.ReadAsStreamAsync(
                        cancellationToken
                    );

                    while (chunkPosition <= chunkEnd)
                    {
                        var toRead = (int)Math.Min(buffer.Length, chunkEnd - chunkPosition + 1);
                        var read = await stream.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken);
                        if (read <= 0)
                            break;

                        await RandomAccess.WriteAsync(
                            handle,
                            buffer.AsMemory(0, read),
                            chunkPosition,
                            cancellationToken
                        );

                        chunkPosition += read;
                        chunkReported += read;
                        report(read);
                    }

                    if (chunkPosition <= chunkEnd)
                        throw new IOException("The server closed the connection early.");

                    position = chunkEnd + 1;
                    break;
                }
                catch (Exception ex)
                    when (ex is HttpRequestException or IOException
                        && attempt < MaxRetries
                        && !cancellationToken.IsCancellationRequested
                    )
                {
                    // Roll back the partial chunk and retry it from the start
                    report(-chunkReported);
                    await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken);
                }
            }
        }
    }

    private static async Task<long?> TryGetContentLengthAsync(
        string url,
        CancellationToken cancellationToken
    )
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await Http.Client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken
            );

            return response.IsSuccessStatusCode ? response.Content.Headers.ContentLength : null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    private static async Task DownloadSequentialAsync(
        string url,
        string filePath,
        IProgress<double>? progress,
        CancellationToken cancellationToken
    )
    {
        using var response = await Http.Client.GetAsync(
            url,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken
        );

        response.EnsureSuccessStatusCode();

        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var destination = File.Create(filePath);
        await source.CopyToAsync(destination, cancellationToken);

        progress?.Report(1);
    }
}
