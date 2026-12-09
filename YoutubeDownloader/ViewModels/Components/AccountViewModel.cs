using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PowerKit.Extensions;
using YoutubeDownloader.Core.Google;
using YoutubeDownloader.Core.Resolving;
using YoutubeDownloader.Framework;
using YoutubeDownloader.Localization;
using YoutubeDownloader.Services;
using YoutubeExplode.Videos;

namespace YoutubeDownloader.ViewModels.Components;

// Account page. Default: sign in to Google inside the app (cookie session, no setup).
// Advanced: sign in through the user's own Google OAuth client.
public partial class AccountViewModel : ViewModelBase
{
    private const string ConsoleUrl = "https://console.cloud.google.com/apis/credentials";

    private readonly GoogleAccountService _accountService;
    private readonly YouTubeSessionService _session;
    private readonly IDisposable _eventSubscription;
    private readonly IDisposable _sessionSubscription;

    private CancellationTokenSource? _signInCancellation;

    public AccountViewModel(
        LocalizationManager localizationManager,
        GoogleAccountService accountService,
        YouTubeSessionService session,
        SettingsService settingsService,
        DialogManager dialogManager
    )
    {
        LocalizationManager = localizationManager;
        Dialogs = dialogManager;
        _accountService = accountService;
        _session = session;

        ClientIdInput = settingsService.GoogleClientId;
        ClientSecretInput = settingsService.GoogleClientSecret;

        _eventSubscription = accountService.WatchAllProperties(() =>
        {
            OnPropertyChanged(nameof(Account));
            RefreshState();
        });

        _sessionSubscription = session.WatchAllProperties(RefreshState);
    }

    public LocalizationManager LocalizationManager { get; }

    public GoogleAccountService Account => _accountService;

    // The sign-in window is a native view drawn above everything, so it hides under dialogs
    public DialogManager Dialogs { get; }

    // Raised with a title and videos to show on the results page
    public event Action<string, IReadOnlyList<IVideo>>? VideosRequested;

