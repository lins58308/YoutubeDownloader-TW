using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Gress;
using YoutubeDownloader.Core.Utils;
using YoutubeExplode;
using YoutubeExplode.Videos;
using YoutubeExplode.Videos.ClosedCaptions;
using YoutubeExplode.Videos.Streams;

namespace YoutubeDownloader.Core.Downloading;

// An audio language that a video offers (for multi-track downloads).
public record AudioTrackOption(string Code, string Name, bool IsDefault);

// Streams for the in-app preview player: one combined stream when YouTube offers it,
// otherwise a picture-only stream plus a sound-only stream that the player keeps in step.
public record PreviewStreams(string VideoUrl, string? AudioUrl);

// Own download engine: streams are fetched with parallel segmented connections, then
// muxed by FFmpeg together with every selected audio track and subtitle track.
public class VideoDownloader(IReadOnlyList<Cookie>? cookies = null) : IDisposable
{
    private readonly YoutubeClient _youtube = new(Http.Client, cookies ?? []);

    // Clients made after the first one failed; disposed with this downloader
    private readonly List<YoutubeClient> _freshClients = [];

    // A fresh client that got through: later lookups for this download try it first
    private YoutubeClient? _workingClient;

    // How many new clients to try after the first one fails
    private const int FreshClientAttempts = 2;

    private static bool IsRetryable(Exception ex) =>
        ex is System.Net.Http.HttpRequestException or YoutubeExplode.Exceptions.YoutubeExplodeException
        && ex is not YoutubeExplode.Exceptions.VideoUnavailableException
        && ex is not OperationCanceledException;

    // Two kinds of refusal get a retry without the first client:
    // - A signed-in session can get HTTP 400 from the player API while the same public video
    //   plays without sign-in.
    // - YouTube can reject the visitor ID a client was given; every stream of every video
    //   then answers 403 for that client (YoutubeExplode issue #987). A new client gets a
    //   new visitor, which is usually accepted.
    // Signed in goes first (members-only and age-restricted videos need it).
    private async Task<StreamManifest> GetStreamManifestAsync(
        VideoId videoId,
        CancellationToken cancellationToken
    )
    {
        if (_workingClient is not null)
        {
            try
            {
                return await _workingClient.Videos.Streams.GetManifestAsync(videoId, cancellationToken);
            }
            catch (Exception ex) when (IsRetryable(ex))
            {
                _workingClient = null;
            }
        }

        Exception firstError;
        try
        {
            return await _youtube.Videos.Streams.GetManifestAsync(videoId, cancellationToken);
        }
        catch (Exception ex) when (IsRetryable(ex))
        {
            firstError = ex;
        }

        for (var i = 0; i < FreshClientAttempts; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var client = new YoutubeClient(Http.Client);
            _freshClients.Add(client);

            try
            {
                var manifest = await client.Videos.Streams.GetManifestAsync(videoId, cancellationToken);
                _workingClient = client;
                return manifest;
            }
            catch (Exception ex) when (IsRetryable(ex)) { }
        }

        // The first error is the most telling (for a signed-in session, the signed-in one)
        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(firstError);
        throw firstError;
    }

