using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using YoutubeDownloader.Core.Google;
using YoutubeDownloader.Core.Utils;

namespace YoutubeDownloader.Services;

// Owns the YouTube session created by signing in to Google inside the app (no OAuth client
// needed). Its cookies are handed to every YouTube request: downloads, queries, playlists.
public partial class YouTubeSessionService : ObservableObject
{
    private readonly SettingsService _settingsService;

    private IReadOnlyList<Cookie> _cookies;

    public YouTubeSessionService(SettingsService settingsService)
    {
        _settingsService = settingsService;
        _cookies = YouTubeWebSession.Deserialize(settingsService.YouTubeCookies);
    }

    // Profile folder of the sign-in window, kept apart from the browser page's profiles
    public static string SignInProfilePath { get; } =
        Path.Combine(AppDirectories.BrowserDirectoryPath, "account");

    public const string SignInUrl =
        "https://accounts.google.com/ServiceLogin?service=youtube&hl=zh-TW&continue=https%3A%2F%2Fwww.youtube.com%2Fsignin%3Faction_handle_signin%3Dtrue%26next%3D%252F";

    public IReadOnlyList<Cookie> Cookies => _cookies;

    public bool IsSignedIn => YouTubeWebSession.IsSignedIn(_cookies);

    public string? AccountName => _settingsService.YouTubeAccountName;

    public string? AccountHandle => _settingsService.YouTubeAccountHandle;

    public string? AccountPictureUrl => _settingsService.YouTubeAccountPictureUrl;

    public YouTubeWebSession Session => new(_cookies);

    private void NotifyStateChanged()
    {
        OnPropertyChanged(nameof(IsSignedIn));
        OnPropertyChanged(nameof(AccountName));
        OnPropertyChanged(nameof(AccountHandle));
        OnPropertyChanged(nameof(AccountPictureUrl));
    }

    // Called with the cookies of the sign-in window once it reached YouTube signed in
    public async Task CompleteSignInAsync(
        IEnumerable<Cookie> cookies,
        CancellationToken cancellationToken = default
    )
    {
        var relevant = cookies
            .Where(c =>
                c.Domain.EndsWith("youtube.com", StringComparison.OrdinalIgnoreCase)
                || c.Domain.EndsWith("google.com", StringComparison.OrdinalIgnoreCase)
            )
            .ToArray();

        if (!YouTubeWebSession.IsSignedIn(relevant))
            throw new InvalidOperationException("Not signed in to YouTube.");

        _cookies = relevant;

        // The profile is a nicety; the session works without it
        YouTubeAccount? account = null;
        try
        {
            account = await new YouTubeWebSession(relevant).GetAccountAsync(cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Ignore
        }

        _settingsService.YouTubeCookies = YouTubeWebSession.Serialize(relevant);
        _settingsService.YouTubeAccountName = account?.Name;
        _settingsService.YouTubeAccountHandle = account?.Handle;
        _settingsService.YouTubeAccountPictureUrl = account?.PictureUrl;
        _settingsService.Save();

        NotifyStateChanged();
    }

    public void SignOut()
    {
        _cookies = [];
        _settingsService.YouTubeCookies = null;
        _settingsService.YouTubeAccountName = null;
        _settingsService.YouTubeAccountHandle = null;
        _settingsService.YouTubeAccountPictureUrl = null;
        _settingsService.Save();

        // Forget the Google login of the sign-in window too (best effort: it may be in use)
        try
        {
            if (Directory.Exists(SignInProfilePath))
                Directory.Delete(SignInProfilePath, true);
        }
        catch
        {
            // Retried at the next sign-out
        }

        NotifyStateChanged();
    }
}
