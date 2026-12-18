using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Aibell.Audio.Wma;

/// <summary>The data type of an ASF metadata value (ASF specification clauses 4.7 and 4.8).</summary>
public enum AsfValueType
{
    /// <summary>A UTF-16LE string.</summary>
    Unicode = 0,

    /// <summary>Bytes whose meaning depends on the attribute.</summary>
    Bytes = 1,

    /// <summary>A Boolean, 2 bytes.</summary>
    Bool = 2,

    /// <summary>A 32-bit unsigned integer.</summary>
    Dword = 3,

    /// <summary>A 64-bit unsigned integer.</summary>
    Qword = 4,

    /// <summary>A 16-bit unsigned integer.</summary>
    Word = 5,

    /// <summary>A GUID (Metadata Library Object only).</summary>
    Uuid = 6,
}

/// <summary>
/// An attribute of one stream of an ASF file, from the Metadata Object (clause 4.7) or the Metadata Library Object (clause 4.8) of the Header
/// Extension Object: a name such as <c>IsVBR</c>, <c>WM/Language</c> or <c>AspectRatioX</c> with its value.
/// </summary>
/// <param name="StreamNumber">The stream the attribute describes (1–127).</param>
/// <param name="LanguageIndex">The index into the file's Language List Object (Metadata Library Object only; 0 otherwise).</param>
/// <param name="Name">The attribute's name (case-sensitive).</param>
/// <param name="Type">The type of <paramref name="Data"/>.</param>
/// <param name="Data">The value's bytes, as stored (little-endian numbers, UTF-16LE text).</param>
public sealed record AsfMetadataItem(int StreamNumber, int LanguageIndex, string Name, AsfValueType Type, ReadOnlyMemory<byte> Data)
{
    /// <summary>The value as text: the string, the number in invariant digits, <c>1</c> or <c>0</c> for a Boolean, the GUID; null for bytes or a short value.</summary>
    public string? Text => Type switch
    {
        AsfValueType.Unicode => AsfMetadata.Utf16(Data.Span),
        AsfValueType.Bool when Data.Length >= 2 => Data.Span[0] != 0 || Data.Span[1] != 0 ? "1" : "0",
        AsfValueType.Dword when Data.Length >= 4 => BinaryPrimitives.ReadUInt32LittleEndian(Data.Span).ToString(CultureInfo.InvariantCulture),
        AsfValueType.Qword when Data.Length >= 8 => BinaryPrimitives.ReadUInt64LittleEndian(Data.Span).ToString(CultureInfo.InvariantCulture),
        AsfValueType.Word when Data.Length >= 2 => BinaryPrimitives.ReadUInt16LittleEndian(Data.Span).ToString(CultureInfo.InvariantCulture),
        AsfValueType.Uuid when Data.Length >= 16 => new Guid(Data.Span[..16]).ToString(),
        _ => null,
    };
}

/// <summary>A named jump point of the ASF Marker Object (clause 3.7).</summary>
/// <param name="Description">The marker's description; empty when it has none.</param>
/// <param name="PresentationTime">The presentation time the file gives the marker (which, like payload times, includes the preroll).</param>
/// <param name="Frame">The marker's position in sample frames from the start of playback: the presentation time less the preroll, never below 0.</param>
/// <param name="DataOffset">The byte offset into the Data Object of the packet holding the marker.</param>
/// <param name="SendTime">The marker's send time in milliseconds.</param>
public sealed record AsfMarker(string Description, TimeSpan PresentationTime, long Frame, long DataOffset, uint SendTime);

// The Marker Object (clause 3.7) and per-stream attributes. Untrusted: a damaged object gives what could be read before the damage.
internal static class AsfMetadata
{
    internal static readonly Guid MarkerObject = new("F487CD01-A951-11CF-8EE6-00C00C205365");
    internal static readonly Guid MetadataObject = new("C5F8CBEA-5BAF-4877-8467-AA8C44FA4CCA");

    // A cap on markers and attributes kept, so a damaged count cannot exhaust memory (the header size caps it too).
    private const int MaxEntries = 1 << 16;

