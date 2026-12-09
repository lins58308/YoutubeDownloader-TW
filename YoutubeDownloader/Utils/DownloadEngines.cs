using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Gress;
using Gress.Integrations;
using PowerKit.Extensions;
using YoutubeDownloader.Core.Downloading;
using YoutubeDownloader.Core.Utils;

namespace YoutubeDownloader.Utils;

// Which tool downloads links from sites other than YouTube.
public enum DownloadEngineKind
{
    Auto,
    YtDlp,
    GalleryDl,
    M3u8,
}

// One external downloader. The official builds ship inside the exe (see BundledFiles) and
// are unpacked into the per-user tools folder; from there they are refreshed weekly from
// their GitHub releases, since site changes break old versions quickly.
// Extra context for a download. IncludePlaylist: fetch every item when the link is a playlist.
// Referer: the page the link was found on (many stream hosts refuse requests without it).
// Title: a name to use when the engine can't find one (bare m3u8 manifests).
// ForEditing: formats video editors import directly (H.264 + AAC in MP4, AAC in M4A).
public record EngineOptions(
    bool IncludePlaylist = false,
    string? Referer = null,
    string? Title = null,
    bool ForEditing = false
)
{
    public static EngineOptions Default { get; } = new();
}

public abstract partial class DownloadEngine
{
    public abstract DownloadEngineKind Kind { get; }

    public abstract string Name { get; }

    public abstract string CliFileName { get; }

    // Can produce an audio-only file by itself; others are converted with FFmpeg afterwards
    public virtual bool SupportsAudioOnly => false;

    public string InstalledFilePath => Path.Combine(AppDirectories.ToolsDirectoryPath, CliFileName);

    public virtual string? TryGetCliFilePath() => AppDirectories.FindTool(CliFileName);

    public bool IsInstalled => TryGetCliFilePath() is not null;

