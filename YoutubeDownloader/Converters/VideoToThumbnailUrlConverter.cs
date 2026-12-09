using System;
using System.Globalization;
using System.Linq;
using Avalonia.Data.Converters;
using YoutubeExplode.Videos;

namespace YoutubeDownloader.Converters;

// Picks a thumbnail suitable for the displayed size. "Small" prefers the medium 16:9 variant
// (320x180) which avoids letterboxing; "Large" picks the highest resolution available.
public class VideoToThumbnailUrlConverter(bool isLarge) : IValueConverter
{
    public static VideoToThumbnailUrlConverter Small { get; } = new(false);

    public static VideoToThumbnailUrlConverter Large { get; } = new(true);

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not IVideo video || video.Thumbnails.Count == 0)
            return null;

        if (isLarge)
            return video.Thumbnails.MaxBy(t => t.Resolution.Area)?.Url;

        return video
                .Thumbnails.Where(t => t.Resolution.Width >= 240)
                .MinBy(t => t.Resolution.Area)
                ?.Url
            ?? video.Thumbnails.MaxBy(t => t.Resolution.Area)?.Url;
    }

    public object ConvertBack(
        object? value,
        Type targetType,
        object? parameter,
        CultureInfo culture
    ) => throw new NotSupportedException();
}
