using System;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using YoutubeDownloader.Core.Google;
using YoutubeDownloader.Framework;
using YoutubeDownloader.Services;
using YoutubeDownloader.ViewModels.Components;

namespace YoutubeDownloader.Views.Components;

public partial class AccountView : UserControl<AccountViewModel>
{
    // The sign-in can end on a page that never fires another navigation (e.g. YouTube's
    // single-page app), so the session is also checked periodically
    private readonly DispatcherTimer _checkTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };

    private NativeWebView? _webView;
    private AccountViewModel? _subscribedViewModel;
    private bool _isChecking;

    public AccountView()
    {
        InitializeComponent();
        _checkTimer.Tick += async (_, _) => await CheckSignInAsync();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_subscribedViewModel is not null)
            _subscribedViewModel.WebSignInRequested -= OnWebSignInRequested;

        _subscribedViewModel = DataContext as AccountViewModel;

        if (_subscribedViewModel is not null)
            _subscribedViewModel.WebSignInRequested += OnWebSignInRequested;
    }

    private void OnWebSignInRequested(bool open)
    {
        if (open)
            OpenSignInWindow();
        else
            CloseSignInWindow();
    }

    private void OpenSignInWindow()
    {
        CloseSignInWindow();

        try
        {
            var webView = new NativeWebView();
            webView.EnvironmentRequested += WebView_OnEnvironmentRequested;
            webView.NavigationCompleted += WebView_OnNavigationCompleted;
            webView.NewWindowRequested += WebView_OnNewWindowRequested;

            SignInPanel.Children.Add(webView);
            _webView = webView;

            webView.Source = new Uri(YouTubeSessionService.SignInUrl);
            _checkTimer.Start();
        }
        catch (Exception ex)
        {
            _subscribedViewModel?.CancelWebSignInCommand.Execute(null);
            if (_subscribedViewModel is not null)
                _subscribedViewModel.ErrorText = ex.Message;
        }
    }

    private void CloseSignInWindow()
    {
        _checkTimer.Stop();

        if (_webView is null)
            return;

        _webView.EnvironmentRequested -= WebView_OnEnvironmentRequested;
        _webView.NavigationCompleted -= WebView_OnNavigationCompleted;
        _webView.NewWindowRequested -= WebView_OnNewWindowRequested;

        SignInPanel.Children.Remove(_webView);
        (_webView as IDisposable)?.Dispose();
        _webView = null;
    }

    private void WebView_OnEnvironmentRequested(
        object? sender,
        WebViewEnvironmentRequestedEventArgs args
    )
    {
        args.EnableDevTools = false;

        if (args is WindowsWebView2EnvironmentRequestedEventArgs windowsArgs)
        {
            windowsArgs.UserDataFolder = YouTubeSessionService.SignInProfilePath;
            windowsArgs.Language = "zh-TW";
        }
    }

    private async void WebView_OnNavigationCompleted(
        object? sender,
        WebViewNavigationCompletedEventArgs args
    ) => await CheckSignInAsync();

    private void WebView_OnNewWindowRequested(object? sender, WebViewNewWindowRequestedEventArgs args)
    {
        // Keep "use another account", help links etc. inside the same window
        args.Handled = true;
        if (args.Request is { } uri)
            _webView?.Navigate(uri);
    }

    private async System.Threading.Tasks.Task CheckSignInAsync()
    {
        if (_isChecking || _webView is null || _subscribedViewModel is not { IsWebSigningIn: true } viewModel)
            return;

        // Only YouTube's own pages carry the YouTube session cookies
        if (_webView.Source is not { } source || !source.Host.EndsWith("youtube.com", StringComparison.OrdinalIgnoreCase))
            return;

        _isChecking = true;
        try
        {
            if (_webView.TryGetCookieManager() is not { } cookieManager)
                return;

            var cookies = await cookieManager.GetCookiesAsync();
            if (!YouTubeWebSession.IsSignedIn(cookies))
                return;

            _checkTimer.Stop();
            await viewModel.CompleteWebSignInAsync(cookies);
        }
        catch
        {
            // Checked again on the next tick
        }
        finally
        {
            _isChecking = false;
        }
    }
}
