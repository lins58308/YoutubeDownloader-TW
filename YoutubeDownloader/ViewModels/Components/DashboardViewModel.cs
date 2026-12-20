using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gress;
using Gress.Completable;
using PowerKit;
using PowerKit.Extensions;
using YoutubeDownloader.Core.Downloading;
using YoutubeDownloader.Core.Resolving;
using YoutubeDownloader.Core.Tagging;
using YoutubeDownloader.Core.Utils;
using YoutubeDownloader.Framework;
using YoutubeDownloader.Localization;
using YoutubeDownloader.Services;
using YoutubeDownloader.Utils;
using YoutubeDownloader.Utils.Extensions;
using YoutubeDownloader.ViewModels.Dialogs;
using YoutubeExplode.Exceptions;
using YoutubeExplode.Videos;

namespace YoutubeDownloader.ViewModels.Components;

public enum DashboardPage
{
    Downloads,
    Search,
    Browser,
    Account,
}

public enum DownloadFilter
{
    All,
    Active,
    Completed,
    Failed,
}

public partial class DashboardViewModel : ViewModelBase
{
    private readonly ViewModelManager _viewModelManager;
    private readonly SnackbarManager _snackbarManager;
    private readonly DialogManager _dialogManager;
    private readonly SettingsService _settingsService;
    private readonly YouTubeSessionService _youTubeSession;

    private readonly IDisposable _eventSubscription;
    private readonly ResizableSemaphore _downloadSemaphore = new();
    private readonly AutoResetProgressMuxer _progressMuxer;

    public DashboardViewModel(
        ViewModelManager viewModelManager,
        SnackbarManager snackbarManager,
        DialogManager dialogManager,
        LocalizationManager localizationManager,
        SettingsService settingsService,
        YouTubeSessionService youTubeSession,
        BrowserViewModel browser,
        AccountViewModel account
    )
    {
        _viewModelManager = viewModelManager;
        _snackbarManager = snackbarManager;
        _dialogManager = dialogManager;
        LocalizationManager = localizationManager;
        _settingsService = settingsService;
        _youTubeSession = youTubeSession;
        Browser = browser;
        Account = account;

        Browser.DownloadRequested += (url, referer, title) => _ = DownloadFromBrowserAsync(url, referer, title);
        Browser.VideosRequested += (title, videos) => _ = DownloadBrowserVideosAsync(title, videos);

        // Links sent by the Chrome extension (including the one that started the app)
        ExternalLinks.SetHandler(request => PostToUI(() => _ = HandleExternalRequestAsync(request)));
        Account.VideosRequested += (title, videos) => ShowSearchResults(title, videos, true);

        _progressMuxer = Progress.CreateMuxer().WithAutoReset();

        _eventSubscription = Disposable.Merge(
            _settingsService.WatchProperty(
                o => o.ParallelLimit,
                v => _downloadSemaphore.MaxCount = v,
                true
            ),
            Progress.WatchProperty(
                o => o.Current,
                _ => OnPropertyChanged(nameof(IsProgressIndeterminate))
            ),
            LocalizationManager.WatchProperty(
                o => o.Language,
                _ =>
                {
                    RefreshTexts();
                    Browser.OnLanguageChanged();
                }
            )
        );

        Downloads.CollectionChanged += OnDownloadsCollectionChanged;
        SearchResults.CollectionChanged += (_, _) =>
        {
            RefreshTexts();
            DownloadSearchResultsBatchCommand.NotifyCanExecuteChanged();
        };
    }

    public LocalizationManager LocalizationManager { get; }

    public SettingsService Settings => _settingsService;

    public BrowserViewModel Browser { get; }

    public AccountViewModel Account { get; }

    // In a narrow window the sidebar collapses automatically (without touching the saved
    // preference); the toggle button can still expand it temporarily.
    private bool _isNarrowWindow;
    private bool _isExpandedWhileNarrow;

    public bool IsSidebarCollapsed
    {
        get => _isNarrowWindow ? !_isExpandedWhileNarrow : _settingsService.IsSidebarCollapsed;
        set
        {
            if (_isNarrowWindow)
                _isExpandedWhileNarrow = !value;
            else
                _settingsService.IsSidebarCollapsed = value;

            OnSidebarChanged();
        }
    }

    public double SidebarWidth => IsSidebarCollapsed ? 60 : 216;

    public void SetNarrowWindow(bool isNarrow)
    {
        if (_isNarrowWindow == isNarrow)
            return;

        _isNarrowWindow = isNarrow;
        _isExpandedWhileNarrow = false;
        OnSidebarChanged();
    }

    private void OnSidebarChanged()
    {
        OnPropertyChanged(nameof(IsSidebarCollapsed));
        OnPropertyChanged(nameof(SidebarWidth));
    }

    [RelayCommand]
    private void ToggleSidebar() => IsSidebarCollapsed = !IsSidebarCollapsed;

    // ---------------------------------------------------------------------
    // State
    // ---------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProgressIndeterminate))]
    [NotifyCanExecuteChangedFor(nameof(ProcessQueryCommand))]
    [NotifyCanExecuteChangedFor(nameof(PasteAndProcessCommand))]
    [NotifyCanExecuteChangedFor(nameof(ShowGenericDownloadSetupCommand))]
    [NotifyCanExecuteChangedFor(nameof(ShowSettingsCommand))]
    [NotifyCanExecuteChangedFor(nameof(DownloadSearchResultCommand))]
    [NotifyCanExecuteChangedFor(nameof(DownloadSearchResultsBatchCommand))]
    public partial bool IsBusy { get; set; }

