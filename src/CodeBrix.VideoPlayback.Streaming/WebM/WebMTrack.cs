using System;
using CodeBrix.VideoPlayback.Decoding;

namespace CodeBrix.VideoPlayback.Streaming.WebM;

/// <summary>One track of a WebM stream, as far as it matters for playing it.</summary>
internal sealed class WebMTrack
{
    public long Number { get; private set; }

    public string CodecId { get; private set; } = string.Empty;

    public byte[] CodecPrivate { get; private set; } = [];

    /// <summary>How much earlier than its block's time the sound was captured.</summary>
    public TimeSpan CodecDelay { get; private set; }

    public TimeSpan DefaultDuration { get; private set; }

    public VideoColorInfo Color { get; private set; } = VideoColorInfo.Unspecified;

    public static WebMTrack Read(ReadOnlySpan<byte> content)
    {
        WebMTrack track = new WebMTrack();
        EbmlSpanReader entry = new EbmlSpanReader(content);
        while (entry.Next())
        {
            switch (entry.Id)
            {
                case WebMIds.TrackNumber:
                    track.Number = (long)entry.Unsigned();
                    break;
                case WebMIds.CodecId:
                    track.CodecId = entry.Text();
                    break;
                case WebMIds.CodecPrivate:
                    track.CodecPrivate = entry.Payload.ToArray();
                    break;
                case WebMIds.CodecDelay:
                    track.CodecDelay = ShortTime(entry.Unsigned());
                    break;
                case WebMIds.DefaultDuration:
                    track.DefaultDuration = ShortTime(entry.Unsigned());
                    break;
                case WebMIds.Video:
                    track.Color = ReadVideo(entry.Payload);
                    break;
            }
        }

        return track;
    }

    /// <summary>Nanoseconds that make sense for a delay or a picture; anything else counts as not stated.</summary>
    private static TimeSpan ShortTime(ulong nanoseconds) =>
        nanoseconds > 10_000_000_000 ? TimeSpan.Zero : TimeSpan.FromTicks((long)nanoseconds / TimeSpan.NanosecondsPerTick);

    private static VideoColorInfo ReadVideo(ReadOnlySpan<byte> content)
    {
        EbmlSpanReader video = new EbmlSpanReader(content);
        while (video.Next())
        {
            if (video.Id == WebMIds.Colour) return ReadColour(video.Payload);
        }

        return VideoColorInfo.Unspecified;
    }

    private static VideoColorInfo ReadColour(ReadOnlySpan<byte> content)
    {
        // The numbers in the file and in the enumerations are the same code points, those of ITU-T H.273.
        VideoColorPrimaries primaries = VideoColorPrimaries.Unspecified;
        VideoTransferCharacteristics transfer = VideoTransferCharacteristics.Unspecified;
        VideoMatrixCoefficients matrix = VideoMatrixCoefficients.Unspecified;
        VideoColorRange range = VideoColorRange.Unspecified;
        EbmlSpanReader colour = new EbmlSpanReader(content);
        while (colour.Next())
        {
            if (colour.Payload.Length > 8) continue;
            int value = (int)Math.Min(colour.Unsigned(), 255);
            switch (colour.Id)
            {
                case WebMIds.Primaries when Enum.IsDefined((VideoColorPrimaries)value):
                    primaries = (VideoColorPrimaries)value;
                    break;
                case WebMIds.TransferCharacteristics when Enum.IsDefined((VideoTransferCharacteristics)value):
                    transfer = (VideoTransferCharacteristics)value;
                    break;
                case WebMIds.MatrixCoefficients when Enum.IsDefined((VideoMatrixCoefficients)value):
                    matrix = (VideoMatrixCoefficients)value;
                    break;
                case WebMIds.Range when Enum.IsDefined((VideoColorRange)value):
                    range = (VideoColorRange)value;
                    break;
            }
        }

        return new VideoColorInfo(primaries, transfer, matrix, range, VideoChromaSiting.Unknown);
    }
}
