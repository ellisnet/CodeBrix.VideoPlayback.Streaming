using System;

namespace CodeBrix.VideoPlayback.Streaming.Tests.Support;

/// <summary>A clock that moves only when a test says so.</summary>
internal sealed class ManualTime : TimeProvider
{
    private TimeSpan elapsed = TimeSpan.FromSeconds(1000);

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public TimeSpan Now => elapsed;

    public override long GetTimestamp() => elapsed.Ticks;

    public void Advance(double milliseconds) => elapsed += TimeSpan.FromMilliseconds(milliseconds);
}
