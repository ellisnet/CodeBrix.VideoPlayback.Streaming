using System;
using System.Linq;
using CodeBrix.Audio.Opus;
using CodeBrix.Audio.Opus.Codecs;
using CodeBrix.Audio.Wave;
using CodeBrix.VideoPlayback.Streaming.Sound;
using CodeBrix.VideoPlayback.Streaming.Sources;
using CodeBrix.VideoPlayback.Streaming.Tests.Support;
using CodeBrix.VideoPlayback.Streaming.Timing;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoPlayback.Streaming.Tests.Sound;

public class PacketSoundOutputTests
{
    [Fact]
    public void It_plays_the_feed_through_the_shared_output()
    {
        //Arrange
        SharedAudioOutput.Shutdown();
        SilentEngine engine = new SilentEngine();
        SharedAudioOutput.UseEngineFactory(() => engine);
        ManualTime time = new ManualTime();
        LiveClock clock = new LiveClock(TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(1));
        using SoundFeed feed = new SoundFeed(clock, time);
        using OpusPacketEncoder encoder = new OpusPacketEncoder(1, 48000);
        feed.Begin(new OpusPacketCodecFactory().CreateDecoder("opus", encoder.IdentificationHeader, null));
        float[] tone = new float[960];
        for (int i = 0; i < tone.Length; i++) tone[i] = 0.5f * MathF.Sin(i * MathF.Tau * 1000 / 48000);
        try
        {
            //Act
            double[] levels = new double[50];
            float[] rendered = new float[960 * 2];
            using (new PacketSoundOutput(feed))
            {
                for (int i = 0; i < levels.Length; i++)
                {
                    encoder.Encode(tone);
                    while (encoder.TryReadPacket(out OpusPacket packet))
                    {
                        TimeSpan captured = TimeSpan.FromSeconds(packet.FirstSample / 48000.0);
                        feed.Add(new MediaPacket(false, packet.Data, captured, false, false).Schedule(clock.Received(false, captured, time.Now), null));
                    }

                    engine.Device.Render(rendered);
                    levels[i] = Math.Sqrt(rendered.Average(sample => (double)sample * sample));
                    time.Advance(20);
                }
            }

            engine.Device.Render(rendered);

            //Assert - the player and the mixer each put their sound in the middle, which halves the level for every sound alike
            engine.Device.Format.SampleRate.Should().Be(SoundFeed.Rate);
            levels.Take(4).Max().Should().Be(0);
            foreach (double level in levels.Skip(10)) level.Should().BeApproximately(0.25 / Math.Sqrt(2), 0.01);
            rendered.Max().Should().Be(0);
        }
        finally
        {
            SharedAudioOutput.Shutdown();
        }
    }
}
