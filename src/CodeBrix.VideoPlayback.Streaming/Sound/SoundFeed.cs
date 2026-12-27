using System;
using System.Collections.Generic;
using System.IO;
using CodeBrix.Audio.Engine.Enums;
using CodeBrix.Audio.Engine.Interfaces;
using CodeBrix.Audio.Playback;
using CodeBrix.VideoPlayback.Streaming.Sources;
using CodeBrix.VideoPlayback.Streaming.Timing;

namespace CodeBrix.VideoPlayback.Streaming.Sound;

/// <summary>
/// Decodes the sound and hands it to the sound device at the right moment, whatever the network does. Whoever plays it gets
/// an endless even stream of stereo sound at 48 kHz: silence where there is nothing.
/// </summary>
/// <remarks>
/// <para>
/// The packet player asks a source for packets and a decoder for their samples. The feed is both. That way it decides the
/// moment something is played, and not only the order, and one player lasts through every reconnect.
/// </para>
/// <para>
/// Everything on the device's side runs on the thread of the sound device. It allocates nothing, apart from what
/// the decoder does, and waits for nothing but a lock that is only ever held for a moment.
/// </para>
/// </remarks>
internal sealed class SoundFeed : IPacketSoundDecoder, IAudioPacketSource
{
    public const int Rate = 48000;

    /// <summary>The frames handed over at a time: 10 ms.</summary>
    public const int BlockFrames = 480;

    private const int MaxPacketFrames = 5760;
    private const int Reserve = BlockFrames + TimeStretcher.Needed;
    private const int Headroom = TimeStretcher.MaxPeriod;
    private const int Capacity = Headroom + Reserve + (2 * MaxPacketFrames);
    private const int FadeFrames = 240;
    private const int MaxQueued = 3000;

    /// <summary>One period in this many is taken out or repeated, which is the five percent the clock counts on.</summary>
    private const int CorrectionInterval = 20;

    private static readonly TimeSpan Lateness = TimeSpan.FromMilliseconds(40);
    private static readonly TimeSpan OutOfStep = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan Gap = TimeSpan.FromMilliseconds(10);
    private static readonly TimeSpan LongestConcealment = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan SameBurst = TimeSpan.FromMilliseconds(4);

    private readonly object sync = new object();
    private readonly LiveClock clock;
    private readonly TimeProvider time;
    private readonly Queue<Entry> queue = new Queue<Entry>();
    private readonly AudioPacket always = new AudioPacket(new byte[1]);

    private readonly TimeStretcher stretcher = new TimeStretcher();
    private readonly float[] samples = new float[Capacity * 2];
    private readonly float[] decoded = new float[MaxPacketFrames * 2];
    private readonly float[] tail = new float[FadeFrames * 2];

    // What the producing side sets and the device's thread reads.
    private IPacketSoundDecoder nextDecoder;
    private volatile float volume = 1;
    private volatile bool isSilent;

    // Only the device's thread uses these. The samples from head on, count frames of them, are waiting to be played.
    private IPacketSoundDecoder decoder;
    private int head = Headroom;
    private int count;
    private TimeSpan headTime;
    private int packetFrames = 960;
    private bool isPlaying;
    private bool hasTail;
    private int fadeIn;
    private float gain;
    private int untilCorrection;
    private int badMatches;
    private TimeSpan lastCall;

    public SoundFeed(LiveClock clock, TimeProvider time)
    {
        this.clock = clock;
        this.time = time;
    }

    public int Channels => 2;

    public int SampleRate => Rate;

    public SampleFormat SampleFormat => SampleFormat.F32;

    public int MaxSamplesPerPacket => BlockFrames * 2;

    public int PreSkipSamples => 0;

    /// <summary>Never: a live stream may always go on, and the player is stopped when nothing more is wanted.</summary>
    public bool EndOfStream => false;

    /// <summary>0 to 1.</summary>
    public float Volume
    {
        get => volume;
        set => volume = value;
    }

    /// <summary>Whether to hand over silence while everything else goes on, so that the sound is in step when it returns.</summary>
    public bool IsSilent
    {
        get => isSilent;
        set => isSilent = value;
    }

    /// <summary>The packets that follow belong to a new connection, and this decoder is for them. The feed disposes it.</summary>
    public void Begin(IPacketSoundDecoder newDecoder)
    {
        lock (sync) nextDecoder = newDecoder;
    }

    /// <summary>Takes a packet with its playback time.</summary>
    public void Add(in MediaPacket packet)
    {
        lock (sync)
        {
            if (nextDecoder == null)
            {
                packet.Release();
                return;
            }

            queue.Enqueue(new Entry(packet, nextDecoder));

            // Only a sound device that has stopped asking lets it come to this.
            if (queue.Count > MaxQueued) queue.Dequeue().Packet.Release();
        }
    }

