using System;
using System.Linq;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoPlayback.Streaming.Tests;

public class LivePlaybackOptionsTests
{
    [Fact]
    public void Defaults_are_accepted() => new LivePlaybackOptions().CheckedCopy().BufferTime.Should().Be(TimeSpan.FromMilliseconds(300));

    [Fact]
    public void Fingerprints_may_have_colons()
    {
        //Arrange
        string digits = new string('A', 62) + "0f";
        string withColons = string.Join(':', digits.Chunk(2).Select(pair => new string(pair)));

        //Act
        LivePlaybackOptions copy = new LivePlaybackOptions { ServerCertificateFingerprint = withColons }.CheckedCopy();

        //Assert
        copy.ServerCertificateFingerprint.Should().Be(digits);
    }

    [Fact]
    public void The_session_takes_a_copy()
    {
        //Arrange
        LivePlaybackOptions options = new LivePlaybackOptions { UserName = "anna" };

        //Act
        LivePlaybackOptions copy = options.CheckedCopy();
        options.UserName = "bert";

        //Assert
        copy.UserName.Should().Be("anna");
    }

    [Fact]
    public void Impossible_options_are_refused()
    {
        //Arrange
        LivePlaybackOptions[] impossible =
        [
            new LivePlaybackOptions { Password = "secret" },
            new LivePlaybackOptions { UserName = "a:b" },
            new LivePlaybackOptions { UserName = "anna", BearerToken = "secret" },
            new LivePlaybackOptions { BearerToken = "secret\r\nX: y" },
            new LivePlaybackOptions { BearerToken = string.Empty },
            new LivePlaybackOptions { BufferTime = TimeSpan.FromMilliseconds(-1) },
            new LivePlaybackOptions { BufferTime = TimeSpan.FromSeconds(3) },
            new LivePlaybackOptions { ReconnectDelay = TimeSpan.Zero },
            new LivePlaybackOptions { MaxReconnectDelay = TimeSpan.FromDays(2) },
            new LivePlaybackOptions { ConnectTimeout = TimeSpan.Zero },
            new LivePlaybackOptions { ReceiveTimeout = TimeSpan.Zero },
            new LivePlaybackOptions { FrameSizeLimit = 0 },
            new LivePlaybackOptions { DecoderThreads = 65 },
            new LivePlaybackOptions { ServerCertificateFingerprint = "abc" },
            new LivePlaybackOptions { ServerCertificateFingerprint = new string('a', 64), ServerCertificateCheck = (_, _, _, _) => true }
        ];

        //Act / Assert
        foreach (LivePlaybackOptions options in impossible)
        {
            ArgumentException failure = Assert.ThrowsAny<ArgumentException>(() => new LivePlaybackSession(options));
            failure.Message.Should().NotContain("secret");
        }
    }
}
