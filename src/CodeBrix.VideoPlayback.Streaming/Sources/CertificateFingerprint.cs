using System;
using System.Net.Security;
using System.Security.Cryptography;

namespace CodeBrix.VideoPlayback.Streaming.Sources;

/// <summary>Accepts the one certificate whose SHA-256 fingerprint is known.</summary>
internal static class CertificateFingerprint
{
    /// <summary>Checks the text of a fingerprint and takes out the colons.</summary>
    public static string Normalize(string fingerprint)
    {
        string digits = fingerprint.Replace(":", string.Empty).Trim();
        bool isHash = digits.Length == 64;
        foreach (char c in digits) isHash &= char.IsAsciiHexDigit(c);
        if (!isHash)
            throw new ArgumentException("The fingerprint must have 64 hexadecimal digits (SHA-256).", nameof(LivePlaybackOptions.ServerCertificateFingerprint));
        return digits;
    }

    public static RemoteCertificateValidationCallback CreateCheck(string fingerprint)
    {
        byte[] expected = Convert.FromHexString(fingerprint);
        return (_, certificate, _, _) =>
            certificate != null && CryptographicOperations.FixedTimeEquals(certificate.GetCertHash(HashAlgorithmName.SHA256), expected);
    }
}
