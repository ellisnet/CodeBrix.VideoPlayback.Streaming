using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core;
using CodeBrix.VideoPlayback.Streaming.Tests.Support;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoPlayback.Streaming.Tests;

public class ReconnectTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromMilliseconds(100);

    [Theory]
    [InlineData("http")]
    [InlineData("rtsp")]
    public async Task The_session_connects_again_after_a_server_restart_and_takes_another_picture_size(string scheme)
    {
        //Arrange
        await using Broadcast before = new Broadcast().Start();
        StreamHost first = new StreamHost(scheme).Add(before.Stream);
        int port = first.Port;
        using Viewer viewer = await Viewer.WatchAsync(first.Url(), new LivePlaybackOptions { ReconnectDelay = Soon });
        int sizeChanges = 0;
        int opened = 0;
        viewer.Session.VideoStreamInfoChanged += (_, _) => Interlocked.Increment(ref sizeChanges);
        viewer.Session.MediaOpened += (_, _) => Interlocked.Increment(ref opened);

        //Act
        await first.DisposeAsync();
        await viewer.ReachesAsync(LivePlaybackState.Waiting);
        LivePlaybackException error = viewer.Session.LastError;
        int seen = viewer.Pictures.Count;
        await using Broadcast after = new Broadcast(width: 320, height: 192).Start();
        await using StreamHost second = new StreamHost(scheme, new LiveServerOptions { Port = port }).Add(after.Stream);
        await Wait.Until(() => viewer.Pictures.Count(picture => picture.Width == 320) > 10, "the larger pictures");

        //Assert
        error.Should().NotBeNull();
        viewer.Session.State.Should().Be(LivePlaybackState.Playing);
        viewer.Session.LastError.Should().BeNull();
        viewer.Session.VideoStreamInfo.Height.Should().Be(192);
        viewer.Session.GetStatistics().Reconnects.Should().Be(1);
        viewer.Pictures.Zip(viewer.Pictures.Skip(1), (one, next) => next.Timestamp > one.Timestamp).Should().NotContain(false);
        viewer.Output.Levels.TakeLast(20).Max(level => level.Level).Should().BeGreaterThan(0.2);
        sizeChanges.Should().Be(1);
        opened.Should().Be(0);
        seen.Should().BeGreaterThan(0);
    }

    [Theory]
    [InlineData("http")]
    [InlineData("rtsp")]
    public async Task The_session_waits_for_a_stream_that_has_not_begun(string scheme)
    {
        //Arrange
        await using StreamHost host = new StreamHost(scheme);
        using Viewer viewer = new Viewer(new LivePlaybackOptions { ReconnectDelay = Soon });
        viewer.Session.Open(host.Url());
        viewer.Session.Play();
        await viewer.ReachesAsync(LivePlaybackState.Waiting);
        int status = viewer.Session.LastError.StatusCode;

        //Act
        await using Broadcast broadcast = new Broadcast().Start();
        host.Add(broadcast.Stream);
        await viewer.SeesAsync(10);

        //Assert
        status.Should().Be(404);
        viewer.Session.State.Should().Be(LivePlaybackState.Playing);
        viewer.Session.GetStatistics().Reconnects.Should().Be(0);
    }

    [Fact]
    public async Task The_wait_grows_up_to_its_limit()
    {
        //Arrange
        TestHandler handler = new TestHandler(_ => LiveServerReply.Refuse(503));
        await using StreamHost host = new StreamHost("http", handler: handler);
        using Viewer viewer = new Viewer(new LivePlaybackOptions
        {
            ReconnectDelay = TimeSpan.FromMilliseconds(100),
            MaxReconnectDelay = TimeSpan.FromMilliseconds(400)
        });
        long started = System.Diagnostics.Stopwatch.GetTimestamp();

        //Act
        viewer.Session.Open(host.Url());
        await Wait.Until(() => handler.Requests.Count == 6, "six attempts");

        //Assert - 100, 200, 400, 400, 400
        System.Diagnostics.Stopwatch.GetElapsedTime(started).Should().BeGreaterThan(TimeSpan.FromMilliseconds(1450));
        viewer.Session.LastError.Message.Should().Contain("busy");
    }

    [Fact]
    public async Task Without_AutoReconnect_a_failure_is_final()
    {
        //Arrange
        await using StreamHost host = new StreamHost("http");
        using Viewer viewer = new Viewer(new LivePlaybackOptions { AutoReconnect = false });

        //Act
        viewer.Session.Open(host.Url());
        await viewer.ReachesAsync(LivePlaybackState.Failed);

        //Assert
        viewer.Session.LastError.StatusCode.Should().Be(404);
        viewer.Session.IsOpen.Should().BeTrue();
    }

    [Fact]
    public async Task A_server_that_says_nothing_is_given_up()
    {
        //Arrange
        using TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using Viewer viewer = new Viewer(new LivePlaybackOptions { ConnectTimeout = TimeSpan.FromMilliseconds(300) });

        //Act
        viewer.Session.Open($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/live");
        await viewer.ReachesAsync(LivePlaybackState.Waiting);

        //Assert
        viewer.Session.LastError.Message.Should().Contain("did not answer in time");
    }

    [Fact]
    public async Task A_connection_on_which_nothing_comes_any_more_is_given_up()
    {
        //Arrange
        await using Broadcast broadcast = new Broadcast().Start();
        await using StreamHost host = new StreamHost("http").Add(broadcast.Stream);
        using Viewer viewer = await Viewer.WatchAsync(
            host.Url(), new LivePlaybackOptions { ReceiveTimeout = TimeSpan.FromMilliseconds(700), ReconnectDelay = Soon });

        //Act
        broadcast.IsStuck = true;
        await viewer.ReachesAsync(LivePlaybackState.Waiting);
        string message = viewer.Session.LastError.Message;
        broadcast.IsStuck = false;
        await viewer.SeesAsync(10);

        //Assert
        message.Should().Contain("not sent anything for too long");
        viewer.Session.GetStatistics().Reconnects.Should().BeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task A_page_that_is_no_stream_is_explained()
    {
        //Arrange
        TestHandler handler = new TestHandler(_ => LiveServerReply.Content(200, "text/html", "<html><body>Hello</body></html>"u8.ToArray()));
        await using StreamHost host = new StreamHost("http", handler: handler);
        using Viewer viewer = new Viewer();

        //Act
        viewer.Session.Open(host.Url());
        await viewer.ReachesAsync(LivePlaybackState.Waiting);

        //Assert
        viewer.Session.LastError.Message.Should().Be("The server does not send a live WebM stream.");
    }
}
