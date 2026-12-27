using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CodeBrix.Audio.Wave;
using CodeBrix.VideoEncoding.Streaming.Core;
using CodeBrix.VideoPlayback.Playback;
using CodeBrix.VideoPlayback.Streaming.Tests.Support;
using CodeBrix.VideoProcessing.Core.Encoding;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoPlayback.Streaming.Tests;

/// <summary>The whole way: a sender with real encoders, a server, the network of this computer, a session, a presenter.</summary>
public class LivePlaybackSessionTests
{
    [Theory]
    [InlineData("http", VideoCodecIds.Vp8)]
    [InlineData("http", VideoCodecIds.Vp9)]
    [InlineData("https", VideoCodecIds.Vp8)]
    [InlineData("rtsp", VideoCodecIds.Vp8)]
    [InlineData("rtsps", VideoCodecIds.Vp8)]
    public async Task Open_shows_the_pictures_that_were_sent(string scheme, string codec)
    {
        //Arrange
        await using Broadcast broadcast = new Broadcast(codec).Start();
        await using StreamHost host = new StreamHost(scheme).Add(broadcast.Stream);

        //Act
        using Viewer viewer = await Viewer.WatchAsync(host.Url(), new LivePlaybackOptions { ServerCertificateFingerprint = host.Fingerprint });
        await viewer.SeesAsync(30);
        LivePlaybackStatistics statistics = viewer.Session.GetStatistics();

        //Assert
        List<Viewer.Seen> pictures = viewer.Pictures.ToList();
        CheckPictures(pictures);
        viewer.Session.State.Should().Be(LivePlaybackState.Playing);
        viewer.Session.LastError.Should().BeNull();
        viewer.Session.SoundError.Should().BeNull();
        viewer.Session.VideoStreamInfo.Width.Should().Be(160);
        viewer.Output.Levels.Count(level => level.Level > 0.2).Should().BeGreaterThan(50);
        statistics.BytesReceived.Should().BeGreaterThan(1000);
        statistics.FramesReceived.Should().BeGreaterThanOrEqualTo(statistics.FramesDecoded);
        statistics.FramesPresented.Should().BeGreaterThanOrEqualTo(30);
        statistics.PacketsLost.Should().Be(0);
        statistics.Reconnects.Should().Be(0);
        statistics.Delay.TotalMilliseconds.Should().BeInRange(150, 900);
    }

    [Fact]
    public async Task Open_receives_rtsp_over_udp()
    {
        //Arrange
        await using Broadcast broadcast = new Broadcast().Start();
        await using StreamHost host = new StreamHost("rtsp").Add(broadcast.Stream);

        //Act
        using Viewer viewer = await Viewer.WatchAsync(host.Url(), new LivePlaybackOptions { UseUdp = true });

        //Assert
        CheckPictures(viewer.Pictures.ToList());
        broadcast.Stream.GetViewers().Single().Transport.Should().Be(ViewerTransport.RtspUdp);
    }

    [Fact]
    public async Task Open_plays_a_stream_without_sound()
    {
        //Arrange
        await using Broadcast broadcast = new Broadcast(hasSound: false).Start();
        await using StreamHost host = new StreamHost("http").Add(broadcast.Stream);

        //Act
        using Viewer viewer = await Viewer.WatchAsync(host.Url());

        //Assert
        CheckPictures(viewer.Pictures.ToList());
        viewer.Output.Should().BeNull();
    }

    [Fact]
    public async Task Without_a_sound_engine_the_pictures_still_play()
    {
        //Arrange
        SharedAudioOutput.Shutdown();
        SharedAudioOutput.UseEngineFactory(() => throw new DllNotFoundException("no such library"));
        await using Broadcast broadcast = new Broadcast().Start();
        await using StreamHost host = new StreamHost("http").Add(broadcast.Stream);
        using LivePlaybackSession session = new LivePlaybackSession();

        //Act
        session.Open(host.Url());
        session.Play();
        await Wait.Until(() => session.GetStatistics().FramesPresented > 10, "pictures");

        //Assert
        session.State.Should().Be(LivePlaybackState.Playing);
        session.SoundError.Message.Should().Contain("CodeBrix.Audio package");
    }

