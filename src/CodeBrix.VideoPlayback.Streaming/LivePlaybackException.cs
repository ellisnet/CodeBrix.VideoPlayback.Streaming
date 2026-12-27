using System;

namespace CodeBrix.VideoPlayback.Streaming;

/// <summary>
/// Why a live stream cannot be played, in words fit for a user. The message never contains a password, a token, or what
/// followed a question mark in the address.
/// </summary>
public sealed class LivePlaybackException : Exception
{
    internal LivePlaybackException(string message, Exception innerException = null)
        : base(message, innerException)
    {
    }

    internal LivePlaybackException(int statusCode, string message, Exception innerException = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
    }

    /// <summary>
    /// The HTTP or RTSP status code with which the server refused, for example 401 or 404; 0 when it was something else.
    /// </summary>
    public int StatusCode { get; }

    /// <summary>True when the server refused the login (401 or 403). The session does not try again by itself then.</summary>
    public bool IsLoginRefused => StatusCode is 401 or 403;
}
