using System;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;

namespace YoutubeDownloader.Framework;

public partial class Toast(SnackbarManager owner, string message, string? actionText, Action? action)
{
    public string Message { get; } = message;

    public string? ActionText { get; } = actionText;

    public bool HasAction => !string.IsNullOrWhiteSpace(ActionText) && action is not null;

    [RelayCommand]
    private void Execute()
    {
        action?.Invoke();
        owner.Dismiss(this);
    }

    [RelayCommand]
    private void Dismiss() => owner.Dismiss(this);
}

// Lightweight toast notifications shown at the bottom of the main window.
public class SnackbarManager
{
    private const int MaxVisibleToasts = 3;
    private static readonly TimeSpan DefaultDuration = TimeSpan.FromSeconds(4);

    public ObservableCollection<Toast> Toasts { get; } = [];

    private void Post(Toast toast, TimeSpan duration) =>
        Dispatcher.UIThread.Post(() =>
        {
            Toasts.Add(toast);
            while (Toasts.Count > MaxVisibleToasts)
                Toasts.RemoveAt(0);

            DispatcherTimer.RunOnce(() => Toasts.Remove(toast), duration);
        });

    public void Notify(string message, TimeSpan? duration = null) =>
        Post(new Toast(this, message, null, null), duration ?? DefaultDuration);

    public void Notify(
        string message,
        string actionText,
        Action actionHandler,
        TimeSpan? duration = null
    ) => Post(new Toast(this, message, actionText, actionHandler), duration ?? DefaultDuration);

    internal void Dismiss(Toast toast) => Dispatcher.UIThread.Post(() => Toasts.Remove(toast));
}
