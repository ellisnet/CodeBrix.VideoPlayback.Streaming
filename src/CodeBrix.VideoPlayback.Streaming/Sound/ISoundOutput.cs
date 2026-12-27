using System;

namespace CodeBrix.VideoPlayback.Streaming.Sound;

/// <summary>Something that keeps asking a <see cref="SoundFeed" /> for sound until it is disposed.</summary>
internal interface ISoundOutput : IDisposable
{
}
