using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Input.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gress;
using PowerKit.Extensions;
using YoutubeDownloader.Converters;
using YoutubeDownloader.Core.Downloading;
using YoutubeDownloader.Framework;
using YoutubeDownloader.Localization;
using YoutubeDownloader.Utils.Extensions;
using YoutubeDownloader.ViewModels.Dialogs;
using YoutubeExplode.Videos;
using YoutubeExplode.Videos.ClosedCaptions;

namespace YoutubeDownloader.ViewModels.Components;

public partial class DownloadViewModel : ViewModelBase
{
    private readonly ViewModelManager _viewModelManager;
    private readonly DialogManager _dialogManager;
    private readonly SnackbarManager _snackbarManager;

    private readonly IDisposable _eventSubscription;
    private readonly CancellationTokenSource _cancellationTokenSource = new();

    private long _progressStartTimestamp;
    private bool _isDisposed;

    public DownloadViewModel(
        ViewModelManager viewModelManager,
        DialogManager dialogManager,
        SnackbarManager snackbarManager,
        LocalizationManager localizationManager
    )
    {
        _viewModelManager = viewModelManager;
        _dialogManager = dialogManager;
        _snackbarManager = snackbarManager;
        LocalizationManager = localizationManager;

        _eventSubscription = Progress.WatchProperty(o => o.Current, _ => OnProgressChanged());
    }

