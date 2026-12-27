using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using CodeBrix.VideoPlayback.Streaming.WebM;

namespace CodeBrix.VideoPlayback.Streaming.Sources;

/// <summary>Gets a stream over HTTP or HTTPS: WebM that is written while it is sent, and has no end.</summary>
internal sealed class HttpLiveSource : ILiveSource
{
    private const int MaxRedirects = 5;

    private readonly LivePlaybackOptions options;
    private readonly bool startedSecure;

    private LiveAddress address;
    private NetworkCredential login;
    private string bearerToken;
    private HttpClient client;
    private HttpResponseMessage response;
    private Stream body;
    private LiveWebMReader reader;
    private CancellationTokenSource timeout;
    private long bytesReceived;

    public HttpLiveSource(LiveAddress address, LivePlaybackOptions options)
    {
        this.address = address;
        this.options = options;
        startedSecure = address.IsSecure;
        bearerToken = options.BearerToken;
        if (bearerToken != null) return;
        if (options.UserName != null) login = new NetworkCredential(options.UserName, options.Password ?? string.Empty);
        else if (address.UserName != null) login = new NetworkCredential(address.UserName, address.Password);
    }

    public long BytesReceived => Interlocked.Read(ref bytesReceived);

    public long PacketsLost => 0;

    public async Task<LiveSourceDescription> ConnectAsync(CancellationToken cancellationToken)
    {
        timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.ConnectTimeout);
        try
        {
            await RequestAsync().ConfigureAwait(false);
            body = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            reader = new LiveWebMReader(ReadAsync);
            return await reader.ReadHeaderAsync().ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is not LivePlaybackException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw Explain(failure, isConnected: false);
        }
    }

    public async Task ReceiveAsync(Action<MediaPacket> onPacket, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                // Media only counts as progress when it is a packet, so a server cannot keep a dead stream alive with filling.
                timeout.CancelAfter(options.ReceiveTimeout);
                MediaPacket packet = await reader.ReadPacketAsync().ConfigureAwait(false);
                if (packet.Data.IsEmpty) return;
                onPacket(packet);
            }
        }
        catch (Exception failure) when (failure is IOException or HttpRequestException or OperationCanceledException or InvalidDataException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw Explain(failure, isConnected: true);
        }
    }

    public ValueTask DisposeAsync()
    {
        response?.Dispose();
        client?.Dispose();
        timeout?.Dispose();
        return default;
    }

    /// <summary>Asks for the stream, wherever the server says it is.</summary>
    private async Task RequestAsync()
    {
        for (int redirects = 0; ; redirects++)
        {
            client = CreateClient();
            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, address.Url);
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("CodeBrix.VideoPlayback.Streaming", null));
            if (bearerToken != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
            response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (response.IsSuccessStatusCode) return;

            if (!IsRedirect(response.StatusCode) || response.Headers.Location == null) throw Refusal((int)response.StatusCode);
            if (redirects == MaxRedirects) throw new LivePlaybackException("The server names one address after the other. They are not followed any further.");
            Follow(response.Headers.Location);
            response.Dispose();
            client.Dispose();
        }
    }

    private void Follow(Uri location)
    {
        LiveAddress next = address.Resolve(location);
        if (next == null) throw new LivePlaybackException("The server names another address that is not an HTTP address.");

        // Once encrypted, always encrypted: also when the unencrypted address comes at the end of a chain.
        if ((address.IsSecure || startedSecure) && !next.IsSecure)
            throw new LivePlaybackException("The server names another address without encryption. It is not followed.");

        // A password is for the server it was meant for, not for whatever server that one names.
        if (!next.IsSameHost(address))
        {
            login = null;
            bearerToken = null;
        }

        address = next;
    }

    private HttpClient CreateClient()
    {
        SocketsHttpHandler handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectTimeout = options.ConnectTimeout
        };
        if (login != null)
        {
            // Only the two ways in which a password is meant for the server itself.
            CredentialCache logins = new CredentialCache();
            logins.Add(address.Url, "Digest", login);
            logins.Add(address.Url, "Basic", login);
            handler.Credentials = logins;
        }

        RemoteCertificateValidationCallback check = options.ServerCertificateFingerprint == null
            ? options.ServerCertificateCheck
            : CertificateFingerprint.CreateCheck(options.ServerCertificateFingerprint);
        if (check != null) handler.SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = check };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private async ValueTask<int> ReadAsync(Memory<byte> buffer)
    {
        int count = await body.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
        Interlocked.Add(ref bytesReceived, count);
        return count;
    }

    private LivePlaybackException Refusal(int statusCode)
    {
        string message = statusCode switch
        {
            401 => login == null && bearerToken == null ? "The server wants a login." : "The server refused the login.",
            403 => "The server does not allow this stream to be watched.",
            404 or 410 => "The server has no such stream now.",
            429 or 503 => "The server is too busy now.",
            _ => $"The server answered with status {statusCode} instead of a stream."
        };
        return new LivePlaybackException(statusCode, message);
    }

    private LivePlaybackException Explain(Exception failure, bool isConnected)
    {
        string message = failure switch
        {
            OperationCanceledException => isConnected ? "The server has not sent anything for too long." : "The server did not answer in time.",
            InvalidDataException => failure.Message,
            HttpRequestException { InnerException: AuthenticationException } or HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } =>
                "There is no encrypted connection: the server's certificate is not accepted, or it does not speak TLS.",
            HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } => "The server's name is not known.",
            _ => isConnected ? "The connection was lost." : "The server cannot be reached."
        };
        return new LivePlaybackException(message, failure);
    }

    private static bool IsRedirect(HttpStatusCode status) => (int)status is 301 or 302 or 303 or 307 or 308;
}
