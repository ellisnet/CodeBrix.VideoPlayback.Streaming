using System;
using CodeBrix.VideoPlayback.Decoding;
using CodeBrix.VideoPlayback.Frames;
using CodeBrix.VideoPlayback.Playback;
using CodeBrix.VideoPlayback.Presentation;
using CodeBrix.VideoPlayback.Streaming.Sources;

namespace CodeBrix.VideoPlayback.Streaming;

/// <summary>
/// Plays a live stream from an <c>http://</c>, <c>https://</c>, <c>rtsp://</c> or <c>rtsps://</c> address: VP8 or VP9 video
/// and Opus sound.
/// </summary>
/// <remarks>
/// <para>
/// It is used like the playback session for files: open an address, attach a presenter to <see cref="Presenter" />, call
/// <see cref="Play" />. What a live stream does not have, such as a duration or seeking, is missing here; what only a live
/// stream has is added: it connects in the background, keeps a small buffer, and connects again by itself.
/// </para>
/// <para>
/// Opening never waits for the network. A server that cannot be reached is therefore not an exception from
/// <see cref="Open" />, but a <see cref="State" /> with a <see cref="LastError" />.
/// </para>
/// <para>
/// All members can be used from any thread. Events come on background threads, never under a lock; an exception from a
/// handler is ignored. A handler that touches a user interface has to go to the interface's thread first.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// LivePlaybackSession session = new LivePlaybackSession();
/// view.Attach(session.Presenter);
/// session.Open("https://server.example.com/live");
/// session.Play();
/// </code>
/// </example>
public sealed class LivePlaybackSession : IDisposable, ILivePlayerOwner
{
    private readonly object sync = new object();
    private readonly LivePlaybackOptions options;
    private readonly PinnedFrameBufferPool pool = new PinnedFrameBufferPool();
    private readonly VideoFramePresenter presenter = new VideoFramePresenter();
    private readonly TimeProvider time = TimeProvider.System;

    private LiveAddress address;
    private LivePlayer player;
    private VideoStreamInfo streamInfo = VideoStreamInfo.Unknown;
    private LivePlaybackStatistics lastStatistics = new LivePlaybackStatistics();
    private float volume = 1;
    private bool isMuted;
    private bool isDisposed;

    /// <summary>Creates a session with the default options.</summary>
    public LivePlaybackSession()
        : this(null)
    {
    }

    /// <summary>Creates a session.</summary>
    /// <param name="options">How to log in, buffer and connect again, or null for the defaults. The session takes a copy.</param>
    /// <exception cref="ArgumentException">An option cannot be used; the message says why.</exception>
    public LivePlaybackSession(LivePlaybackOptions options)
    {
        this.options = (options ?? new LivePlaybackOptions()).CheckedCopy();
    }

    /// <summary><see cref="State" /> has changed.</summary>
    public event EventHandler StateChanged;

    /// <summary>
    /// The stream has begun to come in after <see cref="Open" />. For a stream with video, <see cref="VideoStreamInfo" /> is
    /// known now. It is not raised again when the session connects again.
    /// </summary>
    public event EventHandler MediaOpened;

    /// <summary>
    /// <see cref="VideoStreamInfo" /> has changed: at the first picture, and whenever the pictures get another size or
    /// colour description, for example because the sender was started again with other settings.
    /// </summary>
    public event EventHandler VideoStreamInfoChanged;

    /// <summary>A picture has been handed to <see cref="Presenter" />.</summary>
    public event EventHandler<VideoFrameReadyEventArgs> FrameReady;

    /// <summary>The stream has ended, and connecting again is switched off.</summary>
    public event EventHandler PlaybackEnded;

    /// <summary>
    /// The session has given up; <see cref="State" /> is <see cref="LivePlaybackState.Failed" />. Trouble that it tries to
    /// overcome by itself does not come here, but as <see cref="LivePlaybackState.Waiting" />.
    /// </summary>
    public event EventHandler<MediaFailedEventArgs> MediaFailed;

    /// <summary>What the session is doing now.</summary>
    public LivePlaybackState State
    {
        get
        {
            LivePlayer current = Current;
            return current == null ? LivePlaybackState.Stopped : current.State;
        }
    }