    // A page title as a file name: invalid characters removed, length capped
    internal static string? SanitizeFileName(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return null;

        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(title.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');

        if (cleaned.Length > 120)
            cleaned = cleaned[..120].TrimEnd(' ', '.');

        return cleaned.Length > 0 ? cleaned : null;
    }

    // Parallel downloads from GitHub were seen to stall, so installs run one at a time
    private static readonly SemaphoreSlim InstallLock = new(1, 1);

    public async Task InstallAsync(
        IProgress<Percentage>? progress = null,
        CancellationToken cancellationToken = default
    )
    {
        await InstallLock.WaitAsync(cancellationToken);

        try
        {
            // Never hang forever on a dead connection
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));

            await InstallCoreAsync(progress, timeout.Token);

            // Archives keep the build date; stamp the install time so the weekly
            // refresh doesn't treat a fresh copy as stale
            if (File.Exists(InstalledFilePath))
                File.SetLastWriteTimeUtc(InstalledFilePath, DateTime.UtcNow);
        }
        finally
        {
            InstallLock.Release();
        }
    }

    protected abstract Task InstallCoreAsync(
        IProgress<Percentage>? progress,
        CancellationToken cancellationToken
    );

    // Downloads the link and returns the produced file (or null when it can't tell)
    public abstract Task<string?> DownloadAsync(
        string url,
        string outputDirectoryPath,
        bool audioOnly,
        int segmentCount,
        IProgress<Percentage>? progress,
        Action<string>? onTitleResolved,
        EngineOptions options,
        CancellationToken cancellationToken
    );

    // Engines this app knows about, in fallback order
    public static IReadOnlyList<DownloadEngine> All { get; } =
        [new YtDlpEngine(), new GalleryDlEngine(), new M3u8Engine()];

    public static DownloadEngine Get(DownloadEngineKind kind) =>
        All.FirstOrDefault(e => e.Kind == kind) ?? All[0];

    internal static bool IsStreamManifest(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (
            uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)
            || uri.AbsolutePath.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase)
        );

    // Engines to try for a link, best first. "Auto" picks by link type; an explicit choice
    // goes first. With fallback on, the other installed engines follow.
    public static IReadOnlyList<DownloadEngine> GetCandidates(
        string url,
        DownloadEngineKind preferred,
        bool fallback
    )
    {
        var order = new List<DownloadEngine>();

        if (preferred != DownloadEngineKind.Auto)
            order.Add(Get(preferred));

        // Raw HLS/DASH manifests (e.g. found by the browser) suit the stream downloader
        if (IsStreamManifest(url))
        {
            order.Add(Get(DownloadEngineKind.M3u8));
            order.Add(Get(DownloadEngineKind.YtDlp));
        }
        else
        {
            order.Add(Get(DownloadEngineKind.YtDlp));
            order.Add(Get(DownloadEngineKind.GalleryDl));
        }

        order.AddRange(All);
        var distinct = order.Distinct().ToList();

        if (!fallback)
            return distinct.Take(1).ToArray();

        // The first engine is always tried (it gets installed on demand); backups only
        // when they are already installed
        return distinct.Take(1).Concat(distinct.Skip(1).Where(e => e.IsInstalled)).ToArray();
    }

    // Refreshes installed engines that are older than maxAge (sites change constantly)
    public static async Task TryRefreshAllAsync(
        TimeSpan maxAge,
        CancellationToken cancellationToken = default
    )
    {
        foreach (var engine in All)
        {
            // Only engines that are present (shipped, installed or placed by the user)
            if (engine.TryGetCliFilePath() is not { } filePath)
                continue;

            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(filePath) < maxAge)
                continue;

            try
            {
                await engine.InstallAsync(null, cancellationToken);
            }
            catch
            {
                // Offline, rate-limited, or the old copy is busy: keep it and try next launch
            }
        }
    }

    // ---- Shared helpers ----

    protected static async Task DownloadFileAsync(
        string url,
        string filePath,
        IProgress<Percentage>? progress,
        CancellationToken cancellationToken
    )
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var tempFilePath = filePath + ".download";

        try
        {
            await Http.Client.DownloadAsync(url, tempFilePath, progress, cancellationToken);
            File.Move(tempFilePath, filePath, true);
        }
        finally
        {
            if (File.Exists(tempFilePath))
                File.Delete(tempFilePath);
        }
    }

    // Resolves the URL of a release asset through the GitHub API
    protected static async Task<string> GetLatestAssetUrlAsync(
        string repository,
        Func<string, bool> assetPredicate,
        CancellationToken cancellationToken
    )
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"https://api.github.com/repos/{repository}/releases/latest"
        );
        request.Headers.UserAgent.ParseAdd("YoutubeDownloader-TW");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");

        using var response = await Http.Client.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();

        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(cancellationToken)
        );

        foreach (var asset in document.RootElement.GetProperty("assets").EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString() ?? "";
            if (assetPredicate(name))
                return asset.GetProperty("browser_download_url").GetString()!;
        }

        throw new InvalidOperationException($"No suitable download found in {repository}.");
    }

    protected static string? GetFFmpegDirectory() =>
        Path.GetDirectoryName(FFmpeg.TryGetCliFilePath() ?? "") is { Length: > 0 } dir
            ? dir
            : null;

    protected static HashSet<string> SnapshotFiles(string directoryPath) =>
        Directory.Exists(directoryPath)
            ? Directory
                .EnumerateFiles(directoryPath, "*", SearchOption.AllDirectories)
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    // The newest media file that appeared in the folder during the download
    protected static string? FindNewFile(string directoryPath, HashSet<string> before) =>
        SnapshotFiles(directoryPath)
            .Where(f => !before.Contains(f))
            .Where(f =>
                !f.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
                && !f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
                && !f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                && !f.EndsWith(".log", StringComparison.OrdinalIgnoreCase)
            )
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();

    private static readonly string[] AudioExtensions = [".mp3", ".m4a", ".aac", ".opus", ".ogg", ".flac", ".wav"];

    // For engines that can't extract audio themselves: convert the result to MP3
    protected static async Task<string> ConvertToMp3Async(
        string filePath,
        CancellationToken cancellationToken
    )
    {
        if (AudioExtensions.Contains(Path.GetExtension(filePath), StringComparer.OrdinalIgnoreCase))
            return filePath;

        var ffmpegPath = FFmpeg.TryGetCliFilePath() ?? "ffmpeg";
        var outputPath = Path.ChangeExtension(filePath, ".mp3");

        var result = await RunAsync(
            ffmpegPath,
            ["-y", "-hide_banner", "-loglevel", "error", "-i", filePath, "-vn", "-c:a", "libmp3lame", "-q:a", "0", outputPath],
            Path.GetDirectoryName(filePath)!,
            null,
            null,
            cancellationToken
        );

        if (result.ExitCode != 0 || !File.Exists(outputPath))
            throw new InvalidOperationException("FFmpeg could not extract the audio.\n\n" + result.ErrorTail);

        File.Delete(filePath);
        return outputPath;
    }

    protected record RunResult(int ExitCode, string ErrorTail);

    [GeneratedRegex(@"(\d{1,3}(?:\.\d+)?)\s?%")]
    protected static partial Regex PercentRegex();

    protected static void ReportPercent(string line, IProgress<Percentage>? progress)
    {
        var match = PercentRegex().Match(line);
        if (
            match.Success
            && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var percent)
            && percent is >= 0 and <= 100
        )
        {
            progress?.Report(Percentage.FromFraction(percent / 100.0));
        }
    }

    // Runs a console tool; output is split on both \n and \r so progress bars that
    // redraw a single line still arrive as separate updates
    protected static async Task<RunResult> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        string workingDirectory,
        IReadOnlyDictionary<string, string>? environment,
        Action<string>? onLine,
        CancellationToken cancellationToken
    )
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        startInfo.Environment["PYTHONIOENCODING"] = "utf-8";
        startInfo.Environment["PYTHONUTF8"] = "1";
        startInfo.Environment["NO_COLOR"] = "1";

        if (environment is not null)
        {
            foreach (var (key, value) in environment)
                startInfo.Environment[key] = value;
        }

        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };
        process.Start();

        var errorLines = new List<string>();

        async Task PumpAsync(StreamReader reader, bool isError)
        {
            var buffer = new char[4096];
            var line = new StringBuilder();

            void Flush()
            {
                // Strip ANSI escapes that some tools print regardless of NO_COLOR
                var text = Regex.Replace(line.ToString(), @"\x1B\[[0-9;?]*[ -/]*[@-~]", "").Trim();
                line.Clear();

                if (text.Length == 0)
                    return;

                if (isError)
                {
                    lock (errorLines)
                    {
                        errorLines.Add(text);
                        if (errorLines.Count > 50)
                            errorLines.RemoveAt(0);
                    }
                }

                onLine?.Invoke(text);
            }

            int read;
            while ((read = await reader.ReadAsync(buffer, CancellationToken.None)) > 0)
            {
                for (var i = 0; i < read; i++)
                {
                    if (buffer[i] is '\n' or '\r')
                        Flush();
                    else
                        line.Append(buffer[i]);
                }
            }

            Flush();
        }

        var stdout = PumpAsync(process.StandardOutput, false);
        var stderr = PumpAsync(process.StandardError, true);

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

        await Task.WhenAll(stdout, stderr);

        string tail;
        lock (errorLines)
        {
            var errors = errorLines.Where(l => l.Contains("ERROR", StringComparison.OrdinalIgnoreCase)).TakeLast(3).ToArray();
            tail = string.Join('\n', errors.Length > 0 ? errors : errorLines.TakeLast(5));
        }

        return new RunResult(process.ExitCode, tail);
    }
}

