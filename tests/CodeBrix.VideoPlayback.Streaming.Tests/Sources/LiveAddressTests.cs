using System;
using CodeBrix.VideoPlayback.Streaming.Sources;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoPlayback.Streaming.Tests.Sources;

public class LiveAddressTests
{
    [Theory]
    [InlineData("http://example.com/live", false, false)]
    [InlineData("HTTPS://example.com/live", false, true)]
    [InlineData("rtsp://example.com:8554/live", true, false)]
    [InlineData("rtsps://example.com/live", true, true)]
    public void Parse_tells_the_protocol(string text, bool isRtsp, bool isSecure)
    {
        //Act
        LiveAddress address = LiveAddress.Parse(text);

        //Assert
        address.IsRtsp.Should().Be(isRtsp);
        address.IsSecure.Should().Be(isSecure);
    }

    [Fact]
    public void Parse_takes_the_secrets_apart()
    {
        //Act
        LiveAddress address = LiveAddress.Parse("https://anna:p%40ss%3Aword@example.com:8443/a%20b/live?token=abc#part");

        //Assert
        address.UserName.Should().Be("anna");
        address.Password.Should().Be("p@ss:word");
        address.Url.AbsoluteUri.Should().Be("https://example.com:8443/a%20b/live?token=abc");
        address.SafeUrl.Should().Be("https://example.com:8443/a%20b/live");
    }

    [Theory]
    [InlineData("example.com/live")]
    [InlineData("file:///secret/live.webm")]
    [InlineData("http://")]
    [InlineData("ftp://anna:secret@example.com")]
    public void Parse_refuses_anything_else_without_repeating_it(string text) =>
        Assert.Throws<ArgumentException>(() => LiveAddress.Parse(text)).Message.Should().NotContain("secret");

    [Theory]
    [InlineData("/there?x=1", "http://example.com/there?x=1")]
    [InlineData("https://other.example.com/", "https://other.example.com/")]
    [InlineData("rtsp://example.com/live", null)]
    [InlineData("javascript:alert(1)", null)]
    public void Resolve_follows_http_only(string location, string expected)
    {
        //Arrange
        LiveAddress address = LiveAddress.Parse("http://anna:secret@example.com/live?token=abc");

        //Act
        LiveAddress target = address.Resolve(new Uri(location, UriKind.RelativeOrAbsolute));

        //Assert
        target?.Url.AbsoluteUri.Should().Be(expected);
        target?.UserName.Should().BeNull();
    }
}
