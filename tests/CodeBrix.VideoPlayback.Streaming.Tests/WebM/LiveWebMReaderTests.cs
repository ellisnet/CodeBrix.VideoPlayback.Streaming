using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core;
using CodeBrix.VideoEncoding.Vpx;
using CodeBrix.VideoPlayback.Decoding;
using CodeBrix.VideoPlayback.Streaming.Sources;
using CodeBrix.VideoPlayback.Streaming.WebM;
using CodeBrix.VideoProcessing.Core.Encoding;
using SilverAssertions;
using Xunit;
using CoreColorMatrix = CodeBrix.VideoProcessing.Core.Media.VideoColorMatrix;
using CoreColorRange = CodeBrix.VideoProcessing.Core.Media.VideoColorRange;
using VideoCodecIds = CodeBrix.VideoProcessing.Core.Encoding.VideoCodecIds;

namespace CodeBrix.VideoPlayback.Streaming.Tests.WebM;

public class LiveWebMReaderTests
{
    private const uint Ebml = 0x1A45DFA3;

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(100_000)]
    public async Task ReadPacketAsync_gives_back_what_a_live_stream_wrote(int step)
    {
        //Arrange
        using MemoryStream file = new MemoryStream();
        LiveStream stream = new LiveStream(new LiveStreamOptions
        {
            VideoCodecId = VideoCodecIds.Vp9,
            Width = 320,
            Height = 180,
            OpusHeader = OpusHead(312),
            ColorMatrix = CoreColorMatrix.Bt709,
            ColorRange = CoreColorRange.Full
        });
        Task writing = stream.WriteWebMAsync(file, TestContext.Current.CancellationToken);
        List<byte[]> pictures = Enumerable.Range(0, 30).Select(i => Bytes(i, i == 0 ? 200_000 : 300 + i)).ToList();
        for (int i = 0; i < pictures.Count; i++)
        {
            TimeSpan time = TimeSpan.FromSeconds(5 + (i / 25.0));
            stream.WriteVideo(new EncodedVideoPacket(pictures[i], TimeSpan.Zero, i, i % 20 == 0), time);
            stream.WriteAudio(new byte[] { 31 << 3, (byte)i }, time);
            stream.WriteAudio(new byte[] { 31 << 3, (byte)(100 + i) }, time + TimeSpan.FromMilliseconds(20));
        }

        stream.Complete();
        await writing;
        LiveWebMReader reader = Reader(file.ToArray(), step);

        //Act
        LiveSourceDescription description = await reader.ReadHeaderAsync();
        List<MediaPacket> packets = await AllAsync(reader);

        //Assert
        description.VideoCodec.Should().Be(VpxCodec.Vp9);
        description.HasAudio.Should().BeTrue();
        description.Color.Matrix.Should().Be(VideoMatrixCoefficients.Bt709);
        description.Color.Range.Should().Be(CodeBrix.VideoPlayback.Decoding.VideoColorRange.Full);
        List<MediaPacket> video = packets.Where(packet => packet.IsVideo).ToList();
        List<MediaPacket> audio = packets.Where(packet => !packet.IsVideo).ToList();
        video.Select(packet => Convert.ToHexString(packet.Data.Span)).Should().Equal(pictures.Select(Convert.ToHexString));
        video.Select(packet => packet.IsKeyFrame).Should().Equal(Enumerable.Range(0, 30).Select(i => i % 20 == 0));
        audio.Count.Should().Be(60);

        // A packet begins with what the encoder looked ahead, 6.5 ms here, so it is due that much earlier than its picture.
        for (int i = 0; i < 30; i++) (audio[2 * i].Time - video[i].Time).TotalMilliseconds.Should().BeInRange(-7.6, -5.4);
        (video[29].Time - video[0].Time).TotalMilliseconds.Should().BeApproximately(1160, 1);
    }

    [Fact]
    public async Task ReadPacketAsync_reads_block_groups_and_steps_over_the_unknown()
    {
        //Arrange
        byte[] file = Join(
            Header("V_VP8"),
            [0x1F, 0x43, 0xB6, 0x75, 0xFF],
            Element(0xE7, [0x10]),
            Element(0xEC, new byte[100_000]),
            Element(0xA0, Join(Element(0xA1, [0x81, 0, 5, 0, 1, 2, 3]))),
            Element(0xA0, Join(Element(0xA1, [0x81, 0, 45, 0, 4]), Element(0xFB, [0xD8]))),
            Element(0xA3, [0x89, 0, 0, 0x80, 9, 9]));
        LiveWebMReader reader = Reader(file, 1000);

        //Act
        await reader.ReadHeaderAsync();
        List<MediaPacket> packets = await AllAsync(reader);

        //Assert
        packets.Select(packet => packet.IsKeyFrame).Should().Equal(true, false);
        packets.Select(packet => packet.Time.TotalMilliseconds).Should().Equal(21, 61);
        packets[0].Data.ToArray().Should().Equal(1, 2, 3);
    }

    [Fact]
    public async Task ReadPacketAsync_ends_when_another_stream_begins()
    {
        //Arrange
        LiveWebMReader reader = Reader(Join(Header("V_VP8"), Header("V_VP9")), 1000);

        //Act
        await reader.ReadHeaderAsync();
        MediaPacket packet = await reader.ReadPacketAsync();

        //Assert
        packet.Data.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public async Task ReadHeaderAsync_refuses_other_video()
    {
        //Arrange
        LiveWebMReader reader = Reader(Header("V_MPEG4/ISO/AVC"), 1000);

        //Act
        InvalidDataException failure = await Assert.ThrowsAsync<InvalidDataException>(reader.ReadHeaderAsync);

        //Assert
        failure.Message.Should().Contain("neither VP8 nor VP9");
    }

    [Fact]
    public async Task Damaged_streams_are_refused()
    {
        //Arrange
        byte[] head = Header("V_VP8");
        byte[][] damaged =
        [
            "<html>"u8.ToArray(),
            [0, 0, 0, 0],
            Join(head, [0xA3, 0x08, 0xFF, 0xFF, 0xFF, 0xFF]),
            Join(head, [0xA3, 0x82, 0x81, 0]),
            Join(head, Element(0xA3, [0x81, 0, 0, 0x86, 1, 2])),
            Join(head, Element(0xE7, [1, 2, 3, 4, 5, 6, 7, 8, 9])),
            Join(head, [0xEC, 0xFF]),
            Join(head, Element(0xA0, [0xA1, 0x90])),
            Join(head, Element(0xA3, [0x81, 0, 0, 0x80, 1, 2]).SkipLast(1).ToArray())
        ];

        //Act / Assert
        foreach (byte[] file in damaged)
        {
            LiveWebMReader reader = Reader(file, 1000);
            Exception failure = await Record.ExceptionAsync(async () =>
            {
                await reader.ReadHeaderAsync();
                await AllAsync(reader);
            });
            (failure is InvalidDataException or EndOfStreamException).Should().BeTrue($"{Convert.ToHexString(file)} gave {failure}");
        }
    }

    [Fact]
    public async Task Random_damage_never_causes_another_exception()
    {
        //Arrange
        Random random = new Random(1);
        byte[] whole = Join(Header("V_VP8"), [0x1F, 0x43, 0xB6, 0x75, 0xFF], Element(0xE7, [1]), Element(0xA3, [0x81, 0, 0, 0x80, 1, 2, 3, 4]), Element(0xA3, [0x81, 0, 9, 0, 1]));

        //Act / Assert
        for (int run = 0; run < 5000; run++)
        {
            byte[] file = whole.ToArray();
            for (int i = 0; i < 3; i++) file[random.Next(file.Length)] = (byte)random.Next(256);
            LiveWebMReader reader = Reader(file, 50);
            Exception failure = await Record.ExceptionAsync(async () =>
            {
                await reader.ReadHeaderAsync();
                await AllAsync(reader);
            });
            (failure is null or InvalidDataException or EndOfStreamException).Should().BeTrue($"{Convert.ToHexString(file)} gave {failure}");
        }
    }

    private static async Task<List<MediaPacket>> AllAsync(LiveWebMReader reader)
    {
        List<MediaPacket> packets = new List<MediaPacket>();
        while (true)
        {
            MediaPacket packet = await reader.ReadPacketAsync();
            if (packet.Data.IsEmpty) return packets;
            packets.Add(packet);
        }
    }

    private static LiveWebMReader Reader(byte[] file, int step)
    {
        int position = 0;
        return new LiveWebMReader(buffer =>
        {
            int count = Math.Min(Math.Min(step, buffer.Length), file.Length - position);
            file.AsMemory(position, count).CopyTo(buffer);
            position += count;
            return ValueTask.FromResult(count);
        });
    }

    private static byte[] Header(string codec) => Join(
        Element(Ebml, Element(0x4282, "webm"u8.ToArray())),
        [0x18, 0x53, 0x80, 0x67, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF],
        Element(0x1549A966, Element(0x2AD7B1, [0x0F, 0x42, 0x40])),
        Element(0x1654AE6B, Element(0xAE, Join(Element(0xD7, [1]), Element(0x86, Encoding.ASCII.GetBytes(codec))))));

    private static byte[] Element(uint id, byte[] content)
    {
        List<byte> bytes = new List<byte>();
        for (int shift = 24; shift >= 0; shift -= 8)
        {
            if (id >> shift != 0) bytes.Add((byte)(id >> shift));
        }

        bytes.AddRange([(byte)(0x10 | (content.Length >> 24)), (byte)(content.Length >> 16), (byte)(content.Length >> 8), (byte)content.Length]);
        bytes.AddRange(content);
        return bytes.ToArray();
    }

    private static byte[] Join(params byte[][] parts) => parts.SelectMany(part => part).ToArray();

    private static byte[] Bytes(int seed, int length) => Enumerable.Range(0, length).Select(i => (byte)(seed + (i * 7))).ToArray();

    private static byte[] OpusHead(int preSkip)
    {
        byte[] head = new byte[19];
        "OpusHead"u8.CopyTo(head);
        head[8] = 1;
        head[9] = 1;
        head[10] = (byte)preSkip;
        head[11] = (byte)(preSkip >> 8);
        head[12] = 0x80;
        head[13] = 0xBB;
        return head;
    }
}
