using System.Buffers.Binary;
using System.Text;

namespace Aibell.Audio.Wma;

/// <summary>
/// Reads the tags of an ASF header into <see cref="AudioTags"/> (ASF specification revision 01.20.05): the Content Description Object (clause
/// 3.10: title, author, copyright, description), the Extended Content Description Object (clause 3.11: name/value pairs such as
/// <c>WM/AlbumTitle</c> and <c>WM/Picture</c>) and the Metadata Library Object inside the Header Extension Object (clauses 3.4 and 4.8), where
/// encoders put values too large for the 16-bit lengths of clause 3.11. The attribute names follow Microsoft's Windows Media Format attribute
/// list. Tags are untrusted: a damaged object gives what could be read before the damage, never an exception.
/// </summary>
internal sealed class AsfTags
{
    internal static readonly Guid ContentDescriptionObject = new("75B22633-668E-11CF-A6D9-00AA0062CE6C");
    internal static readonly Guid ExtendedContentDescriptionObject = new("D2D0A440-E307-11D2-97F0-00A0C95EA850");
    internal static readonly Guid HeaderExtensionObject = new("5FBF03B5-A92E-11CF-8EE3-00C00C205365");
    internal static readonly Guid MetadataLibraryObject = new("44231C94-9498-49D1-A141-1D134E457054");

    // Clause 3.11 value types; clause 4.8 shares the numbering but adds GUID (6) and stores BOOL in 2 bytes instead of 4.
    private const int TypeString = 0, TypeBytes = 1, TypeBool = 2, TypeDword = 3, TypeQword = 4, TypeWord = 5;

    private readonly Dictionary<string, List<string>> text = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<AudioPicture> pictures = [];
    private string? title, author, copyright, description;

    /// <summary>Reads clause 3.10's five lengths and the UTF-16LE strings after them (the rating is not a tag field here).</summary>
    public void ReadContentDescription(ReadOnlySpan<byte> body)
    {
        if (body.Length < 10) return;
        Span<int> lengths = stackalloc int[5];
        for (int i = 0; i < 5; i++) lengths[i] = BinaryPrimitives.ReadUInt16LittleEndian(body[(2 * i)..]);
        int position = 10;
        string?[] values = new string?[5];
        for (int i = 0; i < 5; i++)
        {
            if (lengths[i] > body.Length - position) break;
            values[i] = Utf16(body.Slice(position, lengths[i]));
            position += lengths[i];
        }
        title ??= values[0];
        author ??= values[1];
        copyright ??= values[2];
        description ??= values[3];
    }

    /// <summary>Reads clause 3.11: a count, then for each descriptor its name, value type and value.</summary>
    public void ReadExtendedContentDescription(ReadOnlySpan<byte> body)
    {
        if (body.Length < 2) return;
        int count = BinaryPrimitives.ReadUInt16LittleEndian(body);
        int position = 2;
        for (int i = 0; i < count; i++)
        {
            if (body.Length - position < 2) return;
            int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(body[position..]);
            position += 2;
            if (body.Length - position < nameLength + 4) return;
            string? name = Utf16(body.Slice(position, nameLength));
            position += nameLength;
            int type = BinaryPrimitives.ReadUInt16LittleEndian(body[position..]);
            int valueLength = BinaryPrimitives.ReadUInt16LittleEndian(body[(position + 2)..]);
            position += 4;
            if (body.Length - position < valueLength) return;
            if (name is not null) Add(name, type, body.Slice(position, valueLength), boolBytes: 4);
            position += valueLength;
        }
    }

    /// <summary>
    /// Reads clause 3.4's Header Extension Object (a reserved GUID and WORD, the size of its data, then objects) and the Metadata Library Objects
    /// in it. Its Metadata Objects (clause 4.7) carry per-stream attributes that are not tags of the file and are skipped.
    /// </summary>
    public void ReadHeaderExtension(ReadOnlySpan<byte> body)
    {
        if (body.Length < 22) return;
        long size = BinaryPrimitives.ReadUInt32LittleEndian(body[18..]);
        ReadOnlySpan<byte> data = body[22..(int)Math.Min(body.Length, 22 + size)];
        int position = 0;
        while (data.Length - position >= 24)
        {
            Guid id = new(data.Slice(position, 16));
            ulong objectSize = BinaryPrimitives.ReadUInt64LittleEndian(data[(position + 16)..]);
            if (objectSize < 24 || objectSize > (ulong)(data.Length - position)) return;
            if (id == MetadataLibraryObject) ReadMetadataLibrary(data.Slice(position + 24, (int)objectSize - 24));
            position += (int)objectSize;
        }
    }

    // Clause 4.8: a count, then records of language index, stream number, name length, data type, a 32-bit data length, the name and the data.
    // Only records for the whole file (stream number 0) are tags.
    private void ReadMetadataLibrary(ReadOnlySpan<byte> body)
    {
        if (body.Length < 2) return;
        int count = BinaryPrimitives.ReadUInt16LittleEndian(body);
        int position = 2;
        for (int i = 0; i < count; i++)
        {
            if (body.Length - position < 12) return;
            int stream = BinaryPrimitives.ReadUInt16LittleEndian(body[(position + 2)..]);
            int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(body[(position + 4)..]);
            int type = BinaryPrimitives.ReadUInt16LittleEndian(body[(position + 6)..]);
            uint dataLength = BinaryPrimitives.ReadUInt32LittleEndian(body[(position + 8)..]);
            position += 12;
            if (body.Length - position < nameLength || (ulong)(body.Length - position - nameLength) < dataLength) return;
            string? name = Utf16(body.Slice(position, nameLength));
            position += nameLength;
            if (stream == 0 && name is not null) Add(name, type, body.Slice(position, (int)dataLength), boolBytes: 2);
            position += (int)dataLength;
        }
    }

