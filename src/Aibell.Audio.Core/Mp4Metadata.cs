using System.Buffers.Binary;
using System.Text;

namespace Aibell.Audio;

/// <summary>
/// Reads the iTunes-style item list of an MP4 file (<c>moov/udta/meta/ilst</c>) into <see cref="AudioTags"/>, following Apple's QuickTime
/// File Format Specification ("Metadata": the item list, data atoms and well-known data types) and ISO/IEC 14496-12 8.11.1 for <c>meta</c>.
/// The boxes are untrusted: a damaged item is skipped and the items before it are kept.
/// </summary>
/// <remarks>
/// Items read: <c>©nam</c>, <c>©ART</c>, <c>©alb</c>, <c>aART</c>, <c>©wrt</c>, <c>©gen</c> (or the ID3v1 index of <c>gnre</c>),
/// <c>©cmt</c>, <c>cprt</c>, <c>©lyr</c>, <c>©day</c>, <c>trkn</c>, <c>disk</c>, every <c>covr</c> image, and the freeform
/// (<c>----</c>) <c>com.apple.iTunes</c> items <c>replaygain_track_gain</c>, <c>replaygain_track_peak</c>, <c>replaygain_album_gain</c>
/// and <c>replaygain_album_peak</c>; without them, <c>iTunNORM</c> (iTunes Sound Check, <see cref="ReplayGain.FromSoundCheck"/>) gives the track
/// gain.
/// </remarks>
public static class Mp4Metadata
{
    private const uint Udta = 0x75647461, Meta = 0x6D657461, Ilst = 0x696C7374, Hdlr = 0x68646C72, Data = 0x64617461, Mean = 0x6D65616E, Name = 0x6E616D65;
    private const uint Freeform = 0x2D2D2D2D; // "----"

    // "©nam" and its kin start with the byte 0xA9; written as a C# string the © would be encoded as two UTF-8 bytes.
    private static uint Copyright(char a, char b, char c) => 0xA9u << 24 | (uint)a << 16 | (uint)b << 8 | c;

    private static uint Code(string text) => BinaryPrimitives.ReadUInt32BigEndian(Encoding.ASCII.GetBytes(text));

    private static readonly uint TitleItem = Copyright('n', 'a', 'm'), ArtistItem = Copyright('A', 'R', 'T'), AlbumItem = Copyright('a', 'l', 'b');
    private static readonly uint ComposerItem = Copyright('w', 'r', 't'), GenreItem = Copyright('g', 'e', 'n'), CommentItem = Copyright('c', 'm', 't');
    private static readonly uint LyricsItem = Copyright('l', 'y', 'r'), DateItem = Copyright('d', 'a', 'y');
    private static readonly uint AlbumArtistItem = Code("aART"), GenreIndexItem = Code("gnre"), TrackItem = Code("trkn"), DiscItem = Code("disk");
    private static readonly uint CoverItem = Code("covr"), CopyrightItem = Code("cprt");

    /// <summary>Reads the item list of a movie box.</summary>
    /// <param name="movie">The content of the <c>moov</c> box, after its header.</param>
    /// <returns>The tags; <see cref="AudioTags.Empty"/> when the movie has no readable item list.</returns>
    public static AudioTags Read(ReadOnlySpan<byte> movie)
    {
        ReadOnlySpan<byte> udta = Child(movie, Udta);
        // Some writers put the meta box straight in moov.
        ReadOnlySpan<byte> meta = Child(udta, Meta);
        if (meta.IsEmpty) meta = Child(movie, Meta);
        if (meta.Length < 8) return AudioTags.Empty;
        // An ISO meta box is a FullBox (4 bytes of version and flags before its children); QuickTime's is a plain box. Its first child is hdlr.
        bool plain = BinaryPrimitives.ReadUInt32BigEndian(meta[4..]) == Hdlr;
        ReadOnlySpan<byte> ilst = Child(plain ? meta : meta[4..], Ilst);
        return ilst.IsEmpty ? AudioTags.Empty : ReadItems(ilst);
    }

