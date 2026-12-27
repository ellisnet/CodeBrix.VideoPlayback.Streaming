using System;
using System.Collections.Generic;
using System.Threading;
using CodeBrix.VideoEncoding.Vpx;
using CodeBrix.VideoPlayback.Decoding;
using CodeBrix.VideoPlayback.Frames;
using CodeBrix.VideoPlayback.Presentation;
using CodeBrix.VideoPlayback.Streaming.Sources;
using CodeBrix.VideoPlayback.Streaming.Timing;
using CodeBrix.VideoProcessing.Core.Frames;

namespace CodeBrix.VideoPlayback.Streaming.Video;

/// <summary>
/// Decodes the pictures on one thread and hands them to the presenter on another, each at its moment. The second thread
/// does nothing else, so that a picture that is hard to decode does not delay the one before it.
/// </summary>
internal sealed class VideoPipeline : IDisposable
{
    /// <summary>How many pictures are decoded ahead: enough to smooth out one that takes long, such as a key frame.</summary>
    private const int DecodedAhead = 3;

    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(40);

    private readonly object sync = new object();
    private readonly LivePlaybackOptions options;
    private readonly LiveClock clock;
    private readonly TimeProvider time;
    private readonly VideoFramePresenter presenter;
    private readonly PinnedFrameBufferPool pool;
    private readonly IVideoPipelineOwner owner;
    private readonly VideoPacketQueue packets = new VideoPacketQueue();
    private readonly Queue<VideoFrame> ready = new Queue<VideoFrame>();
    private readonly Thread decoding;
    private readonly Thread presenting;

    private bool isStopping;
    private bool isShowing;
    private bool hasShown;
    private long received;
    private long decoded;
    private long presented;
    private long dropped;

    private VpxDecoder decoder;
    private LiveSourceDescription source;
    private VideoStreamInfo info = VideoStreamInfo.Unknown;

    public VideoPipeline(
        LivePlaybackOptions options, LiveClock clock, TimeProvider time, VideoFramePresenter presenter, PinnedFrameBufferPool pool, IVideoPipelineOwner owner)
    {
        this.options = options;
        this.clock = clock;
        this.time = time;
        this.presenter = presenter;
        this.pool = pool;
        this.owner = owner;
        decoding = new Thread(Decode) { IsBackground = true, Name = "CodeBrix live video decoder" };
        presenting = new Thread(Present) { IsBackground = true, Name = "CodeBrix live video presenter", Priority = ThreadPriority.AboveNormal };
    }

    /// <summary>Whether pictures go to the presenter. When not, they are decoded all the same, and thrown away at their moment.</summary>
    public bool IsShowing
    {
        get
        {
            lock (sync) return isShowing;
        }
        set
        {
            lock (sync) isShowing = value;
        }
    }

    public void Start()
    {
        decoding.Start();
        presenting.Start();
    }

    /// <summary>The packets that follow come from a new connection.</summary>
    public void Restart()
    {
        lock (sync) packets.Restart();
    }

    /// <summary>Takes an encoded picture with its playback time.</summary>
    public void Add(in MediaPacket packet)
    {
        lock (sync)
        {
            received++;
            if (isStopping)
            {
                packet.Release();
                return;
            }

            packets.Add(packet);
            Monitor.PulseAll(sync);
        }
    }

    public void GetCounts(out long framesReceived, out long framesDecoded, out long framesPresented, out long framesDropped)
    {
        lock (sync)
        {
            framesReceived = received;
            framesDecoded = decoded;
            framesPresented = presented;
            framesDropped = dropped + packets.Dropped;
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            isStopping = true;
            Monitor.PulseAll(sync);
        }

        // A handler of the application may be what stops it, and that runs on one of these threads.
        if (decoding.IsAlive && Thread.CurrentThread != decoding) decoding.Join();
        if (presenting.IsAlive && Thread.CurrentThread != presenting) presenting.Join();
    }

