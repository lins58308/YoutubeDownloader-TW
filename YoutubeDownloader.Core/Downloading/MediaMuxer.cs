using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace YoutubeDownloader.Core.Downloading;

public enum MuxInputKind
{
    Video,
    Audio,
    Subtitle,
}

// One downloaded file that goes into the output, with its stream metadata.
public record MuxInput(
    string FilePath,
    MuxInputKind Kind,
    string? Container = null,
    string? LanguageCode = null,
    string? Title = null,
    bool IsDefault = false
);

// Combines separately downloaded video, audio and subtitle files into one container with FFmpeg.
// Streams are copied whenever the target container can hold them, and only re-encoded otherwise.
public static class MediaMuxer
{
    // ISO 639-1 → ISO 639-2 (what most players read from the "language" tag)
    private static readonly Dictionary<string, string> LanguageCodes = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        ["en"] = "eng",
        ["zh"] = "chi",
        ["ja"] = "jpn",
        ["ko"] = "kor",
        ["es"] = "spa",
        ["fr"] = "fre",
        ["de"] = "ger",
        ["it"] = "ita",
        ["pt"] = "por",
        ["ru"] = "rus",
        ["ar"] = "ara",
        ["hi"] = "hin",
        ["id"] = "ind",
        ["th"] = "tha",
        ["vi"] = "vie",
        ["tr"] = "tur",
        ["pl"] = "pol",
        ["nl"] = "dut",
        ["uk"] = "ukr",
        ["ms"] = "may",
    };

    private static string? ToIso6392(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return null;

        var primary = code.Split('-', '_')[0];
        return LanguageCodes.TryGetValue(primary, out var mapped) ? mapped : primary.ToLowerInvariant();
    }

    private static string GetAudioCodec(string outputContainer, string? inputContainer) =>
        outputContainer switch
        {
            "mkv" => "copy",
            "mp3" => "libmp3lame",
            "ogg" => "libvorbis",
            "webm" => inputContainer == "webm" ? "copy" : "libopus",
            "mp4" or "m4a" => inputContainer is "mp4" or "m4a" ? "copy" : "aac",
            _ => "copy",
        };

    private static string GetSubtitleCodec(string outputContainer) =>
        outputContainer switch
        {
            "mp4" => "mov_text",
            "webm" => "webvtt",
            _ => "srt",
        };

    internal static IReadOnlyList<string> BuildArguments(
        IReadOnlyList<MuxInput> inputs,
        string outputFilePath,
        string outputContainer
    )
    {
        var isAudioOnlyOutput = outputContainer is "mp3" or "ogg" or "m4a";

        // Containers that only hold a single audio stream and no video or subtitles
        var effectiveInputs = isAudioOnlyOutput
            ? inputs.Where(i => i.Kind == MuxInputKind.Audio).Take(1).ToArray()
            : inputs.ToArray();

        var args = new List<string>
        {
            "-hide_banner",
            "-nostdin",
            "-y",
            "-loglevel",
            "error",
            "-progress",
            "pipe:1",
            "-nostats",
        };

        foreach (var input in effectiveInputs)
        {
            args.Add("-i");
            args.Add(input.FilePath);
        }

        for (var i = 0; i < effectiveInputs.Length; i++)
        {
            args.Add("-map");
            args.Add(i.ToString(CultureInfo.InvariantCulture));
        }

        var audioIndex = 0;
        var subtitleIndex = 0;

        foreach (var input in effectiveInputs)
        {
            switch (input.Kind)
            {
                case MuxInputKind.Video:
                    args.AddRange(["-c:v", "copy"]);
                    break;

                case MuxInputKind.Audio:
                {
                    var spec = $"a:{audioIndex}";
                    var codec = GetAudioCodec(outputContainer, input.Container);
                    args.AddRange([$"-c:{spec}", codec]);

                    if (codec == "libmp3lame" || codec == "libvorbis")
                        args.AddRange([$"-q:{spec}", "2"]);
                    else if (codec is "aac" or "libopus")
                        args.AddRange([$"-b:{spec}", "192k"]);

                    if (ToIso6392(input.LanguageCode) is { } lang)
                        args.AddRange([$"-metadata:s:{spec}", $"language={lang}"]);

                    if (!string.IsNullOrWhiteSpace(input.Title))
                        args.AddRange([$"-metadata:s:{spec}", $"title={input.Title}"]);

                    if (!isAudioOnlyOutput)
                        args.AddRange([$"-disposition:{spec}", audioIndex == 0 ? "default" : "0"]);

                    audioIndex++;
                    break;
                }

                case MuxInputKind.Subtitle:
                {
                    var spec = $"s:{subtitleIndex}";
                    args.AddRange([$"-c:{spec}", GetSubtitleCodec(outputContainer)]);

                    if (ToIso6392(input.LanguageCode) is { } lang)
                        args.AddRange([$"-metadata:s:{spec}", $"language={lang}"]);

                    if (!string.IsNullOrWhiteSpace(input.Title))
                        args.AddRange([$"-metadata:s:{spec}", $"title={input.Title}"]);

                    subtitleIndex++;
                    break;
                }
            }
        }

        if (outputContainer is "mp4" or "m4a")
            args.AddRange(["-movflags", "+faststart"]);

        // Some sources carry timestamps that MP4 rejects; this keeps them consistent
        args.AddRange(["-max_interleave_delta", "0"]);

        args.AddRange(["-f", outputContainer switch
        {
            "mkv" => "matroska",
            "m4a" => "mp4",
            _ => outputContainer,
        }]);

        args.Add(outputFilePath);
        return args;
    }

    public static async Task MuxAsync(
        string ffmpegPath,
        IReadOnlyList<MuxInput> inputs,
        string outputFilePath,
        string outputContainer,
        TimeSpan? duration = null,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default
    )
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (var argument in BuildArguments(inputs, outputFilePath, outputContainer))
            startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };
        var errors = new StringBuilder();

        process.OutputDataReceived += (_, e) =>
        {
            // -progress output: "out_time_us=12345678"
            if (
                duration is { TotalMicroseconds: > 0 } total
                && e.Data?.StartsWith("out_time_us=", StringComparison.Ordinal) == true
                && long.TryParse(e.Data.AsSpan(12), out var micros)
            )
            {
                progress?.Report(Math.Clamp(micros / total.TotalMicroseconds, 0, 1));
            }
        };

        process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
                lock (errors)
                    errors.AppendLine(e.Data);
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
            string message;
            lock (errors)
                message = errors.ToString().Trim();

            throw new InvalidOperationException(
                $"FFmpeg failed (exit code {process.ExitCode})."
                    + (message.Length > 0 ? "\n\n" + message : "")
            );
        }

        progress?.Report(1);
    }
}
