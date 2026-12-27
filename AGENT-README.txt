================================================================================
AGENT-README: CodeBrix.VideoPlayback.Streaming
A Guide for AI Coding Agents - CONSUMING the
CodeBrix.VideoPlayback.Streaming.MitLicenseForever NuGet package
================================================================================

OVERVIEW
========
CodeBrix.VideoPlayback.Streaming plays LIVE video streams. It targets .NET 10
or later. Give it an http://, https://, rtsp:// or rtsps:// address; it
connects, logs in, decodes VP8 / VP9 video and Opus sound, keeps a small live
buffer, keeps sound and picture in step, and connects again by itself.

One class does it all: LivePlaybackSession. It is the live counterpart of
VideoPlaybackSession, the class of CodeBrix.VideoPlayback that plays files, and
has the same shape: Open, Play, Pause, Stop, Close, Volume, IsMuted, Position,
and a Presenter from which the existing presenters read the pictures. An
application that shows files already needs no new drawing code.

What differs from a file:
  - Open does not wait for the network and does not throw when a server cannot
    be reached. Watch State, LastError and StateChanged.
  - There is no duration, no seeking, no captions, no chapters.
  - Pause does not stop time. Play goes on at the live point.
  - The end of a connection is normally not the end: it is tried again.

This package RECEIVES. To SEND or SERVE a stream, use
CodeBrix.VideoEncoding.Streaming.


INSTALLATION
============
NuGet package:   CodeBrix.VideoPlayback.Streaming.MitLicenseForever
Command:         dotnet add package
                     CodeBrix.VideoPlayback.Streaming.MitLicenseForever

The PACKAGE id has the suffix ".MitLicenseForever"; the NAMESPACE is
CodeBrix.VideoPlayback.Streaming, without it.

  License:       MIT (licence acceptance is required). Two of the packages it
                 brings along are BSD-licensed: the VP8/VP9 codec and Opus.
  Target:        .NET 10 or later
  Comes along:   CodeBrix.VideoPlayback.MitLicenseForever
                 CodeBrix.VideoEncoding.Streaming.Core.MitLicenseForever
                 CodeBrix.VideoEncoding.Vpx.BsdLicenseForever
                 CodeBrix.Audio.Opus.BsdLicenseForever
  Native parts:  none of its own; the VP8/VP9 decoder is native code inside
                 the Vpx package, chosen by runtime identifier automatically

THE APPLICATION ADDS, when it wants them:

  Sound          CodeBrix.Audio.MitLicenseForever on Windows, Linux, macOS;
                 CodeBrix.Audio.Android.ApacheLicenseForever on Android, plus
                 CodeBrixAndroidAudio.Initialize(context) at start-up.
                 These contain the sound ENGINE. Without one the pictures play
                 silently and LivePlaybackSession.SoundError says why.
  A presenter    CodeBrix.VideoPlayback.Skia.MitLicenseForever or
                 CodeBrix.VideoPlayback.GraphicsCore.MitLicenseForever

CodeBrixAudioOpus.Register() is NOT needed for live streams. (It is needed when
the same application plays FILES with Opus sound.) CodeBrixVideoEncodingVpx
.Register() is not needed either.


KEY NAMESPACES / USINGS
=======================
  using CodeBrix.VideoPlayback.Streaming;     // everything of this package

From CodeBrix.VideoPlayback, for the types that appear in the API:

  using CodeBrix.VideoPlayback.Presentation;  // VideoFramePresenter
  using CodeBrix.VideoPlayback.Frames;        // VideoFrame,
                                              //   IVideoFrameBufferPool
  using CodeBrix.VideoPlayback.Decoding;      // VideoStreamInfo, VideoColorInfo
  using CodeBrix.VideoPlayback.Playback;      // VideoFrameReadyEventArgs,
                                              //   MediaFailedEventArgs


CORE API REFERENCE
==================
Every public type of this package is listed here.

