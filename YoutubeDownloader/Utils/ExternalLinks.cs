using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using Microsoft.Win32;

namespace YoutubeDownloader.Utils;

// A download request handed to the app from outside (the Chrome extension).
public record ExternalRequest(string Url, bool AudioOnly);

// The Chrome extension opens links like
//   ytdl-tw://download?url=<encoded page url>&audio=1
// Windows starts the app with that link as its argument. If the app is already open,
// the new process forwards the link over a named pipe and exits, so there is only ever
// one window.
public static class ExternalLinks
{
    public const string Scheme = "ytdl-tw";

    private static string PipeName { get; } = "YoutubeDownloaderTW-" + Environment.UserName;

    private static readonly ConcurrentQueue<ExternalRequest> Pending = new();

    private static Action<ExternalRequest>? _handler;

    public static bool IsLink(string? argument) =>
        argument?.StartsWith(Scheme + ":", StringComparison.OrdinalIgnoreCase) == true;

    public static ExternalRequest? TryParse(string? link)
    {
        if (!IsLink(link) || !Uri.TryCreate(link, UriKind.Absolute, out var uri))
            return null;

        var query = HttpUtility.ParseQueryString(uri.Query);
        var url = query["url"];

        // Only web pages; never local files or other schemes
        if (
            string.IsNullOrWhiteSpace(url)
            || !Uri.TryCreate(url, UriKind.Absolute, out var target)
            || target.Scheme is not ("http" or "https")
        )
        {
            return null;
        }

        return new ExternalRequest(target.AbsoluteUri, query["audio"] == "1");
    }

    // ---- Second instance → first instance ----

    public static bool TryForwardToRunningInstance(string link)
    {
        try
        {
            using var client = new NamedPipeClientStream(
                ".",
                PipeName,
                PipeDirection.Out,
                PipeOptions.CurrentUserOnly
            );

            client.Connect(800);

            using var writer = new StreamWriter(client, new UTF8Encoding(false));
            writer.WriteLine(link);
            writer.Flush();
            return true;
        }
        catch
        {
            // No running instance (or it didn't answer in time): handle it ourselves
            return false;
        }
    }

    public static void StartServer(CancellationToken cancellationToken = default) =>
        _ = Task.Run(
            async () =>
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    try
                    {
                        await using var server = new NamedPipeServerStream(
                            PipeName,
                            PipeDirection.In,
                            1,
                            PipeTransmissionMode.Byte,
                            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly
                        );

                        await server.WaitForConnectionAsync(cancellationToken);

                        using var reader = new StreamReader(server, Encoding.UTF8);
                        var line = await reader.ReadLineAsync(cancellationToken);

                        if (TryParse(line) is { } request)
                            Deliver(request);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    catch
                    {
                        // A broken client must not stop the server
                        await Task.Delay(500, CancellationToken.None);
                    }
                }
            },
            cancellationToken
        );

    // ---- Delivery to the UI ----

    public static void Deliver(ExternalRequest request)
    {
        var handler = _handler;
        if (handler is not null)
            handler(request);
        else
            Pending.Enqueue(request);
    }

    // The dashboard subscribes once it exists; requests that arrived earlier
    // (e.g. the link that started the app) are replayed
    public static void SetHandler(Action<ExternalRequest> handler)
    {
        _handler = handler;

        while (Pending.TryDequeue(out var request))
            handler(request);
    }

    // ---- Windows protocol registration (per user, no admin rights) ----

    public static void TryRegisterProtocol()
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath))
                return;

            using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{Scheme}");
            key.SetValue("", "URL:YoutubeDownloader 繁體中文版");
            key.SetValue("URL Protocol", "");

            using (var icon = key.CreateSubKey("DefaultIcon"))
                icon.SetValue("", $"\"{exePath}\",0");

            // Keeps pointing at wherever the exe currently lives (it may be moved)
            using var command = key.CreateSubKey(@"shell\open\command");
            command.SetValue("", $"\"{exePath}\" \"%1\"");
        }
        catch
        {
            // Registry access is best-effort
        }
    }
}
