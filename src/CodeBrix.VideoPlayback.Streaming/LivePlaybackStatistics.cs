using System;

namespace CodeBrix.VideoPlayback.Streaming;

/// <summary>
/// How a live stream is getting on: a snapshot from <see cref="LivePlaybackSession.GetStatistics" />. The counts begin when
/// the address is opened and continue when the session connects again.
/// </summary>
public sealed class LivePlaybackStatistics
{
    internal LivePlaybackStatistics()
    {
    }

    /// <summary>How much of the stream has been received and waits to be played.</summary>
    public TimeSpan BufferedTime { get; internal init; }

    /// <summary>
    /// How long after its arrival at this computer the stream is played now. The time from the camera to this computer
    /// comes on top; the protocols do not tell it.
    /// </summary>
    public TimeSpan Delay { get; internal init; }

    /// <summary>
    /// The delay playback is steering for: <see cref="LivePlaybackOptions.BufferTime" />, or somewhat more for a while after
    /// the network has stalled.
    /// </summary>
    public TimeSpan TargetDelay { get; internal init; }

    /// <summary>The bytes received.</summary>
    public long BytesReceived { get; internal init; }

    /// <summary>The network packets lost. Only RTSP over UDP can lose any.</summary>
    public long PacketsLost { get; internal init; }

    /// <summary>The pictures received.</summary>
    public long FramesReceived { get; internal init; }

    /// <summary>The pictures decoded.</summary>
    public long FramesDecoded { get; internal init; }

    /// <summary>The pictures handed to the presenter.</summary>
    public long FramesPresented { get; internal init; }

    /// <summary>
    /// The pictures received but never handed to the presenter: too late, faulty, or skipped until the next key frame.
    /// Pictures that came during a pause do not count.
    /// </summary>
    public long FramesDropped { get; internal init; }

    /// <summary>How often playback had to stand still because nothing came.</summary>
    public long Stalls { get; internal init; }

    /// <summary>How often a connection was made after the first one.</summary>
    public long Reconnects { get; internal init; }
}
