using System;
using System.Diagnostics;
using Avalonia.Threading;
using Gress;

namespace YoutubeDownloader.Utils;

// YoutubeExplode and yt-dlp report progress very frequently and from background threads.
// This forwards at most ~10 updates per second (plus the final one) and always on the UI
// thread, so bound UI never gets updated from a worker thread or flooded with layout passes.
internal sealed class ThrottledProgress(IProgress<Percentage> target, int intervalMs = 100)
    : IProgress<Percentage>
{
    private readonly object _lock = new();
    private long _lastReportTimestamp;
    private double _lastReportedFraction = -1;

    public void Report(Percentage value)
    {
        lock (_lock)
        {
            var isFinal = value.Fraction >= 1;
            var now = Stopwatch.GetTimestamp();

            if (!isFinal)
            {
                if (Stopwatch.GetElapsedTime(_lastReportTimestamp, now).TotalMilliseconds < intervalMs)
                    return;

                if (Math.Abs(value.Fraction - _lastReportedFraction) < 0.0005)
                    return;
            }

            _lastReportTimestamp = now;
            _lastReportedFraction = value.Fraction;
        }

        if (Dispatcher.UIThread.CheckAccess())
            target.Report(value);
        else
            Dispatcher.UIThread.Post(() => target.Report(value));
    }
}
