using System;
using System.IO;
using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using YoutubeDownloader.Core.Utils;

namespace YoutubeDownloader.Views.Controls;

// Plays a video inside a dialog so the user can check it is the right one before
// downloading.
//  - StreamUrl (+ optional AudioStreamUrl): a direct stream, played in a plain <video>
//    element. YouTube videos use this: YouTube's embedded player refuses to run in an app
//    page (error 153), so the dialog hands over the stream addresses itself.
//  - Url: any other link. Direct video files play in <video>; web pages are shown as-is.
// The web view only exists while IsActive is set, and it uses its own browser profile so it
// never clashes with the built-in browser (whose settings differ).
public class PreviewPlayer : Panel
{
    public static readonly StyledProperty<bool> IsActiveProperty = AvaloniaProperty.Register<
        PreviewPlayer,
        bool
    >(nameof(IsActive));

    public static readonly StyledProperty<string?> StreamUrlProperty = AvaloniaProperty.Register<
        PreviewPlayer,
        string?
    >(nameof(StreamUrl));

    public static readonly StyledProperty<string?> AudioStreamUrlProperty =
        AvaloniaProperty.Register<PreviewPlayer, string?>(nameof(AudioStreamUrl));

    public static readonly StyledProperty<string?> UrlProperty = AvaloniaProperty.Register<
        PreviewPlayer,
        string?
    >(nameof(Url));

    private static readonly Uri HostUri = new("https://preview.ytdl-tw.app/");

    private NativeWebView? _webView;
    private string? _loadedKey;

    public bool IsActive
    {
        get => GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    public string? StreamUrl
    {
        get => GetValue(StreamUrlProperty);
        set => SetValue(StreamUrlProperty, value);
    }

    public string? AudioStreamUrl
    {
        get => GetValue(AudioStreamUrlProperty);
        set => SetValue(AudioStreamUrlProperty, value);
    }

    public string? Url
    {
        get => GetValue(UrlProperty);
        set => SetValue(UrlProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (
            change.Property == IsActiveProperty
            || change.Property == StreamUrlProperty
            || change.Property == AudioStreamUrlProperty
            || change.Property == UrlProperty
        )
        {
            Update();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Update();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Destroy();
    }

    private void Update()
    {
        var key = !string.IsNullOrWhiteSpace(StreamUrl)
            ? StreamUrl + "|" + AudioStreamUrl
            : Url?.Trim();

        if (!IsActive || string.IsNullOrWhiteSpace(key) || VisualRoot is null)
        {
            Destroy();
            return;
        }

        if (_webView is not null && key == _loadedKey)
            return;

        try
        {
            if (_webView is null)
            {
                _webView = new NativeWebView();
                _webView.EnvironmentRequested += WebView_OnEnvironmentRequested;
                Children.Add(_webView);
            }

            _loadedKey = key;

            if (!string.IsNullOrWhiteSpace(StreamUrl))
            {
                _webView.NavigateToString(BuildVideoPage(StreamUrl, AudioStreamUrl), HostUri);
            }
            else if (Uri.TryCreate(key, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            {
                if (IsMediaFile(uri))
                    _webView.NavigateToString(BuildVideoPage(uri.AbsoluteUri, null), HostUri);
                else
                    _webView.Navigate(uri);
            }
        }
        catch
        {
            // No WebView2 runtime: the preview simply stays empty
            Destroy();
        }
    }

    private void Destroy()
    {
        if (_webView is null)
            return;

        _webView.EnvironmentRequested -= WebView_OnEnvironmentRequested;
        Children.Remove(_webView);
        (_webView as IDisposable)?.Dispose();
        _webView = null;
        _loadedKey = null;
    }

    private static void WebView_OnEnvironmentRequested(
        object? sender,
        WebViewEnvironmentRequestedEventArgs args
    )
    {
        args.EnableDevTools = false;

        if (args is WindowsWebView2EnvironmentRequestedEventArgs windowsArgs)
        {
            windowsArgs.UserDataFolder = Path.Combine(AppDirectories.BrowserDirectoryPath, "preview");
            windowsArgs.Language = "zh-TW";
            // The user asked for the preview, so it may start playing with sound right away
            windowsArgs.AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required";
        }
    }

    internal static bool IsMediaFile(Uri uri)
    {
        var path = uri.AbsolutePath.ToLowerInvariant();
        return path.EndsWith(".mp4")
            || path.EndsWith(".webm")
            || path.EndsWith(".m4v")
            || path.EndsWith(".mov")
            || path.EndsWith(".ogv")
            || path.EndsWith(".mp3")
            || path.EndsWith(".m4a");
    }

    private const string PageStyle =
        "html,body{margin:0;height:100%;background:#000;overflow:hidden}"
        + "video{border:0;width:100%;height:100%;display:block;background:#000}"
        + "#err{position:absolute;inset:0;display:none;align-items:center;justify-content:center;"
        + "color:#aaa;font:14px 'Segoe UI','Microsoft JhengHei UI',sans-serif}";

    // With a separate sound stream, the hidden <audio> follows every move of the <video>
    private const string SyncScript =
        "const v=document.querySelector('video'),a=document.querySelector('audio');"
        + "v.addEventListener('error',()=>{document.getElementById('err').style.display='flex'});"
        // Seeking a paused video must not start the sound on its own
        + "if(a){const go=()=>{a.currentTime=v.currentTime;if(!v.paused)a.play().catch(()=>{})};"
        + "v.addEventListener('playing',go);v.addEventListener('seeked',go);"
        + "v.addEventListener('pause',()=>a.pause());v.addEventListener('waiting',()=>a.pause());"
        + "v.addEventListener('ratechange',()=>a.playbackRate=v.playbackRate);"
        + "v.addEventListener('volumechange',()=>{a.volume=v.volume;a.muted=v.muted});"
        // Once a second: pull the sound back into step, and silence it if the picture stopped
        // without a pause event (the browser can suspend the video on its own)
        + "setInterval(()=>{if(v.paused){if(!a.paused)a.pause()}"
        + "else if(Math.abs(a.currentTime-v.currentTime)>0.25)a.currentTime=v.currentTime},1000);}";

    internal static string BuildVideoPage(string videoUrl, string? audioUrl) =>
        "<!doctype html><html><head><meta charset=\"utf-8\">"
        + $"<style>{PageStyle}</style></head><body>"
        + $"<video src=\"{WebUtility.HtmlEncode(videoUrl)}\" controls autoplay playsinline></video>"
        + (
            string.IsNullOrWhiteSpace(audioUrl)
                ? ""
                : $"<audio src=\"{WebUtility.HtmlEncode(audioUrl)}\" preload=\"auto\"></audio>"
        )
        + "<div id=\"err\">無法播放預覽 · Preview unavailable</div>"
        + $"<script>{SyncScript}</script>"
        + "</body></html>";
}
