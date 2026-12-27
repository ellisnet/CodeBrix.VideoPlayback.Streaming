using System;
using System.Linq;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core;
using CodeBrix.VideoPlayback.Streaming.Tests.Support;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoPlayback.Streaming.Tests;

public class RedirectTests
{
    [Theory]
    [InlineData("http", "http")]
    [InlineData("http", "https")]
    [InlineData("rtsp", "rtsp")]
    public async Task A_redirect_on_the_same_host_is_followed_with_the_login(string from, string to)
    {
        //Arrange
        await using Broadcast broadcast = new Broadcast().Start();
        TestHandler target = new TestHandler(
            request => request.Password == "secret" ? LiveServerReply.Watch(broadcast.Stream) : LiveServerReply.AskLogin());
        await using StreamHost second = new StreamHost(to, handler: target);
        await using StreamHost first = new StreamHost(from, handler: new TestHandler(_ => LiveServerReply.Redirect(second.Url("/there"))));

        //Act
        using Viewer viewer = await Viewer.WatchAsync(
            first.Url(), new LivePlaybackOptions { UserName = "anna", Password = "secret", ServerCertificateFingerprint = second.Fingerprint });

        //Assert
        viewer.Session.State.Should().Be(LivePlaybackState.Playing);
        target.Requests.Last().Path.Should().Be("/there");
    }

    [Theory]
    [InlineData("http", false)]
    [InlineData("http", true)]
    [InlineData("rtsp", false)]
    public async Task A_redirect_to_another_host_does_not_take_the_login_along(string scheme, bool isBearer)
    {
        //Arrange
        TestHandler target = new TestHandler(_ => LiveServerReply.AskLogin());
        await using StreamHost second = new StreamHost(scheme, handler: target);
        await using StreamHost first = new StreamHost(scheme, handler: new TestHandler(
            request => request.HasLogin ? LiveServerReply.Redirect(second.Url(host: "localhost")) : LiveServerReply.AskLogin()));
        using Viewer viewer = new Viewer(isBearer
            ? new LivePlaybackOptions { BearerToken = "secret" }
            : new LivePlaybackOptions { UserName = "anna", Password = "secret" });

        //Act
        viewer.Session.Open(first.Url("/live?token=hidden"));
        await viewer.ReachesAsync(LivePlaybackState.Failed);

        //Assert
        target.Requests.Should().NotBeEmpty();
        target.Requests.Any(request => request.HasLogin).Should().BeFalse();
        target.Requests.Any(request => request.Query.Contains("hidden", StringComparison.Ordinal)).Should().BeFalse();
    }

    [Fact]
    public async Task A_redirect_from_encrypted_to_unencrypted_is_refused()
    {
        //Arrange
        TestHandler target = new TestHandler(_ => LiveServerReply.Refuse(404));
        await using StreamHost second = new StreamHost("http", handler: target);
        await using StreamHost first = new StreamHost("https", handler: new TestHandler(_ => LiveServerReply.Redirect(second.Url())));
        using Viewer viewer = new Viewer(new LivePlaybackOptions { ServerCertificateFingerprint = first.Fingerprint });

        //Act
        viewer.Session.Open(first.Url());
        await viewer.ReachesAsync(LivePlaybackState.Waiting);

        //Assert
        viewer.Session.LastError.Message.Should().Contain("without encryption");
        target.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Redirects_without_end_are_given_up()
    {
        //Arrange
        TestHandler handler = new TestHandler(null);
        await using StreamHost host = new StreamHost("http", handler: handler);
        handler.Answer = _ => LiveServerReply.Redirect(host.Url("/again"));
        using Viewer viewer = new Viewer();

        //Act
        viewer.Session.Open(host.Url());
        await viewer.ReachesAsync(LivePlaybackState.Waiting);

        //Assert
        viewer.Session.LastError.Message.Should().Contain("not followed any further");
        handler.Requests.Count.Should().Be(6);
    }
}