    [Fact]
    public async Task Open_shows_the_first_picture_before_Play()
    {
        //Arrange
        await using Broadcast broadcast = new Broadcast().Start();
        await using StreamHost host = new StreamHost("http").Add(broadcast.Stream);
        using Viewer viewer = new Viewer();
        int opened = 0;
        viewer.Session.MediaOpened += (_, _) => Interlocked.Increment(ref opened);

        //Act
        viewer.Session.Open(host.Url());
        await Wait.Until(() => viewer.Session.GetStatistics().FramesDecoded > 25, "the stream");

        //Assert
        viewer.Pictures.Count.Should().Be(1);
        viewer.Session.State.Should().Be(LivePlaybackState.Paused);
        viewer.Output.Levels.Max(level => level.Level).Should().Be(0);
        opened.Should().Be(1);
    }

    [Fact]
    public async Task Sound_and_pictures_stay_in_step()
    {
        //Arrange
        await using Broadcast broadcast = new Broadcast(flashes: true).Start();
        await using StreamHost host = new StreamHost("rtsp").Add(broadcast.Stream);

        //Act
        using Viewer viewer = await Viewer.WatchAsync(host.Url());
        await viewer.SeesAsync(110);

        //Assert
        List<TimeSpan> flashes = viewer.Pictures.Where(picture => picture.Luma < 28).Select(picture => picture.Shown).ToList();
        List<TimeSpan> tones = Beginnings(viewer.Output.Levels);
        flashes.Count.Should().BeGreaterThanOrEqualTo(3);
        List<double> errors = flashes.Select(flash => tones.Select(tone => (flash - tone).TotalMilliseconds).MinBy(Math.Abs)).ToList();

        // One 10 ms block of sound, and what the threads of a busy computer add. Nobody notices less than 80.
        errors.Order().ElementAt(errors.Count / 2).Should().BeInRange(-40, 40);
    }

    [Fact]
    public async Task Playback_catches_up_smoothly_after_the_network_was_stuck()
    {
        //Arrange
        await using Broadcast broadcast = new Broadcast().Start();
        await using StreamHost host = new StreamHost("http").Add(broadcast.Stream);
        using Viewer viewer = await Viewer.WatchAsync(host.Url(), new LivePlaybackOptions { BufferTime = TimeSpan.FromMilliseconds(200) });

        //Act
        broadcast.IsStuck = true;
        await viewer.ReachesAsync(LivePlaybackState.Buffering);
        broadcast.IsStuck = false;
        await viewer.ReachesAsync(LivePlaybackState.Playing);
        int before = viewer.Pictures.Count;
        TimeSpan delayAfterStall = viewer.Session.GetStatistics().Delay;
        await viewer.SeesAsync(100);
        LivePlaybackStatistics statistics = viewer.Session.GetStatistics();

        //Assert
        statistics.Stalls.Should().BeGreaterThanOrEqualTo(1);
        statistics.TargetDelay.Should().BeGreaterThan(TimeSpan.FromMilliseconds(200));
        statistics.Delay.Should().BeLessThan(delayAfterStall);
        List<Viewer.Seen> pictures = viewer.Pictures.Skip(before).ToList();
        CheckPictures(pictures);
    }

    [Fact]
    public async Task Pause_holds_the_picture_and_Play_goes_on_at_the_live_point()
    {
        //Arrange
        await using Broadcast broadcast = new Broadcast().Start();
        await using StreamHost host = new StreamHost("http").Add(broadcast.Stream);
        using Viewer viewer = await Viewer.WatchAsync(host.Url());

        //Act
        viewer.Session.Pause();
        await viewer.ReachesAsync(LivePlaybackState.Paused);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        int whilePaused = viewer.Pictures.Count;
        await Task.Delay(1000, TestContext.Current.CancellationToken);
        int afterASecond = viewer.Pictures.Count;
        TimeSpan last = viewer.Pictures.Last().Timestamp;
        viewer.Session.Play();
        await viewer.SeesAsync(5);

        //Assert
        afterASecond.Should().Be(whilePaused);
        viewer.Pictures.First(picture => picture.Timestamp > last).Timestamp.Should().BeGreaterThan(last + TimeSpan.FromMilliseconds(800));
        viewer.Session.GetStatistics().Reconnects.Should().Be(0);
    }

