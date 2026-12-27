using System;
using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace CodeBrix.VideoPlayback.Streaming.Tests.Support;

/// <summary>
/// An RTSP server for one viewer that does what the family's own never does: it sends packets first, and only later the
/// reports that tell how sound and pictures belong together.
/// </summary>
internal sealed class LateReportSender : IAsyncDisposable
{
    private const uint VideoSource = 0x1111;
    private const uint AudioSource = 0x2222;

    private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
    private readonly TaskCompletionSource playing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object sync = new object();
    private readonly Task answering;

    private TcpClient client;
    private Stream connection;
    private ushort videoSequence;
    private ushort audioSequence;

    public LateReportSender()
    {
        listener.Start();
        answering = Task.Run(AnswerAsync);
    }

    public string Url => $"rtsp://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/live";

    /// <summary>Ends when the viewer has asked for the packets.</summary>
    public Task Playing => playing.Task;

    public void SendPicture(ReadOnlySpan<byte> data, TimeSpan time)
    {
        byte[] payload = new byte[data.Length + 1];
        payload[0] = 0x10;
        data.CopyTo(payload.AsSpan(1));
        SendPacket(0, 96, true, videoSequence++, VideoTime(time), VideoSource, payload);
    }

    public void SendSound(ReadOnlySpan<byte> data, TimeSpan time) =>
        SendPacket(2, 111, false, audioSequence++, AudioTime(time), AudioSource, data);

    /// <summary>Says when, on the sender's clock, something of a track was captured.</summary>
    public void SendReport(bool isVideo, TimeSpan time, TimeSpan captured)
    {
        byte[] report = new byte[28];
        report[0] = 0x80;
        report[1] = 200;
        report[3] = 6;
        BinaryPrimitives.WriteUInt32BigEndian(report.AsSpan(4), isVideo ? VideoSource : AudioSource);
        double seconds = 3_900_000_000 + captured.TotalSeconds;
        BinaryPrimitives.WriteUInt32BigEndian(report.AsSpan(8), (uint)seconds);
        BinaryPrimitives.WriteUInt32BigEndian(report.AsSpan(12), (uint)((seconds - Math.Floor(seconds)) * uint.MaxValue));
        BinaryPrimitives.WriteUInt32BigEndian(report.AsSpan(16), isVideo ? VideoTime(time) : AudioTime(time));
        Send(isVideo ? 1 : 3, report);
    }

    public async ValueTask DisposeAsync()
    {
        listener.Stop();
        client?.Dispose();
        await answering.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private static uint VideoTime(TimeSpan time) => 1_000_000 + (uint)Math.Round(time.TotalSeconds * 90_000);

    private static uint AudioTime(TimeSpan time) => 7_000_000 + (uint)Math.Round(time.TotalSeconds * 48_000);

    private void SendPacket(int channel, byte type, bool marker, ushort sequence, uint timestamp, uint source, ReadOnlySpan<byte> payload)
    {
        byte[] packet = new byte[12 + payload.Length];
        packet[0] = 0x80;
        packet[1] = (byte)(type | (marker ? 0x80 : 0));
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), sequence);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4), timestamp);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8), source);
        payload.CopyTo(packet.AsSpan(12));
        Send(channel, packet);
    }

    private void Send(int channel, byte[] packet)
    {
        byte[] frame = new byte[4 + packet.Length];
        frame[0] = (byte)'$';
        frame[1] = (byte)channel;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(2), (ushort)packet.Length);
        packet.CopyTo(frame, 4);
        lock (sync) connection.Write(frame);
    }

    private async Task AnswerAsync()
    {
        client = await listener.AcceptTcpClientAsync();
        connection = client.GetStream();
        BufferedStream input = new BufferedStream(connection);
        int tracks = 0;
        while (true)
        {
            int first = input.ReadByte();
            if (first < 0) return;
            if (first == '$')
            {
                // The viewer's own reports are of no interest.
                byte[] head = new byte[3];
                input.ReadExactly(head);
                input.ReadExactly(new byte[BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(1))]);
                continue;
            }

            StringBuilder text = new StringBuilder().Append((char)first);
            while (!text.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal)) text.Append((char)input.ReadByte());
            string request = text.ToString();
            string number = Array.Find(request.Split("\r\n"), line => line.StartsWith("CSeq:", StringComparison.OrdinalIgnoreCase));
            string method = request.Substring(0, request.IndexOf(' '));
            string more = method switch
            {
                "OPTIONS" => "Public: OPTIONS, DESCRIBE, SETUP, PLAY, TEARDOWN\r\n\r\n",
                "DESCRIBE" => $"Content-Type: application/sdp\r\nContent-Length: {Description.Length}\r\n\r\n{Description}",
                "SETUP" => $"Session: 1\r\nTransport: RTP/AVP/TCP;unicast;interleaved={2 * tracks}-{(2 * tracks++) + 1}\r\n\r\n",
                _ => "Session: 1\r\n\r\n"
            };
            lock (sync) connection.Write(Encoding.ASCII.GetBytes($"RTSP/1.0 200 OK\r\n{number}\r\n{more}"));
            if (method == "PLAY") playing.TrySetResult();
        }
    }

    private const string Description =
        "v=0\r\no=- 1 1 IN IP4 127.0.0.1\r\ns=test\r\nc=IN IP4 0.0.0.0\r\nt=0 0\r\n" +
        "m=video 0 RTP/AVP 96\r\na=rtpmap:96 VP8/90000\r\na=control:0\r\n" +
        "m=audio 0 RTP/AVP 111\r\na=rtpmap:111 opus/48000/2\r\na=control:1\r\n";
}
