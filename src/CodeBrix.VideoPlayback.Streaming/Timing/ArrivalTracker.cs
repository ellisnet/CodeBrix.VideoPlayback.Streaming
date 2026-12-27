using System;

namespace CodeBrix.VideoPlayback.Streaming.Timing;

/// <summary>
/// Watches one track arrive, and knows how late its media are when nothing holds them up: the smallest difference between
/// arrival and media time of the last seconds.
/// </summary>
/// <remarks>
/// The smallest one is the steady part of the way through the network; everything above it is unevenness, which the buffer
/// is there for. Because old values expire, it also follows a sender whose clock runs a little faster or slower, and a
/// route that has become longer.
/// </remarks>
internal sealed class ArrivalTracker
{
    private const int Buckets = 10;
    private const int Intervals = 16;

    private static readonly TimeSpan BucketLength = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Rounding = TimeSpan.FromMilliseconds(5);

    private readonly TimeSpan[] smallest = new TimeSpan[Buckets];
    private readonly TimeSpan[] intervals = new TimeSpan[Intervals];

    private long currentBucket;
    private int nextInterval;

    public ArrivalTracker()
    {
        Reset();
    }

    public bool HasData { get; private set; }

    /// <summary>The media time of the newest packet.</summary>
    public TimeSpan End { get; private set; }

    /// <summary>When the newest packet came.</summary>
    public TimeSpan LastArrival { get; private set; }

    /// <summary>How much later than its media time a packet arrives when nothing holds it up.</summary>
    public TimeSpan Offset { get; private set; }

    /// <summary>The longest recent time between two packets, by their media times.</summary>
    public TimeSpan Interval { get; private set; }

    public void Reset()
    {
        Array.Fill(smallest, TimeSpan.MaxValue);
        Array.Clear(intervals);
        HasData = false;
        Interval = TimeSpan.Zero;
    }

    /// <summary>Notes a packet.</summary>
    /// <returns>
    /// True when the track has been moved back. Within a track the times only grow, except when a report of the sender
    /// corrects them. Then the earlier packets say nothing about the new times.
    /// </returns>
    public bool Add(TimeSpan mediaTime, TimeSpan now)
    {
        bool isMovedBack = HasData && mediaTime < End - Rounding;
        if (isMovedBack)
        {
            Array.Fill(smallest, TimeSpan.MaxValue);
            End = mediaTime;
        }

        TimeSpan offset = now - mediaTime;
        long bucket = now.Ticks / BucketLength.Ticks;
        if (!HasData)
        {
            currentBucket = bucket;
            End = mediaTime;
        }

        // After a silence, only what came before it is known; it stays until enough new buckets have come.
        for (long skipped = Math.Min(bucket - currentBucket, Buckets); skipped > 0; skipped--)
            smallest[(bucket - skipped + 1) % Buckets] = TimeSpan.MaxValue;
        currentBucket = Math.Max(currentBucket, bucket);

        ref TimeSpan slot = ref smallest[bucket % Buckets];
        if (offset < slot) slot = offset;
        TimeSpan best = TimeSpan.MaxValue;
        foreach (TimeSpan value in smallest) best = value < best ? value : best;
        Offset = best;

        if (HasData && mediaTime > End)
        {
            intervals[nextInterval] = mediaTime - End;
            nextInterval = (nextInterval + 1) % Intervals;
            TimeSpan longest = TimeSpan.Zero;
            foreach (TimeSpan value in intervals) longest = value > longest ? value : longest;
            Interval = longest;
        }

        if (mediaTime > End) End = mediaTime;
        LastArrival = now;
        HasData = true;
        return isMovedBack;
    }
}
