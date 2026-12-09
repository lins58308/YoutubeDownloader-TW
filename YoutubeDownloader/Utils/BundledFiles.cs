using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using YoutubeDownloader.Core.Utils;

namespace YoutubeDownloader.Utils;

// FFmpeg, the download engines, the Chrome extension and the DaVinci Resolve panel are
// built into the exe (the
// YoutubeDownloader.Payload assembly), so deleting them by mistake can't break the app:
// at every start, and whenever a helper is looked up and not found, the built-in copy is
// written back. A file is only replaced when it is missing or older than the built-in one,
// so weekly engine updates are kept. The payload is loaded only when something has to be
// written, so a normal start doesn't pay for unpacking it.
internal static partial class BundledFiles
{
    private const string PayloadAssemblyName = "YoutubeDownloader.Payload";

    private static readonly Lock SyncRoot = new();

    private static readonly Lazy<Assembly> Payload = new(() =>
        Assembly.Load(new AssemblyName(PayloadAssemblyName))
    );

    private static string? _extensionDirectoryPath;

    private record Entry(string Name, string Kind, string RelativePath, DateTime BuiltUtc);

    private static readonly Entry[] Entries = Manifest
        .Select(e =>
        {
            var name = e.Name.Replace('\\', '/');
            var slash = name.IndexOf('/');
            return new Entry(
                e.Name,
                name[..slash],
                name[(slash + 1)..].Replace('/', Path.DirectorySeparatorChar),
                DateTime
                    .Parse(e.Modified, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal)
                    .ToUniversalTime()
            );
        })
        // FFmpeg first: the start-up check asks for it right away
        .OrderBy(e => e.RelativePath.StartsWith("ffmpeg", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
        .ToArray();

    // The unpacked Chrome extension: next to the exe, or in the data folder if the app
    // folder can't be written to
    public static string ExtensionDirectoryPath =>
        _extensionDirectoryPath ??=
            Directory.Exists(Path.Combine(AppDirectories.AppDirectoryPath, "ChromeExtension"))
            || IsWritable(AppDirectories.AppDirectoryPath)
                ? Path.Combine(AppDirectories.AppDirectoryPath, "ChromeExtension")
                : Path.Combine(AppDirectories.DataDirectoryPath, "ChromeExtension");

    private static string GetTargetPath(Entry entry) =>
        Path.Combine(
            entry.Kind switch
            {
                "tools" => AppDirectories.ToolsDirectoryPath,
                "resolve" => ResolvePlugin.DirectoryPath,
                _ => ExtensionDirectoryPath,
            },
            entry.RelativePath
        );

    // Present, not truncated, and at least as new as the built-in copy (2 s of slack for
    // file systems with coarse timestamps)
    private static bool IsCurrent(Entry entry, string path)
    {
        var file = new FileInfo(path);
        return file.Exists
            && file.Length > 0
            && file.LastWriteTimeUtc >= entry.BuiltUtc.AddSeconds(-2);
    }

    // The Resolve panel is only kept up to date once the user has installed it
    private static IEnumerable<Entry> GetOutdated() =>
        Entries.Where(e =>
            (e.Kind != "resolve" || ResolvePlugin.IsInstalled) && !IsCurrent(e, GetTargetPath(e))
        );

    // Writes back everything that is missing or outdated. Returns the number of files written.
    public static int RestoreAll()
    {
        var count = 0;
        foreach (var entry in GetOutdated().ToArray())
        {
            if (TryRestore(entry))
                count++;
        }

        return count;
    }

    // Called by AppDirectories.FindTool when no copy of a helper exists anywhere
    public static bool TryRestoreTool(string fileName)
    {
        var entry = Array.Find(
            Entries,
            e =>
                e.Kind == "tools"
                && string.Equals(e.RelativePath, fileName, StringComparison.OrdinalIgnoreCase)
        );

        return entry is not null && TryRestore(entry);
    }

    // Makes sure the extension folder is complete and returns it
    public static string EnsureExtension()
    {
        foreach (var entry in GetOutdated().Where(e => e.Kind == "ext").ToArray())
            TryRestore(entry);

        return ExtensionDirectoryPath;
    }

    // Writes the Resolve panel's files; true when all of them are in place
    public static bool WriteResolvePlugin()
    {
        var entries = Entries.Where(e => e.Kind == "resolve").ToArray();
        foreach (var entry in entries.Where(e => !IsCurrent(e, GetTargetPath(e))))
            TryRestore(entry);

        return entries.Length > 0 && entries.All(e => IsCurrent(e, GetTargetPath(e)));
    }

    private static bool TryRestore(Entry entry)
    {
        lock (SyncRoot)
        {
            var path = GetTargetPath(entry);

            // Another thread may have written it while this one waited
            if (IsCurrent(entry, path))
                return true;

            var tempPath = path + ".restoring";
            try
            {
                using (var source = Payload.Value.GetManifestResourceStream(entry.Name))
                {
                    if (source is null)
                        return false;

                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using var destination = File.Create(tempPath);
                    source.CopyTo(destination);
                }

                File.SetLastWriteTimeUtc(tempPath, entry.BuiltUtc);
                File.Move(tempPath, path, true);
                return true;
            }
            catch (Exception ex)
                when (ex is IOException or UnauthorizedAccessException or FileNotFoundException
                        or BadImageFormatException
                )
            {
                // In use (an older copy that is running) or not writable: keep what's there
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Best effort
                }

                return File.Exists(path);
            }
        }
    }

    private static bool IsWritable(string directoryPath)
    {
        try
        {
            var probePath = Path.Combine(directoryPath, $".write-test-{Environment.ProcessId}");
            File.WriteAllBytes(probePath, []);
            File.Delete(probePath);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
