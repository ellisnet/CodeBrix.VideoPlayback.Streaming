using System;
using System.IO;
using System.Numerics;
using System.Text;

namespace CodeBrix.VideoPlayback.Streaming.WebM;

/// <summary>Walks over the elements inside an element that is in memory as a whole.</summary>
internal ref struct EbmlSpanReader
{
    /// <summary>What a size field holds when the size is not known.</summary>
    public const long UnknownSize = -1;

    private ReadOnlySpan<byte> rest;

    public EbmlSpanReader(ReadOnlySpan<byte> payload)
    {
        rest = payload;
        Id = 0;
        Payload = default;
    }

    public uint Id { get; private set; }

    public ReadOnlySpan<byte> Payload { get; private set; }

    /// <summary>Goes to the next element. False when there is none.</summary>
    public bool Next()
    {
        if (rest.IsEmpty) return false;
        if (!TryReadHeader(rest, out uint id, out long size, out int length) || size < 0 || size > rest.Length - length)
            throw new InvalidDataException("The WebM stream is damaged: an element is larger than the one around it.");
        Id = id;
        Payload = rest.Slice(length, (int)size);
        rest = rest.Slice(length + (int)size);
        return true;
    }

    /// <summary>The payload as an unsigned number.</summary>
    public readonly ulong Unsigned()
    {
        if (Payload.Length > 8) throw new InvalidDataException("The WebM stream is damaged: a number is too long.");
        ulong value = 0;
        foreach (byte b in Payload) value = (value << 8) | b;
        return value;
    }

    /// <summary>The payload as text, without the zeros that may fill it up.</summary>
    public readonly string Text() => Encoding.UTF8.GetString(Payload.TrimEnd((byte)0));

    /// <summary>Reads an ID and a size.</summary>
    /// <returns>False when there are not enough bytes yet.</returns>
    public static bool TryReadHeader(ReadOnlySpan<byte> bytes, out uint id, out long size, out int length)
    {
        id = 0;
        size = 0;
        length = 0;
        if (bytes.IsEmpty) return false;
        int idLength = BitOperations.LeadingZeroCount((uint)bytes[0]) - 23;
        if (idLength > 4) throw new InvalidDataException("The server does not send a live WebM stream.");
        if (bytes.Length <= idLength) return false;
        for (int i = 0; i < idLength; i++) id = (id << 8) | bytes[i];

        if (!TryReadNumber(bytes.Slice(idLength), out size, out int sizeLength)) return false;
        length = idLength + sizeLength;
        return true;
    }

    /// <summary>Reads a number that says in its first byte how long it is.</summary>
    /// <returns>False when there are not enough bytes yet.</returns>
    public static bool TryReadNumber(ReadOnlySpan<byte> bytes, out long value, out int length)
    {
        value = 0;
        length = 0;
        if (bytes.IsEmpty) return false;
        length = BitOperations.LeadingZeroCount((uint)bytes[0]) - 23;
        if (length > 8) throw new InvalidDataException("The WebM stream is damaged: a size is too long.");
        if (bytes.Length < length) return false;

        value = bytes[0] & (0xFF >> length);
        for (int i = 1; i < length; i++) value = (value << 8) | bytes[i];
        if (value == (1L << (7 * length)) - 1) value = UnknownSize;
        return true;
    }
}
