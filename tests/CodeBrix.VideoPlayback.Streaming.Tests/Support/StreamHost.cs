using System;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core;

namespace CodeBrix.VideoPlayback.Streaming.Tests.Support;

/// <summary>A server on this computer for one of the four kinds of address.</summary>
internal sealed class StreamHost : IAsyncDisposable
{
    private readonly HttpLiveServer web;
    private readonly RtspLiveServer rtsp;
    private readonly string scheme;

    public StreamHost(string scheme, LiveServerOptions options = null, ILiveServerHandler handler = null)
    {
        this.scheme = scheme;
        options ??= new LiveServerOptions();
        options.Port ??= 0;
        if (scheme is "https" or "rtsps")
        {
            Certificate = TestCertificate.Create();
            options.Certificate = ServerCertificate.FromCertificate(Certificate);
        }

        if (scheme.StartsWith("http", StringComparison.Ordinal))
        {
            web = handler == null ? new HttpLiveServer(options) : new HttpLiveServer(handler, options);
            web.Start();
        }
        else
        {
            rtsp = handler == null ? new RtspLiveServer(options) : new RtspLiveServer(handler, options);
            rtsp.Start();
        }
    }

    public X509Certificate2 Certificate { get; }

    public int Port => (web == null ? rtsp.LocalEndPoint : web.LocalEndPoint).Port;

    public string Fingerprint => Certificate == null ? null : TestCertificate.Fingerprint(Certificate);

    public string Url(string path = "/live", string login = null, string host = "127.0.0.1") =>
        $"{scheme}://{(login == null ? string.Empty : login + "@")}{host}:{Port}{path}";

    public StreamHost Add(LiveStream stream, string path = "/live")
    {
        if (web == null) rtsp.AddStream(path, stream);
        else web.AddStream(path, stream);
        return this;
    }

    public async ValueTask DisposeAsync()
    {
        if (web != null) await web.DisposeAsync();
        if (rtsp != null) await rtsp.DisposeAsync();
        Certificate?.Dispose();
    }
}
