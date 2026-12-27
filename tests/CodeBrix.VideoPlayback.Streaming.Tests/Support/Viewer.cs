using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using CodeBrix.VideoPlayback.Frames;

namespace CodeBrix.VideoPlayback.Streaming.Tests.Support;

/// <summary>Someone who watches a session and remembers every picture and every state.</summary>
internal sealed class Viewer : IDisposable
{
    public Viewer(LivePlaybackOptions options = null)
    {
        options ??= new LivePlaybackOptions();
        options.SoundOutputFactory = feed => Output = new SilentOutput(feed);
        Session = new LivePlaybackSession(options);
        Session.StateChanged += (_, _) => States.Enqueue(Session.State);
        Session.Presenter.Invalidated += (_, _) => Look();
    }

    public LivePlaybackSession Session { get; }

    public SilentOutput Output { get; private set; }

    public ConcurrentQueue<LivePlaybackState> States { get; } = new ConcurrentQueue<LivePlaybackState>();

    public ConcurrentQueue<Seen> Pictures { get; } = new ConcurrentQueue<Seen>();

    public static async Task<Viewer> WatchAsync(string address, LivePlaybackOptions options = null)
    {
        Viewer viewer = new Viewer(options);
        viewer.Session.Open(address);
        viewer.Session.Play();
        await viewer.SeesAsync(10);
        return viewer;
    }

    public Task SeesAsync(int pictures)
    {
        int wanted = Pictures.Count + pictures;
        return Wait.Until(() => Pictures.Count >= wanted, $"{pictures} pictures (state {Session.State}, error {Session.LastError})");
    }

    public Task ReachesAsync(LivePlaybackState state) =>
        Wait.Until(() => Session.State == state, $"state {state}, but it is {Session.State}, error {Session.LastError}");

    public void Dispose() => Session.Dispose();

    private void Look()
    {
        if (!Session.Presenter.TryTakeLatest(out VideoFrame frame)) return;
        using (frame)
        {
            Pictures.Enqueue(new Seen(frame, Stopwatch.GetElapsedTime(0)));
        }
    }

    /// <summary>What is remembered of a picture.</summary>
    public sealed class Seen
    {
        public Seen(VideoFrame frame, TimeSpan shown)
        {
            Shown = shown;
            Timestamp = frame.Timestamp;
            Width = frame.Width;
            Height = frame.Height;
            IsKeyFrame = frame.IsKeyFrame;
            Luma = Average(frame.Y);
            LeftBlue = Average(frame.U, 0, frame.U.Width / 2);
            RightBlue = Average(frame.U, frame.U.Width / 2, frame.U.Width);
            LeftRed = Average(frame.V, 0, frame.V.Width / 2);
            RightRed = Average(frame.V, frame.V.Width / 2, frame.V.Width);
        }

        public TimeSpan Shown { get; }

        public TimeSpan Timestamp { get; }

        public int Width { get; }

        public int Height { get; }

        public bool IsKeyFrame { get; }

        public double Luma { get; }

        public double LeftBlue { get; }

        public double RightBlue { get; }

        public double LeftRed { get; }

        public double RightRed { get; }

        /// <summary>Which picture of the cycle this is.</summary>
        public int Index => (int)Math.Round(TestPicture.IndexOf(Luma));

        private static double Average(VideoFramePlane plane) => Average(plane, 0, plane.Width);

        private static double Average(VideoFramePlane plane, int from, int to)
        {
            double sum = 0;
            for (int row = 0; row < plane.Height; row++)
            {
                foreach (byte value in plane.GetRowBytes(row).Slice(from, to - from)) sum += value;
            }

            return sum / (plane.Height * (to - from));
        }
    }
}