// yt-dlp: the main engine, ~1800 video/audio sites
public class YtDlpEngine : DownloadEngine
{
    public override DownloadEngineKind Kind => DownloadEngineKind.YtDlp;

    public override string Name => "yt-dlp";

    public override string CliFileName => YtDlp.CliFileName;

    public override bool SupportsAudioOnly => true;

    public override string? TryGetCliFilePath() => YtDlp.TryGetCliFilePath();

    protected override Task InstallCoreAsync(
        IProgress<Percentage>? progress,
        CancellationToken cancellationToken
    ) => YtDlp.DownloadCliAsync(progress, cancellationToken);

    public override Task<string?> DownloadAsync(
        string url,
        string outputDirectoryPath,
        bool audioOnly,
        int segmentCount,
        IProgress<Percentage>? progress,
        Action<string>? onTitleResolved,
        EngineOptions options,
        CancellationToken cancellationToken
    ) =>
        YtDlp.DownloadAsync(
            url,
            outputDirectoryPath,
            audioOnly,
            segmentCount,
            progress,
            onTitleResolved,
            options.IncludePlaylist,
            options.Referer,
            cancellationToken,
            options.ForEditing
        );
}

// gallery-dl: images and galleries (Instagram, Pixiv, X, Pinterest, DeviantArt, ...)
public class GalleryDlEngine : DownloadEngine
{
    // Official standalone builds of gallery-dl
    private const string DownloadUrl =
        "https://github.com/gdl-org/builds/releases/latest/download/gallery-dl_windows.exe";

