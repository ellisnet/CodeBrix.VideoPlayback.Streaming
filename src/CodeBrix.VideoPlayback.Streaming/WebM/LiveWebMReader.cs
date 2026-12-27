using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Vpx;
using CodeBrix.VideoPlayback.Decoding;
using CodeBrix.VideoPlayback.Streaming.Sources;

namespace CodeBrix.VideoPlayback.Streaming.WebM;

/// <summary>
/// Reads WebM that is written while it is sent: the segment and its clusters say no size, there is no index and no end.
/// </summary>
/// <remarks>
/// The containing elements are not tracked. Every ID that matters here occurs at one level only, so stepping into a segment
/// or cluster and reading on is all it takes, and an unknown size needs no thought.
/// </remarks>
internal sealed class LiveWebMReader
{
    private const int MaxHeaderSize = 1 << 20;
    private const int MaxBlockSize = 1 << 24;
    private const int MaxElementHeader = 12;

    private readonly Func<Memory<byte>, ValueTask<int>> read;

    private byte[] buffer = new byte[1 << 16];
    private int start;
    private int end;
    private uint elementId;
    private long elementSize;

    private long nanosecondsPerUnit = 1_000_000;
    private long clusterTime;
    private WebMTrack video;
    private WebMTrack audio;

    /// <param name="read">Reads some bytes, at least one, or gives 0 at the end.</param>
    public LiveWebMReader(Func<Memory<byte>, ValueTask<int>> read)
    {
        this.read = read;
    }

    /// <summary>Reads up to the list of tracks.</summary>
    public async Task<LiveSourceDescription> ReadHeaderAsync()
    {
        bool isFirst = true;
        while (true)
        {
            if (!await ReadElementHeaderAsync().ConfigureAwait(false)) throw new EndOfStreamException();
            if (isFirst && elementId != WebMIds.Ebml) throw NotWebM();
            isFirst = false;
            switch (elementId)
            {
                case WebMIds.Segment:
                    break;
                case WebMIds.Info:
                    ReadInfo(await ReadWholeAsync().ConfigureAwait(false));
                    break;
                case WebMIds.Tracks:
                    ReadTracks(await ReadWholeAsync().ConfigureAwait(false));
                    return Describe();
                case WebMIds.Cluster:
                    throw NotWebM();
                default:
                    await SkipAsync().ConfigureAwait(false);
                    break;
            }
        }
    }

    /// <summary>Reads up to the next picture or piece of sound. A packet without data means the end of the stream.</summary>
    public async ValueTask<MediaPacket> ReadPacketAsync()
    {
        while (await ReadElementHeaderAsync().ConfigureAwait(false))
        {
            MediaPacket packet = default;
            switch (elementId)
            {
                case WebMIds.Segment:
                case WebMIds.Cluster:
                    break;
                case WebMIds.Timestamp:
                    clusterTime = ReadNumber(await ReadWholeAsync().ConfigureAwait(false));
                    break;
                case WebMIds.Info:
                    ReadInfo(await ReadWholeAsync().ConfigureAwait(false));
                    break;
                case WebMIds.SimpleBlock:
                    packet = await ReadSimpleBlockAsync().ConfigureAwait(false);
                    break;
                case WebMIds.BlockGroup:
                    packet = ReadBlockGroup(await ReadWholeAsync().ConfigureAwait(false));
                    break;
                case WebMIds.Ebml:
                    // Another stream begins, with tracks of its own. A new connection gets it from its beginning.
                    return default;
                default:
                    await SkipAsync().ConfigureAwait(false);
                    break;
            }

            if (!packet.Data.IsEmpty) return packet;
        }

        return default;
    }

    private static InvalidDataException NotWebM() => new InvalidDataException("The server does not send a live WebM stream.");

    private async ValueTask<bool> ReadElementHeaderAsync()
    {
        int length;
        while (!EbmlSpanReader.TryReadHeader(buffer.AsSpan(start, end - start), out elementId, out elementSize, out length))
        {
            if (await FillAsync(end - start + 1).ConfigureAwait(false)) continue;
            if (start == end) return false;
            throw new EndOfStreamException();
        }

        start += length;
        return true;
    }

