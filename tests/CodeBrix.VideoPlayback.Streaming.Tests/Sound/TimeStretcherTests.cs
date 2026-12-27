using System;
using CodeBrix.VideoPlayback.Streaming.Sound;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoPlayback.Streaming.Tests.Sound;

public class TimeStretcherTests
{
    private const int Frames = 2000;

    [Theory]
    [InlineData(150)]
    [InlineData(440)]
    [InlineData(1000)]
    public void Shorten_takes_out_whole_periods_of_a_tone(double frequency)
    {
        //Arrange
        TimeStretcher stretcher = new TimeStretcher();
        float[] sound = Tone(frequency, Frames);

        //Act
        int period = stretcher.FindPeriod(sound, false);
        stretcher.Shorten(sound, period);

        //Assert
        period.Should().BeInRange(120, TimeStretcher.MaxPeriod);
        (period * frequency / 48000 % 1).Should().Match(rest => rest < 0.02 || rest > 0.98);
        CheckTone(sound.AsSpan(period * 2), frequency);
    }

    [Theory]
    [InlineData(150)]
    [InlineData(440)]
    [InlineData(1000)]
    public void Lengthen_repeats_whole_periods_of_a_tone(double frequency)
    {
        //Arrange
        TimeStretcher stretcher = new TimeStretcher();
        float[] tone = Tone(frequency, Frames);
        int period = stretcher.FindPeriod(tone, false);
        float[] sound = new float[(period + Frames) * 2];
        tone.CopyTo(sound, period * 2);

        //Act
        stretcher.Lengthen(sound, period);

        //Assert
        CheckTone(sound, frequency);
    }

    [Fact]
    public void FindPeriod_leaves_noise_alone_unless_it_has_to()
    {
        //Arrange
        Random random = new Random(1);
        float[] noise = new float[Frames * 2];
        for (int i = 0; i < noise.Length; i++) noise[i] = random.NextSingle() - 0.5f;
        TimeStretcher stretcher = new TimeStretcher();

        //Act / Assert
        stretcher.FindPeriod(noise, false).Should().Be(0);
        stretcher.FindPeriod(noise, true).Should().BeGreaterThan(0);
    }

    [Fact]
    public void FindPeriod_takes_the_most_out_of_silence() =>
        new TimeStretcher().FindPeriod(new float[Frames * 2], false).Should().Be(TimeStretcher.MaxPeriod);

    private static float[] Tone(double frequency, int frames)
    {
        float[] sound = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            sound[2 * i] = 0.5f * (float)Math.Sin(i * Math.Tau * frequency / 48000);
            sound[(2 * i) + 1] = -sound[2 * i] / 2;
        }

        return sound;
    }

    /// <summary>A sine satisfies x[i-1] + x[i+1] = 2 cos(w) x[i] everywhere; a click or a jump of the phase does not.</summary>
    private static void CheckTone(ReadOnlySpan<float> sound, double frequency)
    {
        double factor = 2 * Math.Cos(Math.Tau * frequency / 48000);
        for (int i = 1; i < (sound.Length / 2) - 1; i++)
        {
            double error = sound[2 * (i - 1)] + sound[2 * (i + 1)] - (factor * sound[2 * i]);
            Math.Abs(error).Should().BeLessThan(0.002);
            Math.Abs(sound[(2 * i) + 1] + (sound[2 * i] / 2)).Should().BeLessThan(0.001f);
        }
    }
}
