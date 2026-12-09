using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using YoutubeDownloader.Framework;
using YoutubeDownloader.ViewModels;

namespace YoutubeDownloader.Views;

public partial class MainView : Window<MainViewModel>
{
    public MainView()
    {
        InitializeComponent();

        // Windows dims the caption glyphs of inactive windows
        Activated += (_, _) => CaptionButtons.Classes.Set("inactive", false);
        Deactivated += (_, _) => CaptionButtons.Classes.Set("inactive", true);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        // When the platform can't blur the backdrop, use an opaque background instead
        // of letting the desktop show through a translucent tint.
        if (change.Property == ActualTransparencyLevelProperty)
            UpdateBackdrop();

        if (change.Property == WindowStateProperty)
            UpdateMaximizeButton();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        UpdateBackdrop();
    }

    private void UpdateBackdrop()
    {
        // Property changes fire while XAML is still being populated
        if (BackdropBorder is null)
            return;

        var key =
            ActualTransparencyLevel == WindowTransparencyLevel.None
                ? "WindowSolidBrush"
                : "WindowTintBrush";

        if (this.TryFindResource(key, out var brush) && brush is Avalonia.Media.IBrush b)
            BackdropBorder.Background = b;
    }

    // Lets any non-interactive surface (e.g. the toolbar) drag the window and
    // toggle maximize on double-click, like a native title bar.
    public void HandleTitleBarPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        if (e.ClickCount == 2)
            ToggleMaximize();
        else
            BeginMoveDrag(e);

        e.Handled = true;
    }

    private void UpdateMaximizeButton()
    {
        if (MaximizeGlyph is null)
            return;

        var isMaximized = WindowState == WindowState.Maximized;

        // Segoe Fluent Icons: ChromeMaximize / ChromeRestore
        MaximizeGlyph.Text = isMaximized ? "" : "";

        if (DataContext is MainViewModel viewModel)
        {
            ToolTip.SetTip(
                MaximizeButton,
                isMaximized
                    ? viewModel.LocalizationManager.WindowRestoreTooltip
                    : viewModel.LocalizationManager.WindowMaximizeTooltip
            );
        }
    }

    private void ToggleMaximize() =>
        WindowState =
            WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseButton_OnClick(object? sender, RoutedEventArgs e) => Close();

    private void MinimizeButton_OnClick(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    private void MaximizeButton_OnClick(object? sender, RoutedEventArgs e) => ToggleMaximize();
}
