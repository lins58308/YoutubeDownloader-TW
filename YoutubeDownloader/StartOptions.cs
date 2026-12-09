using System;
using System.IO;

namespace YoutubeDownloader;

public partial class StartOptions
{
    public required string SettingsPath { get; init; }
}

public partial class StartOptions
{
    // The single-file build keeps its settings in the user profile instead of next to the exe.
    // Settings from older (folder-based) versions are migrated on first start.
    private static string GetDefaultSettingsPath()
    {
        var path = Path.Combine(
            YoutubeDownloader.Core.Utils.AppDirectories.DataDirectoryPath,
            "Settings.dat"
        );

        try
        {
            var legacyPath = Path.Combine(AppContext.BaseDirectory, "Settings.dat");
            if (!File.Exists(path) && File.Exists(legacyPath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.Copy(legacyPath, path);
            }
        }
        catch
        {
            // Migration is best-effort
        }

        return path;
    }

    public static StartOptions Current { get; } =
        new()
        {
            SettingsPath =
                Environment.GetEnvironmentVariable("YOUTUBEDOWNLOADER_SETTINGS_PATH") is { } path
                && !string.IsNullOrWhiteSpace(path)
                    ? Path.EndsInDirectorySeparator(path) || Directory.Exists(path)
                        ? Path.Combine(path, "Settings.dat")
                        : path
                    : GetDefaultSettingsPath(),
        };
}
