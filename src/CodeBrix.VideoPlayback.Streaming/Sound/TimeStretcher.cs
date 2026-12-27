using System;
using System.Numerics;

namespace CodeBrix.VideoPlayback.Streaming.Sound;

/// <summary>
/// Makes a little sound shorter or longer without changing its pitch, by taking out or repeating one period of the wave
/// where two periods look most alike. The change is hidden in a crossfade.
/// </summary>
internal sealed class TimeStretcher
{
    /// <summary>The longest piece taken out or repeated, in frames: 15 ms, one period of a very deep voice.</summary>
    public const int MaxPeriod = 720;

    /// <summary>How many frames must be in hand for one change.</summary>
    public const int Needed = MaxPeriod + Overlap;

    private const int MinPeriod = 120;
    private const int Overlap = 240;
    private const float GoodMatch = 0.6f;
    private const float Inaudible = 1e-5f * Overlap;

    private readonly float[] mono = new float[Needed];
    private readonly float[] saved = new float[Overlap * 2];

    /// <summary>Finds the best period in stereo sound.</summary>
    /// <param name="sound">At least <see cref="Needed" /> interleaved stereo frames.</param>
    /// <param name="acceptAny">Whether to be content with a poor match, because there was no good one for too long.</param>
    /// <returns>The period in frames, or 0 when nothing is similar enough.</returns>
    public int FindPeriod(ReadOnlySpan<float> sound, bool acceptAny)
    {
        for (int i = 0; i < Needed; i++) mono[i] = sound[2 * i] + sound[(2 * i) + 1];
        ReadOnlySpan<float> start = mono.AsSpan(0, Overlap);
        float startEnergy = Dot(start, start);
        float energy = 0;
        for (int i = MinPeriod; i < MinPeriod + Overlap; i++) energy += mono[i] * mono[i];
        if (startEnergy < Inaudible && energy < Inaudible) return MaxPeriod;

        int best = 0;
        float bestMatch = acceptAny ? -1 : GoodMatch;
        for (int period = MinPeriod; period <= MaxPeriod; period++)
        {
            float match = Dot(start, mono.AsSpan(period, Overlap)) / MathF.Sqrt((startEnergy * energy) + 1e-9f);
            if (match > bestMatch)
            {
                bestMatch = match;
                best = period;
            }

            if (period == MaxPeriod) break;
            energy += (mono[period + Overlap] * mono[period + Overlap]) - (mono[period] * mono[period]);
            if (energy < 0) energy = 0;
        }

        return best;
    }

    /// <summary>Prepares taking out one period: afterwards the sound goes on at that many frames behind the start.</summary>
    public void Shorten(Span<float> sound, int period)
    {
        sound.Slice(0, Overlap * 2).CopyTo(saved);
        Span<float> target = sound.Slice(period * 2, Overlap * 2);
        for (int i = 0; i < Overlap; i++)
        {
            float weight = (i + 0.5f) / Overlap;
            target[2 * i] = (saved[2 * i] * (1 - weight)) + (target[2 * i] * weight);
            target[(2 * i) + 1] = (saved[(2 * i) + 1] * (1 - weight)) + (target[(2 * i) + 1] * weight);
        }
    }

    /// <summary>Repeats one period.</summary>
    /// <param name="sound">First room for one period, then the sound. Afterwards all of it is sound.</param>
    /// <param name="period">The period in frames.</param>
    public void Lengthen(Span<float> sound, int period)
    {
        Span<float> old = sound.Slice(period * 2);
        old.Slice(period * 2, Overlap * 2).CopyTo(saved);
        old.Slice(0, period * 2).CopyTo(sound);
        for (int i = 0; i < Overlap; i++)
        {
            float weight = (i + 0.5f) / Overlap;
            old[2 * i] = (saved[2 * i] * (1 - weight)) + (old[2 * i] * weight);
            old[(2 * i) + 1] = (saved[(2 * i) + 1] * (1 - weight)) + (old[(2 * i) + 1] * weight);
        }
    }

    private static float Dot(ReadOnlySpan<float> first, ReadOnlySpan<float> second)
    {
        Vector<float> sum = Vector<float>.Zero;
        int i = 0;
        for (; i <= first.Length - Vector<float>.Count; i += Vector<float>.Count)
            sum += new Vector<float>(first.Slice(i)) * new Vector<float>(second.Slice(i));
        float result = Vector.Sum(sum);
        for (; i < first.Length; i++) result += first[i] * second[i];
        return result;
    }
}
