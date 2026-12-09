using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Gress;
using Gress.Integrations;
using PowerKit.Extensions;
using YoutubeDownloader.Core.Downloading;
using YoutubeDownloader.Core.Utils;

namespace YoutubeDownloader.Utils;

// Thin wrapper around a bundled yt-dlp executable, used to download media from
// sites that are not covered by YoutubeExplode (Bilibili, X, Vimeo, TikTok, ...).
public static partial class YtDlp
{
    private const string TitlePrefix = "@@TITLE:";
    private const string FilePrefix = "@@FILE:";

    public static string CliFileName { get; } =
        OperatingSystem.IsWindows() ? "yt-dlp.exe" : "yt-dlp";

    private const string DownloadUrl =
        "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";

    public static string? TryGetCliFilePath() => AppDirectories.FindTool(CliFileName);

    // Fetches the official Windows build into the per-user tools folder
    public static async Task DownloadCliAsync(
        IProgress<Percentage>? progress = null,
        CancellationToken cancellationToken = default
    )
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Install yt-dlp with your package manager.");

        Directory.CreateDirectory(AppDirectories.ToolsDirectoryPath);

        var filePath = Path.Combine(AppDirectories.ToolsDirectoryPath, CliFileName);
        var tempFilePath = filePath + ".download";