LivePlaybackSession : IDisposable  (sealed)
-------------------------------------------
    LivePlaybackSession()
    LivePlaybackSession(LivePlaybackOptions options)     // takes a copy

    void Open(string address)
    void Play()
    void Pause()
    void Stop()
    void Close()
    void Dispose()
    LivePlaybackStatistics GetStatistics()

    LivePlaybackState State { get; }
    LivePlaybackException LastError { get; }          // null when all is well
    LivePlaybackException SoundError { get; }         // null when all is well
    string Address { get; }                              // without secrets
    bool IsOpen { get; }
    bool IsPlaying { get; }
    TimeSpan Position { get; }
    float Volume { get; set; }                           // 0 to 1
    bool IsMuted { get; set; }
    VideoFramePresenter Presenter { get; }
    IVideoFrameBufferPool BufferPool { get; }
    VideoStreamInfo VideoStreamInfo { get; }

    event EventHandler StateChanged
    event EventHandler MediaOpened
    event EventHandler VideoStreamInfoChanged
    event EventHandler<VideoFrameReadyEventArgs> FrameReady
    event EventHandler PlaybackEnded
    event EventHandler<MediaFailedEventArgs> MediaFailed

  Open closes what was open, checks the address, and begins to connect in the
  background. It throws ArgumentException for an address that cannot be used
  (another scheme; rtsps:// together with UseUdp) and ObjectDisposedException.
  The first picture is shown even before Play.

  Play shows and plays. After Pause it goes on at the live point at once. After
  Stop, after PlaybackEnded and after MediaFailed it connects again to the same
  address. InvalidOperationException when nothing is open.

  Pause holds the picture and silences the sound; the stream is still received
  and decoded. Stop ends the connection and leaves the last picture. Close also
  takes the picture away and forgets the address.

  Position begins at zero with the first picture or sound and goes on across
  reconnects.

  VideoStreamInfo.IsKnown is false until the first picture has been decoded.
  VideoStreamInfoChanged tells when size or colours have changed, which happens
  when the sender is started again with other settings.

  THREADS. All members can be used from any thread. Events come on background
  threads (StateChanged also on the thread that called a method), never under
  a lock. Exceptions from handlers are ignored. It is allowed to call Stop,
  Close and Dispose from a handler. Go to the user-interface thread before
  touching a control.

LivePlaybackState  (enum)
-------------------------
    Stopped      nothing is open, or it was stopped, or the stream ended and
                 AutoReconnect is off
    Connecting   connecting and logging in
    Buffering    connected; the buffer is being filled, at the start or after
                 the network was stuck
    Playing      seen and heard
    Paused       received, but not shown: Pause was called, or Play was not yet
    Waiting      no connection; it will be tried again. LastError says why.
    Failed       given up: the login was refused, the pictures cannot be
                 decoded, or AutoReconnect is off. LastError says why.

LivePlaybackOptions  (sealed)
-----------------------------
    string UserName { get; set; }                        // null
    string Password { get; set; }                        // null
    string BearerToken { get; set; }                     // null
    RemoteCertificateValidationCallback ServerCertificateCheck { get; set; }
    string ServerCertificateFingerprint { get; set; }    // SHA-256, hex
    bool UseUdp { get; set; }                            // false
    TimeSpan BufferTime { get; set; }                    // 300 ms
    TimeSpan MaxDelay { get; set; }                      // 2 s
    bool PlayAudio { get; set; }                         // true
    bool AutoReconnect { get; set; }                     // true
    TimeSpan ReconnectDelay { get; set; }                // 1 s
    TimeSpan MaxReconnectDelay { get; set; }             // 10 s
    TimeSpan ConnectTimeout { get; set; }                // 20 s
    TimeSpan ReceiveTimeout { get; set; }                // 10 s
    long FrameSizeLimit { get; set; }                    // 8192 * 8192
    int DecoderThreads { get; set; }                     // 0 = automatic

  Checked in the constructor of the session; an impossible value or combination
  throws ArgumentException or ArgumentOutOfRangeException there.

  BufferTime is the delay this library adds. MaxDelay must be greater: it is
  how far playback may fall behind before it jumps to the live point. Up to
  there it catches up by playing five percent faster, with the pitch unchanged.

LivePlaybackException : Exception  (sealed)
-------------------------------------------
    string Message                 // fit for a user, never contains a secret
    int StatusCode { get; }        // HTTP / RTSP status, or 0
    bool IsLoginRefused { get; }   // 401 or 403

  The session does not throw it. It is in LastError, SoundError and
  MediaFailedEventArgs.Exception.

LivePlaybackStatistics  (sealed)
--------------------------------
    TimeSpan BufferedTime { get; }     // received, not played yet
    TimeSpan Delay { get; }            // from arrival here to playing
    TimeSpan TargetDelay { get; }      // what is aimed at
    long BytesReceived { get; }
    long PacketsLost { get; }          // RTSP over UDP only
    long FramesReceived { get; }
    long FramesDecoded { get; }
    long FramesPresented { get; }      // handed to the presenter
    long FramesDropped { get; }      // too late, faulty, or before a key frame
    long Stalls { get; }               // stood still because nothing came
    long Reconnects { get; }

  Delay is not the delay from the camera: the protocols do not tell how old a
  picture is when it arrives. After a stall, TargetDelay is somewhat more than
  BufferTime for up to a minute or two, because the same network will stall
  again.


ADDRESSES AND LOGGING IN
========================
    http://host[:port]/path        live WebM, VP8 or VP9, Opus
    https://host[:port]/path       the same, encrypted
    rtsp://host[:port]/path        VP8, Opus; port 554 when none is given
    rtsps://host[:port]/path       the same, encrypted; port 322

  User name and password: in the options, or in the address as
  scheme://user:password@host/... (percent-encode special characters there).
  The options win. HTTP uses Basic or Digest as the server asks; so does RTSP.

  Bearer token: LivePlaybackOptions.BearerToken. HTTP sends it as
  "Authorization: Bearer ...". RTSP sends it as the PASSWORD of the user name
  "token"; the server has to look for it there.

  Token in the address: https://host/live?token=... or
  rtsp://host/live?token=... It is sent as it is, and never shown.

  Redirects are followed, five at most. An encrypted address is never left for
  an unencrypted one. The login goes along only to the same host name.

  Certificates: by default the operating system decides. For a server with a
  certificate of its own making set ServerCertificateFingerprint. The
  fingerprint of a certificate file:
      openssl x509 -in server.pem -noout -fingerprint -sha256


WHEN SOMETHING GOES WRONG
=========================
  A refused login (401, 403) ends in Failed and is never repeated by itself.

  Everything else - no server, no such stream (404), too many viewers (503), a
  lost connection, silence for ReceiveTimeout, the end of the stream - leads to
  Waiting and another attempt: after ReconnectDelay, then twice that, and so on
  up to MaxReconnectDelay. After a connection that lasted ten seconds the delay
  begins small again. The last picture stays meanwhile.

  With AutoReconnect off, the end of the stream leads to Stopped and
  PlaybackEnded, and a failure to Failed and MediaFailed.

  Lost video (RTSP over UDP) holds the picture until the next key frame. How
  long that is depends on the sender: two seconds between key frames are usual.

  Sound that cannot be played never stops the pictures; see SoundError.


COMPLETE EXAMPLES
=================
1. Play a stream in a console, without a picture on the screen

    using System;
    using CodeBrix.VideoPlayback.Streaming;

    using LivePlaybackSession session = new LivePlaybackSession();
    session.StateChanged += (_, _) =>
        Console.WriteLine($"{session.State} {session.LastError?.Message}");
    session.Open("https://server.example.com/live");
    session.Play();
    Console.ReadLine();

2. Show it with the Skia presenter

    using System;
    using CodeBrix.VideoPlayback.Skia;
    using CodeBrix.VideoPlayback.Streaming;
    using SkiaSharp;

    public sealed class LiveView : IDisposable
    {
        private readonly LivePlaybackSession session =
            new LivePlaybackSession();
        private readonly SkiaVideoPresenter view = new SkiaVideoPresenter();

        public LiveView(Action requestPaint)
        {
            view.Attach(session.Presenter);
            view.Invalidated += (_, _) => requestPaint();
        }

        public void Watch(string address)
        {
            session.Open(address);
            session.Play();
        }

        public void Paint(SKCanvas canvas, float width, float height) =>
            view.Draw(canvas, new SKRect(0, 0, width, height));

        public void Dispose()
        {
            session.Dispose();
            view.Dispose();
        }
    }

   requestPaint must go to the user-interface thread and invalidate the
   control. GraphicsCoreVideoPresenter is used in the same way; see the guide of
   CodeBrix.VideoPlayback.

3. Log in, and tell the user what is going on

    LivePlaybackSession session = new LivePlaybackSession(
        new LivePlaybackOptions
        {
            UserName = userName,
            Password = password
        });
    session.StateChanged += (_, _) => ShowStatus(session.State switch
    {
        LivePlaybackState.Connecting => "Connecting ...",
        LivePlaybackState.Buffering => "Loading ...",
        LivePlaybackState.Waiting =>
            session.LastError.Message + " Trying again.",
        LivePlaybackState.Failed when session.LastError.IsLoginRefused =>
            "The user name or the password is wrong.",
        LivePlaybackState.Failed => session.LastError.Message,
        _ => string.Empty
    });
    session.Open("rtsps://server.example.com:8322/webcam");
    session.Play();

   LastError can change between two reads; keep it in a variable when it is
   used more than once in code that must not fail.

4. A server with its own certificate

    LivePlaybackSession session = new LivePlaybackSession(
        new LivePlaybackOptions
        {
            BearerToken = token,
            ServerCertificateFingerprint = fingerprint
        });
    session.Open("https://192.168.1.20:8443/live");

5. Take the frames yourself

    using CodeBrix.VideoPlayback.Frames;

    session.Presenter.Invalidated += (_, _) =>
    {
        if (!session.Presenter.TryTakeLatest(out VideoFrame frame)) return;
        using (frame)
        {
            for (int row = 0; row < frame.Y.Height; row++)
            {
                ReadOnlySpan<byte> luma = frame.Y.GetRowBytes(row);
                // ... frame.Color says how to turn Y, U and V into RGB
            }
        }
    };

   Dispose every frame: its memory goes back to the pool.


MINIMUM VIABLE PROJECT TEMPLATE
===============================
    <Project Sdk="Microsoft.NET.Sdk">
      <PropertyGroup>
        <OutputType>Exe</OutputType>
        <TargetFramework>net10.0</TargetFramework>
      </PropertyGroup>
      <ItemGroup>
        <PackageReference
          Include="CodeBrix.VideoPlayback.Streaming.MitLicenseForever"
          Version="(latest)" />
        <!-- the sound engine for Windows, Linux and macOS -->
        <PackageReference
          Include="CodeBrix.Audio.MitLicenseForever"
          Version="(latest)" />
      </ItemGroup>
    </Project>

Program.cs is example 1. Replace (latest) with the versions nuget.org shows.


PERFORMANCE TIPS
================
  - Reuse one session for one screen: Open closes what was open and keeps the
    picture memory.
  - A short delay: lower BufferTime. 100 ms is fine in a quiet local network.
    Zero is allowed and shows every picture as soon as it can; every
    unevenness of the network is then visible.
  - Take the pictures quickly in a handler of Invalidated or FrameReady: they
    run on the thread that times the pictures.
  - For a wall of many streams set DecoderThreads to 1 or 2 per session, and
    PlayAudio to false for those that are not heard.
  - Pause still receives and decodes. For a hidden window that stays hidden,
    Stop saves the traffic; Play brings the stream back.


COMMON PITFALLS TO AVOID
========================
  - Waiting for an exception from Open when the server is down. There is none.
    Look at State and LastError.
  - Treating Waiting as the end. It is not; the session is still trying. Call
    Stop when the user wants it to end.
  - Touching controls in an event handler directly. The events come on
    background threads.
  - Not seeing why there is no sound: look at SoundError. Mostly the
    application lacks the CodeBrix.Audio package.
  - Accepting every certificate with ServerCertificateCheck = (_, _, _, _) =>
    true. That gives the protection away; use the fingerprint.
  - Sending a password or token over http:// or rtsp:// through the internet.
    Everybody on the way can read a Basic login and a token. Use https:// or
    rtsps://.
  - Setting a password without a user name, or a user name together with a
    bearer token: both are refused.
  - Showing the address the user typed. Show session.Address, which has no
    secrets in it.
  - Changing an options object after the session was created. The session has
    its own copy; create a new session.


WHAT THIS PACKAGE DOES NOT DO
=============================
  - No HLS, DASH, WebRTC, RTMP or SRT.
  - No H.264, H.265, AV1, AAC or other codecs than VP8, VP9 and Opus. RTSP is
    VP8 and Opus only.
  - No files, no seeking, no recording. Files play with VideoPlaybackSession.
  - No sending and no server: see CodeBrix.VideoEncoding.Streaming.
  - No drawing by itself: that is what the presenters are for.


WORKING EXAMPLES ON GITHUB
==========================
https://github.com/ellisnet/CodeBrix.VideoPlayback.Streaming/tree/main/tests/CodeBrix.VideoPlayback.Streaming.Tests

    LivePlaybackSessionTests.cs   all protocols, pause, stop, volume, stalls,
                                  the end of a stream
    LoginTests.cs                 passwords, tokens, certificates
    RedirectTests.cs              what is followed and what is not
    ReconnectTests.cs             server restart, a stream that begins later,
                                  another picture size
    Support/Viewer.cs             taking frames from the presenter
    Support/Broadcast.cs          a small sender to try things with


QUICK REFERENCE CARD
====================
    var session = new LivePlaybackSession(new LivePlaybackOptions
    {
        UserName = "...", Password = "...",       // or BearerToken = "..."
        ServerCertificateFingerprint = "...",     // own certificate only
        BufferTime = TimeSpan.FromMilliseconds(300)
    });
    view.Attach(session.Presenter);               // Skia or GraphicsCore
    session.StateChanged += ...                   // State, LastError
    session.Open("rtsps://host/path");            // returns at once
    session.Play();
    session.Pause();   session.Play();            // goes on live
    session.Volume = 0.5f;   session.IsMuted = true;
    session.GetStatistics().Delay
    session.Stop();    session.Play();            // connects again
    session.Dispose();

================================================================================
