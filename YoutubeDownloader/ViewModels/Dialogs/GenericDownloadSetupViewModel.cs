using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Input.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PowerKit.Extensions;
using YoutubeDownloader.Framework;
using YoutubeDownloader.Localization;
using YoutubeDownloader.Services;
using YoutubeDownloader.Utils;
using YoutubeDownloader.Utils.Extensions;

namespace YoutubeDownloader.ViewModels.Dialogs;

public record GenericDownloadRequest(
    string Url,
    string OutputDirectoryPath,
    bool AudioOnly,
    DownloadEngineKind Engine = DownloadEngineKind.Auto,
    bool IncludePlaylist = false,
    string? Referer = null,
    string? PageTitle = null
);

// An entry of the engine picker
public record EngineChoice(DownloadEngineKind Kind, string Label);

public partial class GenericDownloadSetupViewModel(
    DialogManager dialogManager,
    LocalizationManager localizationManager,
    SettingsService settingsService
) : DialogViewModelBase<GenericDownloadRequest>
{
    public LocalizationManager LocalizationManager { get; } = localizationManager;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    public partial string? Url { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    public partial string? OutputDirectoryPath { get; set; }

    [ObservableProperty]
    public partial bool AudioOnly { get; set; }

    // Whole playlist when the link is one (defaults to the setting)
    [ObservableProperty]
    public partial bool IncludePlaylist { get; set; }

    // Set when the link comes from a page in the built-in browser
    public string? Referer { get; set; }

    public string? PageTitle { get; set; }

    [ObservableProperty]
    public partial bool IsPreviewOpen { get; set; }

    [RelayCommand]
    private void TogglePreview() => IsPreviewOpen = !IsPreviewOpen && CanPreview;

    // Bare stream manifests have no page to show and browsers can't play them directly
    public bool CanPreview =>
        Uri.TryCreate(Url?.Trim(), UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https"
        && !DownloadEngine.IsStreamManifest(uri.AbsoluteUri);

    partial void OnUrlChanged(string? value)
    {
        OnPropertyChanged(nameof(CanPreview));
        if (!CanPreview)
            IsPreviewOpen = false;
    }

    public IReadOnlyList<EngineChoice> Engines { get; } =
        BuildEngineChoices(localizationManager);

    [ObservableProperty]
    public partial EngineChoice? SelectedEngine { get; set; }

    internal static IReadOnlyList<EngineChoice> BuildEngineChoices(LocalizationManager localization) =>
        [
            new(DownloadEngineKind.Auto, localization.EngineAutoLabel),
            .. DownloadEngine.All.Select(e => new EngineChoice(
                e.Kind,
                e.IsInstalled ? e.Name : e.Name + localization.EngineNotInstalledSuffix
            )),
        ];

    public override async Task InitializeAsync()
    {
        SelectedEngine =
            Engines.FirstOrDefault(e => e.Kind == settingsService.PreferredEngine) ?? Engines[0];

        IncludePlaylist = settingsService.ShouldDownloadWholePlaylist;

        // Default output folder: last used, else the user's Videos folder
        OutputDirectoryPath =
            !string.IsNullOrWhiteSpace(settingsService.LastSaveDirectoryPath)
            && Directory.Exists(settingsService.LastSaveDirectoryPath)
                ? settingsService.LastSaveDirectoryPath
                : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);

        // Pre-fill the URL from the clipboard when it looks like a link (unless one was given)
        if (!string.IsNullOrWhiteSpace(Url))
            return;

        try
        {
            if (
                Application.Current?.ApplicationLifetime?.TryGetTopLevel()?.Clipboard
                is { } clipboard
            )
            {
                var text = await clipboard.TryGetTextAsync();
                if (
                    !string.IsNullOrWhiteSpace(text)
                    && Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri)
                    && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                )
                {
                    Url = text.Trim();
                }
            }
        }
        catch
        {
            // Clipboard access is best-effort
        }
    }

    [RelayCommand]
    private async Task BrowseOutputFolderAsync()
    {
        var path = await dialogManager.PromptDirectoryPathAsync(OutputDirectoryPath ?? "");
        if (!string.IsNullOrWhiteSpace(path))
            OutputDirectoryPath = path;
    }

    private bool CanConfirm() =>
        !string.IsNullOrWhiteSpace(Url) && !string.IsNullOrWhiteSpace(OutputDirectoryPath);

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm()
    {
        if (string.IsNullOrWhiteSpace(Url) || string.IsNullOrWhiteSpace(OutputDirectoryPath))
            return;

        settingsService.LastSaveDirectoryPath = OutputDirectoryPath;
        Close(
            new GenericDownloadRequest(
                Url.Trim(),
                OutputDirectoryPath,
                AudioOnly,
                SelectedEngine?.Kind ?? DownloadEngineKind.Auto,
                IncludePlaylist,
                Referer,
                PageTitle
            )
        );
    }
}