    // Reserved GUID, marker count, reserved WORD, name length and name, then per marker: offset, presentation time, entry length, send time,
    // flags, description length (in WCHARs) and description.
    public static List<AsfMarker> ReadMarkers(ReadOnlySpan<byte> body, long prerollMilliseconds, int sampleRate)
    {
        List<AsfMarker> markers = [];
        if (body.Length < 24) return markers;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(body[16..]);
        int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(body[22..]);
        int position = 24 + nameLength;
        for (uint i = 0; i < count && markers.Count < MaxEntries; i++)
        {
            if (position < 0 || body.Length - position < 30) break;
            ReadOnlySpan<byte> entry = body[position..];
            long offset = (long)Math.Min(BinaryPrimitives.ReadUInt64LittleEndian(entry), long.MaxValue);
            ulong time = BinaryPrimitives.ReadUInt64LittleEndian(entry[8..]);
            int entryLength = BinaryPrimitives.ReadUInt16LittleEndian(entry[16..]);
            uint sendTime = BinaryPrimitives.ReadUInt32LittleEndian(entry[18..]);
            long descriptionBytes = 2L * BinaryPrimitives.ReadUInt32LittleEndian(entry[26..]);
            if (descriptionBytes > entry.Length - 30) break;
            string description = Utf16(entry.Slice(30, (int)descriptionBytes)) ?? "";
            long ticks = (long)Math.Min(time, (ulong)TimeSpan.MaxValue.Ticks);
            double seconds = (ticks - prerollMilliseconds * 10_000.0) / 1e7;
            long frame = seconds > 0 ? (long)Math.Round(Math.Min(seconds * sampleRate, long.MaxValue / 2.0)) : 0;
            markers.Add(new AsfMarker(description, TimeSpan.FromTicks(ticks), frame, offset, sendTime));
            // Entry Length counts the send time, flags, description length and description; older writers added padding to it.
            position += 18 + Math.Max(entryLength, 10 + (int)descriptionBytes);
        }
        return markers;
    }

    // Clauses 4.7 and 4.8: a count, then records of a reserved WORD (4.7) or language index (4.8), stream number, name length, data type and a
    // 32-bit data length, the name and the data. The records for one stream (not 0) are added to `attributes`; `fileRecord` gets the others.
    public static void ReadRecords(ReadOnlySpan<byte> body, bool library, List<AsfMetadataItem> attributes, Action<string, int, ReadOnlySpan<byte>> fileRecord)
    {
        if (body.Length < 2) return;
        int count = BinaryPrimitives.ReadUInt16LittleEndian(body);
        int position = 2;
        for (int i = 0; i < count; i++)
        {
            if (body.Length - position < 12) return;
            int language = library ? BinaryPrimitives.ReadUInt16LittleEndian(body[position..]) : 0;
            int stream = BinaryPrimitives.ReadUInt16LittleEndian(body[(position + 2)..]);
            int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(body[(position + 4)..]);
            int type = BinaryPrimitives.ReadUInt16LittleEndian(body[(position + 6)..]);
            uint dataLength = BinaryPrimitives.ReadUInt32LittleEndian(body[(position + 8)..]);
            position += 12;
            if (body.Length - position < nameLength || (ulong)(body.Length - position - nameLength) < dataLength) return;
            string? name = Utf16(body.Slice(position, nameLength));
            position += nameLength;
            ReadOnlySpan<byte> data = body.Slice(position, (int)dataLength);
            position += (int)dataLength;
            if (name is null) continue;
            if (stream == 0) fileRecord(name, type, data);
            else if (stream <= 127 && type <= (int)AsfValueType.Uuid && attributes.Count < MaxEntries)
                attributes.Add(new AsfMetadataItem(stream, language, name, (AsfValueType)type, data.ToArray()));
        }
    }

    // ASF strings are UTF-16LE and normally end with a NUL code unit; an odd last byte is dropped.
    internal static string? Utf16(ReadOnlySpan<byte> data)
    {
        string s = Encoding.Unicode.GetString(data[..(data.Length & ~1)]);
        int end = s.IndexOf('\0', StringComparison.Ordinal);
        if (end >= 0) s = s[..end];
        s = s.Trim();
        return s.Length == 0 ? null : s;
    }
}
