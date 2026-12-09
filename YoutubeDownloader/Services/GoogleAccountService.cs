using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using YoutubeDownloader.Core.Google;

namespace YoutubeDownloader.Services;

// Owns the Google sign-in state, using the OAuth client configured by the user.
public partial class GoogleAccountService : ObservableObject
{
    private readonly SettingsService _settingsService;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);

    private GoogleTokens? _tokens;

    public GoogleAccountService(SettingsService settingsService)
    {
        _settingsService = settingsService;
        Api = new YouTubeDataApi(GetAccessTokenAsync);
    }

    public YouTubeDataApi Api { get; }

    // The developer's built-in client wins; a user-entered one is only a fallback
    private string? ClientId => Utils.BuiltInOAuth.ClientId ?? _settingsService.GoogleClientId;

    private string? ClientSecret =>
        Utils.BuiltInOAuth.IsAvailable ? Utils.BuiltInOAuth.ClientSecret : _settingsService.GoogleClientSecret;

    public bool IsBuiltIn => Utils.BuiltInOAuth.IsAvailable;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId);

    public bool IsSignedIn => !string.IsNullOrWhiteSpace(_settingsService.GoogleRefreshToken);

    public string? AccountName => _settingsService.GoogleAccountName;

    public string? AccountEmail => _settingsService.GoogleAccountEmail;

    public string? AccountPictureUrl => _settingsService.GoogleAccountPictureUrl;

    private GoogleOAuthClient CreateClient() =>
        new(
            ClientId
                ?? throw new InvalidOperationException("Google OAuth client ID is not configured."),
            ClientSecret
        );

    private void NotifyStateChanged()
    {
        OnPropertyChanged(nameof(IsConfigured));
        OnPropertyChanged(nameof(IsSignedIn));
        OnPropertyChanged(nameof(AccountName));
        OnPropertyChanged(nameof(AccountEmail));
        OnPropertyChanged(nameof(AccountPictureUrl));
    }

    public void Configure(string clientId, string? clientSecret)
    {
        var changed =
            !string.Equals(clientId, _settingsService.GoogleClientId, StringComparison.Ordinal)
            || !string.Equals(clientSecret, _settingsService.GoogleClientSecret, StringComparison.Ordinal);

        _settingsService.GoogleClientId = clientId.Trim();
        _settingsService.GoogleClientSecret = string.IsNullOrWhiteSpace(clientSecret)
            ? null
            : clientSecret.Trim();

        // Tokens belong to a specific OAuth client
        if (changed)
            ClearSession();

        _settingsService.Save();
        NotifyStateChanged();
    }

    public async Task SignInAsync(CancellationToken cancellationToken = default)
    {
        var tokens = await CreateClient().SignInAsync(Utils.ChromeLauncher.Open, cancellationToken);
        var profile = await GoogleOAuthClient.GetProfileAsync(tokens.AccessToken, cancellationToken);

        _tokens = tokens;
        _settingsService.GoogleRefreshToken = tokens.RefreshToken;
        _settingsService.GoogleAccountName = profile.Name;
        _settingsService.GoogleAccountEmail = profile.Email;
        _settingsService.GoogleAccountPictureUrl = profile.PictureUrl;
        _settingsService.Save();

        NotifyStateChanged();
    }

    public async Task SignOutAsync()
    {
        var token = _settingsService.GoogleRefreshToken ?? _tokens?.AccessToken;
        ClearSession();
        _settingsService.Save();
        NotifyStateChanged();

        if (!string.IsNullOrWhiteSpace(token))
            await GoogleOAuthClient.RevokeAsync(token);
    }

    private void ClearSession()
    {
        _tokens = null;
        _settingsService.GoogleRefreshToken = null;
        _settingsService.GoogleAccountName = null;
        _settingsService.GoogleAccountEmail = null;
        _settingsService.GoogleAccountPictureUrl = null;
    }

    public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default)
    {
        await _tokenLock.WaitAsync(cancellationToken);
        try
        {
            if (_tokens is { } tokens && tokens.ExpiresAt > DateTimeOffset.UtcNow)
                return tokens.AccessToken;

            var refreshToken =
                _settingsService.GoogleRefreshToken
                ?? throw new GoogleOAuthException("not_signed_in");

            _tokens = await CreateClient().RefreshAsync(refreshToken, cancellationToken);

            // Google may rotate the refresh token
            if (
                _tokens.RefreshToken is { } newRefreshToken
                && newRefreshToken != _settingsService.GoogleRefreshToken
            )
            {
                _settingsService.GoogleRefreshToken = newRefreshToken;
            }

            return _tokens.AccessToken;
        }
        finally
        {
            _tokenLock.Release();
        }
    }
}
