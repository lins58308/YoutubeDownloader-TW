using YoutubeDownloader.Framework;
using YoutubeDownloader.Localization;
using YoutubeDownloader.Services;
using YoutubeDownloader.ViewModels.Components;

namespace YoutubeDownloader.ViewModels;

public class MainViewModel(
    ViewModelManager viewModelManager,
    DialogManager dialogManager,
    SnackbarManager snackbarManager,
    LocalizationManager localizationManager,
    SettingsService settingsService
) : ViewModelBase
{
    public string Title { get; } = $"{Program.Name} v{Program.VersionString}";

    public DashboardViewModel Dashboard { get; } = viewModelManager.GetDashboardViewModel();

    public DialogManager Dialogs { get; } = dialogManager;

    public SnackbarManager Snackbar { get; } = snackbarManager;

    public LocalizationManager LocalizationManager { get; } = localizationManager;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            settingsService.Save();
        }

        base.Dispose(disposing);
    }
}
