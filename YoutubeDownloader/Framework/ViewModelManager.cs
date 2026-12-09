using System;
using System.Collections.Generic;
using Microsoft.Extensions.DependencyInjection;
using PowerKit.Extensions;
using YoutubeDownloader.Core.Downloading;
using YoutubeDownloader.Localization;
using YoutubeDownloader.ViewModels;
using YoutubeDownloader.ViewModels.Components;
using YoutubeDownloader.ViewModels.Dialogs;
using YoutubeExplode.Videos;
using YoutubeExplode.Videos.ClosedCaptions;

namespace YoutubeDownloader.Framework;

public class ViewModelManager(IServiceProvider services, LocalizationManager localizationManager)
{
    public MainViewModel GetMainViewModel() => services.GetRequiredService<MainViewModel>();

    public DashboardViewModel GetDashboardViewModel() =>
        services.GetRequiredService<DashboardViewModel>();

    public DownloadViewModel GetDownloadViewModel(
        IVideo video,
        VideoDownloadOption downloadOption,
        string filePath,
        IReadOnlyList<string>? audioLanguageCodes = null,
        IReadOnlyList<ClosedCaptionTrackInfo>? subtitleTracks = null
    )
    {
        var viewModel = services.GetRequiredService<DownloadViewModel>();

        viewModel.Video = video;
        viewModel.DownloadOption = downloadOption;
        viewModel.FilePath = filePath;
        viewModel.AudioLanguageCodes = audioLanguageCodes;
        viewModel.SubtitleTracks = subtitleTracks;

        return viewModel;
    }

    public DownloadViewModel GetDownloadViewModel(
        IVideo video,
        VideoDownloadPreference downloadPreference,
        string filePath
    )
    {
        var viewModel = services.GetRequiredService<DownloadViewModel>();

        viewModel.Video = video;
        viewModel.DownloadPreference = downloadPreference;
        viewModel.FilePath = filePath;

        return viewModel;
    }

    public DownloadViewModel GetGenericDownloadViewModel(GenericDownloadRequest request)
    {
        var viewModel = services.GetRequiredService<DownloadViewModel>();

        viewModel.GenericRequest = request;
        viewModel.FilePath = request.OutputDirectoryPath;

        return viewModel;
    }

    public DownloadMultipleSetupViewModel GetDownloadMultipleSetupViewModel(
        string title,
        IReadOnlyList<IVideo> availableVideos,
        bool preselectVideos = true
    )
    {
        var viewModel = services.GetRequiredService<DownloadMultipleSetupViewModel>();

        viewModel.Title = title;
        viewModel.AvailableVideos = availableVideos;

        if (preselectVideos)
            viewModel.SelectedVideos.AddRange(availableVideos);

        return viewModel;
    }

    public DownloadSingleSetupViewModel GetDownloadSingleSetupViewModel(
        IVideo video,
        IReadOnlyList<VideoDownloadOption> availableDownloadOptions,
        IReadOnlyList<ClosedCaptionTrackInfo> availableSubtitleTracks,
        bool preferAudio = false
    )
    {
        var viewModel = services.GetRequiredService<DownloadSingleSetupViewModel>();

        viewModel.Video = video;
        viewModel.Load(availableDownloadOptions, availableSubtitleTracks, preferAudio);

        return viewModel;
    }

    public GenericDownloadSetupViewModel GetGenericDownloadSetupViewModel() =>
        services.GetRequiredService<GenericDownloadSetupViewModel>();

    public MessageBoxViewModel GetMessageBoxViewModel(
        string title,
        string message,
        string? okButtonText,
        string? cancelButtonText
    )
    {
        var viewModel = services.GetRequiredService<MessageBoxViewModel>();

        viewModel.Title = title;
        viewModel.Message = message;
        viewModel.DefaultButtonText = okButtonText;
        viewModel.CancelButtonText = cancelButtonText;

        return viewModel;
    }

    public MessageBoxViewModel GetMessageBoxViewModel(string title, string message) =>
        GetMessageBoxViewModel(title, message, localizationManager.CloseButton, null);

    public SettingsViewModel GetSettingsViewModel() =>
        services.GetRequiredService<SettingsViewModel>();
}
