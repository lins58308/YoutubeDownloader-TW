using System;
using System.Globalization;
using Avalonia.Data.Converters;
using YoutubeDownloader.Core.Downloading;
using YoutubeDownloader.Localization;

namespace YoutubeDownloader.Converters;

public class VideoQualityPreferenceToStringConverter : IValueConverter
{
    public static VideoQualityPreferenceToStringConverter Instance { get; } = new();

    public static string Format(VideoQualityPreference preference) =>
        preference switch
        {
            VideoQualityPreference.Highest => LocalizationManager.Current?.QualityHighest
                ?? "Highest",
            VideoQualityPreference.Lowest => LocalizationManager.Current?.QualityLowest
                ?? "Lowest",
            VideoQualityPreference.UpTo1080p => "≤ 1080p",
            VideoQualityPreference.UpTo720p => "≤ 720p",
            VideoQualityPreference.UpTo480p => "≤ 480p",
            VideoQualityPreference.UpTo360p => "≤ 360p",
            _ => preference.ToString(),
        };

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is VideoQualityPreference preference ? Format(preference) : null;

    public object ConvertBack(
        object? value,
        Type targetType,
        object? parameter,
        CultureInfo culture
    ) => throw new NotSupportedException();
}