    public override DownloadEngineKind Kind => DownloadEngineKind.GalleryDl;

    public override string Name => "gallery-dl";

    public override string CliFileName => OperatingSystem.IsWindows() ? "gallery-dl.exe" : "gallery-dl";

    protected override Task InstallCoreAsync(
        IProgress<Percentage>? progress,
        CancellationToken cancellationToken
    )
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Install gallery-dl with your package manager.");

        return DownloadFileAsync(DownloadUrl, InstalledFilePath, progress, cancellationToken);
    }

    internal static IReadOnlyList<string> BuildArguments(string url, string outputDirectoryPath) =>
        ["--no-colors", "-D", outputDirectoryPath, "--", url];

    public override async Task<string?> DownloadAsync(
        string url,
        string outputDirectoryPath,
        bool audioOnly,
        int segmentCount,
        IProgress<Percentage>? progress,
        Action<string>? onTitleResolved,
        EngineOptions options,
        CancellationToken cancellationToken
    )
    {
        var cliFilePath =
            TryGetCliFilePath() ?? throw new FileNotFoundException("gallery-dl executable not found.");

        Directory.CreateDirectory(outputDirectoryPath);
        var before = SnapshotFiles(outputDirectoryPath);
        var fileCount = 0;

        var result = await RunAsync(
            cliFilePath,
            BuildArguments(url, outputDirectoryPath),
            outputDirectoryPath,
            null,
            line =>
            {
                // gallery-dl prints each saved file path; "# path" means it already existed
                var path = line.TrimStart('#', ' ');
                if (Path.IsPathRooted(path))
                {
                    fileCount++;
                    if (fileCount == 1)
                        onTitleResolved?.Invoke(Path.GetFileNameWithoutExtension(path));
                    // No total is known up front; show steady movement
                    progress?.Report(Percentage.FromFraction(1 - 1.0 / (fileCount + 1)));
                }
            },
            cancellationToken
        );

        if (result.ExitCode != 0 && fileCount == 0)
        {
            throw new InvalidOperationException(
                $"gallery-dl failed (exit code {result.ExitCode})."
                    + (result.ErrorTail.Length > 0 ? "\n\n" + result.ErrorTail : "")
            );
        }

        var newFile = FindNewFile(outputDirectoryPath, before);
        if (newFile is not null && audioOnly)
            newFile = await ConvertToMp3Async(newFile, cancellationToken);

        // Several files (an album): point at the folder
        return fileCount > 1 ? null : newFile;
    }
}

// N_m3u8DL-RE: HLS (.m3u8) and DASH (.mpd) stream downloader
public class M3u8Engine : DownloadEngine
{
    public override DownloadEngineKind Kind => DownloadEngineKind.M3u8;

    public override string Name => "N_m3u8DL-RE";

    public override string CliFileName => OperatingSystem.IsWindows() ? "N_m3u8DL-RE.exe" : "N_m3u8DL-RE";

    protected override async Task InstallCoreAsync(
        IProgress<Percentage>? progress,
        CancellationToken cancellationToken
    )
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Install N_m3u8DL-RE manually.");

