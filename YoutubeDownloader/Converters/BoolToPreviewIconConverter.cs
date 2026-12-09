using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Material.Icons;

namespace YoutubeDownloader.Converters;

// Preview button icon: play while closed, close while the player is open
public class BoolToPreviewIconConverter : IValueConverter
{
    public static BoolToPreviewIconConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? MaterialIconKind.Close : MaterialIconKind.PlayCircleOutline;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
