using System;

namespace CodeBrix.VideoPlayback.Streaming.Sources;

/// <summary>Where a stream comes from, taken apart into what is sent, what is secret and what can be shown.</summary>
internal sealed class LiveAddress
{
    private LiveAddress(Uri uri, string original)
    {
        Original = original;
        IsRtsp = uri.Scheme is "rtsp" or "rtsps";
        IsSecure = uri.Scheme is "https" or "rtsps";
        Host = uri.IdnHost;

        // Built from the parts that may be seen, so that a password can never slip through.
        string path = uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped);
        SafeUrl = path.TrimEnd('/');
        Url = new Uri(uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.PathAndQuery, UriFormat.UriEscaped));

        if (uri.UserInfo.Length == 0) return;
        int colon = uri.UserInfo.IndexOf(':');
        UserName = Uri.UnescapeDataString(colon < 0 ? uri.UserInfo : uri.UserInfo.Substring(0, colon));
        Password = colon < 0 ? string.Empty : Uri.UnescapeDataString(uri.UserInfo.Substring(colon + 1));
    }

    /// <summary>The address as the application gave it, secrets included.</summary>
    public string Original { get; }

    public bool IsRtsp { get; }

    public bool IsSecure { get; }

    public string Host { get; }

    /// <summary>What is asked for: without a user name and password, but with what follows a question mark.</summary>
    public Uri Url { get; }

    /// <summary>Without a user name, a password and what follows a question mark: safe to show and to log.</summary>
    public string SafeUrl { get; }

    /// <summary>The user name in the address, or null.</summary>
    public string UserName { get; }

    /// <summary>The password in the address, or null when there is no user name either.</summary>
    public string Password { get; }

    /// <exception cref="ArgumentException">This is not an address a live stream can come from.</exception>
    public static LiveAddress Parse(string address)
    {
        // The messages do not repeat the address: there may be a password in it.
        ArgumentException.ThrowIfNullOrEmpty(address);
        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri uri) || uri.Host.Length == 0
            || uri.Scheme is not ("http" or "https" or "rtsp" or "rtsps"))
        {
            throw new ArgumentException("The address must begin with http://, https://, rtsp:// or rtsps:// and name a server.", nameof(address));
        }

        return new LiveAddress(uri, address);
    }

    /// <summary>Takes an address a server names instead of this one, or gives null when it is not one to follow.</summary>
    public LiveAddress Resolve(Uri location) =>
        Uri.TryCreate(Url, location, out Uri target) && target.Scheme is "http" or "https" && target.Host.Length > 0
            ? new LiveAddress(target, target.AbsoluteUri)
            : null;

    public bool IsSameHost(LiveAddress other) => Host.Equals(other.Host, StringComparison.OrdinalIgnoreCase);
}
