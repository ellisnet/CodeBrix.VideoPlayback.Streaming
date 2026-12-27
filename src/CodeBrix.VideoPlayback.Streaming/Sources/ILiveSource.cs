using System;
using System.Threading;
using System.Threading.Tasks;

namespace CodeBrix.VideoPlayback.Streaming.Sources;

/// <summary>One connection to a server that sends a live stream. To connect again, a new one is made.</summary>
internal interface ILiveSource : IAsyncDisposable
{
    long BytesReceived { get; }

    long PacketsLost { get; }

    /// <summary>Connects and logs in, and returns once the server has said what it is going to send.</summary>
    /// <exception cref="LivePlaybackException">There is no connection, or no stream that can be played.</exception>
    Task<LiveSourceDescription> ConnectAsync(CancellationToken cancellationToken);

    /// <summary>Hands over every packet in the order it comes, and returns when the server ends the stream.</summary>
    /// <exception cref="LivePlaybackException">The connection was lost, or nothing came for too long.</exception>
    Task ReceiveAsync(Action<MediaPacket> onPacket, CancellationToken cancellationToken);
}
