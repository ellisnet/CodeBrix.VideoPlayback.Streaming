using System;
using CodeBrix.VideoEncoding.Vpx;
using CodeBrix.VideoPlayback.Decoding;

namespace CodeBrix.VideoPlayback.Streaming.Sources;

/// <summary>What a server is going to send.</summary>
internal sealed class LiveSourceDescription
{
    public bool HasVideo { get; init; }

    public VpxCodec VideoCodec { get; init; }

    /// <summary>What the container says about the colours; the codec's own answer fills what it leaves open.</summary>
    public VideoColorInfo Color { get; init; } = VideoColorInfo.Unspecified;

    /// <summary>The nominal time between two pictures, or zero when it is not known.</summary>
    public TimeSpan FrameDuration { get; init; }

    public bool HasAudio => !OpusHeader.IsEmpty;

    /// <summary>The Opus identification header, or empty when there is no sound.</summary>
    public ReadOnlyMemory<byte> OpusHeader { get; init; }
}
