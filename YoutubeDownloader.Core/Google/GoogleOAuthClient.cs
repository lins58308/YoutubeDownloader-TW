using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using YoutubeDownloader.Core.Utils;

namespace YoutubeDownloader.Core.Google;

public record GoogleTokens(string AccessToken, string? RefreshToken, DateTimeOffset ExpiresAt);

public record GoogleProfile(string? Name, string? Email, string? PictureUrl);

public class GoogleOAuthException(string message) : Exception(message);

// OAuth 2.0 for installed apps (RFC 8252): the system browser handles the Google sign-in,
// the authorization code comes back to a loopback listener, and PKCE protects the exchange.
// Works with the user's own "Desktop app" OAuth client from Google Cloud Console.
public class GoogleOAuthClient(string clientId, string? clientSecret)
{
    private const string AuthorizationEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
    private const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    private const string RevocationEndpoint = "https://oauth2.googleapis.com/revoke";
    private const string UserInfoEndpoint = "https://openidconnect.googleapis.com/v1/userinfo";

    private const string YouTubeScope = "https://www.googleapis.com/auth/youtube.readonly";

    public static IReadOnlyList<string> Scopes { get; } = ["openid", "email", "profile", YouTubeScope];

    private static string Base64Url(ReadOnlySpan<byte> data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static async Task<string> ReadRequestLineAsync(
        System.IO.Stream stream,
        CancellationToken cancellationToken
    )
    {
        var buffer = new byte[8192];
        var total = 0;

        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total), cancellationToken);
            if (read <= 0)
                break;

