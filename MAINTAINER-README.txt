================================================================================
MAINTAINER-README: CodeBrix.VideoPlayback.Streaming
Notes for people and agents MAINTAINING this repository - not for package
consumers
================================================================================

If you are CONSUMING the NuGet package, stop reading and open AGENT-README.txt
instead. Everything below is about the repository itself: how it is laid out,
how it builds, how it is tested, how it is packaged, how it works inside, and
the conventions the source follows.


PURPOSE AND SCOPE
=================
PackageId:      CodeBrix.VideoPlayback.Streaming.MitLicenseForever
Assembly:       CodeBrix.VideoPlayback.Streaming (net10.0)
Project:        src/CodeBrix.VideoPlayback.Streaming/CodeBrix.VideoPlayback.Streaming.csproj
License:        MIT (LICENSE)
Consumer doc:   AGENT-README.txt

The receiving end of a live stream. It joins four packages and adds what none
of them has: a live WebM reader, a live clock, and a sound feed that can catch
up. RTSP itself is in CodeBrix.VideoEncoding.Streaming.Core, the codecs are in
CodeBrix.VideoEncoding.Vpx and CodeBrix.Audio.Opus, frames and the presenters'
mailbox are in CodeBrix.VideoPlayback. All are nuget.org package references,
never project references.


REPOSITORY LAYOUT
=================
src/CodeBrix.VideoPlayback.Streaming/
    LivePlaybackSession.cs    the public face; one LivePlayer at a time
    LivePlaybackOptions.cs, LivePlaybackState.cs, LivePlaybackStatistics.cs,
    LivePlaybackException.cs
    LivePlayer.cs             one opened address: the connection loop, the state
    Sources/                  ILiveSource and its two kinds (HTTP, RTSP), the
                              address, the certificate fingerprint, MediaPacket
    WebM/                     LiveWebMReader and what it needs
    Timing/                   LiveClock, ArrivalTracker
    Sound/                    SoundFeed, TimeStretcher, ISoundOutput
    Video/                    VideoPipeline, VideoPacketQueue, FrameConverter
    InternalsVisibleTo.cs     -> the test project
tests/CodeBrix.VideoPlayback.Streaming.Tests/   xUnit v3 test project

Every public type is in the root namespace, so consumers need one using. The
folders' namespaces hold internal types only.

Root files. In the .slnx "Solution Items" folder: .gitignore, AGENT-README.txt,
EXTRAS-README.txt, global.json, icon-codebrix-128.png, LICENSE,
MAINTAINER-README.txt, README-INDEX.txt, README.md, THIRD-PARTY-NOTICES.txt.
Beside them: .gitattributes (LF everywhere) and the eight AI-agent pointer
files, which are byte-for-byte copies shared by the whole family and are never
edited here.

global.json does two things: it selects the Microsoft.Testing.Platform test
runner, and it PINS THE .NET SDK to a .NET 10 one (rolling forward to later
feature bands, never to a preview). Keep both parts.


BUILDING
========
    dotnet build --configuration Release CodeBrix.VideoPlayback.Streaming.slnx

0 warnings, 0 errors. GenerateDocumentationFile is on, so CS1591 is fixed by
writing the doc comment, never with NoWarn.


TESTING
=======
xUnit v3 + SilverAssertions. The test runner IS Microsoft.Testing.Platform,
selected by the root global.json - do not delete it; without it `dotnet test`
falls back to the VSTest bridge, which fails on the .NET 10 SDK.

    dotnet test --solution CodeBrix.VideoPlayback.Streaming.slnx
    dotnet test --solution CodeBrix.VideoPlayback.Streaming.slnx -c Release

If `dotnet test --solution` reports zero tests, run the test assembly directly:

    dotnet tests/CodeBrix.VideoPlayback.Streaming.Tests/bin/Release/net10.0/CodeBrix.VideoPlayback.Streaming.Tests.dll

The tests use the loopback network with ports the system picks. They encode
their own pictures and sound and serve them with the servers of
CodeBrix.VideoEncoding.Streaming.Core. No media file, window or sound device is
used. No coverage collector is referenced.

The end-to-end tests play in real time, so they run one after the other
(Support/TestAssembly.cs) and take a while. Everything about timing that needs
exact numbers is in LiveClockTests and SoundFeedTests, where the time is made
up. Put new timing tests there.

