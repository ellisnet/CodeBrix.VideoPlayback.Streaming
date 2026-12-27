using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Vpx;
using CodeBrix.VideoPlayback.Decoding;
using CodeBrix.VideoPlayback.Frames;
using CodeBrix.VideoPlayback.Presentation;
using CodeBrix.VideoPlayback.Streaming.Sources;
using CodeBrix.VideoPlayback.Streaming.Tests.Support;
using CodeBrix.VideoPlayback.Streaming.Timing;
using CodeBrix.VideoPlayback.Streaming.Video;
using CodeBrix.VideoProcessing.Core.Encoding;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoPlayback.Streaming.Tests.Video;

public class VideoPipelineTests
{
    [Fact]
    public async Task After_a_loss_no_picture_is_shown_until_the_next_key_frame()
    {
        //Arrange
        using Rig rig = new Rig();
        List<EncodedVideoPacket> packets = Encode(20, keyInterval: 10);

        //Act - picture 4 is lost
        for (int i = 0; i < packets.Count; i++)
        {
            if (i != 4) rig.Add(packets[i], i, followsLoss: i == 5);
        }

        await rig.ShowsAsync(19);

        //Assert
        rig.Shown.Should().Equal(0, 1, 2, 3, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19);
        rig.Pipeline.GetCounts(out long received, out long decoded, out long presented, out long dropped);
        received.Should().Be(19);
        decoded.Should().Be(14);
        presented.Should().Be(14);
        dropped.Should().Be(5);
    }

    [Fact]
    public async Task A_damaged_picture_is_skipped_up_to_the_next_key_frame()
    {
        //Arrange
        using Rig rig = new Rig();
        List<EncodedVideoPacket> packets = Encode(20, keyInterval: 10);

        //Act - the key frame 10 consists of nonsense
        for (int i = 0; i < packets.Count; i++) rig.Add(i == 10 ? new EncodedVideoPacket(new byte[30], TimeSpan.Zero, i, true) : packets[i], i, false);
        List<EncodedVideoPacket> more = Encode(3, keyInterval: 10);
        for (int i = 0; i < more.Count; i++) rig.Add(more[i], 20 + i, false);
        await rig.ShowsAsync(22);

        //Assert
        rig.Shown.Should().Equal(0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 20, 21, 22);
        rig.Failure.Should().BeNull();
    }

    [Fact]
    public async Task Pictures_that_are_moved_back_are_all_decoded()
    {
        //Arrange - one key frame only: without any one of the pictures the later ones would be wrong
        using Rig rig = new Rig();
        List<EncodedVideoPacket> packets = Encode(40, keyInterval: 100);

        //Act - from picture 5 on every time is 400 ms earlier, so below zero at first
        for (int i = 0; i < packets.Count; i++) rig.Add(packets[i], i, false, moved: i < 5 ? 0 : -10);
        await rig.ShowsAsync(29);

        //Assert
        rig.Failure.Should().BeNull();
        rig.Pipeline.GetCounts(out _, out long decoded, out _, out _);
        decoded.Should().Be(40);
        rig.Shown.Should().EndWith(new[] { 26, 27, 28, 29 });
    }

    [Fact]
    public async Task Frames_carry_the_colours_of_the_codec()
    {
        //Arrange
        using Rig rig = new Rig();

        //Act
        rig.Add(Encode(1, 10)[0], 0, false);
        await rig.ShowsAsync(0);

        //Assert - VP8 has only this one, whatever the size
        rig.Info.Color.Matrix.Should().Be(VideoMatrixCoefficients.Smpte170M);
        rig.Info.Color.Range.Should().Be(VideoColorRange.Limited);
    }

    [Fact]
    public async Task All_memory_goes_back_to_the_pool()
    {
        //Arrange
        PinnedFrameBufferPool pool = new PinnedFrameBufferPool();
        using (Rig rig = new Rig(pool))
        {
            List<EncodedVideoPacket> packets = Encode(20, keyInterval: 10);
            for (int i = 0; i < packets.Count; i++) rig.Add(packets[i], i, false);
            await rig.ShowsAsync(10);
        }

        //Assert
        VideoFrameBufferPoolStatistics statistics = pool.GetStatistics();
        statistics.Returns.Should().Be(statistics.Rents);
        statistics.Allocations.Should().BeLessThanOrEqualTo(8);
    }

    private static List<EncodedVideoPacket> Encode(int count, int keyInterval)
    {
        using Vp8Encoder encoder = new Vp8Encoder(TestPicture.Request(160, 96), new Vp8EncoderOptions { Deadline = VpxDeadline.Realtime });
        List<EncodedVideoPacket> packets = new List<EncodedVideoPacket>();
        for (int i = 0; i < count; i++)
        {
            encoder.Encode(TestPicture.Create(160, 96, i), i % keyInterval == 0);
            while (encoder.TryReadPacket(out EncodedVideoPacket packet)) packets.Add(packet);
        }

        packets.Count.Should().Be(count);
        return packets;
    }

    /// <summary>A pipeline whose pictures are 40 ms apart and all arrive at once.</summary>
    private sealed class Rig : IVideoPipelineOwner, IDisposable
    {
        private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(40);

        private readonly LiveClock clock = new LiveClock(TimeSpan.FromMilliseconds(1500), TimeSpan.FromSeconds(60));
        private readonly VideoFramePresenter presenter = new VideoFramePresenter();
        private readonly LiveSourceDescription source = new LiveSourceDescription { HasVideo = true, VideoCodec = VpxCodec.Vp8 };
        private readonly List<int> shown = new List<int>();
        private readonly TimeSpan started = TimeProvider.System.GetElapsedTime(0);

        public Rig(PinnedFrameBufferPool pool = null)
        {
            Pipeline = new VideoPipeline(new LivePlaybackOptions(), clock, TimeProvider.System, presenter, pool ?? new PinnedFrameBufferPool(), this) { IsShowing = true };
            Pipeline.Start();
        }

        public VideoPipeline Pipeline { get; }

        public VideoStreamInfo Info { get; private set; }

        public LivePlaybackException Failure { get; private set; }

        public List<int> Shown
        {
            get
            {
                lock (shown) return shown.ToList();
            }
        }

        public void Add(EncodedVideoPacket packet, int index, bool followsLoss, int moved = 0)
        {
            // Told as if each had come at its moment, so the live point is where it would be.
            TimeSpan time = clock.Received(true, Interval * (index + moved), started + (Interval * index));
            Pipeline.Add(new MediaPacket(true, packet.Data, Interval * (index + moved), packet.IsKeyFrame, followsLoss).Schedule(time, source));
        }

        public Task ShowsAsync(int index) => Wait.Until(() => Shown.LastOrDefault(-1) >= index, $"picture {index}; seen {string.Join(' ', Shown)}");

        public void OnStreamInfo(VideoStreamInfo info) => Info = info;

        public void OnPresented(VideoFrame frame)
        {
            lock (shown) shown.Add((int)Math.Round(frame.Timestamp / Interval));
        }

        public void OnTick()
        {
        }

        public void OnUndecodable(LivePlaybackException failure) => Failure = failure;

        public void Dispose()
        {
            Pipeline.Dispose();
            presenter.Dispose();
        }
    }
}
