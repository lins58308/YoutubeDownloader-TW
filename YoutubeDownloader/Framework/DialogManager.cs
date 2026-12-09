using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using YoutubeDownloader.Utils.Extensions;

namespace YoutubeDownloader.Framework;

// Dialogs are rendered by the main window as an in-window overlay bound to ActiveDialog.
public partial class DialogManager : ObservableObject, IDisposable
{
    private readonly SemaphoreSlim _dialogLock = new(1, 1);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDialogOpen))]
    public partial ViewModelBase? ActiveDialog { get; private set; }

    public bool IsDialogOpen => ActiveDialog is not null;

    public async Task<T?> ShowDialogAsync<T>(DialogViewModelBase<T> dialog)
    {
        await _dialogLock.WaitAsync();
        try
        {
            ActiveDialog = dialog;
            await dialog.WaitForCloseAsync();
            return dialog.DialogResult;
        }
        finally
        {
            ActiveDialog = null;
            dialog.Dispose();
            _dialogLock.Release();
        }
    }

    private static TopLevel GetTopLevel() =>
        Application.Current?.ApplicationLifetime?.TryGetTopLevel()
        ?? throw new ApplicationException("Could not find the top-level visual element.");

    public async Task<string?> PromptOpenFilePathAsync(
        IReadOnlyList<FilePickerFileType>? fileTypes = null
    )
    {
        var result = await GetTopLevel()
            .StorageProvider.OpenFilePickerAsync(
                new FilePickerOpenOptions { FileTypeFilter = fileTypes, AllowMultiple = false }
            );

        var file = result.FirstOrDefault();
        return file?.TryGetLocalPath() ?? file?.Path.ToString();
    }

    public async Task<string?> PromptSaveFilePathAsync(
        IReadOnlyList<FilePickerFileType>? fileTypes = null,
        string defaultFilePath = "",
        string? initialDirectoryPath = null
    )
    {
        var storage = GetTopLevel().StorageProvider;

        var startLocation = !string.IsNullOrWhiteSpace(initialDirectoryPath)
            ? await storage.TryGetFolderFromPathAsync(initialDirectoryPath)
            : null;

        var file = await storage.SaveFilePickerAsync(
            new FilePickerSaveOptions
            {
                FileTypeChoices = fileTypes,
                SuggestedFileName = defaultFilePath,
                DefaultExtension = Path.GetExtension(defaultFilePath).TrimStart('.'),
                SuggestedStartLocation = startLocation,
            }
        );

        return file?.TryGetLocalPath() ?? file?.Path.ToString();
    }

    public async Task<string?> PromptDirectoryPathAsync(string? defaultDirPath = null)
    {
        var storage = GetTopLevel().StorageProvider;

        var result = await storage.OpenFolderPickerAsync(
            new FolderPickerOpenOptions
            {
                AllowMultiple = false,
                SuggestedStartLocation = !string.IsNullOrWhiteSpace(defaultDirPath)
                    ? await storage.TryGetFolderFromPathAsync(defaultDirPath)
                    : null,
            }
        );

        var directory = result.FirstOrDefault();
        if (directory is null)
            return null;

        return directory.TryGetLocalPath() ?? directory.Path.ToString();
    }

    public void Dispose() => _dialogLock.Dispose();
}
