using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace YoutubeDownloader.Utils;

// The DaVinci Resolve Studio panel (Workspace → Workflow Integrations → YoutubeDownloader).
// Its page and scripts ship inside the exe; Blackmagic's WorkflowIntegration.node, which
// connects it to Resolve, is copied from the user's own Resolve installation.
internal static class ResolvePlugin
{
    public const string InstallSwitch = "--install-resolve-plugin";

    private static string SupportDirectoryPath { get; } =
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Blackmagic Design",
            "DaVinci Resolve",
            "Support"
        );

    public static string DirectoryPath { get; } =
        Path.Combine(SupportDirectoryPath, "Workflow Integration Plugins", "YoutubeDownloader");

    private static string NativeModulePath => Path.Combine(DirectoryPath, "WorkflowIntegration.node");

    public static bool IsInstalled =>
        File.Exists(Path.Combine(DirectoryPath, "manifest.xml")) && File.Exists(NativeModulePath);

    // Resolve installs its developer kit (with the sample plugins) under Support\Developer
    private static string? FindNativeModule()
    {
        var examples = Path.Combine(SupportDirectoryPath, "Developer", "Workflow Integrations", "Examples");
        if (!Directory.Exists(examples))
            return null;

        return new[] { "SamplePlugin", "SamplePromisePlugin", "CompatibleSamplePlugin" }
                .Select(name => Path.Combine(examples, name, "WorkflowIntegration.node"))
                .Where(File.Exists)
                .Concat(Directory.EnumerateFiles(examples, "WorkflowIntegration.node", SearchOption.AllDirectories))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
    }

    public enum Result
    {
        Installed,
        ResolveNotFound,
        AccessDenied,
        Failed,
    }

    public static Result Install()
    {
        var nativeModule = FindNativeModule();
        if (nativeModule is null)
            return Result.ResolveNotFound;

        try
        {
            Directory.CreateDirectory(DirectoryPath);

            if (!BundledFiles.WriteResolvePlugin())
                return CanWrite() ? Result.Failed : Result.AccessDenied;

            var target = new FileInfo(NativeModulePath);
            var source = new FileInfo(nativeModule);
            if (!target.Exists || target.Length != source.Length || target.LastWriteTimeUtc < source.LastWriteTimeUtc)
                File.Copy(source.FullName, target.FullName, true);

            return IsInstalled ? Result.Installed : Result.Failed;
        }
        catch (UnauthorizedAccessException)
        {
            return Result.AccessDenied;
        }
        catch (IOException)
        {
            // Resolve has the panel open (the .node file is in use) or the disk refused
            return IsInstalled ? Result.Installed : Result.Failed;
        }
    }

    // Runs the install as administrator (the Resolve support folder may only be writable
    // by administrators). Returns null if the user declined the prompt.
    public static Result? InstallElevated()
    {
        try
        {
            using var process = Process.Start(
                new ProcessStartInfo(Environment.ProcessPath!, InstallSwitch)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden,
                }
            );
            if (process is null)
                return Result.Failed;

            process.WaitForExit();
            return Enum.IsDefined(typeof(Result), process.ExitCode) ? (Result)process.ExitCode : Result.Failed;
        }
        catch (Win32Exception)
        {
            return null;
        }
    }

    private static bool CanWrite()
    {
        try
        {
            var probe = Path.Combine(DirectoryPath, $".write-test-{Environment.ProcessId}");
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
