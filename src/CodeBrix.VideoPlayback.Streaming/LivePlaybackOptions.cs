using System;
using System.Net.Security;
using CodeBrix.VideoEncoding.Vpx;
using CodeBrix.VideoPlayback.Streaming.Sound;
using CodeBrix.VideoPlayback.Streaming.Sources;

namespace CodeBrix.VideoPlayback.Streaming;

/// <summary>
/// How a <see cref="LivePlaybackSession" /> logs in, buffers and connects again. A session takes a copy when it is created.
/// </summary>
public sealed class LivePlaybackOptions
{
    private static readonly TimeSpan LongestBuffer = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The user name for the server, or null (the default) for none. A user name and password inside the address do the
    /// same; the options win.
    /// </summary>
    public string UserName { get; set; }

    /// <summary>The password for the server, or null (the default) for none.</summary>
    public string Password { get; set; }

    /// <summary>
    /// A bearer token for the server, or null (the default) for none. Over HTTP it travels in an
    /// <c>Authorization: Bearer</c> header. RTSP has no such header in common use, so there it travels as the password of
    /// the user name <c>token</c>. Not together with <see cref="UserName" />. A token that belongs into the address goes
    /// there, for example <c>https://server/live?token=...</c>.
    /// </summary>
    public string BearerToken { get; set; }

    /// <summary>
    /// With <c>https://</c> and <c>rtsps://</c>: decides whether the server's certificate is accepted. Null (the default)
    /// accepts what the operating system trusts. A check that always says yes gives the protection away; for a server with
    /// a certificate of its own making use <see cref="ServerCertificateFingerprint" />.
    /// </summary>
    public RemoteCertificateValidationCallback ServerCertificateCheck { get; set; }

    /// <summary>
    /// With <c>https://</c> and <c>rtsps://</c>: the SHA-256 fingerprint of the one certificate to accept, 64 hexadecimal
    /// digits with or without colons, or null (the default). Not together with <see cref="ServerCertificateCheck" />.
    /// </summary>
    public string ServerCertificateFingerprint { get; set; }

    /// <summary>
    /// With <c>rtsp://</c>: whether to have the media sent in separate UDP packets. Default false: it travels inside the
    /// RTSP connection, which passes firewalls and loses nothing. Not possible with an encrypted connection.
    /// </summary>
    public bool UseUdp { get; set; }

    /// <summary>
    /// How much of the stream is kept ready to bridge the unevenness of the network. It is also the delay this library
    /// adds. Default 300 milliseconds; 100 is enough in a quiet local network, a mobile network may need 1000. Zero to
    /// 30 seconds.
    /// </summary>
    public TimeSpan BufferTime { get; set; } = TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// How far playback may fall behind before it jumps to the live point. Up to this delay it catches up by playing a
    /// little faster, without a change of pitch. It must be greater than <see cref="BufferTime" />. Default 2 seconds.
    /// </summary>
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Whether to play the sound. Default true. When false, the sound device is not opened at all.</summary>
    public bool PlayAudio { get; set; } = true;

    /// <summary>
    /// Whether to connect again after a failure, a lost connection, or the end of the stream. Default true. A refused
    /// login is never repeated.
    /// </summary>
    public bool AutoReconnect { get; set; } = true;

    /// <summary>The wait before connecting again. It doubles with every failure in a row. Default 1 second.</summary>
    public TimeSpan ReconnectDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The longest wait before connecting again. Default 10 seconds, so that a viewer who came too early does not miss much
    /// of the beginning.
    /// </summary>
    public TimeSpan MaxReconnectDelay { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long connecting may take, until the server has agreed to send. A server that has to fetch the stream first may
    /// need a while. Default 20 seconds.
    /// </summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>How long nothing may come before the connection counts as lost. Default 10 seconds.</summary>
    public TimeSpan ReceiveTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The largest picture that is accepted, as width times height. A stream with larger ones fails. Default 8192 by 8192.
    /// Set it to what the application expects when the server is not trusted.
    /// </summary>
    public long FrameSizeLimit { get; set; } = VpxDecoderOptions.DefaultFrameSizeLimit;

    /// <summary>The threads the video decoder may use, 1 to 64, or 0 (the default) to let it choose.</summary>
    public int DecoderThreads { get; set; }

    /// <summary>Makes the way out for the sound. Tests put in one without a device.</summary>
    internal Func<SoundFeed, ISoundOutput> SoundOutputFactory { get; set; } = feed => new PacketSoundOutput(feed);

    internal LivePlaybackOptions CheckedCopy()
    {
        if (UserName == null && Password != null) throw new ArgumentException("There is a password but no user name.", nameof(UserName));
        if (UserName != null && UserName.Contains(':')) throw new ArgumentException("The user name must not contain a colon.", nameof(UserName));
        if (BearerToken != null && UserName != null)
            throw new ArgumentException("Set either a bearer token or a user name, not both.", nameof(BearerToken));
        if (BearerToken != null && !IsHeaderText(BearerToken))
            throw new ArgumentException("The bearer token must consist of printable ASCII characters without spaces.", nameof(BearerToken));
        if (BufferTime < TimeSpan.Zero || BufferTime > LongestBuffer)
            throw new ArgumentOutOfRangeException(nameof(BufferTime), BufferTime, "The buffer time must be zero to 30 seconds.");
        if (MaxDelay <= BufferTime)
            throw new ArgumentOutOfRangeException(nameof(MaxDelay), MaxDelay, "The greatest delay must be more than the buffer time.");
        CheckTime(MaxDelay, nameof(MaxDelay));
        CheckTime(ReconnectDelay, nameof(ReconnectDelay));
        CheckTime(MaxReconnectDelay, nameof(MaxReconnectDelay));
        CheckTime(ConnectTimeout, nameof(ConnectTimeout));
        CheckTime(ReceiveTimeout, nameof(ReceiveTimeout));
        DecoderOptions().Validate();
        if (ServerCertificateFingerprint != null && ServerCertificateCheck != null)
            throw new ArgumentException("Set either the fingerprint or the check, not both.", nameof(ServerCertificateFingerprint));

        LivePlaybackOptions copy = (LivePlaybackOptions)MemberwiseClone();
        if (ServerCertificateFingerprint != null) copy.ServerCertificateFingerprint = CertificateFingerprint.Normalize(ServerCertificateFingerprint);
        return copy;
    }

    internal VpxDecoderOptions DecoderOptions() => new VpxDecoderOptions { Threads = DecoderThreads, FrameSizeLimit = FrameSizeLimit };

    private static bool IsHeaderText(string text)
    {
        foreach (char c in text)
        {
            if (c <= ' ' || c > '~') return false;
        }

        return text.Length > 0;
    }

    private static void CheckTime(TimeSpan time, string name)
    {
        if (time <= TimeSpan.Zero || time > TimeSpan.FromDays(1))
            throw new ArgumentOutOfRangeException(name, time, "The time must be more than zero and at most a day.");
    }
}
