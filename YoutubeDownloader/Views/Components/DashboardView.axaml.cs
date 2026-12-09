using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using PowerKit.Extensions;
using YoutubeDownloader.Framework;
using YoutubeDownloader.ViewModels.Components;
using YoutubeDownloader.Views;
using YoutubeExplode.Videos;

namespace YoutubeDownloader.Views.Components;

public partial class DashboardView : UserControl<DashboardViewModel>
{
    public DashboardView()
    {
        InitializeComponent();

        // Tunnel so Enter is intercepted before the text box inserts a new line
        QueryTextBox.AddHandler(KeyDownEvent, QueryTextBox_OnKeyDown, RoutingStrategies.Tunnel);
    }

    private void UserControl_OnLoaded(object? sender, RoutedEventArgs args) => QueryTextBox.Focus();

    // Collapse the sidebar automatically when the window gets too narrow for it
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);

        if (DataContext is DashboardViewModel viewModel)
            viewModel.SetNarrowWindow(e.NewSize.Width < 1040);
    }

    // Enter submits; Shift+Enter inserts a new line (several links at once)
    private void QueryTextBox_OnKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Enter && args.KeyModifiers != KeyModifiers.Shift)
        {
            args.Handled = true;
            ProcessQueryButton.Command?.ExecuteIfCan(ProcessQueryButton.CommandParameter);
        }
    }

    private void TitleBar_OnPointerPressed(object? sender, PointerPressedEventArgs args)
    {
        if (TopLevel.GetTopLevel(this) is MainView window)
            window.HandleTitleBarPointerPressed(args);
    }

    private void DownloadRow_OnDoubleTapped(object? sender, TappedEventArgs args)
    {
        if (sender is Control { DataContext: DownloadViewModel download })
            download.OpenFileCommand.ExecuteIfCan(null);
    }

    private void SearchRow_OnDoubleTapped(object? sender, TappedEventArgs args)
    {
        if (sender is Control { DataContext: IVideo video })
            DataContext.DownloadSearchResultCommand.ExecuteIfCan(video);
    }
}
