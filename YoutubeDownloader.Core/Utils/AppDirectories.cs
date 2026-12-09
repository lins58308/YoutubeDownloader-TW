using System;
using System.IO;
using System.Linq;

namespace YoutubeDownloader.Core.Utils;

// Where the app keeps its data and finds its helper programs.
//
// Installed: data in %LOCALAPPDATA%\YoutubeDownloader. Portable (a "portable.txt" file next
// to the exe): everything stays in the app's "Data" folder, so it runs from a USB stick.
// The helpers (FFmpeg, yt-dlp, gallery-dl, N_m3u8DL-RE) are built into the exe and written
// to the "tools" folder under the data folder; weekly updates replace them there.
public static class AppDirectories
{
    public static string AppDirectoryPath { get; } = AppContext.BaseDirectory;

    public static bool IsPortable { get; } =
        File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.txt"));

    public static string DataDirectoryPath { get; } =
        IsPortable
            ? Path.Combine(AppContext.BaseDirectory, "Data")
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "YoutubeDownloader"
            );

    // "tools" next to the exe, where earlier versions shipped the helpers (still searched)
    public static string BundledToolsDirectoryPath { get; } =
        Path.Combine(AppContext.BaseDirectory, "tools");

    // Where the built-in helpers are unpacked and updates are downloaded
    public static string ToolsDirectoryPath { get; } = Path.Combine(DataDirectoryPath, "tools");

    // Embedded browser profiles
    public static string BrowserDirectoryPath { get; } = Path.Combine(DataDirectoryPath, "browser");

    // Puts a built-in helper back on disk when no copy is found (set by the app)
    public static Func<string, bool>? RestoreTool { get; set; }

    // A helper program by file name: the newest copy among the updated, shipped and
    // user-placed ones, so a weekly update always beats the copy that came with the app.
    // If every copy was deleted, the one built into the exe is written back first.
    public static string? FindTool(string fileName) =>
        FindExistingTool(fileName)
        ?? (RestoreTool?.Invoke(fileName) == true ? FindExistingTool(fileName) : null);

    private static string? FindExistingTool(string fileName) =>
        new[] { ToolsDirectoryPath, BundledToolsDirectoryPath, AppDirectoryPath }
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(dir => Path.Combine(dir, fileName))
            .Where(File.Exists)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
}
