using System;
using System.Threading;
using System.Threading.Tasks;
using CodeBrix.Audio.Engine.Interfaces;
using CodeBrix.Audio.Opus.Codecs;
using CodeBrix.VideoPlayback.Decoding;
using CodeBrix.VideoPlayback.Frames;
using CodeBrix.VideoPlayback.Presentation;
using CodeBrix.VideoPlayback.Streaming.Sound;
using CodeBrix.VideoPlayback.Streaming.Sources;
using CodeBrix.VideoPlayback.Streaming.Timing;
using CodeBrix.VideoPlayback.Streaming.Video;

namespace CodeBrix.VideoPlayback.Streaming;

/// <summary>
/// Plays one address from the moment it is opened until it is stopped: makes the connections one after the other, and
/// leads what they bring to the decoders.
/// </summary>
internal sealed class LivePlayer : IVideoPipelineOwner, IDisposable
{
    // A connection that has lasted this long was a good one; the next failure is a new matter.
    private static readonly TimeSpan GoodConnection = TimeSpan.FromSeconds(10);

    // A shorter standstill is not worth telling anybody.
    private static readonly TimeSpan NoticeableWait = TimeSpan.FromMilliseconds(100);

    private readonly object sync = new object();
    private readonly LiveAddress address;
    private readonly LivePlaybackOptions options;
    private readonly TimeProvider time;
    private readonly ILivePlayerOwner owner;
    private readonly LiveClock clock;
    private readonly SoundFeed feed;
    private readonly VideoPipeline video;
    private readonly CancellationTokenSource stop = new CancellationTokenSource();

    private LivePlaybackState connectionState = LivePlaybackState.Connecting;
    private LivePlaybackState state = LivePlaybackState.Connecting;
    private LivePlaybackException lastError;
    private LivePlaybackException undecodable;
    private LivePlaybackException soundError;
    private ILiveSource source;
    private LiveSourceDescription description;
    private ISoundOutput soundOutput;
    private CancellationTokenSource connectionStop;
    private bool isShowing;
    private bool hasOpened;
    private bool isDisposed;
    private bool usesSound;
    private TimeSpan waitingSince;
    private long bytesReceived;
    private long packetsLost;
    private long connections;

    /// <summary>Prepares a player; nothing happens before <see cref="Start" />.</summary>
    /// <exception cref="ArgumentException">The address and the options do not go together.</exception>
    public LivePlayer(LiveAddress address, LivePlaybackOptions options, VideoFramePresenter presenter, PinnedFrameBufferPool pool, TimeProvider time, ILivePlayerOwner owner)
    {
        this.address = address;
        this.options = options;
        this.time = time;
        this.owner = owner;

        // Made now, so that what cannot work is said at once and not in the background.
        source = LiveSources.Create(address, options);
        clock = new LiveClock(options.BufferTime, options.MaxDelay);
        feed = new SoundFeed(clock, time) { IsSilent = true };
        video = new VideoPipeline(options, clock, time, presenter, pool, this);
    }

    public LivePlaybackState State
    {
        get
        {
            lock (sync) return state;
        }
    }

    public LivePlaybackException LastError
    {
        get
        {
            lock (sync) return lastError;
        }
    }

    public LivePlaybackException SoundError
    {
        get
        {
            lock (sync) return soundError;
        }
    }

    public TimeSpan Position
    {
        get
        {
            TimeSpan position = clock.GetPosition(Now());
            return position > TimeSpan.Zero ? position : TimeSpan.Zero;
        }
    }

    public float Volume
    {
        set => feed.Volume = value;
    }

    /// <summary>Whether the stream is seen and heard, or only kept up with.</summary>
    public bool IsShowing
    {
        get
        {
            lock (sync) return isShowing;
        }
        set
        {
            lock (sync) isShowing = value;
            video.IsShowing = value;
            feed.IsSilent = !value;
            UpdateState();
        }
    }

    public void Start()
    {
        video.Start();
        _ = Task.Run(RunAsync);
    }

    public LivePlaybackStatistics GetStatistics()
    {
        TimeSpan now = Now();
        video.GetCounts(out long received, out long decoded, out long presented, out long dropped);
        lock (sync)
        {
            return new LivePlaybackStatistics
            {
                BufferedTime = clock.GetBuffered(now),
                Delay = clock.GetDelay(now),
                TargetDelay = clock.TargetDelay,
                BytesReceived = bytesReceived + (source == null ? 0 : source.BytesReceived),
                PacketsLost = packetsLost + (source == null ? 0 : source.PacketsLost),
                FramesReceived = received,
                FramesDecoded = decoded,
                FramesPresented = presented,
                FramesDropped = dropped,
                Stalls = clock.Stalls,
                Reconnects = Math.Max(0, connections - 1)
            };
        }
    }

    /// <summary>Ends everything. The connection closes in the background; the threads have ended when this returns.</summary>
    public void Dispose()
    {
        ISoundOutput output;
        lock (sync)
        {
            if (isDisposed) return;
            isDisposed = true;
            output = soundOutput;
            soundOutput = null;
        }

        _ = stop.CancelAsync();
        video.Dispose();
        output?.Dispose();
        feed.Dispose();
    }

    void IVideoPipelineOwner.OnStreamInfo(VideoStreamInfo info)
    {
        owner.OnStreamInfo(this, info);
        Opened();
    }

    void IVideoPipelineOwner.OnPresented(VideoFrame frame) => owner.OnPresented(this, frame);

    void IVideoPipelineOwner.OnTick() => UpdateState();

    void IVideoPipelineOwner.OnUndecodable(LivePlaybackException failure)
    {
        lock (sync)
        {
            undecodable = failure;
            if (!isDisposed) connectionStop?.CancelAfter(TimeSpan.Zero);
        }
    }