    private void Decode()
    {
        try
        {
            while (WaitForPacket(out MediaPacket packet))
            {
                VideoFrame frame = null;
                try
                {
                    frame = Decode(packet);
                }
                catch (VpxException failure) when (failure.Error is VpxError.CorruptData or VpxError.NeedsKeyFrame or VpxError.CodecFault or VpxError.Unknown)
                {
                    lock (sync)
                    {
                        dropped++;
                        packets.SkipToKeyFrame();
                    }
                }
                finally
                {
                    packet.Release();
                }

                if (frame != null) MakeReady(frame);
            }
        }
        catch (Exception failure)
        {
            string message = failure is VpxException { Error: VpxError.FrameTooLarge }
                ? "The stream's pictures are larger than allowed."
                : "The stream's pictures cannot be decoded: " + failure.Message;
            owner.OnUndecodable(new LivePlaybackException(message, failure));
        }
        finally
        {
            decoder?.Dispose();
        }
    }

    private bool WaitForPacket(out MediaPacket packet)
    {
        lock (sync)
        {
            packet = default;
            while (!isStopping)
            {
                if (ready.Count < DecodedAhead && packets.TryTake(clock.GetPosition(Now()), out packet)) return true;
                Monitor.Wait(sync);
            }

            packets.Clear();
            return false;
        }
    }

    private VideoFrame Decode(in MediaPacket packet)
    {
        if (packet.Source != source)
        {
            source = packet.Source;
            if (decoder == null || decoder.Codec != source.VideoCodec)
            {
                decoder?.Dispose();
                decoder = new VpxDecoder(source.VideoCodec, options.DecoderOptions());
            }
        }

        if (!decoder.Decode(packet.Data.Span, TimeSpan.Zero, out VideoFrameData picture)) return null;
        VideoColorInfo color = FrameConverter.Describe(source.Color, decoder);
        long number;
        lock (sync) number = decoded++;
        VideoFrame frame = FrameConverter.Convert(picture, pool, packet.Time, number, packet.IsKeyFrame, color);
        if (info.Width != frame.Width || info.Height != frame.Height || info.Layout != frame.Layout || info.Color != color)
        {
            info = new VideoStreamInfo(frame.Width, frame.Height, frame.Width, frame.Height, frame.Layout, 8, color) { FrameDuration = source.FrameDuration };
            owner.OnStreamInfo(info);
        }

        return frame;
    }

    private void MakeReady(VideoFrame frame)
    {
        lock (sync)
        {
            if (!isStopping)
            {
                ready.Enqueue(frame);
                Monitor.PulseAll(sync);
                return;
            }
        }

        frame.Dispose();
    }

    private void Present()
    {
        while (true)
        {
            VideoFrame frame;
            bool isWanted;
            lock (sync)
            {
                if (isStopping) break;
                frame = TakeDue(out TimeSpan wait);
                if (frame == null)
                {
                    Monitor.Wait(sync, wait);
                    if (isStopping) break;
                }

                // The very first picture is shown even before Play, so that there is something to look at.
                isWanted = frame != null && (isShowing || !hasShown);
                hasShown |= isWanted;
                if (isWanted) presented++;
            }

            if (isWanted) Show(frame);
            frame?.Dispose();
            owner.OnTick();
        }

        lock (sync)
        {
            while (ready.TryDequeue(out VideoFrame left)) left.Dispose();
        }
    }

    /// <summary>Takes the picture that should be visible now, and drops the ones before it.</summary>
    private VideoFrame TakeDue(out TimeSpan wait)
    {
        VideoFrame due = null;
        TimeSpan position = clock.GetPosition(Now());
        wait = Tick;
        while (ready.TryPeek(out VideoFrame next))
        {
            if (next.Timestamp > position)
            {
                TimeSpan left = TimeSpan.FromMilliseconds(Math.Ceiling((next.Timestamp - position).TotalMilliseconds));
                if (left < wait) wait = left;
                break;
            }

            if (due != null)
            {
                due.Dispose();
                if (isShowing)
                {
                    dropped++;
                    presenter.NotifyLateFrameDropped();
                }
            }

            due = ready.Dequeue();
        }

        if (due != null) Monitor.PulseAll(sync);
        return due;
    }

    private void Show(VideoFrame frame)
    {
        try
        {
            presenter.Post(frame);
        }
        catch (Exception)
        {
            // Whoever draws has a problem of their own. It must not end the stream.
        }

        owner.OnPresented(frame);
    }

    private TimeSpan Now() => time.GetElapsedTime(0);
}
