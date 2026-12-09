using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YoutubeDownloader.Utils;
using PowerKit.Extensions;
using YoutubeDownloader.Framework;
using YoutubeDownloader.Localization;
using YoutubeDownloader.Services;

namespace YoutubeDownloader.ViewModels.Dialogs;

public partial class SettingsViewModel : DialogViewModelBase
{
    private readonly DialogManager _dialogManager;
    private readonly SettingsService _settingsService;

    private readonly IDisposable _eventSubscription;

    public SettingsViewModel(
        DialogManager dialogManager,
        LocalizationManager localizationManager,
        SettingsService settingsService
    )
    {
        _dialogManager = dialogManager;
        LocalizationManager = localizationManager;
        _settingsService = settingsService;

        _eventSubscription = _settingsService.WatchAllProperties(OnAllPropertiesChanged);
    }

    public LocalizationManager LocalizationManager { get; }

    public IReadOnlyList<Language> AvailableLanguages { get; } = Enum.GetValues<Language>();

    public Language Language
    {
        get => _settingsService.Language;
        set => _settingsService.Language = value;
    }

    public bool IsAuthPersisted
    {
        get => _settingsService.IsAuthPersisted;
        set => _settingsService.IsAuthPersisted = value;
    }

    public bool IsCompletionNotificationEnabled
    {
        get => _settingsService.IsCompletionNotificationEnabled;
        set => _settingsService.IsCompletionNotificationEnabled = value;
    }

    public string? FFmpegFilePath
    {
        get => _settingsService.FFmpegFilePath;
        set => _settingsService.FFmpegFilePath = !string.IsNullOrWhiteSpace(value) ? value : null;
    }

    public bool ShouldInjectLanguageSpecificAudioStreams
    {
        get => _settingsService.ShouldInjectLanguageSpecificAudioStreams;
        set => _settingsService.ShouldInjectLanguageSpecificAudioStreams = value;
    }

    public bool ShouldInjectSubtitles
    {
        get => _settingsService.ShouldInjectSubtitles;
        set => _settingsService.ShouldInjectSubtitles = value;
    }

    public bool ShouldInjectTags
    {
        get => _settingsService.ShouldInjectTags;
        set => _settingsService.ShouldInjectTags = value;
    }

    public bool ShouldSkipExistingFiles
    {
        get => _settingsService.ShouldSkipExistingFiles;
        set => _settingsService.ShouldSkipExistingFiles = value;
    }

    public string FileNameTemplate
    {
        get => _settingsService.FileNameTemplate;
        set => _settingsService.FileNameTemplate = value;
    }

    public int SegmentCount
    {
        get => _settingsService.SegmentCount;
        set => _settingsService.SegmentCount = Math.Clamp(value, 1, 16);
    }

    public bool IsAdBlockEnabled
    {
        get => _settingsService.IsAdBlockEnabled;
        set => _settingsService.IsAdBlockEnabled = value;
    }

    public int ParallelLimit
    {
        get => _settingsService.ParallelLimit;
        set => _settingsService.ParallelLimit = Math.Clamp(value, 1, 10);
    }

    // ---- About ----

    public string AboutTitle => $"YoutubeDownloader 繁體中文版 v{Program.VersionString}";

    public string AboutCopyright => Program.CopyrightNotice;

    // ---- Download engines ----

    public IReadOnlyList<EngineChoice> EngineChoices =>
        GenericDownloadSetupViewModel.BuildEngineChoices(LocalizationManager);

    public EngineChoice? PreferredEngine
    {
        get => EngineChoices.FirstOrDefault(c => c.Kind == _settingsService.PreferredEngine);
        set
        {
            if (value is not null)
                _settingsService.PreferredEngine = value.Kind;
        }
    }

    public bool IsEngineFallbackEnabled
    {
        get => _settingsService.IsEngineFallbackEnabled;
        set => _settingsService.IsEngineFallbackEnabled = value;
    }

    public bool ShouldDownloadWholePlaylist
    {
        get => _settingsService.ShouldDownloadWholePlaylist;
        set => _settingsService.ShouldDownloadWholePlaylist = value;
    }

    public IReadOnlyList<EngineRowViewModel> EngineRows =>
        _engineRows ??= DownloadEngine.All.Select(e => new EngineRowViewModel(e, LocalizationManager, this)).ToArray();

    private IReadOnlyList<EngineRowViewModel>? _engineRows;

    // Installing changes the "(not installed)" labels in the picker
    internal void OnEngineInstalled()
    {
        OnPropertyChanged(nameof(EngineChoices));
        OnPropertyChanged(nameof(PreferredEngine));
    }