        try
        {
            await Http.Client.DownloadAsync(DownloadUrl, tempFilePath, progress, cancellationToken);
            File.Move(tempFilePath, filePath, true);
        }
        finally
        {
            if (File.Exists(tempFilePath))
                File.Delete(tempFilePath);
        }
    }

    [GeneratedRegex(@"\[download\]\s+(\d{1,3}(?:\.\d+)?)%")]
    private static partial Regex ProgressRegex();

    [GeneratedRegex(@"\[download\] Downloading (?:item|video) (\d+) of (\d+)")]
    private static partial Regex PlaylistItemRegex();

    internal static IReadOnlyList<string> BuildArguments(
        string url,
        string outputDirectoryPath,
        bool audioOnly,
        int segmentCount = 4,
        bool includePlaylist = false,
        string? referer = null,
        bool forEditing = false
    )
    {
        var ffmpegDirectoryPath =
            Path.GetDirectoryName(FFmpeg.TryGetCliFilePath() ?? "") is { Length: > 0 } dir
                ? dir
                : AppContext.BaseDirectory;

        var arguments = new List<string>
        {
            "--encoding",
            "utf-8",
            "--no-mtime",
            "--newline",
            includePlaylist ? "--yes-playlist" : "--no-playlist",
            "--no-colors",
            // Segmented download: fetch DASH/HLS fragments in parallel
            "--concurrent-fragments",
            Math.Clamp(segmentCount, 1, 16).ToString(CultureInfo.InvariantCulture),
            "--ffmpeg-location",
            ffmpegDirectoryPath,
            "-o",
            Path.Combine(outputDirectoryPath, "%(title).180B.%(ext)s"),
            "--no-simulate",
            "--print",
            "before_dl:" + TitlePrefix + "%(title)s",
            "--print",
            "after_move:" + FilePrefix + "%(filepath)s",
        };

        // For video editors (DaVinci Resolve): prefer H.264 + AAC, which they always decode
        if (audioOnly)
        {
            arguments.AddRange(
                forEditing
                    ? ["-x", "--audio-format", "m4a", "--audio-quality", "0"]
                    : ["-x", "--audio-format", "mp3", "--audio-quality", "0"]
            );
        }
        else
        {
            if (forEditing)
                arguments.AddRange(["-S", "vcodec:h264,res,acodec:m4a"]);

            arguments.AddRange(["--merge-output-format", "mp4"]);
        }

        if (!string.IsNullOrWhiteSpace(referer))
            arguments.AddRange(["--add-headers", "Referer:" + referer]);

        arguments.Add("--");
        arguments.Add(url);

        return arguments;
    }

    public static async Task<string?> DownloadAsync(
        string url,
        string outputDirectoryPath,
        bool audioOnly,
        int segmentCount,
        IProgress<Percentage>? progress,
        Action<string>? onTitleResolved = null,
        bool includePlaylist = false,
        string? referer = null,
        CancellationToken cancellationToken = default,
        bool forEditing = false
    )
    {
        var cliFilePath =
            TryGetCliFilePath() ?? throw new FileNotFoundException("yt-dlp executable not found.");

        Directory.CreateDirectory(outputDirectoryPath);

        var startInfo = new ProcessStartInfo
        {
            FileName = cliFilePath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = outputDirectoryPath,
            // yt-dlp otherwise writes in the console code page (e.g. CP950), which mangles
            // non-ASCII titles and file paths
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        startInfo.Environment["PYTHONIOENCODING"] = "utf-8";
        startInfo.Environment["PYTHONUTF8"] = "1";

        foreach (var argument in BuildArguments(url, outputDirectoryPath, audioOnly, segmentCount, includePlaylist, referer, forEditing))
            startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };

        string? finalFilePath = null;
        var fileCount = 0;

        // Playlists: "[download] Downloading item 3 of 10" frames the per-item percentages
        var itemIndex = 1;
        var itemCount = 1;
        var errorBuffer = new List<string>();

        process.OutputDataReceived += (_, e) =>
        {
            if (string.IsNullOrEmpty(e.Data))
                return;

            var line = e.Data.Trim();

            if (line.StartsWith(TitlePrefix, StringComparison.Ordinal))
            {
                var title = line[TitlePrefix.Length..];
                onTitleResolved?.Invoke(itemCount > 1 ? $"[{itemIndex}/{itemCount}] {title}" : title);
                return;
            }

            if (line.StartsWith(FilePrefix, StringComparison.Ordinal))
            {
                finalFilePath = line[FilePrefix.Length..];
                fileCount++;
                return;
            }

            var item = PlaylistItemRegex().Match(line);
            if (
                item.Success
                && int.TryParse(item.Groups[1].Value, CultureInfo.InvariantCulture, out var index)
                && int.TryParse(item.Groups[2].Value, CultureInfo.InvariantCulture, out var count)
                && count > 0
            )
            {
                itemIndex = Math.Clamp(index, 1, count);
                itemCount = count;
                progress?.Report(Percentage.FromFraction((itemIndex - 1.0) / itemCount));
                return;
            }

            var match = ProgressRegex().Match(line);
            if (
                match.Success
                && double.TryParse(
                    match.Groups[1].Value,
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var percent
                )
            )
            {
                var fraction = Math.Clamp(percent / 100.0, 0, 1);
                progress?.Report(Percentage.FromFraction((itemIndex - 1 + fraction) / itemCount));
            }
        };

        process.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrEmpty(e.Data))
                return;

            lock (errorBuffer)
                errorBuffer.Add(e.Data);
        };

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(true);
            }
            catch
            {
                // Ignore
            }

            throw;
        }

        if (process.ExitCode != 0)
        {
            string? message;
            lock (errorBuffer)
            {
                message =
                    errorBuffer.Count > 0
                        ? string.Join('\n', errorBuffer.Where(l => l.Contains("ERROR")).TakeLast(3))
                        : null;

                if (string.IsNullOrWhiteSpace(message) && errorBuffer.Count > 0)
                    message = string.Join('\n', errorBuffer.TakeLast(5));
            }

            throw new InvalidOperationException(
                $"yt-dlp failed (exit code {process.ExitCode})."
                    + (!string.IsNullOrWhiteSpace(message) ? "\n\n" + message : "")
            );
        }

        // Several files (a playlist): no single file to point at, the folder is opened instead
        if (fileCount > 1)
            return null;

        return finalFilePath is not null && File.Exists(finalFilePath) ? finalFilePath : null;
    }
}
