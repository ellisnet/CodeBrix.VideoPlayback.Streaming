using System;
using System.Collections.Generic;
using CodeBrix.VideoPlayback.Streaming.Sources;

namespace CodeBrix.VideoPlayback.Streaming.Video;

/// <summary>
/// Encoded pictures on their way to the decoder. What cannot be decoded, or is no longer worth it, is taken out here, always
/// up to a key frame, because a decoder can go on nowhere else.
/// </summary>
/// <remarks>Not safe for several threads by itself: its owner locks.</remarks>
internal sealed class VideoPacketQueue
{
    /// <summary>A decoder that is slower than the stream must not fill the memory.</summary>
    private const long MaxBytes = 64L << 20;

    private readonly Queue<MediaPacket> packets = new Queue<MediaPacket>();

    private long bytes;
    private bool needsKeyFrame = true;

    /// <summary>The pictures that were thrown away.</summary>
    public long Dropped { get; private set; }

    /// <summary>Adds a picture, unless it needs one that is missing.</summary>
    public void Add(in MediaPacket packet)
    {
        if (packet.FollowsLoss || bytes + packet.Data.Length > MaxBytes) needsKeyFrame = true;
        if (needsKeyFrame && !packet.IsKeyFrame)
        {
            Throw(packet);
            return;
        }

        if (bytes + packet.Data.Length > MaxBytes) Clear();
        needsKeyFrame = false;
        packets.Enqueue(packet);
        bytes += packet.Data.Length;
    }

    /// <summary>A new connection starts at a key frame.</summary>
    public void Restart() => needsKeyFrame = true;

    /// <summary>The decoder cannot go on without a key frame, so everything before the next one goes.</summary>
    public void SkipToKeyFrame()
    {
        while (packets.TryPeek(out MediaPacket packet))
        {
            if (packet.IsKeyFrame) return;
            Throw(Take());
        }

        needsKeyFrame = true;
    }

    /// <summary>Gives the next picture. When a later key frame is overdue already, everything before that one is skipped.</summary>
    /// <param name="position">What should be visible now.</param>
    /// <param name="packet">The picture; its receiver releases it.</param>
    /// <returns>False when there is none.</returns>
    public bool TryTake(TimeSpan position, out MediaPacket packet)
    {
        if (packets.TryPeek(out packet) && packet.Time < position)
        {
            int index = 0;
            int skip = 0;
            foreach (MediaPacket candidate in packets)
            {
                if (candidate.Time > position) break;
                if (candidate.IsKeyFrame) skip = index;
                index++;
            }

            while (skip-- > 0) Throw(Take());
        }

        if (packets.Count == 0) return false;
        packet = Take();
        return true;
    }

    public void Clear()
    {
        while (packets.Count > 0) Throw(Take());
    }

    private MediaPacket Take()
    {
        MediaPacket packet = packets.Dequeue();
        bytes -= packet.Data.Length;
        return packet;
    }

    private void Throw(in MediaPacket packet)
    {
        Dropped++;
        packet.Release();
    }
}
