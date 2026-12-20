using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using PowerKit.Extensions;

namespace YoutubeDownloader.Core.Utils;

public static class Http
{
    // Shared client for the whole app. Compressed responses make the YouTube page/API
    // requests used for resolving and searching noticeably smaller, and pooled
    // connections are recycled periodically so DNS changes are picked up.
    public static HttpClient Client { get; } =
        new(
            new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1),
                EnableMultipleHttp2Connections = true,
                // No shared cookie jar. YoutubeExplode keeps each client's cookies itself and
                // signed-in requests set their own Cookie header. A shared jar kept the first
                // YouTube visitor ID (VISITOR_INFO1_LIVE) for every later client, and when
                // YouTube rejected that visitor every download failed with 403 until restart.
                UseCookies = false,
            }
        )
        {
            DefaultRequestHeaders =
            {
                // Required by some of the services we're using
                UserAgent =
                {
                    new ProductInfoHeaderValue(
                        "YoutubeDownloader",
                        Assembly.GetExecutingAssembly().TryGetVersionString()
                    ),
                },
            },
        };
}
