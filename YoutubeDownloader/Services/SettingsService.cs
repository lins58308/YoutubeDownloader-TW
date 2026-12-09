using System.IO;
using System.Text.Json.Serialization;
using Cogwheel;
using CommunityToolkit.Mvvm.ComponentModel;
using YoutubeDownloader.Core.Downloading;
using YoutubeDownloader.Localization;
using Container = YoutubeExplode.Videos.Streams.Container;

namespace YoutubeDownloader.Services;

[ObservableObject]
public partial class SettingsService()
    : SettingsBase(StartOptions.Current.SettingsPath, SettingsSerializerContext.Default)
{
    [ObservableProperty]
    public partial Language Language { get; set; } = Language.ChineseTraditional;

    [ObservableProperty]
    public partial bool IsAuthPersisted { get; set; } = true;

    [ObservableProperty]
    public partial string? FFmpegFilePath { get; set; }

    [ObservableProperty]
    public partial string? LastSaveDirectoryPath { get; set; }

    [ObservableProperty]
    public partial bool IsCompletionNotificationEnabled { get; set; } = true;

    [ObservableProperty]
    public partial bool ShouldInjectLanguageSpecificAudioStreams { get; set; } = true;

    [ObservableProperty]
    public partial bool ShouldInjectSubtitles { get; set; } = true;

    [ObservableProperty]
    public partial bool ShouldInjectTags { get; set; } = true;

    [ObservableProperty]
    public partial bool ShouldSkipExistingFiles { get; set; }

    [ObservableProperty]
    public partial string FileNameTemplate { get; set; } = "$title";

    [ObservableProperty]
    public partial int ParallelLimit { get; set; } = 2;

    // ---- Downloads ----

    // Parallel connections used for each stream of a single video
    [ObservableProperty]
    public partial int SegmentCount { get; set; } = 4;

    // ---- Layout ----

    [ObservableProperty]
    public partial bool IsSidebarCollapsed { get; set; }

    // ---- Browser ----

    [ObservableProperty]
    public partial bool IsAdBlockEnabled { get; set; } = true;

    // Engine for sites other than YouTube; Auto picks by link type
    [ObservableProperty]
    public partial Utils.DownloadEngineKind PreferredEngine { get; set; } =
        Utils.DownloadEngineKind.Auto;

    // When an engine fails, retry the link with the other installed engines
    [ObservableProperty]
    public partial bool IsEngineFallbackEnabled { get; set; } = true;

    // Links that point into a playlist (YouTube watch?v=..&list=.., or a playlist on another
    // site) download the whole list instead of just the one video
    [ObservableProperty]
    public partial bool ShouldDownloadWholePlaylist { get; set; } = true;

    [ObservableProperty]
    public partial string BrowserHomePage { get; set; } = "https://www.youtube.com";

    // ---- YouTube account (signed in inside the app, cookie session) ----

    [ObservableProperty]
    [JsonConverter(typeof(EncryptedStringConverter))]
    public partial string? YouTubeCookies { get; set; }

    [ObservableProperty]
    public partial string? YouTubeAccountName { get; set; }

    [ObservableProperty]
    public partial string? YouTubeAccountHandle { get; set; }

    [ObservableProperty]
    public partial string? YouTubeAccountPictureUrl { get; set; }

    // ---- Google account (user's own OAuth client) ----

    [ObservableProperty]
    public partial string? GoogleClientId { get; set; }

    [ObservableProperty]
    [JsonConverter(typeof(EncryptedStringConverter))]
    public partial string? GoogleClientSecret { get; set; }

    [ObservableProperty]
    [JsonConverter(typeof(EncryptedStringConverter))]
    public partial string? GoogleRefreshToken { get; set; }

    [ObservableProperty]
    public partial string? GoogleAccountName { get; set; }

    [ObservableProperty]
    public partial string? GoogleAccountEmail { get; set; }

    [ObservableProperty]
    public partial string? GoogleAccountPictureUrl { get; set; }

    [ObservableProperty]
    [JsonConverter(typeof(ContainerConverter))]
    public partial Container LastContainer { get; set; } = Container.Mp4;

    [ObservableProperty]
    public partial VideoQualityPreference LastVideoQualityPreference { get; set; } =
        VideoQualityPreference.Highest;

    public override void Save()
    {
        if (Path.GetDirectoryName(Path.GetFullPath(StartOptions.Current.SettingsPath)) is { } dir)
            Directory.CreateDirectory(dir);

        // Don't keep the Google session on disk unless asked to
        var refreshToken = GoogleRefreshToken;
        var youTubeCookies = YouTubeCookies;
        if (!IsAuthPersisted)
        {
            GoogleRefreshToken = null;
            YouTubeCookies = null;
        }

        base.Save();

        GoogleRefreshToken = refreshToken;
        YouTubeCookies = youTubeCookies;
    }
}

public partial class SettingsService
{
    [JsonSerializable(typeof(SettingsService))]
    [JsonSourceGenerationOptions(UseStringEnumConverter = true)]
    private partial class SettingsSerializerContext : JsonSerializerContext;
}
