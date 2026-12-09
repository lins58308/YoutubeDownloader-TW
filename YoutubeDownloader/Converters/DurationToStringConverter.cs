using System;
using System.Globalization;
using Avalonia.Data.Converters;
using YoutubeDownloader.Localization;

namespace YoutubeDownloader.Converters;

public class DurationToStringConverter : IValueConverter
{
    public static DurationToStringConverter Instance { get; } = new();

    public static string Format(TimeSpan? duration) =>
        duration switch
        {
            null => LocalizationManager.Current?.LiveLabel ?? "Live",
            { TotalHours: >= 1 } d => d.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture),
            { } d => d.ToString(@"m\:ss", CultureInfo.InvariantCulture),
        };

    // Formats a whole video, so an unknown duration shows nothing instead of "Live"
    public static string FormatVideo(YoutubeExplode.Videos.IVideo? video) =>
        video switch
        {
            null => "",
            YoutubeDownloader.Core.Google.ApiVideo { IsDurationKnown: false, Duration: null } => "",
            _ => Format(video.Duration),
        };

    public object? Convert(
        object? value,
        Type targetType,
        object? parameter,
        CultureInfo culture
    ) =>
        value is YoutubeExplode.Videos.IVideo video
            ? FormatVideo(video)
            : Format(value as TimeSpan?);

    public object ConvertBack(
        object? value,
        Type targetType,
        object? parameter,
        CultureInfo culture
    ) => throw new NotSupportedException();
}