Broadcast.cs writes into every picture, by its brightness, which one it is; the
tests compare that with the timestamp the picture arrives with. Keep it so: it
finds a picture at the wrong time, which "some picture came" does not.

LateReportSender.cs is an RTSP server written by hand, because the family's own
server always reports before the first packet and so never moves a track.


PACKAGING / PUBLISHING
======================
The csproj carries the family's canonical date-stamped version block
(1.<years since 2026>.<day of year>.<minute of day>, UTC); never hardcode a
<Version>. GeneratePackageOnBuild is on, so every build drops a fresh .nupkg in
src/CodeBrix.VideoPlayback.Streaming/bin/<Configuration>/.

The package contains the assembly, its XML documentation, the icon, README.md,
AGENT-README.txt and THIRD-PARTY-NOTICES.txt. Jeremy publishes. The package of
CodeBrix.VideoEncoding.Streaming.Core that the csproj names has to be on
nuget.org first.


HOW IT WORKS
============
LivePlayer runs a loop: make an ILiveSource, connect, take packets until it
ends, decide whether and when to try again. Every packet gets its PLAYBACK TIME
from LiveClock and goes to VideoPipeline or SoundFeed. Nothing behind the clock
knows about connections: playback time runs through all of them.

LiveClock is the heart. ArrivalTracker finds, per track, the smallest delay of
the last ten seconds between media time and arrival: that is the live point.
Playback aims at BufferTime behind it.
  - Nothing left to play: the clock stands still, and goes on when there is a
    buffer again. A track that sends seldom is allowed its usual interval.
  - Behind (or ahead) by a little: five percent faster (or slower).
  - Behind by more than MaxDelay: a jump, once the newest media are there.
  - After a stall the aim is somewhat later for a while.
  - After a new connection the rest of the old one is played first.
  - Two tracks: the one that arrives later decides, or it would never be heard.
  - A track whose times go BACK has been corrected by a report of the sender
    (RTSP senders that report late do this, and times below zero are normal
    then). Its arrival history is forgotten, and playback stands still until the
    buffer is right again. No picture is kept from the decoder for it.

SoundFeed is handed to PacketAudioPlayer both as the packet source and as the
decoder. So it decides on the sound thread what is heard in the next 10 ms:
silence, sound, or concealment. While it plays, it tells the clock which moment
it has reached, and the clock follows, because the sound device's speed differs
from the computer's clock. The feed also does the catching up: TimeStretcher
takes out or repeats one period of the wave, so the pitch stays.
Times in the feed are those of the first sample a packet decodes to. WebM's
CodecDelay and the RTSP reports already account for the encoder's look-ahead,
therefore no pre-skip is discarded.

VideoPipeline has two threads. One decodes up to three pictures ahead, the other
shows each at its moment and drops those that are overdue. VideoPacketQueue
drops up to a key frame after a loss, and when the decoder has fallen behind.

HttpLiveSource follows redirects itself, because the handler of .NET would not
apply the rules for the login. LiveWebMReader does not track nesting: every ID
it needs occurs at one level only. Sizes from the network are checked before
memory is reserved.

THE ORDER OF LOCKS: LivePlaybackSession, then LivePlayer, then LiveClock.
Events are raised under none of them. The sound thread takes only the lock of
the feed's queue and that of the clock.

SECRETS: a message, an exception or a property for display never contains an
address other than LiveAddress.SafeUrl. RedirectTests and LoginTests check it.


CODING CONVENTIONS
==================
The family's: usings at the top, System first; file-scoped namespaces; one type
per file; no nullable reference annotations, no global usings; XML docs on every
public member; comments say why. Test methods are named Member_does_something
and have //Arrange //Act //Assert or are one expression.

Nothing is allocated per picture or per block of sound except what the decoders
allocate. SoundFeedTests checks the sound thread.


PROVENANCE / VENDORED SOURCES
=============================
None. Everything was written for this repository from public specifications
(RFC 9559 and the WebM guidelines for the container, RFC 7845 for Opus).


NOTES
=====
- CodeBrix.VideoPlayback's own WebM reader is for files and does not read VP8 or
  VP9; that is why there is another one here.
- The delay from the camera cannot be shown as long as the RTSP receiver does
  not tell the sender's clock.
- The RTSP client logs in with Basic and Digest only, so a bearer token travels
  as a password there.