    public bool TryReadPacket(out AudioPacket packet)
    {
        packet = always;
        return true;
    }

    public void Reset()
    {
    }

    /// <summary>Makes the next 10 ms.</summary>
    public int DecodePacket(ReadOnlySpan<byte> packet, Span<float> output)
    {
        output = output.Slice(0, BlockFrames * 2);
        output.Clear();
        TimeSpan now = time.GetElapsedTime(0);
        TimeSpan position = clock.GetPosition(now);
        if (clock.IsWaiting(now)) Stop();
        else if (isPlaying && (headTime - position).Duration() > OutOfStep) Stop();
        AddTail(output);

        int silence = isPlaying ? 0 : Start(position, clock.IsWaiting(now));
        if (isPlaying) Play(output.Slice(silence * 2), now);
        ApplyGain(output);
        return output.Length;
    }

    public void Dispose()
    {
        lock (sync)
        {
            while (queue.TryDequeue(out Entry entry)) entry.Packet.Release();
            nextDecoder?.Dispose();
            nextDecoder = null;
            decoder?.Dispose();
        }
    }

    /// <summary>Looks for sound that is due. Gives the frames of silence before it.</summary>
    private int Start(TimeSpan position, bool isWaiting)
    {
        if (isWaiting) return 0;
        while (TryPeek(out TimeSpan first, out TimeSpan second))
        {
            bool isLate = second <= position || (second == TimeSpan.MaxValue && first < position - Lateness);
            if (isLate)
            {
                if (TryDequeue(out Entry late)) late.Packet.Release();
                continue;
            }

            int wait = ToFrames(first - position);
            if (wait >= BlockFrames) return 0;
            head = Headroom;
            count = 0;
            headTime = first;
            isPlaying = true;
            fadeIn = FadeFrames;
            untilCorrection = 0;
            Fill(Reserve);

            // Begin at the very sample that is due, unless that would leave nothing to go on with.
            int overdue = Math.Min(-wait, count - Reserve);
            if (overdue > 0) Drop(overdue);
            return Math.Max(wait, 0);
        }

        return 0;
    }

    private void Play(Span<float> output, TimeSpan now)
    {
        Fill(Reserve);
        int wanted = output.Length / 2;
        TimeSpan started = headTime;
        bool runsDry = count < wanted;
        if (runsDry) Conceal(wanted + FadeFrames - count);
        else Correct(wanted);

        int frames = Math.Min(wanted, count);
        ReadOnlySpan<float> source = samples.AsSpan(head * 2, frames * 2);
        for (int i = 0; i < source.Length; i++) output[i] += source[i];
        if (fadeIn > 0) FadeIn(output);
        Drop(frames);

        // A device takes several blocks in one go, and then waits. The first one tells the time; the others would only blur it.
        if (now - lastCall > SameBurst && !runsDry) clock.SoundPlayed(started, now);
        lastCall = now;
        if (runsDry) Stop();
    }

    /// <summary>Decodes until enough is in hand or nothing more is there.</summary>
    private void Fill(int frames)
    {
        while (count < frames && TryPeek(out TimeSpan next, out _))
        {
            TimeSpan error = next - headTime - ToTime(count);
            if (error > LongestConcealment) return;
            if (error > Gap)
            {
                int missing = ToFrames(error);
                Conceal(missing);
                headTime = next - ToTime(count);
            }

            if (!TryDequeue(out Entry entry)) return;
            if (count > 0 && error <= -ToTime(packetFrames))
            {
                // Heard already.
                entry.Packet.Release();
                continue;
            }

            // The sender's sound card and its clock disagree a little. The sound stays whole and the time follows it.
            if (error <= Gap) headTime += error / 8;
            Decode(entry);
        }
    }

    private void Decode(in Entry entry)
    {
        if (entry.Decoder != decoder)
        {
            decoder?.Dispose();
            decoder = entry.Decoder;
        }

        int produced;
        try
        {
            produced = decoder.DecodePacket(entry.Packet.Data.Span, decoded);
        }
        catch (InvalidDataException)
        {
            produced = 0;
        }
        finally
        {
            entry.Packet.Release();
        }

        if (produced == 0)
        {
            Conceal(packetFrames);
            return;
        }

        packetFrames = produced / decoder.Channels;
        Append(packetFrames);
    }

    /// <summary>Has the decoder make up sound that is missing.</summary>
    private void Conceal(int frames)
    {
        frames = Math.Min(frames, Capacity - Headroom - count);
        while (frames > 0)
        {
            int produced = 0;
            try
            {
                produced = decoder == null ? 0 : decoder.ConcealLoss(frames, decoded) / decoder.Channels;
            }
            catch (InvalidDataException)
            {
                // Silence will do.
            }

            if (produced == 0)
            {
                produced = Math.Min(frames, MaxPacketFrames);
                decoded.AsSpan().Clear();
            }

            Append(produced);
            frames -= produced;
        }
    }

