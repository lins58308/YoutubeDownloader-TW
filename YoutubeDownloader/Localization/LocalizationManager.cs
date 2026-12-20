using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.ComponentModel;
using PowerKit;
using PowerKit.Extensions;
using YoutubeDownloader.Services;

namespace YoutubeDownloader.Localization;

public partial class LocalizationManager : ObservableObject, IDisposable
{
    private readonly IDisposable _eventSubscription;

    public LocalizationManager(SettingsService settingsService)
    {
        Current = this;

        _eventSubscription = Disposable.Merge(
            settingsService.WatchProperty(o => o.Language, v => Language = v, true),
            this.WatchProperty(
                o => o.Language,
                _ =>
                {
                    foreach (var propertyName in EnglishLocalization.Keys)
                        OnPropertyChanged(propertyName);
                }
            )
        );
    }

    // Used by value converters, which cannot receive dependencies through the constructor
    public static LocalizationManager? Current { get; private set; }

    [ObservableProperty]
    public partial Language Language { get; set; } = Language.System;

    private IReadOnlyDictionary<string, string> ActiveLocalization =>
        Language switch
        {
            Language.English => EnglishLocalization,
            Language.ChineseTraditional => ChineseTraditionalLocalization,
            _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals(
                "zh",
                StringComparison.OrdinalIgnoreCase
            )
                ? ChineseTraditionalLocalization
                : EnglishLocalization,
        };

    private string Get([CallerMemberName] string? key = null)
    {
        if (string.IsNullOrWhiteSpace(key))
            return string.Empty;

        if (
            ActiveLocalization.TryGetValue(key, out var value)
            // English is used as a fallback
            || EnglishLocalization.TryGetValue(key, out value)
        )
        {
            return value;
        }

        return $"Missing localization for '{key}'";
    }

    public void Dispose() => _eventSubscription.Dispose();
}

public partial class LocalizationManager
{
    // ---- Window ----

    public string WindowCloseTooltip => Get();
    public string WindowMinimizeTooltip => Get();
    public string WindowMaximizeTooltip => Get();

    // ---- Toolbar ----

    public string QueryPlaceholderText => Get();
    public string QueryTooltip => Get();
    public string SearchButton => Get();
    public string PasteTooltip => Get();
    public string OpenDownloadsFolderTooltip => Get();
    public string SettingsTooltip => Get();

    // ---- Sidebar ----

    public string SidebarLibraryHeader => Get();
    public string SidebarDiscoverHeader => Get();
    public string NavAllDownloads => Get();
    public string NavActive => Get();
    public string NavCompleted => Get();
    public string NavFailed => Get();
    public string NavSearch => Get();
    public string NavOtherSites => Get();
    public string NavAccount => Get();
    public string NavSettings => Get();

    // ---- Downloads page ----

    public string ItemsCountFormat => Get();
    public string FilterPlaceholderText => Get();
    public string MoreActionsTooltip => Get();
    public string ContextMenuRemoveSuccessful => Get();
    public string ContextMenuRemoveInactive => Get();
    public string ContextMenuRestartFailed => Get();
    public string ContextMenuCancelAll => Get();
    public string EmptyDownloadsTitle => Get();
    public string EmptyDownloadsMessage => Get();
    public string EmptyFilterTitle => Get();
    public string EmptyFilterMessage => Get();
    public string DownloadStatusEnqueued => Get();
    public string DownloadStatusCompleted => Get();
    public string DownloadStatusCanceled => Get();
    public string DownloadStatusFailed => Get();
    public string RemainingFormat => Get();
    public string ClickToCopyErrorTooltip => Get();
    public string ShowFileTooltip => Get();
    public string PlayTooltip => Get();
    public string CancelDownloadTooltip => Get();
    public string RestartDownloadTooltip => Get();
    public string RemoveDownloadTooltip => Get();
    public string OtherSiteLabel => Get();

    // ---- Search page ----

    public string SearchResultsTitle => Get();
    public string SearchResultsCountFormat => Get();
    public string EmptySearchTitle => Get();
    public string EmptySearchMessage => Get();
    public string SearchingText => Get();
    public string DownloadSelectedButton => Get();
    public string DownloadThisTooltip => Get();

    // ---- Status bar ----

    public string StatusSummaryFormat => Get();
    public string AllDownloadsCompletedMessage => Get();
    public string DownloadsFinishedWithFailuresFormat => Get();
    public string DownloadsQueuedFormat => Get();

    // ---- Settings ----

