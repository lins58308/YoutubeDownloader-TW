using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Gress;
using YoutubeDownloader.Core.Downloading;
using YoutubeDownloader.Core.Resolving;
using YoutubeDownloader.Services;
using YoutubeDownloader.Utils.Extensions;
using YoutubeDownloader.ViewModels.Components;

namespace YoutubeDownloader.Utils;

// Windowless download for video editors (the DaVinci Resolve panel):
//
//   YoutubeDownloader.exe --editor-fetch <url> --out <folder> [--audio]
//
// Downloads one video (or only its sound) in a format editors import directly (H.264 + AAC
// MP4, or AAC M4A), using the same engines and Google sign-in as the app, and reports on
// stdout as JSON lines:
//   {"type":"title","value":"..."}  {"type":"progress","value":0.42}
//   {"type":"done","file":"C:\\...\\clip.mp4"}  {"type":"error","message":"..."}
// Exit code 0 on success, 1 on failure.
internal static class EditorBridge
{
    public const string Switch = "--editor-fetch";

    public static bool IsRequested(string[] args) =>
        args.Length > 0 && string.Equals(args[0], Switch, StringComparison.OrdinalIgnoreCase);

    public static int Run(string[] args)
    {
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false))
        {
            AutoFlush = true,
        };

        void Emit(object message)
        {
            lock (output)
                output.WriteLine(JsonSerializer.Serialize(message, EditorBridgeJson.Default.Options));
        }

        var url = args.Length > 1 ? args[1] : null;
        var outputDirectoryPath = GetOption(args, "--out");
        var audioOnly = args.Any(a => string.Equals(a, "--audio", StringComparison.OrdinalIgnoreCase));

        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(outputDirectoryPath))
        {
            Emit(new Dictionary<string, object> { ["type"] = "error", ["message"] = "Usage: --editor-fetch <url> --out <folder> [--audio]" });
            return 1;
        }

        try
        {
            // Off the STA main thread
            var filePath = Task.Run(() => FetchAsync(url.Trim(), outputDirectoryPath, audioOnly, Emit))
                .GetAwaiter()
                .GetResult();

            Emit(new Dictionary<string, object> { ["type"] = "done", ["file"] = filePath });
            return 0;
        }
        catch (Exception ex)
        {
            Emit(new Dictionary<string, object> { ["type"] = "error", ["message"] = ex.Message, ["detail"] = ex.ToString() });
            return 1;
        }
    }

    private static string? GetOption(string[] args, string name)
    {
        var index = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private static async Task<string> FetchAsync(
        string url,
        string outputDirectoryPath,
        bool audioOnly,
        Action<object> emit
    )
    {
        Directory.CreateDirectory(outputDirectoryPath);

        var settings = new SettingsService();
        try
        {
            settings.Load();
        }
        catch
        {
            // Defaults are fine
        }

        // Reported inline (not via Progress<T>, which posts to the thread pool out of order)
        var lastReported = -1;
        var syncProgress = new InlineProgress(p =>
        {
            var permille = (int)Math.Round(p.Fraction * 1000);
            if (Interlocked.Exchange(ref lastReported, permille) == permille)
                return;

            emit(new Dictionary<string, object> { ["type"] = "progress", ["value"] = permille / 1000.0 });
        });

        void ReportTitle(string title) =>
            emit(new Dictionary<string, object> { ["type"] = "title", ["value"] = title });

        if (DashboardViewModel.IsYouTubeUrl(url))
        {
            var cookies = new YouTubeSessionService(settings).Cookies;

            using var resolver = new QueryResolver(cookies);
            var result = await resolver.ResolveAsync(url, false);
            var video =
                result.Videos.FirstOrDefault()
                ?? throw new InvalidOperationException("No video found at this link.");

            using var downloader = new VideoDownloader(cookies);
            video = await downloader.CompleteVideoAsync(video);
            ReportTitle(video.Title);

            var option = await downloader.GetEditingOptionAsync(video.Id, audioOnly);
            var fileName =
                (DownloadEngine.SanitizeFileName(video.Title) ?? video.Id.Value)
                + (audioOnly ? ".m4a" : ".mp4");
            var filePath = Path.EnsureUniqueFilePath(Path.Combine(outputDirectoryPath, fileName));

            try
            {
                await downloader.DownloadVideoAsync(
                    filePath,
                    video,
                    option,
                    null,
                    [],
                    settings.FFmpegFilePath,
                    settings.SegmentCount,
                    syncProgress
                );
            }
            catch
            {
                try
                {
                    File.Delete(filePath);
                }
                catch
                {
                    // Ignore
                }

                throw;
            }

            return filePath;
        }

        // Other sites: the same engines and fallback order as the app
        var candidates = DownloadEngine
            .GetCandidates(url, DownloadEngineKind.Auto, true)
            .Where(e => e.IsInstalled)
            .ToArray();

        if (candidates.Length == 0)
            throw new InvalidOperationException("No download engine is available for this link.");

        var failures = new List<string>();
        foreach (var engine in candidates)
        {
            try
            {
                var filePath = await engine.DownloadAsync(
                    url,
                    outputDirectoryPath,
                    audioOnly,
                    settings.SegmentCount,
                    syncProgress,
                    ReportTitle,
                    new EngineOptions(ForEditing: true),
                    CancellationToken.None
                );

                if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
                    return filePath;

                failures.Add($"[{engine.Name}] no file was produced");
            }
            catch (Exception ex)
            {
                failures.Add($"[{engine.Name}] {ex.Message}");
            }
        }

        throw new InvalidOperationException(string.Join("\n", failures));
    }

    private sealed class InlineProgress(Action<Percentage> report) : IProgress<Percentage>
    {
        public void Report(Percentage value) => report(value);
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, object>))]
[System.Text.Json.Serialization.JsonSerializable(typeof(double))]
[System.Text.Json.Serialization.JsonSerializable(typeof(string))]
internal partial class EditorBridgeJson : System.Text.Json.Serialization.JsonSerializerContext;
