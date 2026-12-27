using System;
using System.Buffers.Binary;
using System.Threading;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core;
using CodeBrix.VideoEncoding.Vpx;

namespace CodeBrix.VideoPlayback.Streaming.Sources;

/// <summary>Gets a stream over RTSP or RTSPS.</summary>
internal sealed class RtspLiveSource : ILiveSource
{
    private const string TokenUserName = "token";

    private readonly RtspReceiver receiver;

    public RtspLiveSource(LiveAddress address, LivePlaybackOptions options)
    {
        receiver = new RtspReceiver(address.Original, new RtspReceiverOptions
        {
            UserName = options.BearerToken == null ? options.UserName : TokenUserName,
            Password = options.BearerToken ?? options.Password,
            UseUdp = options.UseUdp,
            ConnectTimeout = options.ConnectTimeout,
            ReceiveTimeout = options.ReceiveTimeout,
            ServerCertificateCheck = options.ServerCertificateCheck,
            ServerCertificateFingerprint = options.ServerCertificateFingerprint
        });
    }

    public long BytesReceived => receiver.BytesReceived;

    public long PacketsLost => receiver.PacketsLost;

    public async Task<LiveSourceDescription> ConnectAsync(CancellationToken cancellationToken)
    {
        try
        {
            LiveMediaDescription media = await receiver.ConnectAsync(cancellationToken).ConfigureAwait(false);
            return new LiveSourceDescription
            {
                HasVideo = media.HasVideo,
                VideoCodec = VpxCodec.Vp8,
                FrameDuration = media.FrameRate.IsSpecified ? TimeSpan.FromSeconds(1 / media.FrameRate.FramesPerSecond) : TimeSpan.Zero,
                OpusHeader = media.HasAudio ? OpusHeader(media.AudioChannels) : default
            };
        }
        catch (RtspConnectionException failure)
        {
            throw new LivePlaybackException(failure.StatusCode, failure.Message, failure);
        }
    }

    public async Task ReceiveAsync(Action<MediaPacket> onPacket, CancellationToken cancellationToken)
    {
        try
        {
            await receiver.ReceiveAsync(
                packet => onPacket(new MediaPacket(packet.IsVideo, packet.Data, packet.Time, packet.IsKeyFrame, packet.FollowsLoss)),
                cancellationToken).ConfigureAwait(false);
        }
        catch (RtspConnectionException failure)
        {
            throw new LivePlaybackException(failure.StatusCode, failure.Message, failure);
        }
    }

    public ValueTask DisposeAsync() => receiver.DisposeAsync();

    /// <summary>
    /// RTP carries no identification header, so the decoder gets one made from what RTSP does tell. The pre-skip stays
    /// zero: the receiver's times allow for it already.
    /// </summary>
    private static byte[] OpusHeader(int channels)
    {
        byte[] header = new byte[19];
        "OpusHead"u8.CopyTo(header);
        header[8] = 1;
        header[9] = (byte)channels;
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), 48000);
        return header;
    }
}