    public string SettingsTitle => Get();
    public string SettingsGeneralHeader => Get();
    public string SettingsDownloadHeader => Get();
    public string SettingsAdvancedHeader => Get();
    public string LanguageLabel => Get();
    public string LanguageTooltip => Get();
    public string LanguageSystemName => Get();
    public string NotifyOnCompleteLabel => Get();
    public string NotifyOnCompleteTooltip => Get();
    public string PersistAuthLabel => Get();
    public string PersistAuthTooltip => Get();
    public string InjectAltLanguagesLabel => Get();
    public string InjectAltLanguagesTooltip => Get();
    public string InjectSubtitlesLabel => Get();
    public string InjectSubtitlesTooltip => Get();
    public string InjectTagsLabel => Get();
    public string InjectTagsTooltip => Get();
    public string SkipExistingFilesLabel => Get();
    public string SkipExistingFilesTooltip => Get();
    public string FileNameTemplateLabel => Get();
    public string FileNameTemplateTooltip => Get();
    public string ParallelLimitLabel => Get();
    public string ParallelLimitTooltip => Get();
    public string FFmpegPathLabel => Get();
    public string FFmpegPathTooltip => Get();
    public string FFmpegPathPlaceholderText => Get();
    public string FFmpegPathResetTooltip => Get();
    public string FFmpegPathBrowseTooltip => Get();

    public string LogOutButton => Get();

    // ---- Download setup ----

    public string CopyMenuItem => Get();
    public string LiveLabel => Get();
    public string AudioLabel => Get();
    public string UpscaledLabel => Get();
    public string FormatLabel => Get();
    public string ContainerLabel => Get();
    public string VideoQualityLabel => Get();
    public string QualityHighest => Get();
    public string QualityLowest => Get();
    public string SelectAllButton => Get();
    public string SelectNoneButton => Get();
    public string SelectedCountFormat => Get();
    public string PlaylistTitleFormat => Get();
    public string ChannelTitleFormat => Get();
    public string SearchTitleFormat => Get();
    public string AggregateTitleFormat => Get();

    // ---- Common buttons ----

    public string CloseButton => Get();
    public string DoneButton => Get();
    public string DownloadButton => Get();
    public string CancelButton => Get();

    // ---- Dialog messages ----

    public string FFmpegMissingTitle => Get();
    public string FFmpegMissingMessage => Get();
    public string FFmpegDownloadingTitle => Get();
    public string FFmpegDownloadCompletedTitle => Get();
    public string NothingFoundTitle => Get();
    public string NothingFoundMessage => Get();
    public string ErrorTitle => Get();
    public string CopiedMessage => Get();

    // ---- Generic (yt-dlp) download ----

    public string GenericDownloadTitle => Get();
    public string GenericUrlLabel => Get();
    public string GenericUrlPlaceholderText => Get();
    public string GenericOutputFolderLabel => Get();
    public string GenericAudioOnlyLabel => Get();
    public string GenericBrowseFolderTooltip => Get();
    public string GenericDownloadHint => Get();
    public string YtDlpMissingTitle => Get();
    public string YtDlpMissingMessage => Get();

    // ---- New in 2.1 ----

