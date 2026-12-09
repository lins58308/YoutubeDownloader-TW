using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YoutubeDownloader.Framework;
using YoutubeDownloader.Localization;
using YoutubeDownloader.Services;
using YoutubeDownloader.Utils;
using YoutubeDownloader.Core.Google;
using YoutubeExplode.Channels;
using YoutubeExplode.Common;
using YoutubeExplode.Videos;

namespace YoutubeDownloader.ViewModels.Components;

public enum BrowserAction
{
    Navigate,
    Back,
    Forward,
    Reload,
    Recreate,
}

// A downloadable media item found on the current page. VideoId is set for YouTube videos.
public record DetectedMedia(
    string Url,
    string Label,
    string Detail,
    string? VideoId = null,
    int DurationSeconds = 0
);

public partial class BrowserViewModel : ViewModelBase
{
    private readonly SettingsService _settingsService;

    public BrowserViewModel(
        LocalizationManager localizationManager,
        SettingsService settingsService,
        DialogManager dialogManager
    )
    {
        LocalizationManager = localizationManager;
        Dialogs = dialogManager;
        _settingsService = settingsService;
        Address = settingsService.BrowserHomePage;
    }

    public LocalizationManager LocalizationManager { get; }

    // The native web view is drawn above everything else, so it hides while a dialog is open
    public DialogManager Dialogs { get; }

    // Raised for the view, which owns the native web view
    public event Action<BrowserAction, string?>? ActionRequested;

    // Raised when the user wants something on the page downloaded:
    // (link, page it was found on when that differs from the link, page title)
    public event Action<string, string?, string?>? DownloadRequested;

    // Raised with every YouTube video listed on the page (title, videos)
    public event Action<string, IReadOnlyList<IVideo>>? VideosRequested;