    private async Task RunAsync()
    {
        TimeSpan delay = Shorter(options.ReconnectDelay, options.MaxReconnectDelay);
        while (true)
        {
            Change(LivePlaybackState.Connecting, LastError);
            TimeSpan started = Now();
            bool wasConnected;
            LivePlaybackException failure = await PlayOneAsync().ConfigureAwait(false);
            lock (sync)
            {
                wasConnected = connectionState == LivePlaybackState.Playing;
                failure = undecodable ?? failure;
            }

            if (stop.IsCancellationRequested) return;
            if (undecodable != null || (failure != null && failure.IsLoginRefused) || !options.AutoReconnect)
            {
                // What has come in time is still worth seeing.
                if (undecodable == null) await Wait(clock.GetBuffered(Now())).ConfigureAwait(false);
                if (stop.IsCancellationRequested) return;
                Change(failure == null ? LivePlaybackState.Stopped : LivePlaybackState.Failed, failure);
                owner.OnFinished(this);
                return;
            }

            if (wasConnected && Now() - started >= GoodConnection) delay = Shorter(options.ReconnectDelay, options.MaxReconnectDelay);
            Change(LivePlaybackState.Waiting, failure ?? new LivePlaybackException("The stream has ended."));
            await Wait(delay).ConfigureAwait(false);
            if (stop.IsCancellationRequested) return;
            delay = Shorter(delay * 2, options.MaxReconnectDelay);
            lock (sync) source = LiveSources.Create(address, options);
        }
    }

    /// <summary>Makes one connection and plays it as long as it lasts. Returns why it ended, or null when the stream was over.</summary>
    private async Task<LivePlaybackException> PlayOneAsync()
    {
        using CancellationTokenSource connection = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        lock (sync)
        {
            connectionStop = connection;
            if (undecodable != null) connection.CancelAfter(TimeSpan.Zero);
        }

        try
        {
            description = await source.ConnectAsync(connection.Token).ConfigureAwait(false);
            clock.Begin();
            video.Restart();
            usesSound = PrepareSound();
            lock (sync) connections++;
            Change(LivePlaybackState.Playing, null);
            await source.ReceiveAsync(Take, connection.Token).ConfigureAwait(false);
            return null;
        }
        catch (LivePlaybackException failure)
        {
            return failure;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception failure)
        {
            return new LivePlaybackException("The connection was lost.", failure);
        }
        finally
        {
            ILiveSource finished = source;
            lock (sync)
            {
                connectionStop = null;
                source = null;
                bytesReceived += finished.BytesReceived;
                packetsLost += finished.PacketsLost;
            }

            await finished.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void Take(MediaPacket packet)
    {
        if (!packet.IsVideo && !usesSound)
        {
            packet.Release();
            return;
        }

        packet = packet.Schedule(clock.Received(packet.IsVideo, packet.Time, Now()), description);
        if (packet.IsVideo) video.Add(packet);
        else feed.Add(packet);
        if (!description.HasVideo) Opened();
    }

    /// <summary>Gets a decoder and the sound device ready. A computer without a sound device still shows the pictures.</summary>
    private bool PrepareSound()
    {
        if (!options.PlayAudio || !description.HasAudio) return false;
        IPacketSoundDecoder decoder = null;
        try
        {
            decoder = new OpusPacketCodecFactory().CreateDecoder(OpusPacketCodecFactory.OpusCodecId, description.OpusHeader, null);
            if (decoder == null) throw new NotSupportedException("The stream's sound has no valid Opus header.");
            if (soundOutput == null) OpenSound();
            feed.Begin(decoder);
            lock (sync) soundError = null;
            return true;
        }
        catch (Exception failure)
        {
            decoder?.Dispose();
            string reason = IsWithoutEngine(failure)
                ? "the application does not contain the sound engine, which comes with the CodeBrix.Audio package."
                : failure.Message;
            lock (sync) soundError = new LivePlaybackException("The sound cannot be played: " + reason, failure);
            return false;
        }
    }

    private static bool IsWithoutEngine(Exception failure)
    {
        for (Exception cause = failure; cause != null; cause = cause.InnerException)
        {
            if (cause is DllNotFoundException) return true;
        }

        return false;
    }

    private void OpenSound()
    {
        ISoundOutput output = options.SoundOutputFactory(feed);
        lock (sync)
        {
            if (!isDisposed)
            {
                soundOutput = output;
                return;
            }
        }

        output.Dispose();
    }

    private void Opened()
    {
        lock (sync)
        {
            if (hasOpened) return;
            hasOpened = true;
        }

        owner.OnOpened(this);
    }

    private void Change(LivePlaybackState newState, LivePlaybackException error)
    {
        lock (sync)
        {
            connectionState = newState;
            lastError = error;
        }

        UpdateState();
    }

    /// <summary>Makes one state out of what the connection does, what the buffer does and what the application wants.</summary>
    private void UpdateState()
    {
        TimeSpan now = Now();
        bool isWaiting = clock.IsWaiting(now);
        lock (sync)
        {
            if (isDisposed) return;
            if (!isWaiting) waitingSince = now;
            LivePlaybackState next = connectionState;
            if (next == LivePlaybackState.Playing)
            {
                if (!isShowing) next = LivePlaybackState.Paused;
                else if (isWaiting && (state != LivePlaybackState.Playing || now - waitingSince > NoticeableWait)) next = LivePlaybackState.Buffering;
            }

            if (next == state) return;
            state = next;
        }

        owner.OnStateChanged(this);
    }

    private async Task Wait(TimeSpan duration) =>
        await Task.Delay(duration, time, stop.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

    private TimeSpan Now() => time.GetElapsedTime(0);

    private static TimeSpan Shorter(TimeSpan first, TimeSpan second) => first < second ? first : second;
}