            total += read;
            if (Array.IndexOf(buffer, (byte)'\n', 0, total) >= 0)
                break;
        }

        var text = Encoding.ASCII.GetString(buffer, 0, total);
        var lineEnd = text.IndexOf('\n');
        return (lineEnd >= 0 ? text[..lineEnd] : text).Trim();
    }

    // "GET /?code=..&state=.. HTTP/1.1" -> query parameters
    internal static Dictionary<string, string> ParseQuery(string requestLine)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);

        var parts = requestLine.Split(' ');
        if (parts.Length < 2)
            return result;

        var target = parts[1];
        var queryStart = target.IndexOf('?');
        if (queryStart < 0)
            return result;

        foreach (var pair in target[(queryStart + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = pair.IndexOf('=');
            var key = Uri.UnescapeDataString(separator >= 0 ? pair[..separator] : pair);
            var value =
                separator >= 0 ? Uri.UnescapeDataString(pair[(separator + 1)..].Replace('+', ' ')) : "";
            result[key] = value;
        }

        return result;
    }

    internal static string BuildAuthorizationUrl(
        string clientId,
        string redirectUri,
        string state,
        string codeChallenge
    )
    {
        var query = new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["redirect_uri"] = redirectUri,
            ["response_type"] = "code",
            ["scope"] = string.Join(' ', Scopes),
            ["state"] = state,
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256",
            ["access_type"] = "offline",
            ["prompt"] = "consent select_account",
        };

        var builder = new StringBuilder(AuthorizationEndpoint).Append('?');
        foreach (var (key, value) in query)
            builder.Append(key).Append('=').Append(Uri.EscapeDataString(value)).Append('&');

        return builder.ToString().TrimEnd('&');
    }

    private static string RenderPage(string title, string message) =>
        $$"""
        <!DOCTYPE html><html lang="zh-Hant"><head><meta charset="utf-8"><title>{{title}}</title>
        <style>body{margin:0;height:100vh;display:grid;place-items:center;background:#141417;color:#f3f4f6;
        font-family:"Segoe UI","Microsoft JhengHei UI",sans-serif}div{text-align:center}
        h1{font-size:22px;margin:0 0 8px}p{color:#a9acb4;margin:0}i{display:block;width:56px;height:56px;
        margin:0 auto 18px;border-radius:50%;background:#1db954}</style></head>
        <body><div><i></i><h1>{{title}}</h1><p>{{message}}</p></div></body></html>
        """;

    // Opens the browser, waits for Google to redirect back, then exchanges the code for tokens.
    public async Task<GoogleTokens> SignInAsync(
        Action<string>? openBrowser = null,
        CancellationToken cancellationToken = default
    )
    {
        var codeVerifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var codeChallenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));
        var state = Base64Url(RandomNumberGenerator.GetBytes(16));

        // A raw TCP listener avoids HttpListener's URL ACL requirements on Windows
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var redirectUri = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";

        var authorizationUrl = BuildAuthorizationUrl(clientId, redirectUri, state, codeChallenge);

        if (openBrowser is not null)
            openBrowser(authorizationUrl);
        else
            Process.Start(new ProcessStartInfo(authorizationUrl) { UseShellExecute = true });

        string? code = null;
        string? error = null;

        try
        {
            // Ignore stray requests (e.g. /favicon.ico) until the real redirect arrives
            while (code is null && error is null)
            {
                using var client = await listener.AcceptTcpClientAsync(cancellationToken);
                await using var stream = client.GetStream();

                var requestLine = await ReadRequestLineAsync(stream, cancellationToken);
                var query = ParseQuery(requestLine);

                var isRedirect = query.ContainsKey("state") || query.ContainsKey("error");
                if (isRedirect && query.GetValueOrDefault("state") != state)
                    error = query.GetValueOrDefault("error") ?? "state_mismatch";
                else if (query.TryGetValue("error", out var queryError))
                    error = queryError;
                else if (query.TryGetValue("code", out var queryCode))
                    code = queryCode;

                var html =
                    code is not null
                        ? RenderPage("登入完成", "已授權 YoutubeDownloader，可以關閉此分頁並回到程式。")
                        : error is not null
                            ? RenderPage("登入未完成", $"Google 回傳：{WebUtility.HtmlEncode(error)}")
                            : RenderPage("YoutubeDownloader", "等待 Google 授權…");

                var body = Encoding.UTF8.GetBytes(html);
                var header = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\n"
                        + $"Content-Length: {body.Length}\r\nConnection: close\r\n\r\n"
                );

                await stream.WriteAsync(header, cancellationToken);
                await stream.WriteAsync(body, cancellationToken);
            }
        }
        finally
        {
            listener.Stop();
        }

        if (error is not null)
            throw new GoogleOAuthException(error);

        return await RequestTokensAsync(
            new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code!,
                ["redirect_uri"] = redirectUri,
                ["code_verifier"] = codeVerifier,
            },
            null,
            cancellationToken
        );
    }

    public Task<GoogleTokens> RefreshAsync(
        string refreshToken,
        CancellationToken cancellationToken = default
    ) =>
        RequestTokensAsync(
            new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = refreshToken,
            },
            refreshToken,
            cancellationToken
        );

    private async Task<GoogleTokens> RequestTokensAsync(
        Dictionary<string, string> form,
        string? existingRefreshToken,
        CancellationToken cancellationToken
    )
    {
        form["client_id"] = clientId;
        if (!string.IsNullOrWhiteSpace(clientSecret))
            form["client_secret"] = clientSecret;

        using var response = await Http.Client.PostAsync(
            TokenEndpoint,
            new FormUrlEncodedContent(form),
            cancellationToken
        );

        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        if (!response.IsSuccessStatusCode)
        {
            var errorText =
                root.TryGetProperty("error_description", out var description)
                    ? description.GetString()
                    : root.TryGetProperty("error", out var errorCode)
                        ? errorCode.GetString()
                        : response.ReasonPhrase;

            throw new GoogleOAuthException(errorText ?? "token_error");
        }

        var accessToken =
            root.GetProperty("access_token").GetString()
            ?? throw new GoogleOAuthException("missing_access_token");

        // Google's granular consent lets the user untick the YouTube permission;
        // without it every YouTube Data API call fails, so treat it as an incomplete sign-in.
        if (
            form.GetValueOrDefault("grant_type") == "authorization_code"
            && root.TryGetProperty("scope", out var scopeElement)
            && !(scopeElement.GetString() ?? "").Contains(YouTubeScope, StringComparison.Ordinal)
        )
        {
            await RevokeAsync(accessToken, cancellationToken);
            throw new GoogleOAuthException(
                "登入時沒有勾選「查看你的 YouTube 帳戶」權限，請重新登入並勾選該項目。"
            );
        }

        var refreshToken = root.TryGetProperty("refresh_token", out var refreshElement)
            ? refreshElement.GetString()
            : existingRefreshToken;

        var expiresIn = root.TryGetProperty("expires_in", out var expiresElement)
            ? expiresElement.GetInt32()
            : 3600;

        return new GoogleTokens(
            accessToken,
            refreshToken,
            DateTimeOffset.UtcNow.AddSeconds(expiresIn - 60)
        );
    }

    public static async Task<GoogleProfile> GetProfileAsync(
        string accessToken,
        CancellationToken cancellationToken = default
    )
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, UserInfoEndpoint);
        request.Headers.Authorization = new("Bearer", accessToken);

        using var response = await Http.Client.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();

        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(cancellationToken)
        );

        var root = document.RootElement;
        string? Get(string name) =>
            root.TryGetProperty(name, out var value) ? value.GetString() : null;

        return new GoogleProfile(Get("name"), Get("email"), Get("picture"));
    }

    public static async Task RevokeAsync(string token, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await Http.Client.PostAsync(
                RevocationEndpoint,
                new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = token }),
                cancellationToken
            );
        }
        catch (HttpRequestException)
        {
            // Revocation is best-effort; local tokens are cleared regardless
        }
    }
}
