using System;
using System.Collections.Generic;
using System.Linq;
using CodeBrix.Audio.Opus;
using CodeBrix.Audio.Opus.Codecs;
using CodeBrix.VideoPlayback.Streaming.Sound;
using CodeBrix.VideoPlayback.Streaming.Sources;
using CodeBrix.VideoPlayback.Streaming.Tests.Support;
using CodeBrix.VideoPlayback.Streaming.Timing;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoPlayback.Streaming.Tests.Sound;

/// <summary>Real Opus sound, but made-up time: the sound device takes 10 ms whenever the test says so.</summary>
public class SoundFeedTests
{
    [Fact]
    public void The_sound_comes_at_its_moment()
    {
        //Arrange - 200 ms of silence, then a tone
        using Rig rig = new Rig(frame => frame < 9600 ? 0 : Tone(frame, 440));

        //Act
        rig.Run(2000);

        //Assert - the buffer time is 300 ms
        double begins = rig.Output.FindIndex(sample => Math.Abs(sample) > 0.05) / 48.0;
        begins.Should().BeApproximately(500, 12);
        rig.Feed.EndOfStream.Should().BeFalse();
    }

    [Fact]
    public void A_steady_stream_is_handed_over_whole()
    {
        //Arrange
        using Rig rig = new Rig(frame => Tone(frame, 440));

        //Act
        rig.Run(5000);

        //Assert
        CheckTone(rig, 600, 5000, 440);
        rig.Clock.Stalls.Should().Be(0);
    }

    [Fact]
    public void Catching_up_keeps_the_pitch()
    {
        //Arrange - 600 ms of standstill leave playback that much behind
        using Rig rig = new Rig(frame => Tone(frame, 440)) { StuckFrom = 2000, StuckTo = 2900 };

        //Act
        rig.Run(4000);
        double delayBefore = rig.Clock.GetDelay(rig.Time.Now).TotalMilliseconds;
        int from = rig.Output.Count;
        rig.Run(6000);
        double delayAfter = rig.Clock.GetDelay(rig.Time.Now).TotalMilliseconds;

        //Assert
        (delayBefore - delayAfter).Should().BeInRange(150, 320);
        CheckTone(rig, from / 48.0, 10_000, 440);
    }

    [Fact]
    public void Lost_packets_are_covered_and_the_rest_stays_in_its_place()
    {
        //Arrange
        using Rig rig = new Rig(frame => Tone(frame, 440)) { IsLost = index => index is 60 or 90 or 91 };

        //Act
        rig.Run(3000);

        //Assert - concealment goes on with the tone, a little softer
        double[] levels = Levels(rig.Output).Skip(60).ToArray();
        levels.Min().Should().BeGreaterThan(0.1);
        rig.Clock.Stalls.Should().Be(0);
        rig.Clock.GetDelay(rig.Time.Now).TotalMilliseconds.Should().BeApproximately(300, 15);
    }

    [Fact]
    public void A_standstill_fades_out_and_in_without_a_click()
    {
        //Arrange
        using Rig rig = new Rig(frame => Tone(frame, 200)) { StuckFrom = 2000, StuckTo = 3000 };

        //Act
        rig.Run(5000);

        //Assert
        Levels(rig.Output).Skip(100).Min().Should().BeLessThan(0.001);
        float steepest = 0;
        for (int i = 1; i < rig.Output.Count; i++) steepest = Math.Max(steepest, Math.Abs(rig.Output[i] - rig.Output[i - 1]));

        // The tone itself has 0.0131 at its steepest point.
        steepest.Should().BeLessThan(0.03f);
    }

    [Fact]
    public void IsSilent_keeps_the_sound_in_step()
    {
        //Arrange
        using Rig rig = new Rig(frame => Tone(frame, 440));
        rig.Run(1000);

        //Act
        rig.Feed.IsSilent = true;
        rig.Run(1000);
        double silence = Levels(rig.Output).Last();
        rig.Feed.IsSilent = false;
        rig.Run(1000);

        //Assert
        silence.Should().Be(0);
        Levels(rig.Output).Last().Should().BeApproximately(0.5 / Math.Sqrt(2), 0.03);
        rig.Clock.GetDelay(rig.Time.Now).TotalMilliseconds.Should().BeApproximately(300, 15);
    }

    [Fact]
    public void Sound_that_is_moved_back_is_soon_heard_again()
    {
        //Arrange
        using Rig rig = new Rig(frame => Tone(frame, 440)) { MovedFrom = 1000, MovedBy = -500 };

        //Act
        rig.Run(4000);

        //Assert
        CheckTone(rig, 2000, 4000, 440);
        rig.Clock.GetDelay(rig.Time.Now).TotalMilliseconds.Should().BeApproximately(300, 15);
    }

