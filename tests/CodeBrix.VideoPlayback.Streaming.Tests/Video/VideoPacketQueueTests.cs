using System;
using System.Collections.Generic;
using CodeBrix.VideoPlayback.Streaming.Sources;
using CodeBrix.VideoPlayback.Streaming.Video;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoPlayback.Streaming.Tests.Video;

public class VideoPacketQueueTests
{
    [Fact]
    public void A_stream_begins_at_a_key_frame()
    {
        //Arrange
        VideoPacketQueue queue = new VideoPacketQueue();

        //Act
        Add(queue, "p1 p2 K3 p4");

        //Assert
        TakeAll(queue, 0).Should().Equal(3, 4);
        queue.Dropped.Should().Be(2);
    }

    [Fact]
    public void After_a_loss_everything_waits_for_the_next_key_frame()
    {
        //Arrange
        VideoPacketQueue queue = new VideoPacketQueue();

        //Act
        Add(queue, "K1 p2 x3 p4 p5 K6 p7");

        //Assert
        TakeAll(queue, 0).Should().Equal(1, 2, 6, 7);
        queue.Dropped.Should().Be(3);
    }

    [Fact]
    public void A_lost_piece_before_a_key_frame_does_no_harm()
    {
        //Arrange
        VideoPacketQueue queue = new VideoPacketQueue();

        //Act
        Add(queue, "K1 p2 X3 p4");

        //Assert
        TakeAll(queue, 0).Should().Equal(1, 2, 3, 4);
    }

    [Fact]
    public void A_late_decoder_goes_on_at_the_last_key_frame_that_is_due()
    {
        //Arrange
        VideoPacketQueue queue = new VideoPacketQueue();
        Add(queue, "K1 p2 K3 p4 K5 p6 K7 p8");

        //Act
        List<int> taken = TakeAll(queue, 6);

        //Assert
        taken.Should().Equal(5, 6, 7, 8);
        queue.Dropped.Should().Be(4);
    }

    [Fact]
    public void SkipToKeyFrame_waits_when_there_is_none()
    {
        //Arrange
        VideoPacketQueue queue = new VideoPacketQueue();
        Add(queue, "K1 p2 p3");
        queue.TryTake(TimeSpan.Zero, out _);

        //Act
        queue.SkipToKeyFrame();
        Add(queue, "p4 K5 p6");

        //Assert
        TakeAll(queue, 0).Should().Equal(5, 6);
    }

    [Fact]
    public void The_queue_does_not_grow_without_limit()
    {
        //Arrange
        VideoPacketQueue queue = new VideoPacketQueue();
        byte[] large = new byte[10 << 20];

        //Act
        for (int i = 0; i < 20; i++) queue.Add(new MediaPacket(true, large, TimeSpan.FromSeconds(i), i % 10 == 0, false));

        //Assert
        queue.Dropped.Should().BeGreaterThan(10);
    }

    /// <summary>K is a key frame, p another picture; X and x follow a loss.</summary>
    private static void Add(VideoPacketQueue queue, string packets)
    {
        foreach (string packet in packets.Split(' '))
        {
            queue.Add(new MediaPacket(
                true, new byte[10], TimeSpan.FromSeconds(int.Parse(packet.AsSpan(1))), packet[0] is 'K' or 'X', packet[0] is 'X' or 'x'));
        }
    }

    private static List<int> TakeAll(VideoPacketQueue queue, int position)
    {
        List<int> times = new List<int>();
        while (queue.TryTake(TimeSpan.FromSeconds(position), out MediaPacket packet)) times.Add((int)packet.Time.TotalSeconds);
        return times;
    }
}
