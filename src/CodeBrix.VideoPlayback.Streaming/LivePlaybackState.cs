namespace CodeBrix.VideoPlayback.Streaming;

/// <summary>What a <see cref="LivePlaybackSession" /> is doing.</summary>
public enum LivePlaybackState
{
    /// <summary>Nothing is open, or the session was stopped, or the stream ended and is not to be opened again.</summary>
    Stopped,

    /// <summary>It is connecting to the server and logging in.</summary>
    Connecting,

    /// <summary>The server sends, and the live buffer is being filled: at the start, or after the network stalled.</summary>
    Buffering,

    /// <summary>The stream is playing.</summary>
    Playing,

    /// <summary>
    /// The stream is coming in, but it is not shown or heard because <see cref="LivePlaybackSession.Pause" /> was called or
    /// <see cref="LivePlaybackSession.Play" /> was not called yet.
    /// </summary>
    Paused,

    /// <summary>
    /// There is no connection, and it will be tried again after a while. <see cref="LivePlaybackSession.LastError" /> says
    /// what went wrong.
    /// </summary>
    Waiting,

    /// <summary>
    /// It has given up: the server refused the login, or connecting again is switched off.
    /// <see cref="LivePlaybackSession.LastError" /> says why.
    /// </summary>
    Failed
}
