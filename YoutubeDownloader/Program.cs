using System;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using YoutubeDownloader.Core.Utils;
using YoutubeDownloader.Utils;

namespace YoutubeDownloader;

public static class Program
{
    private static Assembly Assembly { get; } = Assembly.GetExecutingAssembly();

    public static string Name { get; } = Assembly.GetName().Name ?? "YoutubeDownloader";

    public static Version Version { get; } = Assembly.GetName().Version ?? new Version(0, 0, 0);

    public static string VersionString { get; } = Version.ToString(3);

    // Author of this edition. The original project's MIT notice (Oleksii Holub) is kept
    // in License.txt and in the assembly copyright.
    public const string Author = "林上恩";

    public static string CopyrightNotice { get; } = $"© 2026 {Author}";

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();

    [STAThread]
    public static int Main(string[] args)
    {
        // Windowless download for the DaVinci Resolve panel (see EditorBridge)
        if (EditorBridge.IsRequested(args))
        {
            AppDirectories.RestoreTool = BundledFiles.TryRestoreTool;
            return EditorBridge.Run(args);
        }

        // Installing the Resolve panel as administrator (see ResolvePlugin.InstallElevated)
        if (args.Length > 0 && string.Equals(args[0], ResolvePlugin.InstallSwitch, StringComparison.OrdinalIgnoreCase))
            return (int)ResolvePlugin.Install();

        // Started by the Chrome extension (ytdl-tw://...): hand the link to the window
        // that is already open, if any, instead of opening a second one
        var link = Array.Find(args, ExternalLinks.IsLink);
        if (link is not null)
        {
            if (ExternalLinks.TryForwardToRunningInstance(link))
                return 0;

            if (ExternalLinks.TryParse(link) is { } request)
                ExternalLinks.Deliver(request);
        }

        // FFmpeg, the engines and the extension are built into the exe: put back anything
        // that was deleted (in the background; a lookup that needs a file waits for it)
        AppDirectories.RestoreTool = BundledFiles.TryRestoreTool;
        Task.Run(BundledFiles.RestoreAll);

        var builder = BuildAvaloniaApp();

        try
        {
            return builder.StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            if (OperatingSystem.IsWindows())
                _ = NativeMethods.Windows.MessageBox(0, ex.ToString(), "Fatal Error", 0x10);

            throw;
        }
        finally
        {
            // Clean up after application shutdown
            if (builder.Instance is IDisposable disposableApp)
                disposableApp.Dispose();
        }
    }
}