    private void Add(string name, int type, ReadOnlySpan<byte> value, int boolBytes)
    {
        if (name.Equals("WM/Picture", StringComparison.OrdinalIgnoreCase))
        {
            if (type == TypeBytes && ReadPicture(value) is { } picture) pictures.Add(picture);
            return;
        }
        string? s = type switch
        {
            TypeString => Utf16(value),
            TypeDword when value.Length >= 4 => BinaryPrimitives.ReadUInt32LittleEndian(value).ToString(System.Globalization.CultureInfo.InvariantCulture),
            TypeQword when value.Length >= 8 => BinaryPrimitives.ReadUInt64LittleEndian(value).ToString(System.Globalization.CultureInfo.InvariantCulture),
            TypeWord when value.Length >= 2 => BinaryPrimitives.ReadUInt16LittleEndian(value).ToString(System.Globalization.CultureInfo.InvariantCulture),
            TypeBool when value.Length >= boolBytes => value[0] != 0 ? "1" : "0",
            _ => null,
        };
        if (s is null || s.Trim().Length == 0) return;
        if (!text.TryGetValue(name, out List<string>? list)) text[name] = list = [];
        list.Add(s.Trim());
    }

    // WM_PICTURE: picture type (byte), data length (DWORD), MIME type and description (NUL-terminated UTF-16LE), then the picture.
    private static AudioPicture? ReadPicture(ReadOnlySpan<byte> value)
    {
        if (value.Length < 5) return null;
        PictureType kind = (PictureType)value[0];
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(value[1..]);
        ReadOnlySpan<byte> rest = value[5..];
        if (!TakeTerminated(ref rest, out string mime) || !TakeTerminated(ref rest, out string caption)) return null;
        if (length == 0 || length > rest.Length || length > AudioPicture.MaxPictureBytes) return null;
        ReadOnlySpan<byte> data = rest[..(int)length];
        if (mime.Length == 0) mime = AudioPicture.GuessMediaType(data) ?? "image/";
        return new AudioPicture(Enum.IsDefined(kind) ? kind : PictureType.Other, mime, caption, 0, 0, 0, 0, data.ToArray());
    }

    // A UTF-16LE string ending at a NUL code unit; the span moves past it.
    private static bool TakeTerminated(ref ReadOnlySpan<byte> data, out string value)
    {
        for (int i = 0; i + 1 < data.Length; i += 2)
        {
            if (data[i] != 0 || data[i + 1] != 0) continue;
            value = Encoding.Unicode.GetString(data[..i]);
            data = data[(i + 2)..];
            return true;
        }
        value = "";
        return false;
    }

    // ASF strings are UTF-16LE and normally end with a NUL code unit; an odd last byte is dropped.
    private static string? Utf16(ReadOnlySpan<byte> data)
    {
        string s = Encoding.Unicode.GetString(data[..(data.Length & ~1)]);
        int end = s.IndexOf('\0', StringComparison.Ordinal);
        if (end >= 0) s = s[..end];
        s = s.Trim();
        return s.Length == 0 ? null : s;
    }

    /// <summary>The tags read so far; <see cref="AudioTags.Empty"/> when there are none.</summary>
    public AudioTags ToAudioTags()
    {
        string? First(string name) => text.TryGetValue(name, out List<string>? list) ? list[0] : null;
        IReadOnlyList<string> All(string name) => text.TryGetValue(name, out List<string>? list) ? list : [];

        // WM/TrackNumber counts from 1; the older WM/Track counts from 0.
        (int track, int trackTotal) = AudioTags.ParseNumberPair(First("WM/TrackNumber"));
        if (track == 0 && int.TryParse(First("WM/Track"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int zeroBased)
            && zeroBased < int.MaxValue)
        {
            track = zeroBased + 1;
        }
        (int disc, int discTotal) = AudioTags.ParseNumberPair(First("WM/PartOfSet"));
        // FFmpeg's ASF muxer writes its own "date" key rather than WM/Year.
        string? date = First("WM/Year") ?? First("date") ?? First("year") ?? First("WM/OriginalReleaseYear");
        List<string> artists = author is null ? [] : [author];
        foreach (string extra in All("Author"))
        {
            if (!artists.Contains(extra, StringComparer.Ordinal)) artists.Add(extra);
        }
        AudioTags tags = new()
        {
            Title = title ?? First("Title"),
            Artists = artists,
            Album = First("WM/AlbumTitle"),
            AlbumArtist = First("WM/AlbumArtist"),
            Composer = First("WM/Composer"),
            Genres = All("WM/Genre"),
            Comment = description ?? First("Description"),
            Copyright = copyright ?? First("Copyright"),
            Lyrics = First("WM/Lyrics"),
            TrackNumber = track,
            TrackTotal = trackTotal,
            DiscNumber = disc,
            DiscTotal = discTotal,
            Date = date,
            Year = AudioTags.ParseYear(date),
            Pictures = pictures,
            ReplayGain = ReplayGain.FromFields(First("REPLAYGAIN_TRACK_GAIN"), First("REPLAYGAIN_TRACK_PEAK"), First("REPLAYGAIN_ALBUM_GAIN"),
                First("REPLAYGAIN_ALBUM_PEAK")),
        };
        return tags.IsEmpty ? AudioTags.Empty : tags;
    }
}