    /// <summary>Puts what was decoded behind what is in hand, as stereo.</summary>
    private void Append(int frames)
    {
        if (head + count + frames > Capacity)
        {
            samples.AsSpan(head * 2, count * 2).CopyTo(samples.AsSpan(Headroom * 2));
            head = Headroom;
            frames = Math.Min(frames, Capacity - Headroom - count);
        }

        Span<float> target = samples.AsSpan((head + count) * 2, frames * 2);
        if (decoder != null && decoder.Channels == 2)
        {
            decoded.AsSpan(0, frames * 2).CopyTo(target);
        }
        else
        {
            for (int i = 0; i < frames; i++)
            {
                target[2 * i] = decoded[i];
                target[(2 * i) + 1] = decoded[i];
            }
        }

        count += frames;
    }

    private void Drop(int frames)
    {
        head += frames;
        count -= frames;
        headTime += ToTime(frames);
    }

    /// <summary>Takes out or repeats a period now and then, as long as the clock wants to catch up or fall back.</summary>
    private void Correct(int played)
    {
        int direction = clock.Correction;
        untilCorrection -= played;
        if (direction == 0 || untilCorrection > 0 || count < Reserve) return;

        Span<float> waiting = samples.AsSpan(head * 2, count * 2);
        int period = stretcher.FindPeriod(waiting, badMatches >= 10);
        if (period == 0)
        {
            badMatches++;
            return;
        }

        badMatches = 0;
        untilCorrection = period * CorrectionInterval;
        if (direction > 0)
        {
            stretcher.Shorten(waiting, period);
            Drop(period);
            return;
        }

        if (head < period)
        {
            waiting.CopyTo(samples.AsSpan(Headroom * 2));
            head = Headroom;
        }

        Drop(-period);
        stretcher.Lengthen(samples.AsSpan(head * 2, count * 2), period);
    }

    /// <summary>Stops playing. The next frames, fading away, are kept for the next block, so that nothing clicks.</summary>
    private void Stop()
    {
        if (!isPlaying) return;
        isPlaying = false;
        if (count < FadeFrames) Conceal(FadeFrames - count);
        for (int i = 0; i < FadeFrames; i++)
        {
            float weight = 1 - ((i + 0.5f) / FadeFrames);
            tail[2 * i] = samples[2 * (head + i)] * weight;
            tail[(2 * i) + 1] = samples[(2 * (head + i)) + 1] * weight;
        }

        hasTail = true;
        count = 0;
    }

    private void AddTail(Span<float> output)
    {
        if (!hasTail) return;
        hasTail = false;
        tail.CopyTo(output);
    }

    private void FadeIn(Span<float> output)
    {
        int frames = Math.Min(fadeIn, output.Length / 2);
        for (int i = 0; i < frames; i++)
        {
            float weight = (FadeFrames - fadeIn + i + 0.5f) / FadeFrames;
            output[2 * i] *= weight;
            output[(2 * i) + 1] *= weight;
        }

        fadeIn -= frames;
    }

    private void ApplyGain(Span<float> output)
    {
        float wanted = isSilent ? 0 : volume;
        if (gain == 1 && wanted == 1) return;
        float step = (wanted - gain) / BlockFrames;
        for (int i = 0; i < BlockFrames; i++)
        {
            float now = gain + (step * (i + 1));
            output[2 * i] *= now;
            output[(2 * i) + 1] *= now;
        }

        gain = wanted;
    }

    /// <summary>Gives the times of the next two packets; the second is the greatest time there is when it has not come yet.</summary>
    private bool TryPeek(out TimeSpan first, out TimeSpan second)
    {
        lock (sync)
        {
            first = default;
            second = TimeSpan.MaxValue;
            int index = 0;
            foreach (Entry entry in queue)
            {
                if (index++ > 0)
                {
                    second = entry.Packet.Time;
                    break;
                }

                first = entry.Packet.Time;
            }

            return index > 0;
        }
    }

    private bool TryDequeue(out Entry entry)
    {
        lock (sync) return queue.TryDequeue(out entry);
    }

    private static int ToFrames(TimeSpan time) => (int)Math.Clamp(time.Ticks * Rate / TimeSpan.TicksPerSecond, -Rate, Rate);

    private static TimeSpan ToTime(int frames) => TimeSpan.FromTicks(frames * TimeSpan.TicksPerSecond / Rate);

    /// <summary>A packet and the decoder of the connection it came with.</summary>
    private readonly struct Entry
    {
        public Entry(in MediaPacket packet, IPacketSoundDecoder decoder)
        {
            Packet = packet;
            Decoder = decoder;
        }

        public MediaPacket Packet { get; }

        public IPacketSoundDecoder Decoder { get; }
    }
}