    [Fact]
    public async Task Stop_ends_the_connection_and_Play_makes_a_new_one()
    {
        //Arrange
        await using Broadcast broadcast = new Broadcast().Start();
        await using StreamHost host = new StreamHost("http").Add(broadcast.Stream);
        using Viewer viewer = await Viewer.WatchAsync(host.Url());

        //Act
        viewer.Session.Stop();
        LivePlaybackState stopped = viewer.Session.State;
        long presented = viewer.Session.GetStatistics().FramesPresented;
        await Wait.Until(() => !broadcast.Stream.HasViewers, "the viewer to go");
        viewer.Session.Play();
        await viewer.SeesAsync(10);

        //Assert
        stopped.Should().Be(LivePlaybackState.Stopped);
        presented.Should().BeGreaterThanOrEqualTo(10);
        viewer.Session.State.Should().Be(LivePlaybackState.Playing);
    }

    [Fact]
    public async Task Volume_and_IsMuted_change_the_sound()
    {
        //Arrange
        await using Broadcast broadcast = new Broadcast().Start();
        await using StreamHost host = new StreamHost("http").Add(broadcast.Stream);
        using Viewer viewer = await Viewer.WatchAsync(host.Url());

        //Act
        viewer.Session.Volume = 0.5f;
        double half = await LevelAsync(viewer);
        viewer.Session.IsMuted = true;
        double muted = await LevelAsync(viewer);

        //Assert
        half.Should().BeApproximately(0.25 / Math.Sqrt(2), 0.03);
        muted.Should().Be(0);
        viewer.Session.Volume.Should().Be(0.5f);
    }

    [Fact]
    public async Task The_end_of_the_stream_is_told_when_it_is_not_to_be_opened_again()
    {
        //Arrange
        await using Broadcast broadcast = new Broadcast().Start();
        await using StreamHost host = new StreamHost("rtsp").Add(broadcast.Stream);
        using Viewer viewer = await Viewer.WatchAsync(host.Url(), new LivePlaybackOptions { AutoReconnect = false });
        int ended = 0;
        viewer.Session.PlaybackEnded += (_, _) => Interlocked.Increment(ref ended);

        //Act
        broadcast.Stream.Complete();
        await viewer.ReachesAsync(LivePlaybackState.Stopped);
        await Wait.Until(() => ended == 1, "the event");

        //Assert
        viewer.Session.LastError.Should().BeNull();
        viewer.Session.IsOpen.Should().BeTrue();
    }

    [Fact]
    public async Task Pictures_that_are_too_large_are_a_failure()
    {
        //Arrange
        await using Broadcast broadcast = new Broadcast().Start();
        await using StreamHost host = new StreamHost("http").Add(broadcast.Stream);
        using Viewer viewer = new Viewer(new LivePlaybackOptions { FrameSizeLimit = 100 * 50 });
        MediaFailedEventArgs failed = null;
        viewer.Session.MediaFailed += (_, e) => failed = e;

        //Act
        viewer.Session.Open(host.Url());
        await Wait.Until(() => Volatile.Read(ref failed) != null, "the failure");

        //Assert
        failed.Message.Should().Contain("larger than allowed");
        viewer.Session.State.Should().Be(LivePlaybackState.Failed);
    }

    [Fact]
    public async Task An_exception_from_a_handler_does_not_end_the_stream()
    {
        //Arrange
        await using Broadcast broadcast = new Broadcast().Start();
        await using StreamHost host = new StreamHost("http").Add(broadcast.Stream);
        using Viewer viewer = new Viewer();
        viewer.Session.StateChanged += (_, _) => throw new InvalidOperationException("state");
        viewer.Session.FrameReady += (_, _) => throw new InvalidOperationException("frame");
        viewer.Session.Presenter.Invalidated += (_, _) => throw new InvalidOperationException("presenter");

        //Act
        viewer.Session.Open(host.Url());
        viewer.Session.Play();
        await viewer.SeesAsync(10);

        //Assert
        viewer.Session.State.Should().Be(LivePlaybackState.Playing);
    }