    /// <summary>
    /// Why the last attempt to connect failed or the last connection ended; null once a connection has been made.
    /// </summary>
    public LivePlaybackException LastError => Current?.LastError;

    /// <summary>
    /// Why the sound of this stream cannot be played although the pictures can, for example because there is no sound
    /// device; null when all is well.
    /// </summary>
    public LivePlaybackException SoundError => Current?.SoundError;

    /// <summary>
    /// The address that is open, without a user name, a password and what followed a question mark: safe to show. Null when
    /// nothing is open.
    /// </summary>
    public string Address
    {
        get
        {
            lock (sync) return address?.SafeUrl;
        }
    }

    /// <summary>
    /// Where the pictures appear. Attach a presenter for the user interface to it, or take them out yourself. It stays the
    /// same as long as the session lives; the session disposes it.
    /// </summary>
    public VideoFramePresenter Presenter => presenter;

    /// <summary>The pool that the memory of the pictures comes from.</summary>
    public IVideoFrameBufferPool BufferPool => pool;

    /// <summary>
    /// The size and colours of the pictures; <see cref="VideoStreamInfo.IsKnown" /> is false before the first one. Do not
    /// change it.
    /// </summary>
    public VideoStreamInfo VideoStreamInfo
    {
        get
        {
            lock (sync) return streamInfo;
        }
    }

    /// <summary>True from <see cref="Open" /> to <see cref="Close" />, with or without a connection.</summary>
    public bool IsOpen
    {
        get
        {
            lock (sync) return address != null;
        }
    }

    /// <summary>True when the stream is being seen and heard now.</summary>
    public bool IsPlaying => State == LivePlaybackState.Playing;

    /// <summary>
    /// How long the stream has been followed, up to the moment that is being shown. It begins at zero with the first
    /// picture or sound and goes on across reconnects.
    /// </summary>
    public TimeSpan Position
    {
        get
        {
            LivePlayer current = Current;
            return current == null ? TimeSpan.Zero : current.Position;
        }
    }

    /// <summary>The volume of the sound, 0 to 1. Default 1. Values outside are brought into the range.</summary>
    public float Volume
    {
        get
        {
            lock (sync) return volume;
        }
        set
        {
            lock (sync)
            {
                volume = float.IsNaN(value) ? 0 : Math.Clamp(value, 0, 1);
                ApplyVolume();
            }
        }
    }

    /// <summary>Whether the sound is switched off. <see cref="Volume" /> keeps its value.</summary>
    public bool IsMuted
    {
        get
        {
            lock (sync) return isMuted;
        }
        set
        {
            lock (sync)
            {
                isMuted = value;
                ApplyVolume();
            }
        }
    }

    private LivePlayer Current
    {
        get
        {
            lock (sync) return player;
        }
    }

    /// <summary>
    /// Opens a live stream. It connects in the background and shows the first picture; <see cref="Play" /> makes it run.
    /// Whatever was open before is closed.
    /// </summary>
    /// <param name="address">
    /// For example <c>https://server.example.com/live</c> or <c>rtsp://server.example.com:8554/webcam</c>. A user name and
    /// password may be part of it, as may a token after a question mark.
    /// </param>
    /// <exception cref="ArgumentException">The address cannot be used, or not with these options; the message says why.</exception>
    /// <exception cref="ObjectDisposedException">The session has been disposed.</exception>
    public void Open(string address)
    {
        LiveAddress parsed = LiveAddress.Parse(address);
        LivePlayer next = new LivePlayer(parsed, options, presenter, pool, time, this);
        Close();
        LivePlayer overtaken;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(isDisposed, this);
            this.address = parsed;
            streamInfo = VideoStreamInfo.Unknown;

            // Another thread may have opened something else since Close.
            overtaken = player;
            player = next;
            ApplyVolume();
            next.Start();
        }

