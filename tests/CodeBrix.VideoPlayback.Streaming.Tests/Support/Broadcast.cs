using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using CodeBrix.Audio.Opus;
using CodeBrix.VideoEncoding.Streaming.Core;
using CodeBrix.VideoEncoding.Vpx;
using CodeBrix.VideoProcessing.Core.Encoding;
using CodeBrix.VideoProcessing.Core.Frames;
using CodeBrix.VideoProcessing.Core.Media;

namespace CodeBrix.VideoPlayback.Streaming.Tests.Support;

/// <summary>
/// A live sender: encodes pictures and sound in real time and serves them. The sound is a tone that is loud during every
/// twenty-fifth picture, and those pictures are the only ones that are black, so both can be found again.
/// </summary>
internal sealed class Broadcast : IAsyncDisposable
{
    public const int FrameRate = 25;

    private const int SoundRate = 48000;
    private const double ToneFrequency = 1000;

    private readonly CancellationTokenSource stop = new CancellationTokenSource();
    private readonly IVideoEncoder encoder;
    private readonly OpusPacketEncoder sound;
    private readonly int width;
    private readonly int height;
    private readonly bool flashes;
    private Task sending = Task.CompletedTask;
    private volatile bool isPaused;

    public Broadcast(string codec = null, bool hasSound = true, int width = 160, int height = 96, bool flashes = false)
    {
        codec ??= VideoCodecIds.Vp8;
        this.width = width;
        this.height = height;
        this.flashes = flashes;
        if (hasSound) sound = new OpusPacketEncoder(1, SoundRate);
        encoder = codec == VideoCodecIds.Vp8
            ? new Vp8Encoder(TestPicture.Request(width, height), new Vp8EncoderOptions { Deadline = VpxDeadline.Realtime })
            : new Vp9Encoder(TestPicture.Request(width, height), new Vp9EncoderOptions { Deadline = VpxDeadline.Realtime });
        Stream = new LiveStream(new LiveStreamOptions
        {
            VideoCodecId = codec,
            Width = width,
            Height = height,
            FrameRate = new FrameRate(FrameRate, 1),
            OpusHeader = sound == null ? default : sound.IdentificationHeader
        });
    }

    public LiveStream Stream { get; }

    public int PicturesSent { get; private set; }

    /// <summary>Stops the packets for a while, as a stuck network does; they are all sent afterwards.</summary>
    public bool IsStuck
    {
        get => isPaused;
        set => isPaused = value;
    }

    public Broadcast Start()
    {
        sending = Task.Factory.StartNew(Send, TaskCreationOptions.LongRunning);
        return this;
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        await sending;
        Stream.Dispose();
        encoder.Dispose();
        sound?.Dispose();
    }

    private void Send()
    {
        Stopwatch watch = Stopwatch.StartNew();
        List<Action> held = new List<Action>();
        SampleClock clock = new SampleClock(SoundRate);
        float[] samples = new float[SoundRate / FrameRate];
        for (int index = 0; !stop.IsCancellationRequested; index++)
        {
            TimeSpan time = TimeSpan.FromSeconds(index / (double)FrameRate);
            TimeSpan wait = time - watch.Elapsed;
            if (wait > TimeSpan.Zero) stop.Token.WaitHandle.WaitOne(wait);

            bool isFlash = flashes && index % FrameRate == 0;
            encoder.Encode(isFlash ? Black() : TestPicture.Create(width, height, index), Stream.TakeKeyFrameRequest() || index % 50 == 0);
            while (encoder.TryReadPacket(out EncodedVideoPacket packet))
            {
                EncodedVideoPacket taken = packet;
                held.Add(() => Stream.WriteVideo(taken, time));
            }

            if (sound != null)
            {
                for (int i = 0; i < samples.Length; i++)
                {
                    float level = isFlash || !flashes ? 0.5f : 0;
                    samples[i] = level * MathF.Sin((float)((((long)index * samples.Length) + i) % SoundRate * ToneFrequency / SoundRate % 1 * Math.Tau));
                }

                clock.AddCaptured(time, samples.Length);
                sound.Encode(samples);
                while (sound.TryReadPacket(out OpusPacket packet))
                {
                    OpusPacket taken = packet;
                    TimeSpan captured = clock.GetCaptureTime(packet.FirstSample, SoundRate);
                    held.Add(() => Stream.WriteAudio(taken.Data, captured));
                }
            }

            PicturesSent = index + 1;
            if (isPaused) continue;
            foreach (Action write in held) write();
            held.Clear();
        }
    }

    private VideoFrameData Black()
    {
        byte[] luma = new byte[width * height];
        Array.Fill(luma, (byte)16);
        byte[] grey = new byte[width * height / 4];
        Array.Fill(grey, (byte)128);
        return VideoFrameData.CreateI420(
            width,
            height,
            VideoPlane.FromArray(luma, width, height),
            VideoPlane.FromArray(grey, width / 2, height / 2),
            VideoPlane.FromArray(grey, width / 2, height / 2),
            TimeSpan.Zero,
            0);
    }
}
