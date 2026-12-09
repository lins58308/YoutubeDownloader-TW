using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using YoutubeDownloader.Core.Utils;

namespace YoutubeDownloader.Core.Google;

public record YouTubeAccount(string? Name, string? Handle, string? PictureUrl);

// A YouTube session made of the cookies captured after signing in to Google inside the app
// (no OAuth client needed). Talks to the same internal API the YouTube website uses.
public class YouTubeWebSession(IReadOnlyList<Cookie> cookies)
{
    private const string Origin = "https://www.youtube.com";
    private const string ClientVersion = "2.20251201.01.00";

    public IReadOnlyList<Cookie> Cookies { get; } = cookies;

    // A signed-in YouTube session always carries the SAPISID cookie family
    public static bool IsSignedIn(IEnumerable<Cookie> cookies) =>
        cookies.Any(c =>
            c.Name is "SAPISID" or "__Secure-3PAPISID"
            && c.Domain.EndsWith("youtube.com", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrEmpty(c.Value)
        );

    // ---- Cookie persistence ----

    private record StoredCookie(
        string Name,
        string Value,
        string Domain,
        string Path,
        DateTime Expires,
        bool Secure,
        bool HttpOnly
    );

    public static string Serialize(IEnumerable<Cookie> cookies) =>
        JsonSerializer.Serialize(
            cookies
                .Select(c => new StoredCookie(
                    c.Name,
                    c.Value,
                    c.Domain,
                    c.Path,
                    c.Expires,
                    c.Secure,
                    c.HttpOnly
                ))
                .ToArray()
        );

    public static IReadOnlyList<Cookie> Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            return (JsonSerializer.Deserialize<StoredCookie[]>(json) ?? [])
                .Select(c => new Cookie(c.Name, c.Value, c.Path, c.Domain)
                {
                    Expires = c.Expires,
                    Secure = c.Secure,
                    HttpOnly = c.HttpOnly,
                })
                .ToArray();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    // ---- Internal API ----

    private string BuildCookieHeader() =>
        string.Join(
            "; ",
            Cookies
                .Where(c => c.Domain.EndsWith("youtube.com", StringComparison.OrdinalIgnoreCase))
                .DistinctBy(c => c.Name)
                .Select(c => $"{c.Name}={c.Value}")
        );

    // Google's cookie-session request signature: SHA1("{time} {SAPISID} {origin}")
    private string? BuildAuthorization()
    {
        var sapisid = Cookies
            .Where(c => c.Domain.EndsWith("youtube.com", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault(c => c.Name is "SAPISID" or "__Secure-3PAPISID")
            ?.Value;

        if (string.IsNullOrEmpty(sapisid))
            return null;

        var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var hash = Convert.ToHexStringLower(
            SHA1.HashData(Encoding.UTF8.GetBytes($"{time} {sapisid} {Origin}"))
        );

        return $"SAPISIDHASH {time}_{hash}";
    }

    private async Task<JsonDocument> PostAsync(
        string endpoint,
        object extraBody,
        CancellationToken cancellationToken
    )
    {
        var body = new Dictionary<string, object>
        {
            ["context"] = new
            {
                client = new
                {
                    clientName = "WEB",
                    clientVersion = ClientVersion,
                    hl = "zh-TW",
                    gl = "TW",
                },
            },
        };

        foreach (var property in extraBody.GetType().GetProperties())
            body[property.Name] = property.GetValue(extraBody)!;

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"{Origin}/youtubei/v1/{endpoint}?prettyPrint=false"
        );

        request.Content = new StringContent(
            JsonSerializer.Serialize(body),
            Encoding.UTF8,
            "application/json"
        );

        request.Headers.TryAddWithoutValidation("Cookie", BuildCookieHeader());
        request.Headers.TryAddWithoutValidation("Origin", Origin);
        request.Headers.TryAddWithoutValidation("X-Origin", Origin);
        request.Headers.TryAddWithoutValidation("X-Goog-AuthUser", "0");
        request.Headers.TryAddWithoutValidation("X-Youtube-Client-Name", "1");
        request.Headers.TryAddWithoutValidation("X-Youtube-Client-Version", ClientVersion);

        if (BuildAuthorization() is { } authorization)
            request.Headers.TryAddWithoutValidation("Authorization", authorization);

        using var response = await Http.Client.SendAsync(request, cancellationToken);
        var json = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"YouTube: {(int)response.StatusCode} {response.ReasonPhrase}",
                null,
                response.StatusCode
            );
        }

        return JsonDocument.Parse(json);
    }

    // Depth-first search for every object stored under the given property name
    private static IEnumerable<JsonElement> FindAll(JsonElement element, string propertyName)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (property.NameEquals(propertyName))
                        yield return property.Value;