    // Raised to open / close the in-app Google sign-in window
    public event Action<bool>? WebSignInRequested;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCredentialsCommand))]
    public partial string? ClientIdInput { get; set; }

    [ObservableProperty]
    public partial string? ClientSecretInput { get; set; }

    [ObservableProperty]
    public partial bool IsEditingCredentials { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SignInCommand))]
    public partial bool IsSigningIn { get; set; }

    [ObservableProperty]
    public partial bool IsWebSigningIn { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorText { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    public ObservableCollection<ApiPlaylist> Playlists { get; } = [];

    public bool HasPlaylists => Playlists.Count > 0;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);

    // ---- Page state ----

    public bool IsWebSignedIn => _session.IsSignedIn;

    private bool IsOAuthSignedIn => !_session.IsSignedIn && _accountService.IsSignedIn;

    // Main card: sign in with Chrome (own OAuth client), in-app sign-in as the alternative
    public bool ShowWebSignIn =>
        !_session.IsSignedIn && !_accountService.IsSignedIn && !IsWebSigningIn && !IsEditingCredentials;

    public bool ShowCredentialsForm => !_session.IsSignedIn && !IsWebSigningIn && IsEditingCredentials;

    // Signed in through Chrome: members-only / age-restricted downloads still need the in-app session
    public bool CanEnableMemberDownloads => IsOAuthSignedIn && !IsEditingCredentials;

    public bool IsChromeInstalled { get; } = Utils.ChromeLauncher.IsChromeInstalled;

    public bool ShowProfile => _session.IsSignedIn || (IsOAuthSignedIn && !IsEditingCredentials);

    // Users never see the OAuth client when the developer built one in
    public bool CanEditCredentials => IsOAuthSignedIn && !_accountService.IsBuiltIn;

    public string ChromeSignInMessage =>
        _accountService.IsBuiltIn
            ? LocalizationManager.AccountChromeSignInMessageReady
            : LocalizationManager.AccountChromeSignInMessage;

    public string? ProfileName =>
        _session.IsSignedIn
            ? _session.AccountName ?? LocalizationManager.AccountSignedInInApp
            : _accountService.AccountName;

    public string? ProfileDetail =>
        _session.IsSignedIn
            ? _session.AccountHandle ?? LocalizationManager.AccountSignedInInApp
            : _accountService.AccountEmail ?? LocalizationManager.AccountOAuthSignedIn;

    public string? ProfilePictureUrl =>
        _session.IsSignedIn ? _session.AccountPictureUrl : _accountService.AccountPictureUrl;

    public string AccountInitial => (ProfileName ?? "?") is { Length: > 0 } name ? name[..1].ToUpperInvariant() : "?";

    partial void OnIsEditingCredentialsChanged(bool value) => RefreshState();

    partial void OnIsWebSigningInChanged(bool value) => RefreshState();

    private void RefreshState()
    {
        OnPropertyChanged(nameof(IsWebSignedIn));
        OnPropertyChanged(nameof(ShowWebSignIn));
        OnPropertyChanged(nameof(ShowCredentialsForm));
        OnPropertyChanged(nameof(CanEnableMemberDownloads));
        OnPropertyChanged(nameof(ShowProfile));
        OnPropertyChanged(nameof(CanEditCredentials));
        OnPropertyChanged(nameof(ProfileName));
        OnPropertyChanged(nameof(ProfileDetail));
        OnPropertyChanged(nameof(ProfilePictureUrl));
        OnPropertyChanged(nameof(AccountInitial));
    }

    private string DescribeError(Exception ex) =>
        ex switch
        {
            GoogleOAuthException { Message: "access_denied" } => LocalizationManager.AccountErrorDenied,
            _ when ex.Message.Contains("insufficient authentication scopes", StringComparison.OrdinalIgnoreCase) =>
                "這次登入沒有給予 YouTube 權限。請按「登出」後重新登入，並在 Google 頁面勾選「查看你的 YouTube 帳戶」。",
            GoogleOAuthException oauth => string.Format(LocalizationManager.AccountErrorFormat, oauth.Message),
            _ => string.Format(LocalizationManager.AccountErrorFormat, ex.Message),
        };

    // ---- In-app sign-in (default) ----

    [RelayCommand]
    private void StartWebSignIn()
    {
        ErrorText = null;
        IsWebSigningIn = true;
        WebSignInRequested?.Invoke(true);
    }

    [RelayCommand]
    private void CancelWebSignIn()
    {
        IsWebSigningIn = false;
        WebSignInRequested?.Invoke(false);
    }

    // Called by the view once the sign-in window reached YouTube with a signed-in session
    public async Task CompleteWebSignInAsync(IReadOnlyList<Cookie> cookies)
    {
        if (!IsWebSigningIn)
            return;

        IsWebSigningIn = false;
        WebSignInRequested?.Invoke(false);
        IsLoading = true;

        try
        {
            await _session.CompleteSignInAsync(cookies);
            RefreshState();
        }
        catch (Exception ex)
        {
            ErrorText = DescribeError(ex);
        }
        finally
        {
            IsLoading = false;
        }

        await LoadPlaylistsAsync();
    }

    // ---- Sign in with Chrome (own OAuth client) ----

    private bool _signInAfterSave;

    [RelayCommand]
    private async Task ChromeSignInAsync()
    {
        ErrorText = null;

        // Google requires an OAuth client for browser sign-in. Normally it's built in by the
        // developer; only a build without one asks for it here.
        if (!_accountService.IsConfigured)
        {
            _signInAfterSave = true;
            IsEditingCredentials = true;
            return;
        }

        await SignInAsync();
    }

    // ---- OAuth client setup ----

    [RelayCommand]
    private void OpenCloudConsole()
    {
        try
        {
            Process.Start(new ProcessStartInfo(ConsoleUrl) { UseShellExecute = true });
        }
        catch
        {
            // Ignore
        }
    }

    private bool CanSaveCredentials() => !string.IsNullOrWhiteSpace(ClientIdInput);

    [RelayCommand(CanExecute = nameof(CanSaveCredentials))]
    private void SaveCredentials()
    {
        if (string.IsNullOrWhiteSpace(ClientIdInput))
            return;

        var clientId = ClientIdInput.Trim();
        if (!clientId.EndsWith(".apps.googleusercontent.com", StringComparison.OrdinalIgnoreCase))
        {
            ErrorText = LocalizationManager.AccountInvalidClientId;
            return;
        }

        ErrorText = null;
        _accountService.Configure(clientId, ClientSecretInput);
        IsEditingCredentials = false;
        RefreshState();

        if (_signInAfterSave)
        {
            _signInAfterSave = false;
            SignInCommand.Execute(null);
        }
    }

    [RelayCommand]
    private void EditCredentials()
    {
        ErrorText = null;
        IsEditingCredentials = true;
    }

    [RelayCommand]
    private void CancelEditCredentials()
    {
        ErrorText = null;
        _signInAfterSave = false;
        IsEditingCredentials = false;
    }

    private bool CanSignIn() => !IsSigningIn;

    [RelayCommand(CanExecute = nameof(CanSignIn))]
    private async Task SignInAsync()
    {
        ErrorText = null;
        IsSigningIn = true;
        _signInCancellation = new CancellationTokenSource(TimeSpan.FromMinutes(5));

        try
        {
            await _accountService.SignInAsync(_signInCancellation.Token);
            RefreshState();
            await LoadPlaylistsAsync();
        }
        catch (OperationCanceledException)
        {
            // Canceled by the user or timed out
        }
        catch (Exception ex)
        {
            ErrorText = DescribeError(ex);
        }
        finally
        {
            IsSigningIn = false;
            _signInCancellation.Dispose();
            _signInCancellation = null;
        }
    }

    [RelayCommand]
    private void CancelSignIn() => _signInCancellation?.Cancel();

    // ---- Shared ----

    [RelayCommand]
    private async Task SignOutAsync()
    {
        ErrorText = null;
        Playlists.Clear();
        OnPropertyChanged(nameof(HasPlaylists));

        if (_session.IsSignedIn)
            _session.SignOut();
        else
            await _accountService.SignOutAsync();

        RefreshState();
    }

    private async Task<IReadOnlyList<IVideo>> GetPlaylistVideosViaSessionAsync(string playlistId)
    {
        using var resolver = new QueryResolver(_session.Cookies);
        var result = await resolver.ResolveAsync($"https://www.youtube.com/playlist?list={playlistId}");
        return result.Videos;
    }

    private async Task RunAsync(Func<Task> action)
    {
        ErrorText = null;
        IsLoading = true;

        try
        {
            await action();
        }
        catch (Exception ex)
        {
            ErrorText = DescribeError(ex);
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private Task LoadPlaylistsAsync()
    {
        if (!_session.IsSignedIn && !_accountService.IsSignedIn)
            return Task.CompletedTask;

        return RunAsync(async () =>
        {
            var playlists = _session.IsSignedIn
                ? await _session.Session.GetPlaylistsAsync()
                : await _accountService.Api.GetMyPlaylistsAsync();

            Playlists.Clear();
            Playlists.AddRange(playlists);
            OnPropertyChanged(nameof(HasPlaylists));
        });
    }

    [RelayCommand]
    private Task OpenLikedVideosAsync() =>
        RunAsync(async () =>
        {
            var videos = _session.IsSignedIn
                ? await GetPlaylistVideosViaSessionAsync("LL")
                : await _accountService.Api.GetLikedVideosAsync();

            VideosRequested?.Invoke(LocalizationManager.AccountLikedVideos, videos);
        });

    [RelayCommand]
    private Task OpenWatchLaterAsync() =>
        RunAsync(async () =>
        {
            var videos = await GetPlaylistVideosViaSessionAsync("WL");
            VideosRequested?.Invoke(LocalizationManager.AccountWatchLater, videos);
        });

    [RelayCommand]
    private Task OpenPlaylistAsync(ApiPlaylist? playlist)
    {
        if (playlist is null)
            return Task.CompletedTask;

        return RunAsync(async () =>
        {
            var videos = _session.IsSignedIn
                ? await GetPlaylistVideosViaSessionAsync(playlist.Id)
                : await _accountService.Api.GetPlaylistVideosAsync(playlist.Id);

            VideosRequested?.Invoke(playlist.Title, videos);
        });
    }

    public void OnShown()
    {
        RefreshState();

        if (
            (_session.IsSignedIn || _accountService.IsSignedIn)
            && Playlists.Count == 0
            && !IsLoading
        )
        {
            LoadPlaylistsCommand.Execute(null);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _signInCancellation?.Cancel();
            _eventSubscription.Dispose();
            _sessionSubscription.Dispose();
        }

        base.Dispose(disposing);
    }
}
