using System;
using CodeBrix.Audio.Playback;
using CodeBrix.Audio.Wave;

namespace CodeBrix.VideoPlayback.Streaming.Sound;

/// <summary>Plays the feed through the shared sound output, as the playback session for files does.</summary>
internal sealed class PacketSoundOutput : ISoundOutput
{
    private readonly PacketAudioPlayer player = new PacketAudioPlayer();

    public PacketSoundOutput(SoundFeed feed)
    {
        try
        {
            SharedAudioOutput.Configure(SoundFeed.Rate);
        }
        catch (InvalidOperationException)
        {
            // The shared output is already running at a rate somebody else chose. It converts.
        }

        try
        {
            player.Open(feed, feed, leaveOpen: true);
            player.Play();
        }
        catch (Exception)
        {
            player.Dispose();
            throw;
        }
    }

    public void Dispose() => player.Dispose();
}