                    foreach (var nested in FindAll(property.Value, propertyName))
                        yield return nested;
                }
                break;

            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                foreach (var nested in FindAll(item, propertyName))
                    yield return nested;
                break;
        }
    }

    private static JsonElement? Get(JsonElement element, params string[] path)
    {
        foreach (var segment in path)
        {
            if (element.ValueKind == JsonValueKind.Array)
            {
                if (!int.TryParse(segment, out var index) || index >= element.GetArrayLength())
                    return null;

                element = element[index];
                continue;
            }

            if (
                element.ValueKind != JsonValueKind.Object
                || !element.TryGetProperty(segment, out element)
            )
            {
                return null;
            }
        }

        return element;
    }

    // Text fields come as {"simpleText": ".."}, {"runs": [{"text": ".."}]} or {"content": ".."}
    private static string? GetText(JsonElement? element)
    {
        if (element is not { } value)
            return null;

        if (value.ValueKind == JsonValueKind.String)
            return value.GetString();

        if (Get(value, "simpleText") is { ValueKind: JsonValueKind.String } simple)
            return simple.GetString();

        if (Get(value, "content") is { ValueKind: JsonValueKind.String } content)
            return content.GetString();

        if (Get(value, "runs") is { ValueKind: JsonValueKind.Array } runs)
        {
            return string.Concat(
                runs.EnumerateArray().Select(r => Get(r, "text")?.GetString() ?? "")
            );
        }

        return null;
    }

    private static int ParseCount(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return 0;

        var digits = new string(text.Where(char.IsDigit).ToArray());
        return int.TryParse(digits, out var count) ? count : 0;
    }

    public async Task<YouTubeAccount> GetAccountAsync(CancellationToken cancellationToken = default)
    {
        using var document = await PostAsync("account/account_menu", new { }, cancellationToken);

        var header = FindAll(document.RootElement, "activeAccountHeaderRenderer").FirstOrDefault();
        if (header.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Not signed in to YouTube.");

        var picture = Get(header, "accountPhoto", "thumbnails") is
        { ValueKind: JsonValueKind.Array } thumbnails && thumbnails.GetArrayLength() > 0
            ? Get(thumbnails[thumbnails.GetArrayLength() - 1], "url")?.GetString()
            : null;

        return new YouTubeAccount(
            GetText(Get(header, "accountName")),
            GetText(Get(header, "channelHandle")) ?? GetText(Get(header, "email")),
            picture
        );
    }

    public async Task<IReadOnlyList<ApiPlaylist>> GetPlaylistsAsync(
        CancellationToken cancellationToken = default
    )
    {
        using var document = await PostAsync(
            "browse",
            new { browseId = "FEplaylist_aggregation" },
            cancellationToken
        );

        var playlists = new List<ApiPlaylist>();

        // Current layout
        foreach (var lockup in FindAll(document.RootElement, "lockupViewModel"))
        {
            if (Get(lockup, "contentType")?.GetString() != "LOCKUP_CONTENT_TYPE_PLAYLIST")
                continue;

            if (Get(lockup, "contentId")?.GetString() is not { Length: > 0 } id)
                continue;

            var title = GetText(Get(lockup, "metadata", "lockupMetadataViewModel", "title")) ?? id;

            var thumbnail = FindAll(lockup, "sources")
                .Where(s => s.ValueKind == JsonValueKind.Array && s.GetArrayLength() > 0)
                .Select(s => Get(s[0], "url")?.GetString())
                .FirstOrDefault(u => !string.IsNullOrWhiteSpace(u));

            var count = FindAll(lockup, "thumbnailBadgeViewModel")
                .Select(b => GetText(Get(b, "text")))
                .Select(ParseCount)
                .FirstOrDefault();

            playlists.Add(new ApiPlaylist(id, title, count, thumbnail));
        }

        // Older layout
        foreach (var grid in FindAll(document.RootElement, "gridPlaylistRenderer"))
        {
            if (Get(grid, "playlistId")?.GetString() is not { Length: > 0 } id)
                continue;

            var thumbnail = Get(grid, "thumbnail", "thumbnails", "0", "url")?.GetString();
            var count = ParseCount(
                GetText(Get(grid, "videoCountShortText")) ?? GetText(Get(grid, "videoCountText"))
            );

            playlists.Add(
                new ApiPlaylist(id, GetText(Get(grid, "title")) ?? id, count, thumbnail)
            );
        }

        // Liked videos / Watch later have their own shortcuts on the account page
        return playlists
            .Where(p => p.Id is not ("LL" or "WL" or "LM"))
            .DistinctBy(p => p.Id)
            .ToArray();
    }
}
