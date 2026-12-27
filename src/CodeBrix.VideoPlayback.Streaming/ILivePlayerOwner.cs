using CodeBrix.VideoPlayback.Decoding;
using CodeBrix.VideoPlayback.Frames;

namespace CodeBrix.VideoPlayback.Streaming;

/// <summary>Hears what happens in a <see cref="LivePlayer" />, on whatever thread it happens and never under a lock.</summary>
internal interface ILivePlayerOwner
{
    void OnStateChanged(LivePlayer player);

    void OnOpened(LivePlayer player);

    void OnStreamInfo(LivePlayer player, VideoStreamInfo info);

    void OnPresented(LivePlayer player, VideoFrame frame);

    /// <summary>The stream is over and is not going to be opened again. The player's last state says why.</summary>
    void OnFinished(LivePlayer player);
}