    public LocalizationManager LocalizationManager { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    [NotifyPropertyChangedFor(nameof(Subtitle))]
    [NotifyPropertyChangedFor(nameof(DurationText))]
    public partial IVideo? Video { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormatLabel))]
    public partial VideoDownloadOption? DownloadOption { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormatLabel))]
    public partial VideoDownloadPreference? DownloadPreference { get; set; }

    // Audio languages to include (null = everything the format offers)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormatLabel))]
    public partial IReadOnlyList<string>? AudioLanguageCodes { get; set; }

    // Subtitle tracks to embed (null = follow the settings)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormatLabel))]
    public partial IReadOnlyList<ClosedCaptionTrackInfo>? SubtitleTracks { get; set; }

    // --- Downloads from other sites (yt-dlp) ---

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGeneric))]
    [NotifyPropertyChangedFor(nameof(Title))]
    [NotifyPropertyChangedFor(nameof(Subtitle))]
    [NotifyPropertyChangedFor(nameof(FormatLabel))]
    public partial GenericDownloadRequest? GenericRequest { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    public partial string? ResolvedTitle { get; set; }

    public bool IsGeneric => GenericRequest is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FileName))]
    [NotifyPropertyChangedFor(nameof(Title))]
    public partial string? FilePath { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEnqueued))]
    [NotifyPropertyChangedFor(nameof(IsStarted))]
    [NotifyPropertyChangedFor(nameof(IsCompleted))]
    [NotifyPropertyChangedFor(nameof(IsFailed))]
    [NotifyPropertyChangedFor(nameof(IsCanceled))]
    [NotifyPropertyChangedFor(nameof(IsActive))]
    [NotifyPropertyChangedFor(nameof(IsCanceledOrFailed))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    [NotifyCanExecuteChangedFor(nameof(ShowFileCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenFileCommand))]
    public partial DownloadStatus Status { get; set; } = DownloadStatus.Enqueued;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CopyErrorMessageCommand))]
    public partial string? ErrorMessage { get; set; }

    [ObservableProperty]
    public partial string? RemainingText { get; private set; }

    public CancellationToken CancellationToken => _cancellationTokenSource.Token;

    public string? FileName => Path.GetFileName(FilePath);

    public string Title =>
        Video?.Title
        ?? ResolvedTitle
        ?? (
            !string.IsNullOrWhiteSpace(FilePath) && File.Exists(FilePath)
                ? Path.GetFileNameWithoutExtension(FilePath)
                : null
        )
        ?? GenericRequest?.Url
        ?? FileName
        ?? "";

    public string Subtitle =>
        Video?.Author.ChannelTitle
        ?? (
            Uri.TryCreate(GenericRequest?.Url, UriKind.Absolute, out var uri)
                ? uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
                    ? uri.Host[4..]
                    : uri.Host
                : LocalizationManager.OtherSiteLabel
        );

    public string? DurationText => Video is not null ? DurationToStringConverter.FormatVideo(Video) : null;

    public string FormatLabel
    {
        get
        {
            if (IsGeneric)
                return GenericRequest!.AudioOnly ? $"{LocalizationManager.AudioLabel} · MP3" : "MP4";

            if (DownloadOption is { } option)
            {
                var container = option.Container.Name.ToUpperInvariant();
                var label = option.IsAudioOnly || option.VideoQuality is null
                    ? $"{LocalizationManager.AudioLabel} · {container}"
                    : $"{option.VideoQuality.Value.Label} · {container}";

                if (AudioLanguageCodes is { Count: > 1 } && !option.IsAudioOnly)
                    label += " · " + string.Format(LocalizationManager.AudioTracksCountFormat, AudioLanguageCodes.Count);

                if (SubtitleTracks is { Count: > 0 } && !option.IsAudioOnly)
                    label += " · " + string.Format(LocalizationManager.SubtitlesCountFormat, SubtitleTracks.Count);

                return label;
            }

            if (DownloadPreference is { } preference)
            {
                var container = preference.PreferredContainer.Name.ToUpperInvariant();
                return preference.PreferredContainer.IsAudioOnly
                    ? $"{LocalizationManager.AudioLabel} · {container}"
                    : $"{VideoQualityPreferenceToStringConverter.Format(preference.PreferredVideoQuality)} · {container}";
            }

            return "";
        }
    }

    public ProgressContainer<Percentage> Progress { get; } = new();

    public bool IsProgressIndeterminate => Progress.Current.Fraction is <= 0 or >= 1;

    public bool IsEnqueued => Status == DownloadStatus.Enqueued;

    public bool IsStarted => Status == DownloadStatus.Started;

    public bool IsCompleted => Status == DownloadStatus.Completed;

    public bool IsFailed => Status == DownloadStatus.Failed;

    public bool IsCanceled => Status == DownloadStatus.Canceled;

    public bool IsActive => Status is DownloadStatus.Enqueued or DownloadStatus.Started;

    public bool IsCanceledOrFailed => Status is DownloadStatus.Canceled or DownloadStatus.Failed;

    public bool Matches(string? filter) =>
        string.IsNullOrWhiteSpace(filter)
        || Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
        || Subtitle.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
        || (FileName?.Contains(filter, StringComparison.CurrentCultureIgnoreCase) ?? false);

    private void OnProgressChanged()
    {
        OnPropertyChanged(nameof(IsProgressIndeterminate));

        var fraction = Progress.Current.Fraction;
        if (fraction <= 0)
        {
            RemainingText = null;
            return;
        }

        if (_progressStartTimestamp == 0)
        {
            _progressStartTimestamp = Stopwatch.GetTimestamp();
            return;
        }

        // Estimate after a little progress has been made so the number is meaningful
        if (fraction is < 0.02 or >= 1)
        {
            RemainingText = null;
            return;
        }

        var elapsed = Stopwatch.GetElapsedTime(_progressStartTimestamp);
        var remaining = TimeSpan.FromSeconds(elapsed.TotalSeconds * (1 - fraction) / fraction);

        RemainingText = string.Format(
            LocalizationManager.RemainingFormat,
            DurationToStringConverter.Format(TimeSpan.FromSeconds(Math.Ceiling(remaining.TotalSeconds)))
        );
    }

    private bool CanCancel() => Status is DownloadStatus.Enqueued or DownloadStatus.Started;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        if (_isDisposed)
            return;

        _cancellationTokenSource.Cancel();
    }

    private bool CanShowFile() => Status == DownloadStatus.Completed && OperatingSystem.IsWindows();

    [RelayCommand(CanExecute = nameof(CanShowFile))]
    private async Task ShowFileAsync()
    {
        if (string.IsNullOrWhiteSpace(FilePath))
            return;

        try
        {
            if (File.Exists(FilePath))
                Process.Start("explorer", ["/select,", FilePath]);
            else if (Directory.Exists(FilePath))
                Process.Start("explorer", [FilePath]);
        }
        catch (Exception ex)
        {
            await _dialogManager.ShowDialogAsync(
                _viewModelManager.GetMessageBoxViewModel(LocalizationManager.ErrorTitle, ex.Message)
            );
        }
    }

    private bool CanOpenFile() => Status == DownloadStatus.Completed;

    [RelayCommand(CanExecute = nameof(CanOpenFile))]
    private async Task OpenFileAsync()
    {
        if (string.IsNullOrWhiteSpace(FilePath))
            return;

        try
        {
            Process.StartShellExecute(FilePath);
        }
        catch (Exception ex)
        {
            await _dialogManager.ShowDialogAsync(
                _viewModelManager.GetMessageBoxViewModel(LocalizationManager.ErrorTitle, ex.Message)
            );
        }
    }

    [RelayCommand]
    private async Task CopyErrorMessageAsync()
    {
        if (string.IsNullOrWhiteSpace(ErrorMessage))
            return;

        if (Application.Current?.ApplicationLifetime?.TryGetTopLevel()?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(ErrorMessage);
            _snackbarManager.Notify(LocalizationManager.CopiedMessage);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (_isDisposed)
            return;

        _isDisposed = true;

        _eventSubscription.Dispose();
        _cancellationTokenSource.Dispose();
    }
}