    /// <summary>Has at least so many bytes in the buffer. False when the stream ends before.</summary>
    private async ValueTask<bool> FillAsync(int count)
    {
        if (end - start >= count) return true;
        if (buffer.Length - start < Math.Max(count, MaxElementHeader))
        {
            byte[] target = count <= buffer.Length ? buffer : new byte[count];
            buffer.AsSpan(start, end - start).CopyTo(target);
            end -= start;
            start = 0;
            buffer = target;
        }

        while (end - start < count)
        {
            int got = await read(buffer.AsMemory(end)).ConfigureAwait(false);
            if (got == 0) return false;
            end += got;
        }

        return true;
    }

    /// <summary>Gives the whole content of the element. It is valid until the next read.</summary>
    private async ValueTask<ReadOnlyMemory<byte>> ReadWholeAsync()
    {
        int limit = elementId == WebMIds.BlockGroup ? MaxBlockSize : MaxHeaderSize;
        if (elementSize < 0 || elementSize > limit) throw new InvalidDataException("The WebM stream is damaged: an element has an impossible size.");
        int size = (int)elementSize;
        if (!await FillAsync(size).ConfigureAwait(false)) throw new EndOfStreamException();
        ReadOnlyMemory<byte> content = buffer.AsMemory(start, size);
        start += size;
        return content;
    }

    private async ValueTask SkipAsync()
    {
        if (elementSize < 0) throw new InvalidDataException("The WebM stream is damaged: an element has no size.");
        long left = elementSize;
        while (left > 0)
        {
            if (start == end && !await FillAsync(1).ConfigureAwait(false)) throw new EndOfStreamException();
            int step = (int)Math.Min(left, end - start);
            start += step;
            left -= step;
        }
    }

    private async ValueTask<MediaPacket> ReadSimpleBlockAsync()
    {
        if (elementSize < 4 || elementSize > MaxBlockSize) throw new InvalidDataException("The WebM stream is damaged: a block has an impossible size.");
        int size = (int)elementSize;
        if (!await FillAsync(Math.Min(size, MaxElementHeader)).ConfigureAwait(false)) throw new EndOfStreamException();
        BlockHead head = BlockHead.Read(buffer.AsSpan(start, Math.Min(size, end - start)));
        WebMTrack track = Find(head.TrackNumber);
        if (track == null)
        {
            await SkipAsync().ConfigureAwait(false);
            return default;
        }

        head.CheckLacing();
        start += head.Length;
        int length = size - head.Length;
        byte[] data = ArrayPool<byte>.Shared.Rent(Math.Max(length, 1));
        try
        {
            // A large picture goes straight to its place, not through the buffer.
            int done = Math.Min(length, end - start);
            buffer.AsSpan(start, done).CopyTo(data);
            start += done;
            while (done < length)
            {
                int got = await read(data.AsMemory(done, length - done)).ConfigureAwait(false);
                if (got == 0) throw new EndOfStreamException();
                done += got;
            }
        }
        catch (Exception)
        {
            ArrayPool<byte>.Shared.Return(data);
            throw;
        }

        return new MediaPacket(track == video, data.AsMemory(0, length), TimeOf(head, track), (head.Flags & 0x80) != 0, false, data);
    }

    private MediaPacket ReadBlockGroup(ReadOnlyMemory<byte> content)
    {
        ReadOnlySpan<byte> block = default;
        bool isKeyFrame = true;
        EbmlSpanReader group = new EbmlSpanReader(content.Span);
        while (group.Next())
        {
            if (group.Id == WebMIds.Block) block = group.Payload;
            else if (group.Id == WebMIds.ReferenceBlock) isKeyFrame = false;
        }

        if (block.Length < 4) return default;
        BlockHead head = BlockHead.Read(block);
        WebMTrack track = Find(head.TrackNumber);
        if (track == null) return default;
        head.CheckLacing();
        ReadOnlySpan<byte> payload = block.Slice(head.Length);
        byte[] data = ArrayPool<byte>.Shared.Rent(Math.Max(payload.Length, 1));
        payload.CopyTo(data);
        return new MediaPacket(track == video, data.AsMemory(0, payload.Length), TimeOf(head, track), isKeyFrame, false, data);
    }

