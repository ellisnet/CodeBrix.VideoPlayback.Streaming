using System;
using CodeBrix.VideoProcessing.Core.Encoding;
using CodeBrix.VideoProcessing.Core.Frames;
using CodeBrix.VideoProcessing.Core.Media;

namespace CodeBrix.VideoPlayback.Streaming.Tests.Support;

/// <summary>A ramp of brightness with coloured halves. How bright it is says which picture it is.</summary>
internal static class TestPicture
{
    /// <summary>After so many pictures the brightness begins again.</summary>
    public const int Cycle = 60;

    private const int Darkest = 40;
    private const int Step = 3;

    public static VideoFrameData Create(int width, int height, int index)
    {
        byte[] luma = new byte[width * height];
        for (int i = 0; i < luma.Length; i++) luma[i] = Luma(i % width, width, index);
        byte[] blue = new byte[width * height / 4];
        byte[] red = new byte[blue.Length];
        for (int i = 0; i < blue.Length; i++)
        {
            bool isLeft = i % (width / 2) < width / 4;
            blue[i] = (byte)(isLeft ? 100 : 160);
            red[i] = (byte)(isLeft ? 170 : 90);
        }

        return VideoFrameData.CreateI420(
            width,
            height,
            VideoPlane.FromArray(luma, width, height),
            VideoPlane.FromArray(blue, width / 2, height / 2),
            VideoPlane.FromArray(red, width / 2, height / 2),
            TimeSpan.Zero,
            index);
    }

    public static VideoEncoderRequest Request(int width, int height) =>
        new VideoEncoderRequest { Width = width, Height = height, FrameRate = new FrameRate(25, 1) };

    /// <summary>What the average brightness of a picture says about its index, within the cycle.</summary>
    public static double IndexOf(double averageLuma) => (averageLuma - Darkest - 7.5) / Step;

    private static byte Luma(int x, int width, int index) => (byte)(Darkest + (index % Cycle * Step) + (x * 16 / width));
}
