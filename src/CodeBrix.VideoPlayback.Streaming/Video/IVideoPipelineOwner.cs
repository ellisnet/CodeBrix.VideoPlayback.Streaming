using CodeBrix.VideoPlayback.Decoding;
using CodeBrix.VideoPlayback.Frames;

namespace CodeBrix.VideoPlayback.Streaming.Video;

/// <summary>Hears what happens in a <see cref="VideoPipeline" />, on the pipeline's threads and never under its lock.</summary>
internal interface IVideoPipelineOwner
{
    /// <summary>The first picture has been decoded, or the first one of another size or colour.</summary>
    void OnStreamInfo(VideoStreamInfo info);

    /// <summary>The presenter has got a picture. It is only borrowed.</summary>
    void OnPresented(VideoFrame frame);

    /// <summary>Called at least every few hundredths of a second while the pipeline lives.</summary>
    void OnTick();

    /// <summary>These pictures cannot be decoded, however often the stream is opened.</summary>
    void OnUndecodable(LivePlaybackException failure);
}
