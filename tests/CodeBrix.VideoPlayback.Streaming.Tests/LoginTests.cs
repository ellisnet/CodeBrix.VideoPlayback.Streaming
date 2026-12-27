using System;
using System.Linq;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core;
using CodeBrix.VideoPlayback.Streaming.Tests.Support;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoPlayback.Streaming.Tests;

public class LoginTests
{
    private const string User = "anna";
    private const string Secret = "S\u00e9cret/42 %";

    [Theory]
    [InlineData("http", false)]
    [InlineData("https", true)]
    [InlineData("rtsp", false)]
    [InlineData("rtsps", true)]
    public async Task A_right_password_opens_the_stream(string scheme, bool isInAddress)
    {
        //Arrange
        await using Broadcast broadcast = new Broadcast().Start();
        await using StreamHost host = Protected(scheme).Add(broadcast.Stream);
        LivePlaybackOptions options = new LivePlaybackOptions { ServerCertificateFingerprint = host.Fingerprint };
        if (!isInAddress)
        {
            options.UserName = User;
            options.Password = Secret;
        }

        //Act
        using Viewer viewer = await Viewer.WatchAsync(host.Url(login: isInAddress ? $"{User}:{Uri.EscapeDataString(Secret)}" : null), options);

        //Assert
        viewer.Session.State.Should().Be(LivePlaybackState.Playing);
        viewer.Session.Address.Should().NotContain(User);
    }

    [Fact]
    public async Task A_password_works_with_digest_over_rtsp()
    {
        //Arrange
        await using Broadcast broadcast = new Broadcast().Start();
        await using StreamHost host = new StreamHost(
            "rtsp", new LiveServerOptions { UserName = User, Password = "plain", RtspLogin = RtspLoginMethods.Digest }).Add(broadcast.Stream);

        //Act
        using Viewer viewer = await Viewer.WatchAsync(host.Url(), new LivePlaybackOptions { UserName = User, Password = "plain" });

        //Assert
        viewer.Session.State.Should().Be(LivePlaybackState.Playing);
    }

    [Theory]
    [InlineData("http", "wrong-password")]
    [InlineData("rtsp", "wrong-password")]
    [InlineData("https", null)]
    [InlineData("rtsps", null)]
    public async Task A_refused_login_is_final_and_tells_no_secret(string scheme, string password)
    {
        //Arrange
        await using Broadcast broadcast = new Broadcast().Start();
        await using StreamHost host = Protected(scheme).Add(broadcast.Stream);
        using Viewer viewer = new Viewer(new LivePlaybackOptions
        {
            UserName = password == null ? null : User,
            Password = password,
            ServerCertificateFingerprint = host.Fingerprint,
            ReconnectDelay = TimeSpan.FromMilliseconds(10)
        });
        string failed = null;
        viewer.Session.MediaFailed += (_, e) => failed = e.Exception.ToString();

        //Act
        viewer.Session.Open(host.Url("/live?token=hidden-token"));
        viewer.Session.Play();
        await viewer.ReachesAsync(LivePlaybackState.Failed);
        await Wait.Until(() => failed != null, "the event");

        //Assert
        viewer.Session.LastError.IsLoginRefused.Should().BeTrue();
        viewer.Session.LastError.StatusCode.Should().Be(401);
        viewer.States.Should().NotContain(LivePlaybackState.Waiting);
        (failed + viewer.Session.Address).Should().NotContain("wrong-password");
        (failed + viewer.Session.Address).Should().NotContain("hidden-token");
    }

    [Fact]
    public async Task A_bearer_token_travels_in_the_header_over_http()
    {
        //Arrange
        await using Broadcast broadcast = new Broadcast().Start();
        TestHandler handler = new TestHandler(
            request => request.BearerToken == "abc.def" ? LiveServerReply.Watch(broadcast.Stream) : LiveServerReply.AskLogin());
        await using StreamHost host = new StreamHost("http", handler: handler);

        //Act
        using Viewer viewer = await Viewer.WatchAsync(host.Url(), new LivePlaybackOptions { BearerToken = "abc.def" });

        //Assert
        viewer.Session.State.Should().Be(LivePlaybackState.Playing);
        handler.Requests.Count.Should().Be(1);
    }