        overtaken?.Dispose();
        Raise(StateChanged);
    }

    /// <summary>
    /// Shows and plays the stream. After <see cref="Pause" /> it goes on at the live point; what was missed is gone. After
    /// <see cref="Stop" />, after the end of the stream and after a failure it connects again to the same address.
    /// </summary>
    /// <exception cref="InvalidOperationException">Nothing is open.</exception>
    /// <exception cref="ObjectDisposedException">The session has been disposed.</exception>
    public void Play()
    {
        LivePlayer finished = null;
        LivePlayer current;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(isDisposed, this);
            if (address == null) throw new InvalidOperationException("Open an address first.");
            current = player;
            if (current == null || current.State is LivePlaybackState.Stopped or LivePlaybackState.Failed)
            {
                finished = current;
                current = new LivePlayer(address, options, presenter, pool, time, this);
                player = current;
                ApplyVolume();
                current.Start();
            }
        }

        finished?.Dispose();
        current.IsShowing = true;
        if (finished != null) Raise(StateChanged);
    }

    /// <summary>
    /// Holds the picture and silences the sound. The connection stays and the stream is followed in the background, so that
    /// <see cref="Play" /> continues at once. To save the network traffic too, use <see cref="Stop" />.
    /// </summary>
    public void Pause()
    {
        LivePlayer current = Current;
        if (current != null) current.IsShowing = false;
    }

    /// <summary>Ends the connection. The last picture stays, and <see cref="Play" /> connects again.</summary>
    public void Stop()
    {
        LivePlayer current;
        lock (sync)
        {
            current = player;
            player = null;
        }

        if (current == null) return;
        LivePlaybackStatistics statistics = current.GetStatistics();
        current.Dispose();
        lock (sync) lastStatistics = statistics;
        Raise(StateChanged);
    }

    /// <summary>Ends the connection, takes the picture away and forgets the address.</summary>
    public void Close()
    {
        Stop();
        lock (sync)
        {
            address = null;
            streamInfo = VideoStreamInfo.Unknown;
            lastStatistics = new LivePlaybackStatistics();
        }

        presenter.Clear();
    }

    /// <summary>
    /// Takes a snapshot of how the stream is getting on. After <see cref="Stop" /> it is the state at the end.
    /// </summary>
    /// <returns>The numbers since the connection was asked for with <see cref="Open" /> or <see cref="Play" />.</returns>
    public LivePlaybackStatistics GetStatistics()
    {
        lock (sync) return player == null ? lastStatistics : player.GetStatistics();
    }

    /// <summary>Closes the session and frees the pictures' memory.</summary>
    public void Dispose()
    {
        lock (sync)
        {
            if (isDisposed) return;
            isDisposed = true;
        }

        Close();
        presenter.Dispose();
        pool.Dispose();
    }

    void ILivePlayerOwner.OnStateChanged(LivePlayer sender)
    {
        if (sender == Current) Raise(StateChanged);
    }

    void ILivePlayerOwner.OnOpened(LivePlayer sender)
    {
        if (sender == Current) Raise(MediaOpened);
    }

    void ILivePlayerOwner.OnStreamInfo(LivePlayer sender, VideoStreamInfo info)
    {
        lock (sync)
        {
            if (sender != player) return;
            streamInfo = info;
        }

        Raise(VideoStreamInfoChanged);
    }

    void ILivePlayerOwner.OnPresented(LivePlayer sender, VideoFrame frame)
    {
        EventHandler<VideoFrameReadyEventArgs> handlers = FrameReady;
        if (handlers != null && sender == Current) Raise(handlers, new VideoFrameReadyEventArgs(frame.Timestamp, frame.FrameNumber));
    }

    void ILivePlayerOwner.OnFinished(LivePlayer sender)
    {
        if (sender != Current) return;
        if (sender.State == LivePlaybackState.Failed) Raise(MediaFailed, new MediaFailedEventArgs(sender.LastError));
        else Raise(PlaybackEnded);
    }

    private void ApplyVolume()
    {
        if (player != null) player.Volume = isMuted ? 0 : volume;
    }

    private void Raise(EventHandler handlers)
    {
        if (handlers == null) return;
        foreach (EventHandler handler in Delegate.EnumerateInvocationList(handlers))
        {
            try
            {
                handler(this, EventArgs.Empty);
            }
            catch (Exception)
            {
                // The application's problem must not end the stream.
            }
        }
    }

    private void Raise<T>(EventHandler<T> handlers, T arguments)
    {
        if (handlers == null) return;
        foreach (EventHandler<T> handler in Delegate.EnumerateInvocationList(handlers))
        {
            try
            {
                handler(this, arguments);
            }
            catch (Exception)
            {
                // The application's problem must not end the stream.
            }
        }
    }
}
