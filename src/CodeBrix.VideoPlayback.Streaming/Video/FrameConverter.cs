using System;
using System.Runtime.InteropServices;
using CodeBrix.VideoEncoding.Vpx;
using CodeBrix.VideoPlayback.Decoding;
using CodeBrix.VideoPlayback.Frames;
using CodeBrix.VideoProcessing.Core.Frames;
using CoreColorMatrix = CodeBrix.VideoProcessing.Core.Media.VideoColorMatrix;
using CoreColorRange = CodeBrix.VideoProcessing.Core.Media.VideoColorRange;
using CorePixelLayout = CodeBrix.VideoProcessing.Core.Frames.VideoPixelLayout;
using VideoPixelLayout = CodeBrix.VideoPlayback.Decoding.VideoPixelLayout;

namespace CodeBrix.VideoPlayback.Streaming.Video;

/// <summary>Turns what the decoder gives into the frames the presenters take.</summary>
internal static class FrameConverter
{
    /// <summary>Copies a picture into a frame from the pool. The caller disposes the frame.</summary>
    public static VideoFrame Convert(in VideoFrameData picture, PinnedFrameBufferPool pool, TimeSpan time, long number, bool isKeyFrame, VideoColorInfo color)
    {
        VideoPixelLayout layout = picture.Layout switch
        {
            CorePixelLayout.I420 => VideoPixelLayout.I420,
            CorePixelLayout.I422 => VideoPixelLayout.I422,
            CorePixelLayout.I444 => VideoPixelLayout.I444,
            _ => throw new NotSupportedException("The decoder gave a picture of a kind that cannot be shown.")
        };
        VideoFrameBuffer buffer = pool.Rent(new VideoFrameBufferDescriptor(picture.Width, picture.Height, layout, 8));
        Copy(picture.Y, buffer.Y);
        Copy(picture.U, buffer.U);
        Copy(picture.V, buffer.V);
        VideoFrameInfo info = new VideoFrameInfo(
            picture.Width, picture.Height, picture.Width, picture.Height, layout, 8, time, time.Ticks, number, isKeyFrame, color, null);
        return VideoFrame.Create(buffer, info, pool);
    }

    /// <summary>Says how the colours are meant: the container's word first, then the codec's.</summary>
    public static VideoColorInfo Describe(VideoColorInfo container, VpxDecoder decoder)
    {
        VideoMatrixCoefficients matrix = container.Matrix;
        if (matrix == VideoMatrixCoefficients.Unspecified)
        {
            // VP8 knows only the one matrix, whatever the size of the picture.
            matrix = decoder.Codec == VpxCodec.Vp8 ? VideoMatrixCoefficients.Smpte170M : decoder.ColorMatrix switch
            {
                CoreColorMatrix.Bt601 => VideoMatrixCoefficients.Smpte170M,
                CoreColorMatrix.Bt709 => VideoMatrixCoefficients.Bt709,
                CoreColorMatrix.Bt2020NonConstant => VideoMatrixCoefficients.Bt2020NonConstantLuminance,
                CoreColorMatrix.Bt2020Constant => VideoMatrixCoefficients.Bt2020ConstantLuminance,
                CoreColorMatrix.Rgb => VideoMatrixCoefficients.Identity,
                _ => VideoMatrixCoefficients.Unspecified
            };
        }

        VideoColorRange range = container.Range;
        if (range == VideoColorRange.Unspecified) range = decoder.ColorRange == CoreColorRange.Full ? VideoColorRange.Full : VideoColorRange.Limited;
        return new VideoColorInfo(container.Primaries, container.Transfer, matrix, range, container.ChromaSiting);
    }

    private static void Copy(in VideoPlane source, in VideoFramePlane target)
    {
        if (!MemoryMarshal.TryGetArray(source.Data, out ArraySegment<byte> array)) array = source.Data.ToArray();
        int offset = array.Offset;
        IntPtr row = target.Data;
        for (int i = 0; i < source.Rows; i++)
        {
            Marshal.Copy(array.Array, offset, row, source.RowLength);
            offset += source.Stride;
            row += target.Stride;
        }
    }
}
