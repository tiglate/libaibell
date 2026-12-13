using System.Buffers.Binary;
using System.Text;

namespace Aibell.Audio;

/// <summary>What an embedded picture shows: the picture types of RFC 9639 section 8.8 (Table 13), shared with ID3v2 APIC frames.</summary>
public enum PictureType
{
    /// <summary>Other.</summary>
    Other = 0,

    /// <summary>A 32×32 pixel PNG file icon.</summary>
    FileIcon = 1,

    /// <summary>Another file icon.</summary>
    OtherFileIcon = 2,

    /// <summary>Front cover.</summary>
    FrontCover = 3,

    /// <summary>Back cover.</summary>
    BackCover = 4,

    /// <summary>Liner notes page.</summary>
    LinerNotesPage = 5,

    /// <summary>Media label (the CD, vinyl record or the like).</summary>
    MediaLabel = 6,

    /// <summary>Lead artist, lead performer or soloist.</summary>
    LeadArtist = 7,

    /// <summary>Artist or performer.</summary>
    Artist = 8,

    /// <summary>Conductor.</summary>
    Conductor = 9,

    /// <summary>Band or orchestra.</summary>
    Band = 10,

    /// <summary>Composer.</summary>
    Composer = 11,

    /// <summary>Lyricist or text writer.</summary>
    Lyricist = 12,

    /// <summary>Recording location.</summary>
    RecordingLocation = 13,

    /// <summary>During recording.</summary>
    DuringRecording = 14,

    /// <summary>During performance.</summary>
    DuringPerformance = 15,

    /// <summary>Movie or video screen capture.</summary>
    ScreenCapture = 16,

    /// <summary>A bright colored fish.</summary>
    BrightColoredFish = 17,

    /// <summary>Illustration.</summary>
    Illustration = 18,

    /// <summary>Band or artist logotype.</summary>
    BandLogotype = 19,

    /// <summary>Publisher or studio logotype.</summary>
    PublisherLogotype = 20,
}

/// <summary>
/// A picture embedded in a file, in the layout of the FLAC PICTURE metadata block (RFC 9639 section 8.8), which Vorbis and Opus comments also
/// carry, base64 encoded, in a <c>METADATA_BLOCK_PICTURE</c> field.
/// </summary>
/// <param name="Type">What the picture shows. Values above 20 are reserved and kept as they are.</param>
/// <param name="MediaType">The media type, such as <c>image/jpeg</c> or <c>image/png</c>; <c>--&gt;</c> when <see cref="Data"/> is a URL (<see cref="IsLink"/>).</param>
/// <param name="Description">The description, often empty.</param>
/// <param name="Width">The width in pixels, or 0 when not given.</param>
/// <param name="Height">The height in pixels, or 0 when not given.</param>
/// <param name="ColorDepth">The bits per pixel, or 0 when not given.</param>
/// <param name="ColorCount">The colors of an indexed picture, or 0 for other pictures.</param>
/// <param name="Data">The image file (or the URL's bytes when <see cref="IsLink"/>).</param>
public sealed record AudioPicture(PictureType Type, string MediaType, string Description, int Width, int Height, int ColorDepth, int ColorCount, byte[] Data)
{
    /// <summary>The largest picture <see cref="TryParse"/> accepts: 16 MiB, the most a FLAC metadata block can hold.</summary>
    public const int MaxPictureBytes = 16 << 20;

    /// <summary>True when <see cref="Data"/> holds a URL to the picture rather than the picture itself.</summary>
    public bool IsLink => MediaType == "-->";

    /// <summary>Reads a picture in the FLAC PICTURE block layout (big-endian fields, RFC 9639 section 8.8).</summary>
    /// <param name="data">The block body, without the four-byte metadata block header.</param>
    /// <returns>The picture, or null when the data is truncated or a length field is out of range.</returns>
    public static AudioPicture? TryParse(ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxPictureBytes + 1024) return null;
        int at = 0;
        if (!TryUInt(data, ref at, out uint type)) return null;
        if (!TryBytes(data, ref at, out ReadOnlySpan<byte> mediaType)) return null;
        if (!TryBytes(data, ref at, out ReadOnlySpan<byte> description)) return null;
        if (!TryUInt(data, ref at, out uint width) || !TryUInt(data, ref at, out uint height)
            || !TryUInt(data, ref at, out uint depth) || !TryUInt(data, ref at, out uint colors)) return null;
        if (!TryBytes(data, ref at, out ReadOnlySpan<byte> image)) return null;
        return new AudioPicture((PictureType)(int)Math.Min(type, int.MaxValue), Encoding.Latin1.GetString(mediaType), Encoding.UTF8.GetString(description),
            Clamp(width), Clamp(height), Clamp(depth), Clamp(colors), image.ToArray());
    }

    private static int Clamp(uint value) => (int)Math.Min(value, int.MaxValue);

    private static bool TryUInt(ReadOnlySpan<byte> data, ref int at, out uint value)
    {
        value = 0;
        if (data.Length - at < 4) return false;
        value = BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
        at += 4;
        return true;
    }

    private static bool TryBytes(ReadOnlySpan<byte> data, ref int at, out ReadOnlySpan<byte> bytes)
    {
        bytes = default;
        if (!TryUInt(data, ref at, out uint length) || length > (uint)(data.Length - at)) return false;
        bytes = data.Slice(at, (int)length);
        at += (int)length;
        return true;
    }

    /// <summary>Names the image format from its signature, for pictures a tag stores without a media type.</summary>
    /// <param name="data">The picture's bytes; the first dozen are enough.</param>
    /// <returns><c>image/jpeg</c>, <c>image/png</c>, <c>image/gif</c>, <c>image/bmp</c> or <c>image/webp</c>; null for anything else.</returns>
    public static string? GuessMediaType(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])) return "image/jpeg";
        if (data.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G'])) return "image/png";
        if (data.StartsWith("GIF8"u8)) return "image/gif";
        if (data.StartsWith("BM"u8)) return "image/bmp";
        if (data.Length >= 12 && data.StartsWith("RIFF"u8) && data[8..12].SequenceEqual("WEBP"u8)) return "image/webp";
        return null;
    }
}