    // Videos picked up from a web page only carry an id and a title; fetch the rest
    // (channel, duration) so tags and progress are right. Falls back to what we have.
    public async Task<IVideo> CompleteVideoAsync(
        IVideo video,
        CancellationToken cancellationToken = default
    )
    {
        if (
            video is not Google.ApiVideo api
            || (api.IsDurationKnown && !string.IsNullOrEmpty(api.Author.ChannelTitle))
        )
            return video;

        try
        {
            return await _youtube.Videos.GetAsync(api.Id, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return video;
        }
    }

    public async Task<IReadOnlyList<VideoDownloadOption>> GetDownloadOptionsAsync(
        VideoId videoId,
        bool includeLanguageSpecificAudioStreams = true,
        CancellationToken cancellationToken = default
    )
    {
        var manifest = await GetStreamManifestAsync(videoId, cancellationToken);
        return VideoDownloadOption.ResolveAll(manifest, includeLanguageSpecificAudioStreams);
    }

    // For video editors (DaVinci Resolve): H.264 video + AAC audio in MP4, or AAC alone in
    // M4A. Editors decode these everywhere, unlike VP9/AV1/Opus, and nothing is re-encoded.
    // Picks the best H.264 picture up to maxHeight (YouTube's H.264 tops out at 1080p).
    public async Task<VideoDownloadOption> GetEditingOptionAsync(
        VideoId videoId,
        bool audioOnly,
        int maxHeight = 2160,
        CancellationToken cancellationToken = default
    )
    {
        var manifest = await GetStreamManifestAsync(videoId, cancellationToken);

        var audio =
            manifest
                .GetAudioOnlyStreams()
                .OrderByDescending(s => s.IsAudioLanguageDefault ?? true)
                .ThenByDescending(s => s.Container == Container.Mp4)
                .ThenByDescending(s => s.Bitrate)
                .FirstOrDefault()
            ?? throw new InvalidOperationException("This video has no audio stream.");

        if (audioOnly)
            return new VideoDownloadOption(new Container("m4a"), true, [audio]);

        static bool IsH264(IVideoStreamInfo s) =>
            s.VideoCodec.StartsWith("avc1", StringComparison.OrdinalIgnoreCase);

        var videos = manifest
            .GetVideoOnlyStreams()
            .Where(s => s.VideoQuality.MaxHeight <= maxHeight)
            .ToArray();

        var video =
            videos.Where(IsH264).OrderByDescending(s => s.VideoQuality).FirstOrDefault()
            ?? videos
                .Where(s => s.Container == Container.Mp4)
                .OrderByDescending(s => s.VideoQuality)
                .FirstOrDefault()
            ?? throw new InvalidOperationException("No MP4 video stream found for this video.");

        return new VideoDownloadOption(Container.Mp4, false, [video, audio]);
    }

    public async Task<PreviewStreams> GetPreviewStreamsAsync(
        VideoId videoId,
        CancellationToken cancellationToken = default
    )
    {
        var manifest = await GetStreamManifestAsync(videoId, cancellationToken);

        var muxed = manifest
            .GetMuxedStreams()
            .OrderByDescending(s => s.Container == Container.Mp4)
            .ThenByDescending(s => s.VideoQuality)
            .FirstOrDefault();

        if (muxed is not null)
            return new PreviewStreams(muxed.Url, null);

        // Up to 720p is plenty for a check and starts quickly; H.264 plays everywhere
        var video =
            manifest
                .GetVideoOnlyStreams()
                .Where(s => s.VideoQuality.MaxHeight <= 720)
                .OrderByDescending(s => s.Container == Container.Mp4)
                .ThenByDescending(s => s.VideoQuality)
                .FirstOrDefault()
            ?? manifest.GetVideoOnlyStreams().OrderBy(s => s.VideoQuality).FirstOrDefault()
            ?? throw new InvalidOperationException("No playable stream.");

        var audio = manifest
            .GetAudioOnlyStreams()
            .Where(s => s.AudioLanguage is null || s.IsAudioLanguageDefault == true)
            .OrderByDescending(s => s.Container == Container.Mp4)
            .ThenByDescending(s => s.Bitrate)
            .FirstOrDefault();

        return new PreviewStreams(video.Url, audio?.Url);
    }

    public async Task<IReadOnlyList<ClosedCaptionTrackInfo>> GetSubtitleTracksAsync(
        VideoId videoId,
        CancellationToken cancellationToken = default
    )
    {
        var manifest = await _youtube.Videos.ClosedCaptions.GetManifestAsync(
            videoId,
            cancellationToken
        );

        return manifest.Tracks;
    }

    // Distinct audio languages contained in a set of download options
    public static IReadOnlyList<AudioTrackOption> GetAudioTracks(
        IEnumerable<VideoDownloadOption> options
    ) =>
        options
            .SelectMany(o => o.StreamInfos)
            .OfType<AudioOnlyStreamInfo>()
            .Where(s => s.AudioLanguage is not null)
            .DistinctBy(s => s.AudioLanguage!.Value.Code)
            .OrderByDescending(s => s.IsAudioLanguageDefault == true)
            .ThenBy(s => s.AudioLanguage!.Value.Name, StringComparer.CurrentCulture)
            .Select(s => new AudioTrackOption(
                s.AudioLanguage!.Value.Code,
                s.AudioLanguage!.Value.Name,
                s.IsAudioLanguageDefault == true
            ))
            .ToArray();

    public async Task<VideoDownloadOption> GetBestDownloadOptionAsync(
        VideoId videoId,
        VideoDownloadPreference preference,
        bool includeLanguageSpecificAudioStreams = true,
        CancellationToken cancellationToken = default
    )
    {
        var options = await GetDownloadOptionsAsync(
            videoId,
            includeLanguageSpecificAudioStreams,
            cancellationToken
        );

        return preference.TryGetBestOption(options)
            ?? throw new InvalidOperationException("No suitable download option found.");
    }

    // Picks the streams of an option that match the requested audio languages.
    internal static (IStreamInfo? Video, IReadOnlyList<IStreamInfo> Audio) SelectStreams(
        VideoDownloadOption option,
        IReadOnlyCollection<string>? audioLanguageCodes
    )
    {
        // Muxed streams already contain audio
        var video = option.StreamInfos.FirstOrDefault(s => s is IVideoStreamInfo);
        var audio = option
            .StreamInfos.Where(s => s is IAudioStreamInfo && s is not IVideoStreamInfo)
            .ToArray();

        if (audioLanguageCodes is { Count: > 0 } && audio.Length > 1)
        {
            var filtered = audio
                .Where(s =>
                    s is IAudioStreamInfo { AudioLanguage: { } language }
                    && audioLanguageCodes.Contains(language.Code, StringComparer.OrdinalIgnoreCase)
                )
                .ToArray();

            if (filtered.Length > 0)
                audio = filtered;
        }

        // Single-track containers only keep the first (default) language
        if (option.Container == Container.Mp3 || option.Container.Name == "ogg")
            audio = audio.Take(1).ToArray();

        return (option.IsAudioOnly ? null : video, audio);
    }

    public async Task DownloadVideoAsync(
        string filePath,
        IVideo video,
        VideoDownloadOption downloadOption,
        IReadOnlyCollection<string>? audioLanguageCodes,
        IReadOnlyList<ClosedCaptionTrackInfo> subtitleTracks,
        string? ffmpegPath = null,
        int segmentCount = 4,
        IProgress<Percentage>? progress = null,
        CancellationToken cancellationToken = default
    )
    {
        var container = downloadOption.Container.Name;
        var (videoStream, audioStreams) = SelectStreams(downloadOption, audioLanguageCodes);

        var streams = new List<IStreamInfo>();
        if (videoStream is not null)
            streams.Add(videoStream);
        streams.AddRange(audioStreams);

        if (streams.Count == 0)
            throw new InvalidOperationException("The selected format has no downloadable streams.");

        // Subtitles can't go into audio-only files
        var subtitles = downloadOption.IsAudioOnly ? [] : subtitleTracks;

        var dirPath = Path.GetDirectoryName(Path.GetFullPath(filePath)) ?? ".";
        Directory.CreateDirectory(dirPath);

        // Temporary parts live next to the output so the final move never crosses drives
        var partsDirPath = Path.Combine(dirPath, $".{Path.GetFileName(filePath)}.parts");
        Directory.CreateDirectory(partsDirPath);

        try
        {
            var totalBytes = streams.Sum(s => Math.Max(1, s.Size.Bytes));
            var completedBytes = 0L;
            const double downloadWeight = 0.92;

            var inputs = new List<MuxInput>();

            for (var i = 0; i < streams.Count; i++)
            {
                var stream = streams[i];
                var partPath = Path.Combine(partsDirPath, $"{i}.{stream.Container.Name}");
                var streamBytes = Math.Max(1, stream.Size.Bytes);
                var bytesBefore = completedBytes;

                await SegmentedDownloader.DownloadAsync(
                    stream.Url,
                    stream.Size.Bytes,
                    partPath,
                    segmentCount,
                    new Progress<double>(p =>
                        progress?.Report(
                            Percentage.FromFraction(
                                downloadWeight * (bytesBefore + p * streamBytes) / totalBytes
                            )
                        )
                    ),
                    cancellationToken
                );

                completedBytes += streamBytes;

                inputs.Add(
                    stream is IVideoStreamInfo
                        ? new MuxInput(partPath, MuxInputKind.Video, stream.Container.Name)
                        : stream is IAudioStreamInfo { AudioLanguage: { } language } audioStream
                            ? new MuxInput(
                                partPath,
                                MuxInputKind.Audio,
                                stream.Container.Name,
                                language.Code,
                                language.Name,
                                audioStream.IsAudioLanguageDefault == true
                            )
                            : new MuxInput(partPath, MuxInputKind.Audio, stream.Container.Name)
                );
            }

            for (var i = 0; i < subtitles.Count; i++)
            {
                var track = subtitles[i];
                var subtitlePath = Path.Combine(partsDirPath, $"sub{i}.srt");

                try
                {
                    await _youtube.Videos.ClosedCaptions.DownloadAsync(
                        track,
                        subtitlePath,
                        null,
                        cancellationToken
                    );

                    inputs.Add(
                        new MuxInput(
                            subtitlePath,
                            MuxInputKind.Subtitle,
                            "srt",
                            track.Language.Code,
                            track.IsAutoGenerated
                                ? $"{track.Language.Name} (auto)"
                                : track.Language.Name
                        )
                    );
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A broken subtitle track shouldn't fail the whole download
                }
            }

            var outputPartPath = Path.Combine(partsDirPath, "output." + container);

            await MediaMuxer.MuxAsync(
                ffmpegPath ?? FFmpeg.TryGetCliFilePath() ?? "ffmpeg",
                inputs,
                outputPartPath,
                container,
                video.Duration,
                new Progress<double>(p =>
                    progress?.Report(Percentage.FromFraction(downloadWeight + (1 - downloadWeight) * p))
                ),
                cancellationToken
            );

            File.Move(outputPartPath, filePath, true);
            progress?.Report(Percentage.FromFraction(1));
        }
        finally
        {
            try
            {
                Directory.Delete(partsDirPath, true);
            }
            catch
            {
                // Best effort
            }
        }
    }

    public void Dispose()
    {
        _youtube.Dispose();
        foreach (var client in _freshClients)
            client.Dispose();
    }
}
