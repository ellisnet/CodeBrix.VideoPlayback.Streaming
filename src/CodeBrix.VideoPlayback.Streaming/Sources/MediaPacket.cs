using System;
using System.Buffers;

namespace CodeBrix.VideoPlayback.Streaming.Sources;

/// <summary>One encoded picture or piece of sound on its way from the network to a decoder.</summary>
internal readonly struct MediaPacket
{
    private readonly byte[] rented;

    public MediaPacket(bool isVideo, ReadOnlyMemory<byte> data, TimeSpan time, bool isKeyFrame, bool followsLoss, byte[] rented = null, LiveSourceDescription source = null)
    {
        IsVideo = isVideo;
        Data = data;
        Time = time;
        IsKeyFrame = isKeyFrame;
        FollowsLoss = followsLoss;
        this.rented = rented;
        Source = source;
    }

    public bool IsVideo { get; }

    public ReadOnlyMemory<byte> Data { get; }

    /// <summary>When it was captured. The clock starts anywhere, but sound and pictures share it.</summary>
    public TimeSpan Time { get; }

    public bool IsKeyFrame { get; }

    /// <summary>Whether something of the same track is missing before it.</summary>
    public bool FollowsLoss { get; }

    /// <summary>What the connection it came with sends; null as long as it has not been scheduled.</summary>
    public LiveSourceDescription Source { get; }

    /// <summary>Gives the same packet with its playback time.</summary>
    public MediaPacket Schedule(TimeSpan time, LiveSourceDescription source) =>
        new MediaPacket(IsVideo, Data, time, IsKeyFrame, FollowsLoss, rented, source);

    /// <summary>Gives the memory back. Call it once, when nobody reads <see cref="Data" /> any more.</summary>
    public void Release()
    {
        if (rented != null) ArrayPool<byte>.Shared.Return(rented);
    }
}