    /// <summary>Reads the item list of an MP4 file's movie box; the stream position is restored.</summary>
    /// <param name="stream">The file, seekable.</param>
    /// <returns>The tags; <see cref="AudioTags.Empty"/> when the file has none or the stream cannot seek.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    public static AudioTags Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek) return AudioTags.Empty;
        long saved = stream.Position;
        try
        {
            return Mp4AudioTrack.TryReadMovieBox(stream) is { } movie ? Read(movie) : AudioTags.Empty;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException)
        {
            return AudioTags.Empty;
        }
        finally
        {
            stream.Position = saved;
        }
    }

    private static AudioTags ReadItems(ReadOnlySpan<byte> ilst)
    {
        Dictionary<uint, string> text = [];
        Dictionary<string, string> freeform = new(StringComparer.OrdinalIgnoreCase);
        List<AudioPicture> pictures = [];
        int track = 0, trackTotal = 0, disc = 0, discTotal = 0;
        string? indexGenre = null;
        foreach ((uint type, int start, int end) in Boxes(ilst))
        {
            ReadOnlySpan<byte> item = ilst[start..end];
            if (type == Freeform)
            {
                string? mean = null, name = null, value = null;
                foreach ((uint childType, int s, int e) in Boxes(item))
                {
                    ReadOnlySpan<byte> child = item[s..e];
                    if (childType == Mean && child.Length >= 4) mean = Encoding.UTF8.GetString(child[4..]);
                    else if (childType == Name && child.Length >= 4) name = Encoding.UTF8.GetString(child[4..]);
                    else if (childType == Data && value is null && DataText(child) is { } v) value = v;
                }
                if (mean == "com.apple.iTunes" && name is not null && value is not null) freeform.TryAdd(name, value);
                continue;
            }
            foreach ((uint childType, int s, int e) in Boxes(item))
            {
                if (childType != Data) continue;
                ReadOnlySpan<byte> data = item[s..e];
                if (data.Length < 8) continue;
                int wellKnown = data[1] << 16 | data[2] << 8 | data[3];
                ReadOnlySpan<byte> value = data[8..];
                if (type == CoverItem)
                {
                    if (value.Length == 0 || value.Length > AudioPicture.MaxPictureBytes) continue;
                    string mediaType = wellKnown switch { 13 => "image/jpeg", 14 => "image/png", 27 => "image/bmp", _ => AudioPicture.GuessMediaType(value) ?? "image/" };
                    // The first cover is the front cover; iTunes does not say what the others show.
                    pictures.Add(new AudioPicture(pictures.Count == 0 ? PictureType.FrontCover : PictureType.Other, mediaType, "", 0, 0, 0, 0, value.ToArray()));
                    continue;
                }
                if (type == TrackItem || type == DiscItem)
                {
                    // Two reserved bytes, the number, the total (16-bit each).
                    if (value.Length < 6) break;
                    int number = BinaryPrimitives.ReadUInt16BigEndian(value[2..]), total = BinaryPrimitives.ReadUInt16BigEndian(value[4..]);
                    if (type == TrackItem) (track, trackTotal) = (number, total);
                    else (disc, discTotal) = (number, total);
                    break;
                }
                if (type == GenreIndexItem)
                {
                    // The ID3v1 genre index plus one.
                    if (value.Length >= 2) indexGenre = Id3Tags.GenreName(BinaryPrimitives.ReadUInt16BigEndian(value) - 1);
                    break;
                }
                if (DataText(data) is { } t && !text.ContainsKey(type)) text[type] = t;
                break;
            }
        }

        string? Text(uint type) => text.TryGetValue(type, out string? value) && value.Trim().Length > 0 ? value.Trim() : null;
        string? Free(string name) => freeform.GetValueOrDefault(name);
        string? date = Text(DateItem);
        AudioTags tags = new()
        {
            Title = Text(TitleItem),
            Artists = Text(ArtistItem) is { } artist ? [artist] : [],
            Album = Text(AlbumItem),
            AlbumArtist = Text(AlbumArtistItem),
            Composer = Text(ComposerItem),
            Genres = (Text(GenreItem) ?? indexGenre) is { } genre ? [genre] : [],
            Comment = Text(CommentItem),
            Copyright = Text(CopyrightItem),
            Lyrics = Text(LyricsItem),
            TrackNumber = track,
            TrackTotal = trackTotal,
            DiscNumber = disc,
            DiscTotal = discTotal,
            Date = date,
            Year = AudioTags.ParseYear(date),
            Pictures = pictures,
            ReplayGain = ReplayGain.FromFields(Free("replaygain_track_gain"), Free("replaygain_track_peak"), Free("replaygain_album_gain"), Free("replaygain_album_peak"))
                is { IsEmpty: false } gain ? gain : ReplayGain.FromSoundCheck(Free("iTunNORM")),
        };
        return tags.IsEmpty ? AudioTags.Empty : tags;
    }

    // A data atom's value as text: well-known type 1 (UTF-8) or 2 (UTF-16 big-endian); null for other types.
    private static string? DataText(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8) return null;
        int wellKnown = data[1] << 16 | data[2] << 8 | data[3];
        return wellKnown switch
        {
            1 => Encoding.UTF8.GetString(data[8..]).TrimEnd('\0'),
            2 => Encoding.BigEndianUnicode.GetString(data[8..]).TrimEnd('\0'),
            _ => null,
        };
    }

    private static ReadOnlySpan<byte> Child(ReadOnlySpan<byte> parent, uint wanted)
    {
        foreach ((uint type, int start, int end) in Boxes(parent))
        {
            if (type == wanted) return parent[start..end];
        }
        return [];
    }

    private static List<(uint Type, int Start, int End)> Boxes(ReadOnlySpan<byte> data)
    {
        List<(uint, int, int)> boxes = [];
        int position = 0;
        while (data.Length - position >= 8)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(data[position..]);
            uint type = BinaryPrimitives.ReadUInt32BigEndian(data[(position + 4)..]);
            int header = 8;
            if (size == 1)
            {
                if (data.Length - position < 16) break;
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(data[(position + 8)..]);
                header = 16;
            }
            else if (size == 0) size = data.Length - position;
            if (size < header || size > data.Length - position) break;
            boxes.Add((type, position + header, position + (int)size));
            position += (int)size;
        }
        return boxes;
    }
}