        var assetUrl = await GetLatestAssetUrlAsync(
            "nilaoda/N_m3u8DL-RE",
            name =>
                name.Contains("win-x64", StringComparison.OrdinalIgnoreCase)
                && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase),
            cancellationToken
        );

        var archivePath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".zip");

        try
        {
            await Http.Client.DownloadAsync(assetUrl, archivePath, progress, cancellationToken);

            using var zip = ZipFile.OpenRead(archivePath);
            var entry =
                zip.Entries.FirstOrDefault(e =>
                    e.Name.Equals(CliFileName, StringComparison.OrdinalIgnoreCase)
                )
                ?? throw new InvalidOperationException($"'{CliFileName}' not found in the archive.");

            Directory.CreateDirectory(AppDirectories.ToolsDirectoryPath);
            var tempFilePath = InstalledFilePath + ".download";
            entry.ExtractToFile(tempFilePath, true);
            File.Move(tempFilePath, InstalledFilePath, true);
        }
        finally
        {
            if (File.Exists(archivePath))
                File.Delete(archivePath);
        }
    }

    internal static IReadOnlyList<string> BuildArguments(
        string url,
        string outputDirectoryPath,
        string tempDirectoryPath,
        string saveName,
        int segmentCount,
        string? ffmpegPath,
        string? referer = null
    )
    {
        var arguments = new List<string>
        {
            url,
            "--save-dir",
            outputDirectoryPath,
            "--save-name",
            saveName,
            "--tmp-dir",
            tempDirectoryPath,
            // Best video + best audio without asking
            "--auto-select",
            "--thread-count",
            Math.Clamp(segmentCount * 2, 2, 32).ToString(CultureInfo.InvariantCulture),
            "--del-after-done",
            "--no-log",
            "--ui-language",
            "en-US",
            "-M",
            "format=mp4",
        };

        if (!string.IsNullOrWhiteSpace(ffmpegPath))
        {
            arguments.Add("--ffmpeg-binary-path");
            arguments.Add(ffmpegPath);
        }

        if (!string.IsNullOrWhiteSpace(referer))
        {
            arguments.Add("-H");
            arguments.Add("Referer: " + referer);
        }

        return arguments;
    }

    public override async Task<string?> DownloadAsync(
        string url,
        string outputDirectoryPath,
        bool audioOnly,
        int segmentCount,
        IProgress<Percentage>? progress,
        Action<string>? onTitleResolved,
        EngineOptions options,
        CancellationToken cancellationToken
    )
    {
        var cliFilePath =
            TryGetCliFilePath() ?? throw new FileNotFoundException("N_m3u8DL-RE executable not found.");

        Directory.CreateDirectory(outputDirectoryPath);

        // Manifests rarely carry a title; name the file after the page time instead
        var saveName =
            SanitizeFileName(options.Title)
            ?? "stream_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        onTitleResolved?.Invoke(saveName);

        var tempDirectoryPath = Path.Combine(Path.GetTempPath(), "ytd-m3u8-" + Path.GetRandomFileName());
        var before = SnapshotFiles(outputDirectoryPath);

        try
        {
            var result = await RunAsync(
                cliFilePath,
                BuildArguments(
                    url,
                    outputDirectoryPath,
                    tempDirectoryPath,
                    saveName,
                    segmentCount,
                    FFmpeg.TryGetCliFilePath(),
                    options.Referer
                ),
                outputDirectoryPath,
                null,
                line => ReportPercent(line, progress),
                cancellationToken
            );

            var newFile = FindNewFile(outputDirectoryPath, before);

            if (result.ExitCode != 0 || newFile is null)
            {
                throw new InvalidOperationException(
                    $"N_m3u8DL-RE failed (exit code {result.ExitCode})."
                        + (result.ErrorTail.Length > 0 ? "\n\n" + result.ErrorTail : "")
                );
            }

            return audioOnly ? await ConvertToMp3Async(newFile, cancellationToken) : newFile;
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDirectoryPath))
                    Directory.Delete(tempDirectoryPath, true);
            }
            catch
            {
                // Best effort
            }
        }
    }
}