    [Fact]
    public async Task Dispose_can_be_called_from_a_handler()
    {
        //Arrange
        await using Broadcast broadcast = new Broadcast().Start();
        await using StreamHost host = new StreamHost("http").Add(broadcast.Stream);
        using Viewer viewer = new Viewer();
        viewer.Session.FrameReady += (_, _) => viewer.Session.Dispose();

        //Act
        viewer.Session.Open(host.Url());
        viewer.Session.Play();
        await viewer.SeesAsync(1);
        await Wait.Until(() => !broadcast.Stream.HasViewers, "the viewer to go");

        //Assert
        viewer.Session.State.Should().Be(LivePlaybackState.Stopped);
        Assert.Throws<ObjectDisposedException>(() => viewer.Session.Open(host.Url()));
    }

    [Fact]
    public void Open_refuses_what_is_no_address_without_repeating_it()
    {
        //Arrange
        using LivePlaybackSession session = new LivePlaybackSession();

        //Act
        ArgumentException failure = Assert.Throws<ArgumentException>(() => session.Open("ftp://anna:secret@example.com/live"));

        //Assert
        failure.Message.Should().NotContain("secret");
        session.IsOpen.Should().BeFalse();
    }

    [Fact]
    public void Open_refuses_udp_with_encryption()
    {
        //Arrange
        using LivePlaybackSession session = new LivePlaybackSession(new LivePlaybackOptions { UseUdp = true });

        //Act
        Action open = () => session.Open("rtsps://example.com/live");

        //Assert
        open.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Play_needs_an_address()
    {
        //Arrange
        using LivePlaybackSession session = new LivePlaybackSession();

        //Act
        Action play = session.Play;

        //Assert
        play.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Address_shows_no_secrets()
    {
        //Arrange
        using LivePlaybackSession session = new LivePlaybackSession(new LivePlaybackOptions { AutoReconnect = false });

        //Act
        session.Open("http://anna:secret@127.0.0.1:1/live?token=hidden");

        //Assert
        session.Address.Should().Be("http://127.0.0.1:1/live");
    }

    private static void CheckPictures(List<Viewer.Seen> pictures)
    {
        for (int i = 1; i < pictures.Count; i++)
        {
            // The brightness tells which picture it is, and the timestamp has to agree with it.
            double passed = (pictures[i].Timestamp - pictures[i - 1].Timestamp).TotalMilliseconds;
            int steps = (int)Math.Round(passed / (1000.0 / Broadcast.FrameRate));
            passed.Should().BeApproximately(steps * 1000.0 / Broadcast.FrameRate, 2);
            ((pictures[i - 1].Index + steps) % TestPicture.Cycle).Should().Be(pictures[i].Index);
        }

        foreach (Viewer.Seen picture in pictures)
        {
            TestPicture.IndexOf(picture.Luma).Should().BeApproximately(picture.Index, 0.35);
            picture.LeftBlue.Should().BeApproximately(100, 4);
            picture.RightBlue.Should().BeApproximately(160, 4);
            picture.LeftRed.Should().BeApproximately(170, 4);
            picture.RightRed.Should().BeApproximately(90, 4);
        }
    }

    private static List<TimeSpan> Beginnings(List<(TimeSpan Time, double Level)> levels)
    {
        List<TimeSpan> beginnings = new List<TimeSpan>();
        for (int i = 1; i < levels.Count; i++)
        {
            if (levels[i].Level > 0.15 && levels[i - 1].Level <= 0.15) beginnings.Add(levels[i].Time);
        }

        return beginnings;
    }

    private static async Task<double> LevelAsync(Viewer viewer)
    {
        await Task.Delay(100, TestContext.Current.CancellationToken);
        int from = viewer.Output.Levels.Count;
        await Task.Delay(300, TestContext.Current.CancellationToken);
        return viewer.Output.Levels.Skip(from).Select(level => level.Level).Order().ElementAt(10);
    }
}
