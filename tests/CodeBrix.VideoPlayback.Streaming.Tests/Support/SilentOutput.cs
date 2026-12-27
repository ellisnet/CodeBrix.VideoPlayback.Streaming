using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using CodeBrix.VideoPlayback.Streaming.Sound;

namespace CodeBrix.VideoPlayback.Streaming.Tests.Support;

/// <summary>A sound device that nobody hears: takes the sound in real time and notes how loud it was when.</summary>
internal sealed class SilentOutput : ISoundOutput
{
    private readonly Thread thread;
    private readonly SoundFeed feed;
    private readonly List<(TimeSpan Time, double Level)> levels = new List<(TimeSpan Time, double Level)>();
    private readonly long started = Stopwatch.GetTimestamp();
    private volatile bool isStopping;

    public SilentOutput(SoundFeed feed)
    {
        this.feed = feed;
        thread = new Thread(Run) { IsBackground = true };
        thread.Start();
    }

    /// <summary>The loudness of every 10 ms, and when they were handed over on the computer's clock.</summary>
    public List<(TimeSpan Time, double Level)> Levels
    {
        get
        {
            lock (levels) return new List<(TimeSpan Time, double Level)>(levels);
        }
    }

    public void Dispose()
    {
        isStopping = true;
        thread.Join();
    }

    private void Run()
    {
        float[] samples = new float[feed.MaxSamplesPerPacket];
        TimeSpan block = TimeSpan.FromSeconds(SoundFeed.BlockFrames / (double)SoundFeed.Rate);
        for (long index = 0; !isStopping; index++)
        {
            TimeSpan wait = (block * index) - Stopwatch.GetElapsedTime(started);
            if (wait > TimeSpan.Zero) Thread.Sleep(wait);
            int count = feed.DecodePacket(new byte[1], samples);
            double energy = 0;
            for (int i = 0; i < count; i++) energy += samples[i] * samples[i];
            lock (levels) levels.Add((Stopwatch.GetElapsedTime(0), Math.Sqrt(energy / count)));
        }
    }
}
