namespace CodeBrix.VideoPlayback.Streaming.WebM;

/// <summary>The Matroska / WebM element IDs that are read (RFC 9559).</summary>
internal static class WebMIds
{
    public const uint Ebml = 0x1A45DFA3;
    public const uint Segment = 0x18538067;

    public const uint Info = 0x1549A966;
    public const uint TimestampScale = 0x2AD7B1;

    public const uint Tracks = 0x1654AE6B;
    public const uint TrackEntry = 0xAE;
    public const uint TrackNumber = 0xD7;
    public const uint DefaultDuration = 0x23E383;
    public const uint CodecId = 0x86;
    public const uint CodecPrivate = 0x63A2;
    public const uint CodecDelay = 0x56AA;

    public const uint Video = 0xE0;
    public const uint Colour = 0x55B0;
    public const uint MatrixCoefficients = 0x55B1;
    public const uint Range = 0x55B9;
    public const uint TransferCharacteristics = 0x55BA;
    public const uint Primaries = 0x55BB;

    public const uint Cluster = 0x1F43B675;
    public const uint Timestamp = 0xE7;
    public const uint SimpleBlock = 0xA3;
    public const uint BlockGroup = 0xA0;
    public const uint Block = 0xA1;
    public const uint ReferenceBlock = 0xFB;
}
