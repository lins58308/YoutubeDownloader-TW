using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using YoutubeDownloader.Core.Utils;
using YoutubeExplode;
using YoutubeExplode.Channels;
using YoutubeExplode.Common;
using YoutubeExplode.Playlists;
using YoutubeExplode.Videos;

namespace YoutubeDownloader.Core.Resolving;

// Cookies come from the in-app Google sign-in; they unlock private, members-only and
// age-restricted content, plus the account's own Watch Later / Liked playlists.
public class QueryResolver(IReadOnlyList<Cookie>? cookies = null) : IDisposable
{
    private readonly YoutubeClient _youtube = new(Http.Client, cookies ?? []);
    private readonly bool _isSignedIn = cookies is { Count: > 0 };

    private async Task<QueryResult?> TryResolvePlaylistAsync(
        string query,
        CancellationToken cancellationToken = default
    )
    {
        if (PlaylistId.TryParse(query) is not { } playlistId)
            return null;

        // Personal system playlists (Watch Later, Liked...) need a signed-in session
        if (!_isSignedIn && (playlistId == "WL" || playlistId == "LL" || playlistId == "LM"))
            return null;

        var playlist = await _youtube.Playlists.GetAsync(playlistId, cancellationToken);
        var videos = await _youtube.Playlists.GetVideosAsync(playlistId, cancellationToken);

        return new QueryResult(QueryResultKind.Playlist, playlist.Title, videos);
    }

    private async Task<QueryResult?> TryResolveVideoAsync(
        string query,
        CancellationToken cancellationToken = default
    )
    {
        if (VideoId.TryParse(query) is not { } videoId)
            return null;

        var video = await _youtube.Videos.GetAsync(videoId, cancellationToken);
        return new QueryResult(QueryResultKind.Video, video.Title, [video]);
    }

    private async Task<QueryResult?> TryResolveChannelAsync(
        string query,
        CancellationToken cancellationToken = default
    )
    {
        if (ChannelId.TryParse(query) is { } channelId)
        {
            var channel = await _youtube.Channels.GetAsync(channelId, cancellationToken);
            var videos = await _youtube.Channels.GetUploadsAsync(channelId, cancellationToken);

            return new QueryResult(QueryResultKind.Channel, channel.Title, videos);
        }

        if (ChannelHandle.TryParse(query) is { } channelHandle)
        {
            var channel = await _youtube.Channels.GetByHandleAsync(
                channelHandle,
                cancellationToken
            );

            var videos = await _youtube.Channels.GetUploadsAsync(channel.Id, cancellationToken);

            return new QueryResult(QueryResultKind.Channel, channel.Title, videos);
        }

        if (UserName.TryParse(query) is { } userName)
        {
            var channel = await _youtube.Channels.GetByUserAsync(userName, cancellationToken);
            var videos = await _youtube.Channels.GetUploadsAsync(channel.Id, cancellationToken);

            return new QueryResult(QueryResultKind.Channel, channel.Title, videos);
        }

        if (ChannelSlug.TryParse(query) is { } channelSlug)
        {
            var channel = await _youtube.Channels.GetBySlugAsync(channelSlug, cancellationToken);
            var videos = await _youtube.Channels.GetUploadsAsync(channel.Id, cancellationToken);

            return new QueryResult(QueryResultKind.Channel, channel.Title, videos);
        }

        return null;
    }

    public async Task<QueryResult> SearchAsync(
        string query,
        int maxResults = 30,
        CancellationToken cancellationToken = default
    )
    {
        var videos = await _youtube
            .Search.GetVideosAsync(query, cancellationToken)
            .CollectAsync(maxResults);

        return new QueryResult(QueryResultKind.Search, query, videos);
    }

    private Task<QueryResult> ResolveSearchAsync(
        string query,
        CancellationToken cancellationToken = default
    ) => SearchAsync(query, 30, cancellationToken);

    // A video link that also carries a playlist (watch?v=...&list=...) resolves to the whole
    // playlist when wholePlaylist is set, otherwise to just that video. Lists YouTube won't
    // hand out (private, some auto-generated mixes) fall back to the video itself.
    public async Task<QueryResult> ResolveAsync(
        string query,
        CancellationToken cancellationToken = default
    ) => await ResolveAsync(query, true, cancellationToken);

    public async Task<QueryResult> ResolveAsync(
        string query,
        bool wholePlaylist,
        CancellationToken cancellationToken = default
    )
    {
        // If the query starts with a question mark, it's always treated as a search query
        if (query.StartsWith('?'))
            return await ResolveSearchAsync(query[1..], cancellationToken);

        var hasVideo = VideoId.TryParse(query) is not null;

        QueryResult? playlist = null;
        if (wholePlaylist || !hasVideo)
        {
            try
            {
                playlist = await TryResolvePlaylistAsync(query, cancellationToken);
            }
            catch (YoutubeExplode.Exceptions.YoutubeExplodeException) when (hasVideo)
            {
                // Keep going with the video
            }

            // An empty list (e.g. a mix YouTube only builds in its player) is no use either
            if (playlist is { Videos.Count: 0 } && hasVideo)
                playlist = null;
        }

        return playlist
            ?? await TryResolveVideoAsync(query, cancellationToken)
            ?? await TryResolveChannelAsync(query, cancellationToken)
            ?? await ResolveSearchAsync(query, cancellationToken);
    }

    public void Dispose() => _youtube.Dispose();
}