    [ObservableProperty]
    public partial string? Address { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DownloadPageCommand))]
    public partial string? CurrentUrl { get; set; }

    [ObservableProperty]
    public partial string? PageTitle { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GoBackCommand))]
    public partial bool CanGoBack { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GoForwardCommand))]
    public partial bool CanGoForward { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BlockedText))]
    public partial int BlockedRequestCount { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BlockedText))]
    public partial int BlockedOnPageCount { get; set; }

    [ObservableProperty]
    public partial bool IsMediaPanelOpen { get; set; } = true;

    public ObservableCollection<DetectedMedia> DetectedMedia { get; } = [];

    public bool HasDetectedMedia => DetectedMedia.Count > 0;

    public int PageVideoCount => DetectedMedia.Count(m => m.VideoId is not null);

    public bool HasPageVideos => PageVideoCount > 1;

    public string DownloadAllText =>
        string.Format(LocalizationManager.BrowserDownloadAllFormat, PageVideoCount);

    public bool IsAdBlockEnabled
    {
        get => _settingsService.IsAdBlockEnabled;
        set
        {
            if (_settingsService.IsAdBlockEnabled == value)
                return;

            _settingsService.IsAdBlockEnabled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(BlockedText));

            // The blocking rules are part of the browser environment, so restart it
            ActionRequested?.Invoke(BrowserAction.Recreate, CurrentUrl);
        }
    }

    public string BlockedText =>
        IsAdBlockEnabled
            ? string.Format(
                LocalizationManager.BrowserBlockedFormat,
                BlockedRequestCount + BlockedOnPageCount
            )
            : LocalizationManager.BrowserAdBlockOff;

    public string HomePage => _settingsService.BrowserHomePage;

    // Turns address bar input into a URL (or a search when it doesn't look like one)
    internal static string NormalizeAddress(string input)
    {
        var text = input.Trim();

        if (Uri.TryCreate(text, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https")
            return absolute.AbsoluteUri;

        if (!text.Contains(' ') && text.Contains('.') && Uri.TryCreate("https://" + text, UriKind.Absolute, out var withScheme))
            return withScheme.AbsoluteUri;

        return "https://www.google.com/search?q=" + Uri.EscapeDataString(text);
    }

    [RelayCommand]
    private void Navigate()
    {
        if (string.IsNullOrWhiteSpace(Address))
            return;

        var url = NormalizeAddress(Address);
        Address = url;
        ActionRequested?.Invoke(BrowserAction.Navigate, url);
    }

    [RelayCommand]
    private void GoHome()
    {
        Address = HomePage;
        ActionRequested?.Invoke(BrowserAction.Navigate, HomePage);
    }

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void GoBack() => ActionRequested?.Invoke(BrowserAction.Back, null);

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private void GoForward() => ActionRequested?.Invoke(BrowserAction.Forward, null);

    [RelayCommand]
    private void Reload() => ActionRequested?.Invoke(BrowserAction.Reload, null);

    [RelayCommand]
    private void ToggleMediaPanel() => IsMediaPanelOpen = !IsMediaPanelOpen;

    private bool CanDownloadPage() => !string.IsNullOrWhiteSpace(CurrentUrl);

    [RelayCommand(CanExecute = nameof(CanDownloadPage))]
    private void DownloadPage()
    {
        if (string.IsNullOrWhiteSpace(CurrentUrl))
            return;

        // YouTube home/search/feed pages are not a video themselves: take every video listed
        if (
            Uri.TryCreate(CurrentUrl, UriKind.Absolute, out var uri)
            && DashboardViewModel.IsYouTubeUrl(CurrentUrl)
            && !IsYouTubeCollectionPage(uri)
            && !uri.AbsolutePath.Equals("/watch", StringComparison.OrdinalIgnoreCase)
            && !uri.AbsolutePath.StartsWith("/shorts/", StringComparison.OrdinalIgnoreCase)
            && !uri.AbsolutePath.StartsWith("/live/", StringComparison.OrdinalIgnoreCase)
            && PageVideoCount > 0
        )
        {
            DownloadAllVideos();
            return;
        }

        DownloadRequested?.Invoke(CurrentUrl, null, PageTitle);
    }

    [RelayCommand]
    private void DownloadMedia(DetectedMedia? media)
    {
        if (media is null)
            return;

        // Streams and files found on a page often only load with that page as the referer
        var referer =
            media.VideoId is null
            && !string.Equals(media.Url, CurrentUrl, StringComparison.Ordinal)
            && !DashboardViewModel.IsYouTubeUrl(media.Url)
                ? CurrentUrl
                : null;

        DownloadRequested?.Invoke(media.Url, referer, PageTitle);
    }

    [RelayCommand]
    private void DownloadAllVideos()
    {
        var videos = DetectedMedia
            .Where(m => m.VideoId is not null && VideoId.TryParse(m.VideoId) is not null)
            .Select(m => (IVideo)
                new ApiVideo(
                    VideoId.Parse(m.VideoId!),
                    m.Detail,
                    new Author(default(ChannelId), ""),
                    m.DurationSeconds > 0 ? TimeSpan.FromSeconds(m.DurationSeconds) : null,
                    [
                        new Thumbnail(
                            $"https://i.ytimg.com/vi/{m.VideoId}/mqdefault.jpg",
                            new Resolution(320, 180)
                        ),
                    ],
                    m.DurationSeconds > 0
                )
            )
            .ToArray();

        if (videos.Length > 0)
            VideosRequested?.Invoke(PageTitle ?? "YouTube", videos);
    }

    private void NotifyMediaChanged()
    {
        OnPropertyChanged(nameof(HasDetectedMedia));
        OnPropertyChanged(nameof(PageVideoCount));
        OnPropertyChanged(nameof(HasPageVideos));
        OnPropertyChanged(nameof(DownloadAllText));
    }

    // Playlist and channel pages can be downloaded as a whole even without a player
    private static bool IsYouTubeCollectionPage(Uri uri) =>
        (uri.Host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase))
        && (
            (uri.AbsolutePath.Equals("/playlist", StringComparison.OrdinalIgnoreCase)
                && uri.Query.Contains("list=", StringComparison.Ordinal))
            || uri.AbsolutePath.StartsWith("/@", StringComparison.Ordinal)
            || uri.AbsolutePath.StartsWith("/channel/", StringComparison.OrdinalIgnoreCase)
            || uri.AbsolutePath.StartsWith("/c/", StringComparison.OrdinalIgnoreCase)
            || uri.AbsolutePath.StartsWith("/user/", StringComparison.OrdinalIgnoreCase)
        );

    private static string? TryGetQueryValue(Uri uri, string name)
    {
        foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            if (pair.Length == 2 && pair[0] == name && pair[1].Length > 0)
                return Uri.UnescapeDataString(pair[1]);
        }

        return null;
    }

    // Search result pages are not something to download
    private static bool IsSearchEnginePage(Uri uri) =>
        uri.Host.StartsWith("www.google.", StringComparison.OrdinalIgnoreCase)
        || uri.Host.StartsWith("google.", StringComparison.OrdinalIgnoreCase)
        || uri.Host.Equals("www.bing.com", StringComparison.OrdinalIgnoreCase)
        || uri.Host.Equals("duckduckgo.com", StringComparison.OrdinalIgnoreCase);

    // ---- Called by the view ----

    public void OnNavigationStarted(string url)
    {
        CurrentUrl = url;
        Address = url;
        IsLoading = true;
        BlockedOnPageCount = 0;
        DetectedMedia.Clear();
        NotifyMediaChanged();
    }

    /// <summary>True while the user is typing in the address box, so it is not overwritten.</summary>
    public bool IsAddressEditing { get; set; }

    public void OnNavigationCompleted() => IsLoading = false;

    public void OnRequestBlocked() => BlockedRequestCount++;

    private static string DescribeMedia(Uri uri)
    {
        var path = uri.AbsolutePath.ToLowerInvariant();
        if (path.EndsWith(".m3u8"))
            return "HLS";
        if (path.EndsWith(".mpd"))
            return "DASH";

        var extension = System.IO.Path.GetExtension(path).TrimStart('.');
        return extension.Length is > 0 and <= 4 ? extension.ToUpperInvariant() : "MEDIA";
    }

    // Parses the JSON returned by AdBlock.MediaScanScript
    public void ApplyScanResult(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return;

        try
        {
            // WebView2 returns script results JSON-encoded, so a string result arrives quoted
            if (json.StartsWith('"'))
                json = JsonSerializer.Deserialize<string>(json);

            if (string.IsNullOrWhiteSpace(json))
                return;

            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            if (root.TryGetProperty("title", out var title))
                PageTitle = title.GetString();

            // Single-page sites (YouTube included) change the URL through the history API
            // without a navigation event, so keep the address in sync from the page itself
            if (
                root.TryGetProperty("url", out var urlElement)
                && urlElement.GetString() is { } pageUrl
                && Uri.TryCreate(pageUrl, UriKind.Absolute, out var parsedUrl)
                && parsedUrl.Scheme is "http" or "https"
                && !string.Equals(pageUrl, CurrentUrl, StringComparison.Ordinal)
            )
            {
                CurrentUrl = pageUrl;
                if (!IsAddressEditing)
                    Address = pageUrl;
            }

            if (root.TryGetProperty("blocked", out var blocked) && blocked.TryGetInt32(out var count))
                BlockedOnPageCount = count;

            var hasPlayer = root.TryGetProperty("hasPlayer", out var player) && player.GetBoolean();

            var items = new System.Collections.Generic.List<DetectedMedia>();

            // The page itself: works for YouTube and every site yt-dlp supports
            if (
                Uri.TryCreate(CurrentUrl, UriKind.Absolute, out var pageUri)
                && pageUri.Scheme is "http" or "https"
            )
            {
                if (IsYouTubeCollectionPage(pageUri))
                {
                    items.Add(
                        new DetectedMedia(
                            pageUri.AbsoluteUri,
                            LocalizationManager.BrowserMediaWholeList,
                            PageTitle ?? pageUri.Host
                        )
                    );
                }
                else if (DashboardViewModel.IsYouTubeUrl(pageUri.AbsoluteUri))
                {
                    // YouTube's home/search pages have preview players but are not downloadable
                    var isVideoPage =
                        pageUri.AbsolutePath.Equals("/watch", StringComparison.OrdinalIgnoreCase)
                        || pageUri.AbsolutePath.StartsWith("/shorts/", StringComparison.OrdinalIgnoreCase)
                        || pageUri.AbsolutePath.StartsWith("/live/", StringComparison.OrdinalIgnoreCase);

                    if (hasPlayer && isVideoPage)
                    {
                        // A video played from a playlist: offer the video alone and the whole list
                        var videoId = VideoId.TryParse(pageUri.AbsoluteUri);
                        var listId = TryGetQueryValue(pageUri, "list");

                        items.Add(
                            new DetectedMedia(
                                videoId is not null && listId is not null
                                    ? "https://www.youtube.com/watch?v=" + videoId
                                    : pageUri.AbsoluteUri,
                                LocalizationManager.BrowserMediaThisPage,
                                PageTitle ?? pageUri.Host
                            )
                        );

                        if (listId is not null)
                        {
                            items.Add(
                                new DetectedMedia(
                                    "https://www.youtube.com/playlist?list=" + Uri.EscapeDataString(listId),
                                    LocalizationManager.BrowserMediaPlaylist,
                                    // The page title is the current video's, so name the list itself
                                    root.TryGetProperty("playlistTitle", out var listTitle)
                                    && listTitle.ValueKind == JsonValueKind.String
                                    && !string.IsNullOrWhiteSpace(listTitle.GetString())
                                        ? listTitle.GetString()!
                                        : "list=" + listId
                                )
                            );
                        }
                    }
                }
                // Any other site: the page itself goes to the other-site engines (videos via
                // yt-dlp, albums/images via gallery-dl), whether or not a player was spotted
                else if (!IsSearchEnginePage(pageUri))
                {
                    items.Add(
                        new DetectedMedia(
                            pageUri.AbsoluteUri,
                            hasPlayer
                                ? LocalizationManager.BrowserMediaThisPage
                                : LocalizationManager.BrowserMediaOtherSite,
                            PageTitle ?? pageUri.Host
                        )
                    );
                }
            }

            if (root.TryGetProperty("videos", out var videos) && videos.ValueKind == JsonValueKind.Array)
            {
                foreach (var element in videos.EnumerateArray())
                {
                    if (
                        element.TryGetProperty("id", out var idElement)
                        && idElement.GetString() is { } id
                        && VideoId.TryParse(id) is not null
                    )
                    {
                        var isShorts =
                            element.TryGetProperty("shorts", out var shortsElement)
                            && shortsElement.ValueKind == JsonValueKind.True;
                        var videoTitle =
                            element.TryGetProperty("title", out var titleElement)
                            && titleElement.GetString() is { Length: > 0 } t
                                ? t
                                : id;

                        var seconds =
                            element.TryGetProperty("secs", out var secsElement)
                            && secsElement.TryGetInt32(out var s)
                                ? s
                                : 0;

                        items.Add(
                            new DetectedMedia(
                                "https://www.youtube.com/watch?v=" + id,
                                isShorts ? "Shorts" : LocalizationManager.BrowserMediaVideo,
                                videoTitle,
                                id,
                                seconds
                            )
                        );
                    }
                }
            }

            if (root.TryGetProperty("media", out var media))
            {
                foreach (var element in media.EnumerateArray())
                {
                    if (
                        element.GetString() is { } url
                        && Uri.TryCreate(url, UriKind.Absolute, out var uri)
                        && uri.Scheme is "http" or "https"
                        // Raw googlevideo chunks are useless on their own; the page entry covers them
                        && !uri.Host.EndsWith("googlevideo.com", StringComparison.OrdinalIgnoreCase)
                        // YouTube's own links (og:video embed etc.) duplicate the page entry
                        && !uri.Host.EndsWith("youtube.com", StringComparison.OrdinalIgnoreCase)
                    )
                    {
                        items.Add(new DetectedMedia(uri.AbsoluteUri, DescribeMedia(uri), uri.Host));
                    }
                }
            }

            // Update in place to avoid flicker
            var distinct = items.DistinctBy(i => i.Url).ToArray();
            if (!distinct.SequenceEqual(DetectedMedia))
            {
                DetectedMedia.Clear();
                foreach (var item in distinct)
                    DetectedMedia.Add(item);

                NotifyMediaChanged();
            }
        }
        catch (JsonException)
        {
            // Ignore malformed results (e.g. page navigated mid-scan)
        }
    }

    public void OnLanguageChanged()
    {
        OnPropertyChanged(nameof(BlockedText));
        OnPropertyChanged(nameof(DownloadAllText));
    }
}
