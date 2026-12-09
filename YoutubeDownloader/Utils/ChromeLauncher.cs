using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace YoutubeDownloader.Utils;

// Opens links in Google Chrome when it's installed, otherwise in the default browser.
internal static class ChromeLauncher
{
    public static string? TryFindChrome()
    {
        if (!OperatingSystem.IsWindows())
            return null;

        // Registered install location (per-machine, then per-user)
        foreach (var root in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            try
            {
                using var key = root.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe"
                );

                if (key?.GetValue(null) is string path && File.Exists(path))
                    return path;
            }
            catch
            {
                // Ignore
            }
        }

        foreach (
            var baseDir in new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            }
        )
        {
            if (string.IsNullOrWhiteSpace(baseDir))
                continue;

            var path = Path.Combine(baseDir, "Google", "Chrome", "Application", "chrome.exe");
            if (File.Exists(path))
                return path;
        }

        return null;
    }

    public static bool IsChromeInstalled => TryFindChrome() is not null;

    public static void Open(string url)
    {
        if (TryFindChrome() is { } chrome)
        {
            var startInfo = new ProcessStartInfo(chrome) { UseShellExecute = false };
            startInfo.ArgumentList.Add(url);
            Process.Start(startInfo);
            return;
        }

        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }
}