    [RelayCommand]
    private async Task BrowseFFmpegFilePathAsync()
    {
        var fileTypes = OperatingSystem.IsWindows()
            ? new[]
            {
                new FilePickerFileType("FFmpeg") { Patterns = ["*.exe"] },
                FilePickerFileTypes.All,
            }
            : null;

        var filePath = await _dialogManager.PromptOpenFilePathAsync(fileTypes);

        if (string.IsNullOrWhiteSpace(filePath))
            return;

        FFmpegFilePath = filePath;
    }

    [RelayCommand]
    private void ResetFFmpegFilePath() => FFmpegFilePath = null;

    // The extension ships next to the exe; show the folder (needed for "Load unpacked") and its guide
    [RelayCommand]
    private void OpenExtensionFolder()
    {
        // Rebuilt from the copy inside the exe if any of it was deleted
        var dirPath = BundledFiles.EnsureExtension();
        if (!Directory.Exists(dirPath))
            return;

        try
        {
            Process.Start("explorer", [dirPath]);

            var readmePath = Path.Combine(dirPath, "README.txt");
            if (File.Exists(readmePath))
                Process.Start(new ProcessStartInfo(readmePath) { UseShellExecute = true });
        }
        catch
        {
            // Ignore: nothing useful to report if Explorer can't start
        }
    }

    // DaVinci Resolve Studio panel
    public string ResolvePluginButtonText =>
        ResolvePlugin.IsInstalled
            ? LocalizationManager.ResolvePluginReinstallButton
            : LocalizationManager.ResolvePluginInstallButton;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallResolvePluginCommand))]
    public partial bool IsInstallingResolvePlugin { get; set; }

    [ObservableProperty]
    public partial string? ResolvePluginStatus { get; set; }

    private bool CanInstallResolvePlugin() => !IsInstallingResolvePlugin;

    [RelayCommand(CanExecute = nameof(CanInstallResolvePlugin))]
    private async Task InstallResolvePluginAsync()
    {
        IsInstallingResolvePlugin = true;
        try
        {
            var result = await Task.Run(ResolvePlugin.Install);
            if (result == ResolvePlugin.Result.AccessDenied)
                result = await Task.Run(ResolvePlugin.InstallElevated) ?? ResolvePlugin.Result.AccessDenied;

            ResolvePluginStatus = result switch
            {
                ResolvePlugin.Result.Installed => LocalizationManager.ResolvePluginInstalledMessage,
                ResolvePlugin.Result.ResolveNotFound => LocalizationManager.ResolvePluginNoResolveMessage,
                ResolvePlugin.Result.AccessDenied => LocalizationManager.ResolvePluginAccessDeniedMessage,
                _ => LocalizationManager.ResolvePluginFailedMessage,
            };
            OnPropertyChanged(nameof(ResolvePluginButtonText));
        }
        finally
        {
            IsInstallingResolvePlugin = false;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _settingsService.Save();
            _eventSubscription.Dispose();
        }

        base.Dispose(disposing);
    }
}

// One engine in Settings: what it's for, whether it's installed, install/update button
public partial class EngineRowViewModel(
    DownloadEngine engine,
    LocalizationManager localizationManager,
    SettingsViewModel owner
) : ObservableObject
{
    public string Name => engine.Name;

    public string Description =>
        engine.Kind switch
        {
            DownloadEngineKind.YtDlp => localizationManager.EngineYtDlpDescription,
            DownloadEngineKind.GalleryDl => localizationManager.EngineGalleryDlDescription,
            DownloadEngineKind.M3u8 => localizationManager.EngineM3u8Description,
            _ => "",
        };

    public bool IsInstalled => engine.IsInstalled;

    public string StatusText =>
        IsBusy ? localizationManager.EngineInstallingStatus
        : !string.IsNullOrEmpty(ErrorText) ? ErrorText
        : IsInstalled ? localizationManager.EngineInstalledStatus
        : localizationManager.EngineNotInstalledStatus;

    public string ActionText =>
        IsInstalled ? localizationManager.EngineUpdateButton : localizationManager.EngineInstallButton;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial string? ErrorText { get; set; }

    private bool CanInstall() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task InstallAsync()
    {
        IsBusy = true;
        ErrorText = null;

        try
        {
            await engine.InstallAsync();
        }
        catch (Exception ex)
        {
            ErrorText = ex.Message;
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(IsInstalled));
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(ActionText));
            owner.OnEngineInstalled();
        }
    }
}
