using System.Buffers.Binary;
using System.Text;

namespace Aibell.Audio;

/// <summary>One field of a Vorbis comment: the name as written (compare it case-insensitively) and the value.</summary>
/// <param name="Name">The field name, such as <c>TITLE</c> or <c>ARTIST</c>.</param>
/// <param name="Value">The value, UTF-8 decoded.</param>
public readonly record struct VorbisCommentField(string Name, string Value);

/// <summary>
/// A Vorbis comment block (the Vorbis I specification, section 5): the vendor string and a list of <c>NAME=value</c> fields, which FLAC
/// (VORBIS_COMMENT), Ogg Vorbis and Ogg Opus (OpusTags) all use for their tags. A name may repeat (several artists, for example), names are
/// case-insensitive, and the field order is kept. <c>METADATA_BLOCK_PICTURE</c> fields are decoded into <see cref="Pictures"/>.
/// </summary>
/// <example>
/// <code language="csharp">
/// using FlacDecoder decoder = FlacDecoder.Open(File.OpenRead("song.flac"));
/// Console.WriteLine($"{decoder.Comments["ARTIST"]} - {decoder.Comments["TITLE"]}");
/// foreach (string genre in decoder.Comments.GetValues("GENRE")) Console.WriteLine(genre);
/// </code>
/// </example>
public sealed class VorbisComments
{
    /// <summary>The largest comment block <see cref="Parse"/> reads: 64 MiB. Larger blocks yield the fields that fit.</summary>
    public const int MaxBlockBytes = 64 << 20;

    private const string PictureField = "METADATA_BLOCK_PICTURE";
    private static readonly UTF8Encoding Utf8 = new(false, false);

    private readonly VorbisCommentField[] fields;

    private VorbisComments(string vendor, VorbisCommentField[] fields, AudioPicture[] pictures)
    {
        Vendor = vendor;
        this.fields = fields;
        Pictures = pictures;
    }

    /// <summary>No vendor string and no fields: what a decoder reports for a file without comments.</summary>
    public static VorbisComments Empty { get; } = new("", [], []);

    /// <summary>The vendor string, which names the encoder; empty when absent.</summary>
    public string Vendor { get; }

    /// <summary>Every field in the order it is stored, <c>METADATA_BLOCK_PICTURE</c> fields included.</summary>
    public IReadOnlyList<VorbisCommentField> Fields => fields;

    /// <summary>The pictures from <c>METADATA_BLOCK_PICTURE</c> fields that decode; damaged ones are left out.</summary>
    public IReadOnlyList<AudioPicture> Pictures { get; }

    /// <summary>The first value of the field <paramref name="name"/> (case-insensitive), or null when there is none.</summary>
    /// <param name="name">The field name, such as <c>TITLE</c>.</param>
    public string? this[string name]
    {
        get
        {
            ArgumentNullException.ThrowIfNull(name);
            foreach (VorbisCommentField field in fields)
            {
                if (string.Equals(field.Name, name, StringComparison.OrdinalIgnoreCase)) return field.Value;
            }
            return null;
        }
    }

    /// <summary>Every value of the field <paramref name="name"/> (case-insensitive), in order; empty when there is none.</summary>
    /// <param name="name">The field name, such as <c>ARTIST</c>.</param>
    /// <returns>The values, possibly none.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is null.</exception>
    public IReadOnlyList<string> GetValues(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        List<string> values = [];
        foreach (VorbisCommentField field in fields)
        {
            if (string.Equals(field.Name, name, StringComparison.OrdinalIgnoreCase)) values.Add(field.Value);
        }
        return values;
    }

    /// <summary>
    /// Reads a comment block: vendor length and string, field count, then each field's length and text, all lengths little-endian (Vorbis I
    /// section 5.2.1). Tags never stop a file from playing, so damage is tolerated: a truncated block yields the fields before the damage, a
    /// field without <c>=</c> or with an invalid name is skipped, and invalid UTF-8 is replaced.
    /// </summary>
    /// <param name="data">The block, from the vendor length on: without the <c>\x03vorbis</c> or <c>OpusTags</c> magic or the FLAC block header.</param>
    /// <returns>The comments; <see cref="Empty"/>'s content when nothing could be read.</returns>
    public static VorbisComments Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxBlockBytes) data = data[..MaxBlockBytes];
        int at = 0;
        if (!TryText(data, ref at, out ReadOnlySpan<byte> vendorBytes)) return Empty;
        string vendor = Utf8.GetString(vendorBytes);
        List<VorbisCommentField> fields = [];
        List<AudioPicture> pictures = [];
        if (data.Length - at >= 4)
        {
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
            at += 4;
            for (uint i = 0; i < count && TryText(data, ref at, out ReadOnlySpan<byte> text); i++)
            {
                int equals = text.IndexOf((byte)'=');
                if (equals <= 0 || !IsValidName(text[..equals])) continue;
                VorbisCommentField field = new(Encoding.ASCII.GetString(text[..equals]), Utf8.GetString(text[(equals + 1)..]));
                fields.Add(field);
                if (string.Equals(field.Name, PictureField, StringComparison.OrdinalIgnoreCase) && DecodePicture(field.Value) is { } picture) pictures.Add(picture);
            }
        }
        return new VorbisComments(vendor, [.. fields], [.. pictures]);
    }

    // Field names are ASCII 0x20 to 0x7D without '=' (Vorbis I section 5.2.3).
    private static bool IsValidName(ReadOnlySpan<byte> name)
    {
        foreach (byte b in name)
        {
            if (b is < 0x20 or > 0x7D) return false;
        }
        return true;
    }

    private static AudioPicture? DecodePicture(string base64)
    {
        byte[] bytes = new byte[base64.Length * 3 / 4 + 3];
        return Convert.TryFromBase64String(base64.Trim(), bytes, out int written) ? AudioPicture.TryParse(bytes.AsSpan(0, written)) : null;
    }

    private static bool TryText(ReadOnlySpan<byte> data, ref int at, out ReadOnlySpan<byte> text)
    {
        text = default;
        if (data.Length - at < 4) return false;
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
        if (length > (uint)(data.Length - at - 4)) return false;
        text = data.Slice(at + 4, (int)length);
        at += 4 + (int)length;
        return true;
    }
}