    private WebMTrack Find(long number) => video?.Number == number ? video : audio?.Number == number ? audio : null;

    private TimeSpan TimeOf(in BlockHead head, WebMTrack track) =>
        TimeSpan.FromTicks((long)((Int128)(clusterTime + head.RelativeTime) * nanosecondsPerUnit / TimeSpan.NanosecondsPerTick)) - track.CodecDelay;

    private static long ReadNumber(ReadOnlyMemory<byte> content)
    {
        ulong value = 0;
        foreach (byte b in content.Span) value = (value << 8) | b;

        // Far more than any stream lasts, and small enough to calculate with.
        if (content.Length > 8 || value > 1UL << 48) throw new InvalidDataException("The WebM stream is damaged: a time is impossible.");
        return (long)value;
    }

    private void ReadInfo(ReadOnlyMemory<byte> content)
    {
        EbmlSpanReader info = new EbmlSpanReader(content.Span);
        while (info.Next())
        {
            if (info.Id != WebMIds.TimestampScale) continue;
            ulong scale = info.Unsigned();
            if (scale == 0 || scale > 1_000_000_000) throw new InvalidDataException("The WebM stream is damaged: its unit of time is impossible.");
            nanosecondsPerUnit = (long)scale;
        }
    }

    private void ReadTracks(ReadOnlyMemory<byte> content)
    {
        string otherVideo = null;
        EbmlSpanReader tracks = new EbmlSpanReader(content.Span);
        while (tracks.Next())
        {
            if (tracks.Id != WebMIds.TrackEntry) continue;
            WebMTrack track = WebMTrack.Read(tracks.Payload);
            if (track.CodecId is "V_VP8" or "V_VP9") video ??= track;
            else if (track.CodecId == "A_OPUS") audio ??= track;
            else if (track.CodecId.StartsWith("V_", StringComparison.Ordinal)) otherVideo = track.CodecId;
        }

        if (video == null && otherVideo != null)
            throw new InvalidDataException("The stream's video is neither VP8 nor VP9, so it cannot be played.");
        if (video == null && audio == null) throw new InvalidDataException("The stream has neither VP8 or VP9 video nor Opus sound.");
    }

    private LiveSourceDescription Describe() => new LiveSourceDescription
    {
        HasVideo = video != null,
        VideoCodec = video?.CodecId == "V_VP9" ? VpxCodec.Vp9 : VpxCodec.Vp8,
        Color = video == null ? VideoColorInfo.Unspecified : video.Color,
        FrameDuration = video == null ? TimeSpan.Zero : video.DefaultDuration,
        OpusHeader = audio == null ? default(ReadOnlyMemory<byte>) : audio.CodecPrivate
    };

    /// <summary>What stands before the data in a block.</summary>
    private readonly struct BlockHead
    {
        private BlockHead(long trackNumber, short relativeTime, byte flags, int length)
        {
            TrackNumber = trackNumber;
            RelativeTime = relativeTime;
            Flags = flags;
            Length = length;
        }

        public long TrackNumber { get; }

        public short RelativeTime { get; }

        public byte Flags { get; }

        public int Length { get; }

        public static BlockHead Read(ReadOnlySpan<byte> block)
        {
            if (!EbmlSpanReader.TryReadNumber(block, out long number, out int length) || block.Length < length + 3)
                throw new InvalidDataException("The WebM stream is damaged: a block is too short.");
            return new BlockHead(number, BinaryPrimitives.ReadInt16BigEndian(block.Slice(length)), block[length + 2], length + 3);
        }

        /// <summary>Several packets in one block save a few bytes and cost time, so live streams do not have them.</summary>
        public void CheckLacing()
        {
            if ((Flags & 0x06) != 0) throw new InvalidDataException("The WebM stream packs several packets into one block, which is not supported.");
        }
    }
}
