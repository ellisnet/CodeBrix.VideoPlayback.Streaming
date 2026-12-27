using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using CodeBrix.Audio.Opus;
using CodeBrix.Audio.Opus.Codecs;
using CodeBrix.VideoEncoding.Vpx;
using CodeBrix.VideoPlayback.Streaming.Tests.Support;
using CodeBrix.VideoProcessing.Core.Encoding;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoPlayback.Streaming.Tests;

public class LateReportTests
{
    private const int Count = 100;
    private const double Interval = 40;

    [Fact]
    public async Task A_report_that_moves_the_pictures_back_loses_none_of_them()
    {
        //Arrange - only the first picture is a key frame, and the camera needs 400 ms more than the microphone
        const double cameraDelay = 400;
        List<EncodedVideoPacket> pictures = Encode();
        using OpusPacketEncoder sound = new OpusPacketEncoder(1, 48000);
        await using LateReportSender sender = new LateReportSender();
        using Viewer viewer = new Viewer();
        viewer.Session.Open(sender.Url);
        viewer.Session.Play();
        await sender.Playing.WaitAsync(Wait.Limit, TestContext.Current.CancellationToken);

        //Act - the reports come after picture 4, so the next one is at 200 - 400 ms
        TimeSpan begun = Stopwatch.GetElapsedTime(0);
        Stopwatch watch = Stopwatch.StartNew();
        for (int i = 0; i < Count; i++)
        {
            TimeSpan time = TimeSpan.FromMilliseconds(i * Interval);
            SendSound(sender, sound);
            sender.SendPicture(pictures[i].Data.Span, time);
            if (i == 4)
            {
                sender.SendReport(false, time, time);
                sender.SendReport(true, time, time - TimeSpan.FromMilliseconds(cameraDelay));
            }

            TimeSpan wait = TimeSpan.FromMilliseconds((i + 1) * Interval) - watch.Elapsed;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, TestContext.Current.CancellationToken);
        }

        await Wait.Until(() => viewer.Session.GetStatistics().FramesDecoded == Count, "all pictures decoded");

        //Assert - one lost picture would show in all that follow
        viewer.Session.LastError.Should().BeNull();
        List<Viewer.Seen> late = viewer.Pictures.Where(picture => picture.Timestamp > TimeSpan.FromSeconds(1.2)).ToList();
        late.Count.Should().BeGreaterThan(20);
        foreach (Viewer.Seen picture in late)
        {
            double sent = (picture.Timestamp.TotalMilliseconds + cameraDelay) / Interval;
            sent.Should().BeApproximately(Math.Round(sent), 0.2);
            picture.Index.Should().Be((int)Math.Round(sent) % TestPicture.Cycle);
        }

        // They wait for the camera and for the 300 ms of buffer; without the second they would come as unevenly as the network.
        List<double> delays = late.Select(picture => (picture.Shown - begun - picture.Timestamp).TotalMilliseconds).Order().ToList();
        delays[delays.Count / 2].Should().BeInRange(cameraDelay + 200, cameraDelay + 500);
        viewer.Output.Levels.TakeLast(50).Count(level => level.Level > 0.05).Should().BeGreaterThan(20);
    }

    private static void SendSound(LateReportSender sender, OpusPacketEncoder encoder)
    {
        float[] samples = new float[960];
        for (int part = 0; part < 2; part++)
        {
            for (int i = 0; i < samples.Length; i++) samples[i] = 0.5f * (float)Math.Sin(i * Math.Tau * 10 / samples.Length);
            encoder.Encode(samples);
            while (encoder.TryReadPacket(out OpusPacket packet))
                sender.SendSound(packet.Data.Span, TimeSpan.FromSeconds(packet.FirstSample / 48000.0));
        }
    }

    private static List<EncodedVideoPacket> Encode()
    {
        using Vp8Encoder encoder = new Vp8Encoder(TestPicture.Request(160, 96), new Vp8EncoderOptions { Deadline = VpxDeadline.Realtime });
        List<EncodedVideoPacket> packets = new List<EncodedVideoPacket>();
        for (int i = 0; i < Count; i++)
        {
            encoder.Encode(TestPicture.Create(160, 96, i), i == 0);
            while (encoder.TryReadPacket(out EncodedVideoPacket packet)) packets.Add(packet);
        }

        packets.Count.Should().Be(Count);
        return packets;
    }
}