    [Fact]
    public async Task A_bearer_token_travels_as_a_password_over_rtsp()
    {
        //Arrange
        await using Broadcast broadcast = new Broadcast().Start();
        TestHandler handler = new TestHandler(
            request => request.Password == "abc.def" ? LiveServerReply.Watch(broadcast.Stream) : LiveServerReply.AskLogin());
        await using StreamHost host = new StreamHost("rtsp", handler: handler);

        //Act
        using Viewer viewer = await Viewer.WatchAsync(host.Url(), new LivePlaybackOptions { BearerToken = "abc.def" });

        //Assert
        viewer.Session.State.Should().Be(LivePlaybackState.Playing);
    }

    [Theory]
    [InlineData("http")]
    [InlineData("rtsp")]
    public async Task A_token_in_the_address_reaches_the_server_and_nobody_else(string scheme)
    {
        //Arrange
        await using Broadcast broadcast = new Broadcast().Start();
        TestHandler handler = new TestHandler(
            request => request.GetQueryValue("token") == "abc" ? LiveServerReply.Watch(broadcast.Stream) : LiveServerReply.Refuse(403));
        await using StreamHost host = new StreamHost(scheme, handler: handler);

        //Act
        using Viewer viewer = await Viewer.WatchAsync(host.Url("/live?token=abc"));

        //Assert
        viewer.Session.Address.Should().Be(host.Url());
    }

    [Theory]
    [InlineData("https")]
    [InlineData("rtsps")]
    public async Task A_certificate_nobody_has_signed_is_not_accepted_by_itself(string scheme)
    {
        //Arrange
        await using Broadcast broadcast = new Broadcast().Start();
        await using StreamHost host = new StreamHost(scheme).Add(broadcast.Stream);
        using Viewer viewer = new Viewer();

        //Act
        viewer.Session.Open(host.Url());
        await viewer.ReachesAsync(LivePlaybackState.Waiting);

        //Assert
        viewer.Session.LastError.Message.Should().Contain("certificate");
        viewer.Pictures.Count.Should().Be(0);
    }

    [Theory]
    [InlineData("https")]
    [InlineData("rtsps")]
    public async Task Another_certificate_than_the_expected_one_is_not_accepted(string scheme)
    {
        //Arrange
        await using Broadcast broadcast = new Broadcast().Start();
        await using StreamHost host = new StreamHost(scheme).Add(broadcast.Stream);
        using Viewer viewer = new Viewer(new LivePlaybackOptions { ServerCertificateFingerprint = new string('a', 64) });

        //Act
        viewer.Session.Open(host.Url());
        await viewer.ReachesAsync(LivePlaybackState.Waiting);

        //Assert
        viewer.Pictures.Count.Should().Be(0);
    }

    [Theory]
    [InlineData("https")]
    [InlineData("rtsps")]
    public async Task ServerCertificateCheck_decides(string scheme)
    {
        //Arrange
        await using Broadcast broadcast = new Broadcast().Start();
        await using StreamHost host = new StreamHost(scheme).Add(broadcast.Stream);
        LivePlaybackOptions options = new LivePlaybackOptions
        {
            ServerCertificateCheck = (_, certificate, _, _) => certificate.Subject == "CN=localhost"
        };

        //Act
        using Viewer viewer = await Viewer.WatchAsync(host.Url(), options);

        //Assert
        viewer.Session.State.Should().Be(LivePlaybackState.Playing);
    }

    private static StreamHost Protected(string scheme) => new StreamHost(scheme, new LiveServerOptions { UserName = User, Password = Secret });
}
