using System;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Threading;
using YoutubeDownloader.Core.Utils;
using YoutubeDownloader.Framework;
using YoutubeDownloader.Utils;
using YoutubeDownloader.ViewModels.Components;

namespace YoutubeDownloader.Views.Components;

public partial class BrowserView : UserControl<BrowserViewModel>
{
    private readonly DispatcherTimer _scanTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    private NativeWebView? _webView;
    private BrowserViewModel? _subscribedViewModel;
    private bool _isAdBlockActive;

    public BrowserView()
    {
        InitializeComponent();

        _scanTimer.Tick += async (_, _) => await ScanPageAsync();

        AddressTextBox.AddHandler(KeyDownEvent, AddressTextBox_OnKeyDown, RoutingStrategies.Tunnel);
        AddressTextBox.GotFocus += (_, _) =>
        {
            if (_subscribedViewModel is not null)
                _subscribedViewModel.IsAddressEditing = true;
        };
        AddressTextBox.LostFocus += (_, _) =>
        {
            if (_subscribedViewModel is not null)
                _subscribedViewModel.IsAddressEditing = false;
        };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_subscribedViewModel is not null)
            _subscribedViewModel.ActionRequested -= OnActionRequested;

        _subscribedViewModel = DataContext as BrowserViewModel;

        if (_subscribedViewModel is not null)
            _subscribedViewModel.ActionRequested += OnActionRequested;
    }

    // The page is part of the dashboard and only hidden when not selected, so the browser
    // (and its session) is created the first time the page is shown and then kept alive.
    private void EnsureWebView()
    {
        if (_webView is null && IsLoaded && IsVisible)
            CreateWebView(_subscribedViewModel?.CurrentUrl ?? _subscribedViewModel?.HomePage);
    }

    protected override void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        EnsureWebView();
        _scanTimer.Start();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == IsVisibleProperty)
            EnsureWebView();
    }

    protected override void OnUnloaded(RoutedEventArgs e)
    {
        base.OnUnloaded(e);
        _scanTimer.Stop();
    }

    private void AddressTextBox_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        e.Handled = true;
        _subscribedViewModel?.NavigateCommand.Execute(null);
        _webView?.Focus();
    }

    private void CreateWebView(string? initialUrl)
    {
        if (_subscribedViewModel is not { } viewModel)
            return;

        _isAdBlockActive = viewModel.IsAdBlockEnabled;

        try
        {
            var webView = new NativeWebView();
            webView.EnvironmentRequested += WebView_OnEnvironmentRequested;
            webView.NavigationStarted += WebView_OnNavigationStarted;
            webView.NavigationCompleted += WebView_OnNavigationCompleted;
            webView.NewWindowRequested += WebView_OnNewWindowRequested;
            webView.WebResourceRequested += WebView_OnWebResourceRequested;

            WebViewPanel.Children.Add(webView);
            _webView = webView;

            if (!string.IsNullOrWhiteSpace(initialUrl))
                webView.Source = new Uri(initialUrl);
        }
        catch (Exception)
        {
            UnavailableText.IsVisible = true;
        }
    }

    private void DestroyWebView()
    {
        if (_webView is null)
            return;

        _webView.EnvironmentRequested -= WebView_OnEnvironmentRequested;
        _webView.NavigationStarted -= WebView_OnNavigationStarted;
        _webView.NavigationCompleted -= WebView_OnNavigationCompleted;
        _webView.NewWindowRequested -= WebView_OnNewWindowRequested;
        _webView.WebResourceRequested -= WebView_OnWebResourceRequested;

        WebViewPanel.Children.Remove(_webView);
        (_webView as IDisposable)?.Dispose();
        _webView = null;
    }

    private void OnActionRequested(BrowserAction action, string? url)
    {
        switch (action)
        {
            case BrowserAction.Navigate when !string.IsNullOrWhiteSpace(url):
                if (_webView is null)
                    CreateWebView(url);
                else
                    _webView.Navigate(new Uri(url));
                break;
            case BrowserAction.Back:
                _webView?.GoBack();
                break;
            case BrowserAction.Forward:
                _webView?.GoForward();
                break;
            case BrowserAction.Reload:
                _webView?.Refresh();
                break;
            case BrowserAction.Recreate:
                DestroyWebView();
                CreateWebView(url);
                break;
        }
    }

    private void WebView_OnEnvironmentRequested(
        object? sender,
        WebViewEnvironmentRequestedEventArgs args
    )
    {
        args.EnableDevTools = false;

        if (args is WindowsWebView2EnvironmentRequestedEventArgs windowsArgs)
        {
            // Separate profiles: blocking rules are fixed per browser process
            windowsArgs.UserDataFolder = Path.Combine(
                AppDirectories.BrowserDirectoryPath,
                _isAdBlockActive ? "protected" : "standard"
            );

            windowsArgs.Language = "zh-TW";

            if (_isAdBlockActive)
                windowsArgs.AdditionalBrowserArguments = AdBlock.BrowserArguments;
        }
    }

    private void WebView_OnNavigationStarted(object? sender, WebViewNavigationStartingEventArgs args)
    {
        if (args.Request is not { } uri)
            return;

        if (_isAdBlockActive && AdBlock.IsBlockedHost(uri.Host))
        {
            args.Cancel = true;
            _subscribedViewModel?.OnRequestBlocked();
            return;
        }

        _subscribedViewModel?.OnNavigationStarted(uri.AbsoluteUri);
    }

    private async void WebView_OnNavigationCompleted(
        object? sender,
        WebViewNavigationCompletedEventArgs args
    )
    {
        if (_webView is null || _subscribedViewModel is not { } viewModel)
            return;

        viewModel.OnNavigationCompleted();
        viewModel.CanGoBack = _webView.CanGoBack;
        viewModel.CanGoForward = _webView.CanGoForward;

        if (args.Request is { } uri)
        {
            viewModel.CurrentUrl = uri.AbsoluteUri;
            viewModel.Address = uri.AbsoluteUri;
        }

        try
        {
            if (_isAdBlockActive)
                await _webView.InvokeScript(AdBlock.PageScript);
        }
        catch
        {
            // The page may have navigated away already
        }

        await ScanPageAsync();
    }

    private void WebView_OnNewWindowRequested(
        object? sender,
        WebViewNewWindowRequestedEventArgs args
    )
    {
        // Never spawn separate windows: ads are dropped, real links open in place
        args.Handled = true;

        if (args.Request is not { } uri)
            return;

        if (_isAdBlockActive && AdBlock.IsBlockedHost(uri.Host))
        {
            _subscribedViewModel?.OnRequestBlocked();
            return;
        }

        _webView?.Navigate(uri);
    }

    private void WebView_OnWebResourceRequested(object? sender, WebResourceRequestedEventArgs args)
    {
        if (!_isAdBlockActive || args.Request?.Uri is not { } uri)
            return;

        // These never resolve (see AdBlock.BrowserArguments); only count them here
        if (AdBlock.IsBlockedHost(uri.Host))
            Dispatcher.UIThread.Post(() => _subscribedViewModel?.OnRequestBlocked());
    }

    private bool _isScanning;

    private async System.Threading.Tasks.Task ScanPageAsync()
    {
        if (_isScanning || _webView is null || !IsEffectivelyVisible || _subscribedViewModel is null)
            return;

        _isScanning = true;
        try
        {
            var result = await _webView.InvokeScript(AdBlock.MediaScanScript);
            _subscribedViewModel.ApplyScanResult(result);
            _subscribedViewModel.CanGoBack = _webView.CanGoBack;
            _subscribedViewModel.CanGoForward = _webView.CanGoForward;
        }
        catch
        {
            // Scanning is best-effort
        }
        finally
        {
            _isScanning = false;
        }
    }
}