    [Fact]
    public void The_device_thread_allocates_nothing_but_what_the_decoder_does()
    {
        //Arrange
        using Rig rig = new Rig(frame => Tone(frame, 440));
        rig.Run(1000);

        //Act
        rig.CallsWithoutAllocation = 0;
        rig.Run(1000);

        //Assert - a packet lasts 20 ms, so every other call decodes one, and the Opus decoder does allocate
        rig.CallsWithoutAllocation.Should().Be(50);
    }

    private static float Tone(long frame, double frequency) => 0.5f * (float)Math.Sin(frame * Math.Tau * frequency / 48000);

    private static IEnumerable<double> Levels(List<float> samples) =>
        samples.Chunk(480).Select(block => Math.Sqrt(block.Sum(sample => sample * sample) / block.Length));

    /// <summary>Counts how often the wave goes up through zero, which is what makes the pitch, and looks for gaps.</summary>
    private static void CheckTone(Rig rig, double from, double to, double frequency)
    {
        List<float> part = rig.Output.Skip((int)(from * 48)).Take((int)((to - from) * 48)).ToList();
        int periods = 0;
        for (int i = 1; i < part.Count; i++) periods += part[i - 1] < 0 && part[i] >= 0 ? 1 : 0;
        (periods * 48000.0 / part.Count).Should().BeApproximately(frequency, frequency * 0.005);
        Levels(part).SkipLast(1).Min().Should().BeGreaterThan(0.3);
    }

    /// <summary>A sender, a network and a sound device with one clock that a test moves.</summary>
    private sealed class Rig : IDisposable
    {
        private readonly Func<long, float> signal;
        private readonly OpusPacketEncoder encoder = new OpusPacketEncoder(1, 48000);
        private readonly Queue<(double Time, MediaPacket Packet)> network = new Queue<(double Time, MediaPacket Packet)>();
        private double sent;
        private double now;
        private int index;

        public Rig(Func<long, float> signal)
        {
            this.signal = signal;
            Clock = new LiveClock(TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(2));
            Feed = new SoundFeed(Clock, Time);
            Feed.Begin(new OpusPacketCodecFactory().CreateDecoder("opus", encoder.IdentificationHeader, null));
        }

        public ManualTime Time { get; } = new ManualTime();

        public LiveClock Clock { get; }

        public SoundFeed Feed { get; }

        /// <summary>The left channel of everything that was handed to the device.</summary>
        public List<float> Output { get; } = new List<float>();

        public int CallsWithoutAllocation { get; set; }

        public Func<int, bool> IsLost { get; init; } = _ => false;

        public double StuckFrom { get; init; } = double.MaxValue;

        public double StuckTo { get; init; }

        /// <summary>From this moment on the packets' times are different by <see cref="MovedBy" />.</summary>
        public double MovedFrom { get; init; } = double.MaxValue;

        public double MovedBy { get; init; }

        public void Run(double milliseconds)
        {
            float[] samples = new float[Feed.MaxSamplesPerPacket];
            for (double end = now + milliseconds; now < end;)
            {
                Deliver();
                long before = GC.GetAllocatedBytesForCurrentThread();
                int count = Feed.DecodePacket(default, samples);
                if (GC.GetAllocatedBytesForCurrentThread() == before) CallsWithoutAllocation++;
                count.Should().Be(samples.Length);
                for (int i = 0; i < count; i += 2) Output.Add(samples[i]);
                Time.Advance(10);
                now += 10;
            }
        }

        public void Dispose()
        {
            Feed.Dispose();
            encoder.Dispose();
        }

        /// <summary>Brings what should have come by now.</summary>
        private void Deliver()
        {
            float[] samples = new float[960];
            for (; sent <= now; sent += 20)
            {
                for (int i = 0; i < samples.Length; i++) samples[i] = signal((long)(sent * 48) + i);
                encoder.Encode(samples);
                while (encoder.TryReadPacket(out OpusPacket packet))
                {
                    TimeSpan time = TimeSpan.FromSeconds((packet.FirstSample - encoder.PreSkip) / 48000.0);
                    if (sent >= MovedFrom) time += TimeSpan.FromMilliseconds(MovedBy);
                    network.Enqueue((sent, new MediaPacket(false, packet.Data, time, false, false)));
                }
            }

            while (network.TryPeek(out (double Time, MediaPacket Packet) next))
            {
                if (now >= StuckFrom && now < StuckTo) break;
                network.Dequeue();
                if (IsLost(index++)) continue;
                Feed.Add(next.Packet.Schedule(Clock.Received(false, next.Packet.Time, Time.Now), null));
            }
        }
    }
}