    public string WindowRestoreTooltip => Get();
    public string ToggleSidebarTooltip => Get();
    public string NavBrowser => Get();
    public string AudioTracksCountFormat => Get();
    public string SubtitlesCountFormat => Get();
    public string AutoGeneratedLabel => Get();
    public string FormatsLabel => Get();
    public string FormatsHint => Get();
    public string AudioTracksLabel => Get();
    public string SubtitlesLabel => Get();
    public string SegmentCountLabel => Get();
    public string SegmentCountHint => Get();
    public string FormatSelectionSummary => Get();
    public string FormatSummaryFormats => Get();
    public string FormatSummaryAudio => Get();
    public string FormatSummarySubtitles => Get();
    public string SegmentCountTooltip => Get();
    public string AdBlockLabel => Get();
    public string AdBlockTooltip => Get();
    public string BrowserBackTooltip => Get();
    public string BrowserForwardTooltip => Get();
    public string BrowserReloadTooltip => Get();
    public string BrowserHomeTooltip => Get();
    public string BrowserAddressPlaceholder => Get();
    public string BrowserBlockedFormat => Get();
    public string BrowserAdBlockOff => Get();
    public string BrowserAdBlockTooltip => Get();
    public string BrowserDownloadPageButton => Get();
    public string BrowserDownloadPageTooltip => Get();
    public string BrowserMediaPanelTooltip => Get();
    public string BrowserMediaTitle => Get();
    public string BrowserMediaHint => Get();
    public string BrowserMediaEmpty => Get();
    public string BrowserMediaThisPage => Get();
    public string BrowserMediaWholeList => Get();
    public string BrowserMediaVideo => Get();
    public string BrowserDownloadAllFormat => Get();
    public string ExternalBusyMessage => Get();
    public string YouTubeRefusedFallbackMessage => Get();
    public string WholePlaylistLabel => Get();
    public string WholePlaylistTooltip => Get();
    public string SettingsExtensionHeader => Get();
    public string ExtensionLabel => Get();
    public string ExtensionDescription => Get();
    public string ExtensionButton => Get();
    public string ResolvePluginLabel => Get();
    public string ResolvePluginDescription => Get();
    public string ResolvePluginInstallButton => Get();
    public string ResolvePluginReinstallButton => Get();
    public string ResolvePluginInstalledMessage => Get();
    public string ResolvePluginNoResolveMessage => Get();
    public string ResolvePluginAccessDeniedMessage => Get();
    public string ResolvePluginFailedMessage => Get();
    public string GenericPlaylistLabel => Get();
    public string BrowserMediaPlaylist => Get();
    public string BrowserMediaOtherSite => Get();
    public string PreviewButton => Get();
    public string PreviewCloseButton => Get();
    public string PreviewTooltip => Get();
    public string PreviewLoading => Get();
    public string PreviewFailedFormat => Get();
    public string EngineAutoLabel => Get();
    public string EngineNotInstalledSuffix => Get();
    public string EngineMissingTitleFormat => Get();
    public string EngineMissingMessageFormat => Get();
    public string EngineInstallingFormat => Get();
    public string EngineInstalledFormat => Get();
    public string EngineNoneInstalledMessage => Get();
    public string EngineFallbackFormat => Get();
    public string SettingsEnginesHeader => Get();
    public string PreferredEngineLabel => Get();
    public string PreferredEngineTooltip => Get();
    public string EngineFallbackLabel => Get();
    public string EngineFallbackTooltip => Get();
    public string EngineYtDlpDescription => Get();
    public string EngineGalleryDlDescription => Get();
    public string EngineM3u8Description => Get();
    public string EngineInstalledStatus => Get();
    public string EngineNotInstalledStatus => Get();
    public string EngineInstallingStatus => Get();
    public string EngineInstallButton => Get();
    public string EngineUpdateButton => Get();
    public string GenericEngineLabel => Get();
    public string SettingsAboutHeader => Get();
    public string AboutOriginalNotice => Get();
    public string BrowserUnavailableMessage => Get();
    public string AccountPageTitle => Get();
    public string AccountPageSubtitle => Get();
    public string AccountSetupTitle => Get();
    public string AccountSetupSubtitle => Get();
    public string AccountSetupSteps => Get();
    public string AccountOpenConsole => Get();
    public string AccountClientSecretLabel => Get();
    public string AccountSaveCredentials => Get();
    public string AccountInvalidClientId => Get();
    public string AccountSignInTitle => Get();
    public string AccountSignInMessage => Get();
    public string AccountSignInButton => Get();
    public string AccountWaitingForBrowser => Get();
    public string AccountEditCredentials => Get();
    public string AccountLikedVideos => Get();
    public string AccountLikedVideosHint => Get();
    public string AccountPlaylists => Get();
    public string AccountRefreshHint => Get();
    public string AccountOpenPlaylist => Get();
    public string AccountErrorDenied => Get();
    public string AccountErrorFormat => Get();
    public string AccountWebSignInTitle => Get();
    public string AccountWebSignInMessage => Get();
    public string AccountWebSignInButton => Get();
    public string AccountWebSignInHint => Get();
    public string AccountAdvancedOAuth => Get();
    public string AccountHideAdvanced => Get();
    public string AccountWatchLater => Get();
    public string AccountSignedInInApp => Get();
    public string AccountOAuthSignedIn => Get();
    public string AccountChromeSignInMessage => Get();
    public string AccountChromeSignInButton => Get();
    public string AccountInAppSignInLink => Get();
    public string AccountEnableMemberDownloads => Get();
    public string AccountEnableMemberDownloadsTip => Get();
    public string AccountChromeSignInMessageReady => Get();
    public string AccountChromeSignInLink => Get();
    public string YtDlpDownloadingMessage => Get();
}
