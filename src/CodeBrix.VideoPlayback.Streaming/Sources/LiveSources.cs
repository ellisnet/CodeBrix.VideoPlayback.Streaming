namespace CodeBrix.VideoPlayback.Streaming.Sources;

/// <summary>Chooses the protocol for an address.</summary>
internal static class LiveSources
{
    public static ILiveSource Create(LiveAddress address, LivePlaybackOptions options) =>
        address.IsRtsp ? new RtspLiveSource(address, options) : new HttpLiveSource(address, options);
}