    public ProgressContainer<Percentage> Progress { get; } = new();

    public bool IsProgressIndeterminate => IsBusy && Progress.Current.Fraction is <= 0 or >= 1;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ProcessQueryCommand))]
    [NotifyPropertyChangedFor(nameof(PrimaryActionText))]
    public partial string? Query { get; set; }

    public string PrimaryActionText =>
        IsLinkLike(Query) ? LocalizationManager.DownloadButton : LocalizationManager.SearchButton;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDownloadsPage))]
    [NotifyPropertyChangedFor(nameof(IsSearchPage))]
    [NotifyPropertyChangedFor(nameof(IsBrowserPage))]
    [NotifyPropertyChangedFor(nameof(IsAccountPage))]
    [NotifyPropertyChangedFor(nameof(HasPageHeader))]
    public partial DashboardPage CurrentPage { get; set; } = DashboardPage.Downloads;

    [ObservableProperty]
    public partial DownloadFilter CurrentFilter { get; set; } = DownloadFilter.All;

    [ObservableProperty]
    public partial string? FilterText { get; set; }

    public bool IsDownloadsPage => CurrentPage == DashboardPage.Downloads;

    public bool IsSearchPage => CurrentPage == DashboardPage.Search;

    public bool IsBrowserPage => CurrentPage == DashboardPage.Browser;

    public bool IsAccountPage => CurrentPage == DashboardPage.Account;

    // The browser uses the full content area for its own toolbar
    public bool HasPageHeader => !IsBrowserPage;

    // Title used when the results page shows a playlist or the liked videos
    private string? _resultsTitle;

    public bool IsNavAllSelected => IsDownloadsPage && CurrentFilter == DownloadFilter.All;

    public bool IsNavActiveSelected => IsDownloadsPage && CurrentFilter == DownloadFilter.Active;

    public bool IsNavCompletedSelected =>
        IsDownloadsPage && CurrentFilter == DownloadFilter.Completed;

    public bool IsNavFailedSelected => IsDownloadsPage && CurrentFilter == DownloadFilter.Failed;

    public ObservableCollection<DownloadViewModel> Downloads { get; } = [];

    // Subset of Downloads shown in the list, after applying the sidebar filter and text filter
    public ObservableCollection<DownloadViewModel> FilteredDownloads { get; } = [];

    public ObservableCollection<IVideo> SearchResults { get; } = [];

    [ObservableProperty]
    public partial string? SearchQuery { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSearchEmptyState))]
    public partial bool IsSearching { get; set; }

    // ---------------------------------------------------------------------
    // Derived text / statistics
    // ---------------------------------------------------------------------

    public int TotalCount => Downloads.Count;

    public int ActiveCount => Downloads.Count(d => d.IsActive);

    public int CompletedCount => Downloads.Count(d => d.Status == DownloadStatus.Completed);

    public int FailedCount => Downloads.Count(d => d.IsCanceledOrFailed);

    public bool HasDownloads => Downloads.Count > 0;

    public bool HasFilteredDownloads => FilteredDownloads.Count > 0;

    public bool ShowLibraryEmptyState => !HasDownloads;

    public bool ShowFilterEmptyState => HasDownloads && !HasFilteredDownloads;

    public bool HasSearchResults => SearchResults.Count > 0;

    public bool ShowSearchEmptyState => !HasSearchResults && !IsSearching;

    public string PageTitle =>
        IsAccountPage ? LocalizationManager.AccountPageTitle
        : IsSearchPage ? _resultsTitle ?? LocalizationManager.SearchResultsTitle
            : CurrentFilter switch
            {
                DownloadFilter.Active => LocalizationManager.NavActive,
                DownloadFilter.Completed => LocalizationManager.NavCompleted,
                DownloadFilter.Failed => LocalizationManager.NavFailed,
                _ => LocalizationManager.NavAllDownloads,
            };

    public string PageSubtitle =>
        IsAccountPage ? LocalizationManager.AccountPageSubtitle
        : IsSearchPage && _resultsTitle is not null
            ? string.Format(LocalizationManager.ItemsCountFormat, SearchResults.Count)
        : IsSearchPage
            ? !string.IsNullOrWhiteSpace(SearchQuery)
                ? string.Format(
                    LocalizationManager.SearchResultsCountFormat,
                    SearchQuery,
                    SearchResults.Count
                )
                : ""
            : string.Format(LocalizationManager.ItemsCountFormat, FilteredDownloads.Count);

    public string StatusSummary =>
        string.Format(LocalizationManager.StatusSummaryFormat, TotalCount, ActiveCount);

    private void RefreshTexts()
    {
        OnPropertyChanged(nameof(PrimaryActionText));
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(PageSubtitle));
        OnPropertyChanged(nameof(StatusSummary));
        OnPropertyChanged(nameof(HasSearchResults));
        OnPropertyChanged(nameof(ShowSearchEmptyState));
    }

    private void RefreshStatistics()
    {
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(ActiveCount));
        OnPropertyChanged(nameof(CompletedCount));
        OnPropertyChanged(nameof(FailedCount));
        OnPropertyChanged(nameof(HasDownloads));
        OnPropertyChanged(nameof(StatusSummary));
    }

    private void RefreshNavigation()
    {
        OnPropertyChanged(nameof(IsNavAllSelected));
        OnPropertyChanged(nameof(IsNavActiveSelected));
        OnPropertyChanged(nameof(IsNavCompletedSelected));
        OnPropertyChanged(nameof(IsNavFailedSelected));
        RefreshTexts();
    }

    partial void OnCurrentPageChanged(DashboardPage value) => RefreshNavigation();

    partial void OnCurrentFilterChanged(DownloadFilter value)
    {
        RefreshNavigation();
        SyncFilteredDownloads();
    }

    partial void OnFilterTextChanged(string? value) => SyncFilteredDownloads();

    partial void OnSearchQueryChanged(string? value) => RefreshTexts();

    // ---------------------------------------------------------------------
    // Filtering
    // ---------------------------------------------------------------------

    private bool PassesFilter(DownloadViewModel download) =>
        CurrentFilter switch
        {
            DownloadFilter.Active => download.IsActive,
            DownloadFilter.Completed => download.Status == DownloadStatus.Completed,
            DownloadFilter.Failed => download.IsCanceledOrFailed,
            _ => true,
        } && download.Matches(FilterText);

    // Incrementally sync FilteredDownloads with the desired content so unchanged rows keep
    // their containers (no flicker, no thumbnail reloads).
    private void SyncFilteredDownloads()
    {
        var desired = Downloads.Where(PassesFilter).ToList();

        for (var i = 0; i < desired.Count; i++)
        {
            var item = desired[i];

            if (i < FilteredDownloads.Count && ReferenceEquals(FilteredDownloads[i], item))
                continue;

            var existingIndex = FilteredDownloads.IndexOf(item);
            if (existingIndex >= 0)
                FilteredDownloads.Move(existingIndex, i);
            else
                FilteredDownloads.Insert(i, item);
        }

        while (FilteredDownloads.Count > desired.Count)
            FilteredDownloads.RemoveAt(FilteredDownloads.Count - 1);

        OnPropertyChanged(nameof(HasFilteredDownloads));
        OnPropertyChanged(nameof(ShowLibraryEmptyState));
        OnPropertyChanged(nameof(ShowFilterEmptyState));
        OnPropertyChanged(nameof(PageSubtitle));
    }

    private void OnDownloadsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
        {
            foreach (DownloadViewModel download in e.OldItems)
                download.PropertyChanged -= OnDownloadPropertyChanged;
        }

        if (e.NewItems is not null)
        {
            foreach (DownloadViewModel download in e.NewItems)
                download.PropertyChanged += OnDownloadPropertyChanged;
        }

        RefreshStatistics();
        SyncFilteredDownloads();
    }

    private void OnDownloadPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DownloadViewModel.Status))
        {
            RefreshStatistics();
            SyncFilteredDownloads();
        }
        else if (
            e.PropertyName is nameof(DownloadViewModel.Title)
            && !string.IsNullOrWhiteSpace(FilterText)
        )
        {
            SyncFilteredDownloads();
        }
    }

    // ---------------------------------------------------------------------
    // Navigation
    // ---------------------------------------------------------------------

    private void ShowDownloads(DownloadFilter filter)
    {
        CurrentFilter = filter;
        CurrentPage = DashboardPage.Downloads;
    }

    [RelayCommand]
    private void ShowAllDownloads() => ShowDownloads(DownloadFilter.All);

    [RelayCommand]
    private void ShowActiveDownloads() => ShowDownloads(DownloadFilter.Active);

    [RelayCommand]
    private void ShowCompletedDownloads() => ShowDownloads(DownloadFilter.Completed);

    [RelayCommand]
    private void ShowFailedDownloads() => ShowDownloads(DownloadFilter.Failed);

    [RelayCommand]
    private void ShowSearch() => CurrentPage = DashboardPage.Search;

    [RelayCommand]
    private void ShowBrowser() => CurrentPage = DashboardPage.Browser;

    [RelayCommand]
    private void ShowAccount()
    {
        CurrentPage = DashboardPage.Account;
        Account.OnShown();
    }

    // ---------------------------------------------------------------------
    // FFmpeg
    // ---------------------------------------------------------------------

    private async Task EnsureFFmpegAsync()
    {
        // If a custom path is set, trust that the user knows what they're doing
        if (_settingsService.FFmpegFilePath is not null)
            return;

        // If FFmpeg can be auto-detected, all good
        if (FFmpeg.TryGetCliFilePath() is not null)
            return;

        var dialog = _viewModelManager.GetMessageBoxViewModel(
            LocalizationManager.FFmpegMissingTitle,
            string.Format(LocalizationManager.FFmpegMissingMessage, Program.Name),
            LocalizationManager.DownloadButton,
            LocalizationManager.CloseButton
        );

        // If the user declined, open settings to nudge them to set a custom FFmpeg path
        if (await _dialogManager.ShowDialogAsync(dialog) != true)
        {
            await _dialogManager.ShowDialogAsync(_viewModelManager.GetSettingsViewModel());
            return;
        }

        IsBusy = true;
        var progress = _progressMuxer.CreateInput();
        _snackbarManager.Notify(LocalizationManager.FFmpegDownloadingTitle);

        try
        {
            Directory.CreateDirectory(AppDirectories.ToolsDirectoryPath);
            await FFmpeg.DownloadAsync(
                Path.Combine(AppDirectories.ToolsDirectoryPath, FFmpeg.CliFileName),
                progress
            );

            _snackbarManager.Notify(LocalizationManager.FFmpegDownloadCompletedTitle);
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(ex.Message);
            App.Shutdown(3);
        }
        finally
        {
            progress.ReportCompletion();
            IsBusy = false;
        }
    }

    public override async Task InitializeAsync()
    {
        _ = Task.Run(() => DownloadEngine.TryRefreshAllAsync(TimeSpan.FromDays(7)));
        await EnsureFFmpegAsync();
    }

    private async Task ShowErrorAsync(string message) =>
        await _dialogManager.ShowDialogAsync(
            _viewModelManager.GetMessageBoxViewModel(LocalizationManager.ErrorTitle, message)
        );

    // ---------------------------------------------------------------------
    // Toolbar / sidebar commands
    // ---------------------------------------------------------------------

    private bool CanShowSettings() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanShowSettings))]
    private async Task ShowSettingsAsync() =>
        await _dialogManager.ShowDialogAsync(_viewModelManager.GetSettingsViewModel());

    private bool CanPasteAndProcess() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanPasteAndProcess))]
    private async Task PasteAndProcessAsync()
    {
        if (
            Application.Current?.ApplicationLifetime?.TryGetTopLevel()?.Clipboard is not { } clipboard
        )
            return;

        var text = await clipboard.TryGetTextAsync();
        if (string.IsNullOrWhiteSpace(text))
            return;

        Query = text.Trim();

        if (ProcessQueryCommand.CanExecute(null))
            await ProcessQueryCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private async Task OpenDownloadsFolderAsync()
    {
        var directoryPath = Downloads
            .Where(d => d.Status == DownloadStatus.Completed)
            .Select(d => d.FilePath)
            .FirstOrDefault(p => !string.IsNullOrWhiteSpace(p))
            is { } filePath
            ? Directory.Exists(filePath)
                ? filePath
                : Path.GetDirectoryName(filePath)
            : _settingsService.LastSaveDirectoryPath;

        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
            directoryPath = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);

        try
        {
            if (OperatingSystem.IsWindows() && !string.IsNullOrWhiteSpace(directoryPath))
                Process.Start("explorer", [directoryPath]);
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(ex.Message);
        }
    }

    // ---------------------------------------------------------------------
    // Query processing (links, search, batch)
    // ---------------------------------------------------------------------

    [GeneratedRegex(@"^[A-Za-z0-9_-]{11}$")]
    private static partial Regex VideoIdRegex();

    [GeneratedRegex(@"^(PL|OL|UU|FL|RD|LL)[A-Za-z0-9_-]{10,}$")]
    private static partial Regex PlaylistIdRegex();

    [GeneratedRegex(@"^UC[A-Za-z0-9_-]{22}$")]
    private static partial Regex ChannelIdRegex();

    // Decides whether a single line of input is a link/ID (resolve it) or keywords (search).
    internal static bool IsLinkLike(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return false;

        var text = query.Trim();

        // Several lines: batch of links
        if (text.Contains('\n'))
            return true;

        if (text.StartsWith('?'))
            return false;

        if (
            text.Contains("://", StringComparison.Ordinal)
            || text.Contains("youtube.", StringComparison.OrdinalIgnoreCase)
            || text.Contains("youtu.be", StringComparison.OrdinalIgnoreCase)
        )
            return true;

        // Channel handle
        if (text.StartsWith('@') && !text.Contains(' '))
            return true;

        if (PlaylistIdRegex().IsMatch(text) || ChannelIdRegex().IsMatch(text))
            return true;

        // Bare video ID: 11 chars, mixed case plus a digit or symbol (plain words don't qualify)
        return VideoIdRegex().IsMatch(text)
            && text.Any(char.IsUpper)
            && text.Any(char.IsLower)
            && text.Any(c => char.IsDigit(c) || c is '-' or '_');
    }

    private string FormatQueryTitle(QueryResult result) =>
        result.Kind switch
        {
            QueryResultKind.Playlist => string.Format(
                LocalizationManager.PlaylistTitleFormat,
                result.Title
            ),
            QueryResultKind.Channel => string.Format(
                LocalizationManager.ChannelTitleFormat,
                result.Title
            ),
            QueryResultKind.Search => string.Format(
                LocalizationManager.SearchTitleFormat,
                result.Title
            ),
            QueryResultKind.Aggregate => string.Format(
                LocalizationManager.AggregateTitleFormat,
                result.Title
            ),
            _ => result.Title,
        };

    private bool CanProcessQuery() => !IsBusy && !string.IsNullOrWhiteSpace(Query);

    [RelayCommand(CanExecute = nameof(CanProcessQuery))]
    private async Task ProcessQueryAsync()
    {
        if (string.IsNullOrWhiteSpace(Query))
            return;

        if (!IsLinkLike(Query))
        {
            await SearchAsync(Query.Trim().TrimStart('?').Trim());
            return;
        }

        // A single web link from another site goes to the other-sites downloader
        // instead of being misread as a YouTube search
        var single = Query.Trim();
        if (
            !single.Contains('\n')
            && Uri.TryCreate(single, UriKind.Absolute, out var linkUri)
            && linkUri.Scheme is "http" or "https"
            && !IsYouTubeUrl(single)
        )
        {
            Query = "";
            await ShowGenericDownloadSetupAsync(single);
            return;
        }

        IsBusy = true;

        // Small weight so as to not offset any existing download operations
        var progress = _progressMuxer.CreateInput(0.01);

        try
        {
            using var resolver = new QueryResolver(_youTubeSession.Cookies);

            var queries = Query.Split(
                '\n',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
            );

            var queryResults = new List<QueryResult>();
            foreach (var (i, query) in queries.Index())
            {
                try
                {
                    queryResults.Add(
                        await resolver.ResolveAsync(query, _settingsService.ShouldDownloadWholePlaylist)
                    );
                }
                // If it's not the only query in the list, don't interrupt the process
                // and report the error via an async notification instead of a sync dialog.
                catch (YoutubeExplodeException ex)
                    when (ex is VideoUnavailableException or PlaylistUnavailableException
                        && queries.Length > 1
                    )
                {
                    _snackbarManager.Notify(ex.Message);
                }

                progress.Report(Percentage.FromFraction((i + 1.0) / queries.Length));
            }

            if (queryResults.Count == 0)
            {
                await ShowNothingFoundAsync();
                return;
            }

            var queryResult = QueryResult.Aggregate(queryResults);

            // A single search query lands on the search page instead of a dialog
            if (queryResult.Kind == QueryResultKind.Search)
            {
                ShowSearchResults(queryResult.Title, queryResult.Videos, false);
                Query = "";
                return;
            }

            if (queryResult.Videos.Count == 1)
            {
                if (await PromptSingleDownloadAsync(queryResult.Videos.Single()))
                    Query = "";
            }
            else if (queryResult.Videos.Count > 1)
            {
                var downloads = await _dialogManager.ShowDialogAsync(
                    _viewModelManager.GetDownloadMultipleSetupViewModel(
                        FormatQueryTitle(queryResult),
                        queryResult.Videos,
                        // Pre-select videos if they come from a single query and not from search
                        queryResult.Kind is not QueryResultKind.Aggregate
                    )
                );

                if (downloads is null)
                    return;

                EnqueueDownloads(downloads);
                Query = "";
            }
            else
            {
                await ShowNothingFoundAsync();
            }
        }
        catch (Exception ex)
        {
            // Short error message for YouTube-related errors, full for others
            await ShowErrorAsync(ex is YoutubeExplodeException ? ex.Message : ex.ToString());
        }
        finally
        {
            progress.ReportCompletion();
            IsBusy = false;
        }
    }

    private async Task ShowNothingFoundAsync() =>
        await _dialogManager.ShowDialogAsync(
            _viewModelManager.GetMessageBoxViewModel(
                LocalizationManager.NothingFoundTitle,
                LocalizationManager.NothingFoundMessage
            )
        );

    private void ShowSearchResults(string query, IReadOnlyList<IVideo> videos, bool isCollection)
    {
        _resultsTitle = isCollection ? query : null;
        SearchQuery = query;
        SearchResults.Clear();
        foreach (var video in videos)
            SearchResults.Add(video);

        CurrentPage = DashboardPage.Search;
        RefreshTexts();
    }

    private async Task SearchAsync(string keywords)
    {
        if (string.IsNullOrWhiteSpace(keywords))
            return;

        IsBusy = true;
        IsSearching = true;
        _resultsTitle = null;
        SearchQuery = keywords;
        SearchResults.Clear();
        CurrentPage = DashboardPage.Search;

        var progress = _progressMuxer.CreateInput(0.01);

        try
        {
            using var resolver = new QueryResolver(_youTubeSession.Cookies);
            var result = await resolver.SearchAsync(keywords, 30);

            ShowSearchResults(keywords, result.Videos, false);
            Query = "";
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(ex is YoutubeExplodeException ? ex.Message : ex.ToString());
        }
        finally
        {
            progress.ReportCompletion();
            IsSearching = false;
            IsBusy = false;
            RefreshTexts();
        }
    }

    // Fetches the available formats for a video, lets the user choose one and enqueues it.
    private async Task<bool> PromptSingleDownloadAsync(IVideo video, bool preferAudio = false)
    {
        using var downloader = new VideoDownloader(_youTubeSession.Cookies);

        // Always fetch every language; the dialog lets the user pick the tracks
        var downloadOptionsTask = downloader.GetDownloadOptionsAsync(video.Id, true);
        var subtitleTracksTask = downloader.GetSubtitleTracksAsync(video.Id);

        IReadOnlyList<VideoDownloadOption> downloadOptions;
        try
        {
            downloadOptions = await downloadOptionsTask;
        }
        catch (Exception ex) when (IsYouTubeRefusal(ex))
        {
            // YouTube turned the built-in downloader away even after retrying with new
            // visitors. yt-dlp gets the streams its own way and is updated weekly.
            _snackbarManager.Notify(LocalizationManager.YouTubeRefusedFallbackMessage);
            await ShowGenericDownloadSetupAsync(video.Url, preferAudio, pageTitle: video.Title);
            return true;
        }

        IReadOnlyList<YoutubeExplode.Videos.ClosedCaptions.ClosedCaptionTrackInfo> subtitleTracks;
        try
        {
            subtitleTracks = await subtitleTracksTask;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Subtitles are optional
            subtitleTracks = [];
        }

        var downloads = await _dialogManager.ShowDialogAsync(
            _viewModelManager.GetDownloadSingleSetupViewModel(
                video,
                downloadOptions,
                subtitleTracks,
                preferAudio
            )
        );

        if (downloads is null || downloads.Count == 0)
            return false;

        EnqueueDownloads(downloads);
        return true;
    }

    // HTTP refusals (403 for a rejected visitor, 400/429 for bot checks) and YouTube's own
    // errors, but not videos that simply can't be played
    private static bool IsYouTubeRefusal(Exception ex) =>
        ex is System.Net.Http.HttpRequestException
        || (
            ex is YoutubeExplodeException
            && ex is not YoutubeExplode.Exceptions.VideoUnavailableException
        );

    private bool CanDownloadSearchResult(IVideo? video) => !IsBusy && video is not null;

    [RelayCommand(CanExecute = nameof(CanDownloadSearchResult))]
    private async Task DownloadSearchResultAsync(IVideo? video)
    {
        if (video is null)
            return;

        IsBusy = true;
        var progress = _progressMuxer.CreateInput(0.01);

        try
        {
            await PromptSingleDownloadAsync(video);
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(ex is YoutubeExplodeException ? ex.Message : ex.ToString());
        }
        finally
        {
            progress.ReportCompletion();
            IsBusy = false;
        }
    }

    private bool CanDownloadSearchResultsBatch() => !IsBusy && SearchResults.Count > 0;

    [RelayCommand(CanExecute = nameof(CanDownloadSearchResultsBatch))]
    private async Task DownloadSearchResultsBatchAsync()
    {
        var downloads = await _dialogManager.ShowDialogAsync(
            _viewModelManager.GetDownloadMultipleSetupViewModel(
                string.Format(LocalizationManager.SearchTitleFormat, SearchQuery),
                SearchResults.ToArray(),
                false
            )
        );

        if (downloads is not null)
            EnqueueDownloads(downloads);
    }

    // ---------------------------------------------------------------------
    // Other sites (yt-dlp)
    // ---------------------------------------------------------------------

    private bool CanShowGenericDownloadSetup() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanShowGenericDownloadSetup))]
    private Task ShowGenericDownloadSetupAsync() => ShowGenericDownloadSetupAsync(null);

    // Engines are fetched on demand (from their official GitHub releases) after asking the user
    private async Task<bool> EnsureEngineAsync(DownloadEngine engine)
    {
        if (engine.IsInstalled)
            return true;

        var dialog = _viewModelManager.GetMessageBoxViewModel(
            string.Format(LocalizationManager.EngineMissingTitleFormat, engine.Name),
            string.Format(LocalizationManager.EngineMissingMessageFormat, engine.Name),
            LocalizationManager.DownloadButton,
            LocalizationManager.CancelButton
        );

        if (await _dialogManager.ShowDialogAsync(dialog) != true)
            return false;

        return await InstallEngineAsync(engine);
    }

    public async Task<bool> InstallEngineAsync(DownloadEngine engine)
    {
        IsBusy = true;
        var progress = _progressMuxer.CreateInput();
        _snackbarManager.Notify(string.Format(LocalizationManager.EngineInstallingFormat, engine.Name));

        try
        {
            await engine.InstallAsync(progress);
            _snackbarManager.Notify(string.Format(LocalizationManager.EngineInstalledFormat, engine.Name));
            return true;
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(ex.Message);
            return false;
        }
        finally
        {
            progress.ReportCompletion();
            IsBusy = false;
        }
    }

    private async Task ShowGenericDownloadSetupAsync(
        string? url,
        bool audioOnly = false,
        string? referer = null,
        string? pageTitle = null
    )
    {
        var setup = _viewModelManager.GetGenericDownloadSetupViewModel();
        setup.Url = url;
        setup.AudioOnly = audioOnly;
        setup.Referer = referer;
        setup.PageTitle = pageTitle;

        var request = await _dialogManager.ShowDialogAsync(setup);

        if (request is null)
            return;

        // The first engine for this link must be present; backups are used only if installed
        var candidates = DownloadEngine.GetCandidates(
            request.Url,
            request.Engine,
            _settingsService.IsEngineFallbackEnabled
        );

        if (!await EnsureEngineAsync(candidates[0]))
            return;

        EnqueueGenericDownload(_viewModelManager.GetGenericDownloadViewModel(request), request);
        ShowDownloads(DownloadFilter.All);
        _snackbarManager.Notify(string.Format(LocalizationManager.DownloadsQueuedFormat, 1));
    }

    private async void EnqueueGenericDownload(
        DownloadViewModel download,
        GenericDownloadRequest request,
        int position = 0
    )
    {
        Downloads.Insert(position, download);
        var progress = _progressMuxer.CreateInput();

        try
        {
            using var access = await _downloadSemaphore.AcquireAsync(download.CancellationToken);

            download.Status = DownloadStatus.Started;

            var candidates = DownloadEngine
                .GetCandidates(
                    request.Url,
                    request.Engine,
                    _settingsService.IsEngineFallbackEnabled
                )
                .Where(e => e.IsInstalled)
                .ToArray();

            if (candidates.Length == 0)
                throw new InvalidOperationException(LocalizationManager.EngineNoneInstalledMessage);

            var failures = new List<string>();
            string? finalFilePath = null;
            var succeeded = false;

            foreach (var (i, engine) in candidates.Index())
            {
                if (i > 0)
                {
                    PostToUI(() =>
                        _snackbarManager.Notify(
                            string.Format(
                                LocalizationManager.EngineFallbackFormat,
                                candidates[i - 1].Name,
                                engine.Name
                            )
                        )
                    );
                }

                try
                {
                    finalFilePath = await engine.DownloadAsync(
                        request.Url,
                        request.OutputDirectoryPath,
                        request.AudioOnly,
                        _settingsService.SegmentCount,
                        new ThrottledProgress(download.Progress.Merge(progress)),
                        title => PostToUI(() => download.ResolvedTitle = title),
                        new EngineOptions(request.IncludePlaylist, request.Referer, request.PageTitle),
                        download.CancellationToken
                    );

                    succeeded = true;
                    break;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failures.Add($"[{engine.Name}] {ex.Message}");
                }
            }

            if (!succeeded)
                throw new InvalidOperationException(string.Join("\n\n", failures));

            download.FilePath = finalFilePath ?? request.OutputDirectoryPath;
            download.Status = DownloadStatus.Completed;
        }
        catch (Exception ex)
        {
            download.Status =
                ex is OperationCanceledException ? DownloadStatus.Canceled : DownloadStatus.Failed;
            download.ErrorMessage = ex.Message;
        }
        finally
        {
            progress.ReportCompletion();
            download.Dispose();
            NotifyIfAllComplete();
        }
    }

    // ---------------------------------------------------------------------
    // Browser
    // ---------------------------------------------------------------------

    internal static bool IsYouTubeUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (
            uri.Host.Equals("youtu.be", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase)
        );

    private async Task DownloadFromBrowserAsync(string url, string? referer = null, string? pageTitle = null)
    {
        if (IsBusy)
            return;

        // YouTube pages go through the built-in engine (formats, tracks, subtitles)
        if (IsYouTubeUrl(url))
        {
            Query = url;
            if (ProcessQueryCommand.CanExecute(null))
                await ProcessQueryCommand.ExecuteAsync(null);

            return;
        }

        // Everything else goes to the other-site engines (yt-dlp, gallery-dl, N_m3u8DL-RE)
        await ShowGenericDownloadSetupAsync(url, false, referer, pageTitle);
    }

    // A page sent from the Chrome extension
    private async Task HandleExternalRequestAsync(ExternalRequest request)
    {
        BringWindowToFront();

        // The link that started the app arrives while startup checks are still running;
        // give the current work a moment to finish before giving up
        for (var i = 0; i < 100 && (IsBusy || _dialogManager.IsDialogOpen); i++)
            await Task.Delay(300);

        if (IsBusy || _dialogManager.IsDialogOpen)
        {
            _snackbarManager.Notify(LocalizationManager.ExternalBusyMessage);
            return;
        }

        if (!IsYouTubeUrl(request.Url))
        {
            await ShowGenericDownloadSetupAsync(request.Url, request.AudioOnly);
            return;
        }

        if (!request.AudioOnly)
        {
            await DownloadFromBrowserAsync(request.Url);
            return;
        }

        // "Audio only" on a YouTube video: same format dialog, with MP3 pre-selected
        IsBusy = true;
        var progress = _progressMuxer.CreateInput(0.01);

        try
        {
            using var resolver = new QueryResolver(_youTubeSession.Cookies);
            var result = await resolver.ResolveAsync(
                request.Url,
                _settingsService.ShouldDownloadWholePlaylist
            );

            if (result.Videos.Count == 1)
            {
                await PromptSingleDownloadAsync(result.Videos[0], true);
            }
            else
            {
                IsBusy = false;
                await DownloadFromBrowserAsync(request.Url);
            }
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(ex is YoutubeExplodeException ? ex.Message : ex.ToString());
        }
        finally
        {
            progress.ReportCompletion();
            IsBusy = false;
        }
    }

    private static void BringWindowToFront()
    {
        if (
            Application.Current?.ApplicationLifetime
            is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } window }
        )
        {
            return;
        }

        if (window.WindowState == Avalonia.Controls.WindowState.Minimized)
            window.WindowState = Avalonia.Controls.WindowState.Normal;

        window.Activate();
    }

    // Every video listed on a browser page, straight into the batch dialog (no per-video lookup)
    private async Task DownloadBrowserVideosAsync(string title, IReadOnlyList<IVideo> videos)
    {
        if (IsBusy || videos.Count == 0)
            return;

        var downloads = await _dialogManager.ShowDialogAsync(
            _viewModelManager.GetDownloadMultipleSetupViewModel(title, videos, true)
        );

        if (downloads is not null)
            EnqueueDownloads(downloads);
    }

    private static void PostToUI(Action action) => Avalonia.Threading.Dispatcher.UIThread.Post(action);

    // ---------------------------------------------------------------------
    // YouTube downloads
    // ---------------------------------------------------------------------

    private void EnqueueDownloads(IReadOnlyList<DownloadViewModel> downloads)
    {
        foreach (var download in downloads)
            EnqueueDownload(download);

        if (downloads.Count > 0)
        {
            ShowDownloads(DownloadFilter.All);
            _snackbarManager.Notify(
                string.Format(LocalizationManager.DownloadsQueuedFormat, downloads.Count)
            );
        }
    }

    private async void EnqueueDownload(DownloadViewModel download, int position = 0)
    {
        Downloads.Insert(position, download);
        var progress = _progressMuxer.CreateInput();

        try
        {
            using var downloader = new VideoDownloader(_youTubeSession.Cookies);
            var tagInjector = new MediaTagInjector();

            using var access = await _downloadSemaphore.AcquireAsync(download.CancellationToken);

            download.Status = DownloadStatus.Started;

            var video = await downloader.CompleteVideoAsync(
                download.Video!,
                download.CancellationToken
            );

            var downloadOption =
                download.DownloadOption
                ?? await downloader.GetBestDownloadOptionAsync(
                    download.Video!.Id,
                    download.DownloadPreference!,
                    _settingsService.ShouldInjectLanguageSpecificAudioStreams,
                    download.CancellationToken
                );

            // Batch downloads (no explicit choice) follow the settings
            var subtitleTracks =
                download.SubtitleTracks
                ?? (
                    _settingsService.ShouldInjectSubtitles && !downloadOption.IsAudioOnly
                        ? await TryGetSubtitleTracksAsync(downloader, download)
                        : []
                );

            await downloader.DownloadVideoAsync(
                download.FilePath!,
                video,
                downloadOption,
                download.AudioLanguageCodes,
                subtitleTracks,
                _settingsService.FFmpegFilePath,
                _settingsService.SegmentCount,
                new ThrottledProgress(download.Progress.Merge(progress)),
                download.CancellationToken
            );

            if (_settingsService.ShouldInjectTags)
            {
                try
                {
                    await tagInjector.InjectTagsAsync(
                        download.FilePath!,
                        video,
                        download.CancellationToken
                    );
                }
                catch
                {
                    // Media tagging is not critical
                }
            }

            download.Status = DownloadStatus.Completed;
        }
        catch (Exception ex)
        {
            try
            {
                // Delete the incompletely downloaded file
                if (!string.IsNullOrWhiteSpace(download.FilePath))
                    File.Delete(download.FilePath);
            }
            catch
            {
                // Ignore
            }

            download.Status =
                ex is OperationCanceledException ? DownloadStatus.Canceled : DownloadStatus.Failed;

            // Short error message for YouTube-related errors, full for others
            download.ErrorMessage = ex is YoutubeExplodeException ? ex.Message : ex.ToString();
        }
        finally
        {
            progress.ReportCompletion();
            download.Dispose();
            NotifyIfAllComplete();
        }
    }

    private static async Task<IReadOnlyList<YoutubeExplode.Videos.ClosedCaptions.ClosedCaptionTrackInfo>> TryGetSubtitleTracksAsync(
        VideoDownloader downloader,
        DownloadViewModel download
    )
    {
        try
        {
            return await downloader.GetSubtitleTracksAsync(download.Video!.Id, download.CancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return [];
        }
    }

    private void NotifyIfAllComplete()
    {
        if (!_settingsService.IsCompletionNotificationEnabled)
            return;

        // Only notify once the queue has fully drained
        if (ActiveCount > 0)
            return;

        if (CompletedCount == 0 && FailedCount == 0)
            return;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                NativeMethods.Windows.PlayNotificationSound();

                var handle =
                    (
                        Application.Current?.ApplicationLifetime
                        as IClassicDesktopStyleApplicationLifetime
                    )
                        ?.MainWindow?.TryGetPlatformHandle()
                        ?.Handle ?? 0;

                NativeMethods.Windows.FlashTaskbar(handle);
            }
        }
        catch
        {
            // Notification is best-effort
        }

        _snackbarManager.Notify(
            FailedCount > 0
                ? string.Format(
                    LocalizationManager.DownloadsFinishedWithFailuresFormat,
                    CompletedCount,
                    FailedCount
                )
                : LocalizationManager.AllDownloadsCompletedMessage
        );
    }

    // ---------------------------------------------------------------------
    // List management
    // ---------------------------------------------------------------------

    [RelayCommand]
    private void RemoveDownload(DownloadViewModel download)
    {
        Downloads.Remove(download);
        download.CancelCommand.ExecuteIfCan(null);
        download.Dispose();
    }

    [RelayCommand]
    private void RemoveSuccessfulDownloads()
    {
        foreach (var download in Downloads.ToArray())
        {
            if (download.Status == DownloadStatus.Completed)
                RemoveDownload(download);
        }
    }

    [RelayCommand]
    private void RemoveInactiveDownloads()
    {
        foreach (var download in Downloads.ToArray())
        {
            if (!download.IsActive)
                RemoveDownload(download);
        }
    }

    [RelayCommand]
    private void RestartDownload(DownloadViewModel download)
    {
        var position = Math.Max(0, Downloads.IndexOf(download));
        RemoveDownload(download);

        if (download.IsGeneric)
        {
            var request = download.GenericRequest!;

            EnqueueGenericDownload(
                _viewModelManager.GetGenericDownloadViewModel(request),
                request,
                position
            );

            return;
        }

        var newDownload = download.DownloadOption is not null
            ? _viewModelManager.GetDownloadViewModel(
                download.Video!,
                download.DownloadOption,
                download.FilePath!,
                download.AudioLanguageCodes,
                download.SubtitleTracks
            )
            : _viewModelManager.GetDownloadViewModel(
                download.Video!,
                download.DownloadPreference!,
                download.FilePath!
            );

        EnqueueDownload(newDownload, position);
    }

    [RelayCommand]
    private void RestartFailedDownloads()
    {
        foreach (var download in Downloads.ToArray())
        {
            if (download.Status == DownloadStatus.Failed)
                RestartDownload(download);
        }
    }

    [RelayCommand]
    private void CancelAllDownloads()
    {
        foreach (var download in Downloads)
            download.CancelCommand.ExecuteIfCan(null);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CancelAllDownloads();

            _eventSubscription.Dispose();
            _downloadSemaphore.Dispose();
        }

        base.Dispose(disposing);
    }
}
