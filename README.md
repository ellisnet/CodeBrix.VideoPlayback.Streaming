# CodeBrix.VideoPlayback.Streaming

A player client for live video streams: it receives live WebM over HTTP and HTTPS and live streams over RTSP and RTSPS, decodes the pictures and the sound, and hands the pictures to the same presenters that CodeBrix.VideoPlayback uses for files. CodeBrix.VideoPlayback.Streaming is provided as a .NET 10 library and associated `CodeBrix.VideoPlayback.Streaming.MitLicenseForever` NuGet package.

CodeBrix.VideoPlayback.Streaming supports applications and assemblies that target Microsoft .NET version 10.0 and later.
Microsoft .NET version 10.0 is a Long-Term Supported (LTS) version of .NET, and was released on Nov 11, 2025; and will be actively supported by Microsoft until Nov 14, 2028.
Please update your C#/.NET code and projects to the latest LTS version of Microsoft .NET.

## Installation

```
dotnet add package CodeBrix.VideoPlayback.Streaming.MitLicenseForever
```

Note that the NuGet package ID and the namespace are different - there is no package named plain `CodeBrix.VideoPlayback.Streaming`:

* NuGet package ID: `CodeBrix.VideoPlayback.Streaming.MitLicenseForever`
* Assembly and primary namespace: `CodeBrix.VideoPlayback.Streaming` - i.e. `using CodeBrix.VideoPlayback.Streaming;`

XML documentation (IntelliSense) ships alongside the assembly.

These packages come along by themselves: `CodeBrix.VideoPlayback.MitLicenseForever` (frames, presenters' mailbox), `CodeBrix.VideoEncoding.Streaming.Core.MitLicenseForever` (RTSP), `CodeBrix.VideoEncoding.Vpx.BsdLicenseForever` (the VP8 and VP9 decoder) and `CodeBrix.Audio.Opus.BsdLicenseForever` (the Opus decoder).

Two more are up to the application:

* **For sound**, `CodeBrix.Audio.MitLicenseForever` on Windows, Linux and macOS, or `CodeBrix.Audio.Android.ApacheLicenseForever` on Android. They contain the sound engine. Without one of them the pictures play silently.
* **For the screen**, a presenter: `CodeBrix.VideoPlayback.Skia.MitLicenseForever` or `CodeBrix.VideoPlayback.GraphicsCore.MitLicenseForever`. Or take the frames yourself.

## CodeBrix.VideoPlayback.Streaming supports:

* Live WebM over `http://` and `https://`: VP8 or VP9 video with Opus sound
* `rtsp://` and `rtsps://`: VP8 video with Opus sound, inside the RTSP connection or over UDP
* Logging in with a user name and password, a bearer token, or a token in the address; none of them ever appears in a message
* Servers with a certificate of their own making, by its SHA-256 fingerprint or a check of your own
* Safe redirects: never from encrypted to unencrypted, and never with the login to another host
* A small live buffer with a length of your choice, and sound and picture in step
* Catching up after the network was stuck: a little faster for a while, without a change of pitch, or with a jump when it was long
* Connecting again by itself, also when the stream has not begun yet, the server was restarted, or the picture size has changed
* Streams without sound, computers without a sound device, lost packets
* Statistics: buffered time, delay, received bytes, lost packets, dropped pictures, stalls
* Decoding and drawing on threads of their own; the caller is never held up

## Sample Code

### Play a stream

```csharp
using CodeBrix.VideoPlayback.Streaming;

using LivePlaybackSession session = new LivePlaybackSession();
session.StateChanged += (_, _) => Console.WriteLine($"{session.State} {session.LastError?.Message}");
session.Open("https://server.example.com/live");
session.Play();
```

`Open` returns at once and connects in the background. When there is no connection, the session tries again by itself.

### Show it with a presenter

This is the same as for a file. The presenter reads the pictures from `session.Presenter`:

```csharp
using CodeBrix.VideoPlayback.Skia;
using CodeBrix.VideoPlayback.Streaming;

SkiaVideoPresenter view = new SkiaVideoPresenter();
view.Attach(session.Presenter);
view.Invalidated += (_, _) => surface.Invalidate();   // your control; go to the UI thread here if it needs that

// in the paint handler of your control
view.Draw(canvas, new SKRect(0, 0, width, height));
```

`GraphicsCoreVideoPresenter` from the GraphicsCore package is used in the same way.

### Log in

```csharp
LivePlaybackSession session = new LivePlaybackSession(new LivePlaybackOptions
{
    UserName = "anna",
    Password = password
});
session.Open("rtsps://server.example.com:8322/webcam");
```

With a token instead:

```csharp
LivePlaybackSession session = new LivePlaybackSession(new LivePlaybackOptions { BearerToken = token });
session.Open("https://server.example.com/live");
```

A login can also be part of the address: `rtsp://anna:secret@server.example.com/webcam` or `https://server.example.com/live?token=...`. A refused login is final: the state becomes `Failed`, and `LastError.IsLoginRefused` is true.

### Use a server with its own certificate

```csharp
LivePlaybackSession session = new LivePlaybackSession(new LivePlaybackOptions
{
    ServerCertificateFingerprint = "3A:7F:...:C2"   // SHA-256, 64 hexadecimal digits
});
```

### Choose between a short delay and a calm picture

```csharp
LivePlaybackSession session = new LivePlaybackSession(new LivePlaybackOptions
{
    BufferTime = TimeSpan.FromMilliseconds(100)   // a quiet local network; a mobile network needs more
});
LivePlaybackStatistics now = session.GetStatistics();
Console.WriteLine($"delay {now.Delay.TotalMilliseconds:F0} ms, dropped {now.FramesDropped}, stalls {now.Stalls}");
```

## Documentation

The NuGet package includes `AGENT-README.txt`, a complete API reference and usage guide written for AI coding agents - point your agent at that file when it is writing code against this library.

Additional sample code and usage examples are available in the `CodeBrix.VideoPlayback.Streaming.Tests` project:
https://github.com/ellisnet/CodeBrix.VideoPlayback.Streaming/tree/main/tests/CodeBrix.VideoPlayback.Streaming.Tests

## License

CodeBrix.VideoPlayback.Streaming is licensed under the MIT License - see the
[LICENSE](https://github.com/ellisnet/CodeBrix.VideoPlayback.Streaming/blob/main/LICENSE) file.

For licensing and provenance information about the open source code included in
this package, see [THIRD-PARTY-NOTICES.txt](https://github.com/ellisnet/CodeBrix.VideoPlayback.Streaming/blob/main/THIRD-PARTY-NOTICES.txt).
