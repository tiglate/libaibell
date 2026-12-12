using System.Buffers.Binary;
using System.Text;

namespace Aibell.Audio;

/// <summary>
/// Reads APEv2 and APEv1 tags (the "APEv2 specification" and "APE key" pages of the Hydrogenaudio wiki) into <see cref="AudioTags"/>. The
/// tag is untrusted: reading stops at the first item that does not fit and keeps the items before it.
/// </summary>
public static class ApeTags
{
    /// <summary>The length of the <c>APETAGEX</c> footer that ends a tag.</summary>
    public const int FooterLength = 32;

    // The "Cover Art (…)" keys, in the order of the ID3v2 picture types.
    private static readonly string[] CoverKeys =
    [
        "Other", "Icon", "Other Icon", "Front", "Back", "Leaflet", "Media", "Lead Artist", "Artist", "Conductor", "Band", "Composer", "Lyricist",
        "Recording Location", "During Recording", "During Performance", "Video Capture", "Fish", "Illustration", "Band Logotype", "Publisher Logotype",
    ];

    /// <summary>The size of the tag a footer ends (items and footer, without the optional header), or 0 when the bytes are not a footer.</summary>
    /// <param name="footer">The last <see cref="FooterLength"/> bytes of the tag.</param>
    /// <returns>The tag size in bytes, or 0.</returns>
    public static long TagSize(ReadOnlySpan<byte> footer) =>
        footer.Length >= FooterLength && footer[..8].SequenceEqual("APETAGEX"u8) ? BinaryPrimitives.ReadUInt32LittleEndian(footer[12..]) : 0;

    /// <summary>
    /// Reads a tag: the items <c>Title</c>, <c>Artist</c>, <c>Album</c>, <c>Album Artist</c>, <c>Composer</c>, <c>Genre</c>,
    /// <c>Comment</c>, <c>Copyright</c>, <c>Lyrics</c>, <c>Track</c>, <c>Disc</c>, <c>Year</c>, <c>REPLAYGAIN_*</c> and the binary <c>Cover Art (…)</c> items
    /// (a file name, a zero byte, then the image). Keys are matched without regard to case; text items may hold several null-separated values.
    /// </summary>
    /// <param name="tag">The tag's items followed by its footer (an optional header before the items is allowed).</param>
    /// <returns>The tags; <see cref="AudioTags.Empty"/> when the bytes end in no readable tag.</returns>
    public static AudioTags Read(ReadOnlySpan<byte> tag)
    {
        long size = TagSize(tag.Length >= FooterLength ? tag[^FooterLength..] : []);
        if (size < FooterLength) return AudioTags.Empty;
        ReadOnlySpan<byte> footer = tag[^FooterLength..];
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(footer[16..]);
        ReadOnlySpan<byte> items = tag[(int)Math.Max(0, tag.Length - size)..^FooterLength];

        Dictionary<string, List<string>> text = new(StringComparer.OrdinalIgnoreCase);
        List<AudioPicture> pictures = [];
        for (uint i = 0; i < count && items.Length >= 9; i++)
        {
            uint valueLength = BinaryPrimitives.ReadUInt32LittleEndian(items);
            uint flags = BinaryPrimitives.ReadUInt32LittleEndian(items[4..]);
            ReadOnlySpan<byte> rest = items[8..];
            int keyEnd = rest.IndexOf((byte)0);
            if (keyEnd is < 2 or > 255 || valueLength > rest.Length - keyEnd - 1) break;
            ReadOnlySpan<byte> keyBytes = rest[..keyEnd];
            if (keyBytes.IndexOfAnyExceptInRange((byte)0x20, (byte)0x7E) >= 0) break;
            string key = Encoding.ASCII.GetString(keyBytes);
            ReadOnlySpan<byte> value = rest.Slice(keyEnd + 1, (int)valueLength);
            items = rest[(keyEnd + 1 + (int)valueLength)..];
            int type = (int)(flags >> 1 & 3);
            if (type == 0)
            {
                List<string> values = [.. Encoding.UTF8.GetString(value).Split('\0').Select(v => v.Trim()).Where(v => v.Length > 0)];
                if (values.Count > 0 && !text.ContainsKey(key)) text[key] = values;
            }
            else if (type == 1 && key.StartsWith("Cover Art (", StringComparison.OrdinalIgnoreCase) && key.EndsWith(')'))
            {
                int nameEnd = value.IndexOf((byte)0);
                if (nameEnd < 0) continue;
                ReadOnlySpan<byte> image = value[(nameEnd + 1)..];
                if (image.Length == 0 || image.Length > AudioPicture.MaxPictureBytes) continue;
                int typeIndex = Array.FindIndex(CoverKeys, k => k.Equals(key[11..^1], StringComparison.OrdinalIgnoreCase));
                string name = Encoding.UTF8.GetString(value[..nameEnd]);
                pictures.Add(new AudioPicture(typeIndex < 0 ? PictureType.Other : (PictureType)typeIndex, AudioPicture.GuessMediaType(image) ?? "image/",
                    name, 0, 0, 0, 0, image.ToArray()));
            }
        }

        string? First(params string[] keys) => keys.Select(k => text.GetValueOrDefault(k)?[0]).FirstOrDefault(v => v is not null);
        string[] All(string key) => text.TryGetValue(key, out List<string>? values) ? [.. values] : [];
        (int track, int trackTotal) = AudioTags.ParseNumberPair(First("Track"));
        (int disc, int discTotal) = AudioTags.ParseNumberPair(First("Disc"));
        string? date = First("Year", "Date");
        AudioTags tags = new()
        {
            Title = First("Title"),
            Artists = All("Artist"),
            Album = First("Album"),
            AlbumArtist = First("Album Artist", "AlbumArtist"),
            Composer = First("Composer"),
            Genres = All("Genre"),
            Comment = First("Comment"),
            Copyright = First("Copyright"),
            Lyrics = First("Lyrics"),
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
