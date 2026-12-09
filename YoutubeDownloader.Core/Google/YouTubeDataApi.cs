using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using YoutubeDownloader.Core.Utils;
using YoutubeExplode.Channels;
using YoutubeExplode.Common;
using YoutubeExplode.Videos;

namespace YoutubeDownloader.Core.Google;

// A video returned by the YouTube Data API, usable anywhere the app expects an IVideo.
public class ApiVideo(
    VideoId id,
    string title,
    Author author,
    TimeSpan? duration,
    IReadOnlyList<Thumbnail> thumbnails,
    bool isDurationKnown = true
) : IVideo
{
    // False when the source (e.g. a web page) didn't say; a null Duration then means
    // "unknown" rather than "live stream"
    public bool IsDurationKnown { get; } = isDurationKnown;

    public VideoId Id { get; } = id;

    public string Url => $"https://www.youtube.com/watch?v={Id}";

    public string Title { get; } = title;

    public Author Author { get; } = author;

    public TimeSpan? Duration { get; } = duration;

    public IReadOnlyList<Thumbnail> Thumbnails { get; } = thumbnails;
}

public record ApiPlaylist(string Id, string Title, int ItemCount, string? ThumbnailUrl);

// Minimal YouTube Data API v3 client for the signed-in user's own content.
public class YouTubeDataApi(Func<CancellationToken, Task<string>> getAccessTokenAsync)
{
    private const string BaseUrl = "https://www.googleapis.com/youtube/v3/";

    private async Task<JsonDocument> GetAsync(string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, BaseUrl + path);
        request.Headers.Authorization = new("Bearer", await getAccessTokenAsync(cancellationToken));

        using var response = await Http.Client.SendAsync(request, cancellationToken);
        var json = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var message = response.ReasonPhrase ?? "error";
            try
            {
                using var error = JsonDocument.Parse(json);
                message =
                    error.RootElement.GetProperty("error").GetProperty("message").GetString()
                    ?? message;
            }
            catch
            {
                // Keep the HTTP reason phrase
            }

            throw new HttpRequestException($"YouTube Data API: {message}", null, response.StatusCode);
        }

        return JsonDocument.Parse(json);
    }

    private static string? GetString(JsonElement element, params string[] path)
    {
        foreach (var name in path)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out element))
                return null;
        }

        return element.ValueKind == JsonValueKind.String ? element.GetString() : null;
    }

    private static IReadOnlyList<Thumbnail> ParseThumbnails(JsonElement snippet)
    {
        if (!snippet.TryGetProperty("thumbnails", out var thumbnails))
            return [];

        return thumbnails
            .EnumerateObject()
            .Select(p => new Thumbnail(
                GetString(p.Value, "url") ?? "",
                new Resolution(
                    p.Value.TryGetProperty("width", out var w) ? w.GetInt32() : 0,
                    p.Value.TryGetProperty("height", out var h) ? h.GetInt32() : 0
                )
            ))
            .Where(t => !string.IsNullOrWhiteSpace(t.Url))
            .ToArray();
    }

    private static TimeSpan? ParseDuration(string? isoDuration)
    {
        if (string.IsNullOrWhiteSpace(isoDuration))
            return null;

        try
        {
            return XmlConvert.ToTimeSpan(isoDuration);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static ApiVideo? ParseVideo(string? videoId, JsonElement snippet, string? isoDuration)
    {
        if (string.IsNullOrWhiteSpace(videoId) || VideoId.TryParse(videoId) is not { } id)
            return null;

        // Deleted/private videos in a list have no owner; an empty id must not throw
        var channelId =
            ChannelId.TryParse(GetString(snippet, "videoOwnerChannelId") ?? GetString(snippet, "channelId"))
            ?? default;
        var channelTitle =
            GetString(snippet, "videoOwnerChannelTitle") ?? GetString(snippet, "channelTitle") ?? "";

        return new ApiVideo(
            id,
            GetString(snippet, "title") ?? id.Value,
            new Author(channelId, channelTitle),
            ParseDuration(isoDuration),
            ParseThumbnails(snippet)
        );
    }

    public async Task<IReadOnlyList<ApiPlaylist>> GetMyPlaylistsAsync(
        CancellationToken cancellationToken = default
    )
    {
        var result = new List<ApiPlaylist>();
        string? pageToken = null;

        do
        {
            using var document = await GetAsync(
                "playlists?part=snippet,contentDetails&mine=true&maxResults=50"
                    + (pageToken is not null ? "&pageToken=" + Uri.EscapeDataString(pageToken) : ""),
                cancellationToken
            );

            foreach (var item in document.RootElement.GetProperty("items").EnumerateArray())
            {
                var snippet = item.GetProperty("snippet");
                result.Add(
                    new ApiPlaylist(
                        GetString(item, "id") ?? "",
                        GetString(snippet, "title") ?? "",
                        item.TryGetProperty("contentDetails", out var details)
                        && details.TryGetProperty("itemCount", out var count)
                            ? count.GetInt32()
                            : 0,
                        ParseThumbnails(snippet).OrderByDescending(t => t.Resolution.Area).FirstOrDefault()?.Url
                    )
                );
            }

            pageToken = GetString(document.RootElement, "nextPageToken");
        } while (pageToken is not null && result.Count < 500);

        return result;
    }

    public async Task<IReadOnlyList<ApiVideo>> GetPlaylistVideosAsync(
        string playlistId,
        int maxResults = 500,
        CancellationToken cancellationToken = default
    )
    {
        var result = new List<ApiVideo>();
        string? pageToken = null;

        do
        {
            using var document = await GetAsync(
                $"playlistItems?part=snippet,contentDetails&maxResults=50&playlistId={Uri.EscapeDataString(playlistId)}"
                    + (pageToken is not null ? "&pageToken=" + Uri.EscapeDataString(pageToken) : ""),
                cancellationToken
            );

            foreach (var item in document.RootElement.GetProperty("items").EnumerateArray())
            {
                var snippet = item.GetProperty("snippet");
                var videoId = GetString(item, "contentDetails", "videoId")
                    ?? GetString(snippet, "resourceId", "videoId");

                if (ParseVideo(videoId, snippet, null) is { } video)
                    result.Add(video);
            }

            pageToken = GetString(document.RootElement, "nextPageToken");
        } while (pageToken is not null && result.Count < maxResults);

        return result;
    }

    public async Task<IReadOnlyList<ApiVideo>> GetLikedVideosAsync(
        int maxResults = 200,
        CancellationToken cancellationToken = default
    )
    {
        var result = new List<ApiVideo>();
        string? pageToken = null;

        do
        {
            using var document = await GetAsync(
                "videos?part=snippet,contentDetails&myRating=like&maxResults=50"
                    + (pageToken is not null ? "&pageToken=" + Uri.EscapeDataString(pageToken) : ""),
                cancellationToken
            );

            foreach (var item in document.RootElement.GetProperty("items").EnumerateArray())
            {
                if (
                    ParseVideo(
                        GetString(item, "id"),
                        item.GetProperty("snippet"),
                        GetString(item, "contentDetails", "duration")
                    )
                    is { } video
                )
                {
                    result.Add(video);
                }
            }

            pageToken = GetString(document.RootElement, "nextPageToken");
        } while (pageToken is not null && result.Count < maxResults);

        return result;
    }
}
