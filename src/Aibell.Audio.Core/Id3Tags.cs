using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Aibell.Audio;

/// <summary>
/// Reads ID3 tags into <see cref="AudioTags"/>: ID3v2.2, ID3v2.3 and ID3v2.4 (id3.org: "ID3 tag version 2", "ID3 tag version 2.3.0", "ID3
/// tag version 2.4.0 – Main Structure" and "– Native Frames") and ID3v1/ID3v1.1 (id3.org "ID3v1"). Tags are untrusted: a damaged frame is
/// skipped and the frames before it are kept; nothing here throws on bad data.
/// </summary>
/// <remarks>
/// ID3v2 handles whole-tag (v2.2, v2.3) and per-frame (v2.4) unsynchronisation, the extended header, zlib-compressed frames, grouping and the
/// data length indicator. Encrypted frames are skipped. Text frames are read in all four encodings, with the null-separated values of v2.4.
/// v2.4 tags whose frame sizes were written as plain 32-bit numbers, as some taggers do, are read too.
/// </remarks>
public static class Id3Tags
{
    /// <summary>The largest ID3v2 tag read; a larger one is skipped unread.</summary>
    public const int MaxTagBytes = 64 << 20;

    /// <summary>The length of an ID3v1 tag, the last bytes of a file.</summary>
    public const int V1Length = 128;

    /// <summary>
    /// Reads an ID3v2 tag: <c>TIT2</c>, <c>TPE1</c>, <c>TALB</c>, <c>TPE2</c>, <c>TCOM</c>, <c>TCON</c>, <c>TCOP</c>, <c>COMM</c>, <c>USLT</c>, <c>TRCK</c>,
    /// <c>TPOS</c>, <c>TDRC</c> (or <c>TYER</c> and <c>TDAT</c>, else <c>TDRL</c>), <c>APIC</c>, and the <c>TXXX</c> frames
    /// <c>REPLAYGAIN_*</c>, <c>ALBUM ARTIST</c> and the comment and lyrics FFmpeg writes there; the v2.2 equivalents (<c>TT2</c>, <c>PIC</c>…) too.
    /// Without <c>REPLAYGAIN_*</c> frames, iTunes Sound Check (a <c>COMM</c> frame described <c>iTunNORM</c>) gives the track gain
    /// (<see cref="ReplayGain.FromSoundCheck"/>).
    /// </summary>
    /// <param name="tag">The tag, from its <c>ID3</c> header on; bytes after it are ignored.</param>
    /// <returns>The tags; <see cref="AudioTags.Empty"/> when there is no readable tag.</returns>
    public static AudioTags ReadV2(ReadOnlySpan<byte> tag)
    {
        if (ParseV2(tag) is not { } parsed) return AudioTags.Empty;
        V2Builder builder = new();
        foreach ((string id, byte[] data) in parsed.Frames) builder.Add(id, data, parsed.Major);
        return builder.Build();
    }

    /// <summary>
    /// Reads the chapters (<c>CHAP</c>) and tables of contents (<c>CTOC</c>) of an ID3v2.3 or ID3v2.4 tag (id3.org "ID3v2 Chapter Frame
    /// Addendum" 1.0), each with the tags of its embedded frames (<c>TIT2</c> for its title, <c>APIC</c> for its picture…).
    /// </summary>
    /// <param name="tag">The tag, from its <c>ID3</c> header on; bytes after it are ignored.</param>
    /// <returns>The chapters and tables of contents in tag order; <see cref="Id3ChapterIndex.Empty"/> when there are none.</returns>
    /// <example>
    /// <code language="csharp">
    /// foreach (Id3Chapter chapter in Id3Tags.ReadChapters(tagBytes).Chapters)
    ///     Console.WriteLine($"{chapter.Start:mm\:ss} {chapter.Title}");
    /// </code>
    /// </example>
    public static Id3ChapterIndex ReadChapters(ReadOnlySpan<byte> tag)
    {
        if (ParseV2(tag) is not { } parsed || parsed.Major < 3) return Id3ChapterIndex.Empty;
        List<Id3Chapter> chapters = [];
        List<Id3TableOfContents> contents = [];
        foreach ((string id, byte[] data) in parsed.Frames)
        {
            if (id == "CHAP" && ReadChapter(data, parsed.Major) is { } chapter) chapters.Add(chapter);
            else if (id == "CTOC" && ReadTableOfContents(data, parsed.Major) is { } toc) contents.Add(toc);
        }
        return chapters.Count == 0 && contents.Count == 0 ? Id3ChapterIndex.Empty : new Id3ChapterIndex(chapters, contents);
    }

    // The frames of an ID3v2 tag, decoded (unsynchronisation, compression, grouping and the data length indicator undone), with the v2.2 IDs
    // mapped to their v2.3 equivalents; null when it is no readable tag.
    private static (int Major, List<(string Id, byte[] Data)> Frames)? ParseV2(ReadOnlySpan<byte> tag)
    {
        if (tag.Length < 10 || !tag[..3].SequenceEqual("ID3"u8)) return null;
        int major = tag[3];
        byte flags = tag[5];
        if (major is < 2 or > 4 || tag[4] == 0xFF || (tag[6] | tag[7] | tag[8] | tag[9]) >= 0x80) return null;
        // ID3v2.2 defined a compression flag but no compression scheme: such a tag cannot be read.
        if (major == 2 && (flags & 0x40) != 0) return null;
        int size = Syncsafe(tag[6..10]);
        ReadOnlySpan<byte> body = tag.Slice(10, Math.Min(size, tag.Length - 10));
        // Before v2.4 the unsynchronisation flag covers the whole tag, the extended header included.
        if ((flags & 0x80) != 0 && major < 4) body = Resynchronise(body);
        if (major >= 3 && (flags & 0x40) != 0)
        {
            if (body.Length < 4) return null;
            long skip = major == 3 ? 4L + BinaryPrimitives.ReadUInt32BigEndian(body) : Syncsafe(body[..4]);
            if (skip < 4 || skip > body.Length) return null;
            body = body[(int)skip..];
        }
        return (major, Frames(body, major, allUnsynchronised: major == 4 && (flags & 0x80) != 0));
    }

    private static List<(string Id, byte[] Data)> Frames(ReadOnlySpan<byte> body, int major, bool allUnsynchronised)
    {
        List<Frame> frames = [];
        if (!Walk(body, major, syncsafe: major == 4, frames) && major == 4)
        {
            List<Frame> plain = [];
            if (Walk(body, major, syncsafe: false, plain)) frames = plain;
        }
        List<(string, byte[])> result = [];
        foreach (Frame frame in frames)
        {
            byte[]? data = FrameData(body.Slice(frame.Start, frame.Length), major, frame.Flags, allUnsynchronised);
            if (data is not null) result.Add((major == 2 ? FromV22(frame.Id) : frame.Id, data));
        }
        return result;
    }

    // CHAP: element ID (null-terminated ISO-8859-1), start and end time in milliseconds, start and end byte offset (0xFFFFFFFF when unused),
    // then embedded frames.
    private static Id3Chapter? ReadChapter(byte[] data, int major)
    {
        (int length, int next) = Terminated(0, data);
        if (data.Length - next < 16) return null;
        ReadOnlySpan<byte> times = data.AsSpan(next, 16);
        static long Offset(uint value) => value == uint.MaxValue ? -1 : value;
        return new Id3Chapter(Encoding.Latin1.GetString(data, 0, length),
            TimeSpan.FromMilliseconds(BinaryPrimitives.ReadUInt32BigEndian(times)), TimeSpan.FromMilliseconds(BinaryPrimitives.ReadUInt32BigEndian(times[4..])),
            Offset(BinaryPrimitives.ReadUInt32BigEndian(times[8..])), Offset(BinaryPrimitives.ReadUInt32BigEndian(times[12..])),
            Embedded(data.AsSpan(next + 16), major));
    }

    // CTOC: element ID, flags (bit 1 top-level, bit 0 ordered), an entry count, the child element IDs (null-terminated), then embedded frames.
    private static Id3TableOfContents? ReadTableOfContents(byte[] data, int major)
    {
        (int length, int next) = Terminated(0, data);
        if (data.Length - next < 2) return null;
        byte flags = data[next];
        int count = data[next + 1];
        ReadOnlySpan<byte> rest = data.AsSpan(next + 2);
        List<string> children = [];
        for (int i = 0; i < count && rest.Length > 0; i++)
        {
            (int childLength, int childNext) = Terminated(0, rest);
            children.Add(Encoding.Latin1.GetString(rest[..childLength]));
            rest = rest[childNext..];
        }
        return new Id3TableOfContents(Encoding.Latin1.GetString(data, 0, length), (flags & 2) != 0, (flags & 1) != 0, children, Embedded(rest, major));
    }

    private static AudioTags Embedded(ReadOnlySpan<byte> frames, int major)
    {
        V2Builder builder = new();
        foreach ((string id, byte[] data) in Frames(frames, major, allUnsynchronised: false)) builder.Add(id, data, major);
        return builder.Build();
    }

    /// <summary>Reads an ID3v1 or ID3v1.1 tag: title, artist, album, year, comment, the v1.1 track number and the genre index.</summary>
    /// <param name="tag">The last <see cref="V1Length"/> bytes of the file.</param>
    /// <returns>The tags; <see cref="AudioTags.Empty"/> when the bytes are not an ID3v1 tag.</returns>
    public static AudioTags ReadV1(ReadOnlySpan<byte> tag)
    {
        if (tag.Length < V1Length) return AudioTags.Empty;
        tag = tag[^V1Length..];
        if (!tag[..3].SequenceEqual("TAG"u8)) return AudioTags.Empty;
        ReadOnlySpan<byte> comment = tag.Slice(97, 30);
        int track = 0;
        // ID3v1.1: a zero 29th comment byte makes the 30th the track number.
        if (comment[28] == 0 && comment[29] != 0)
        {
            track = comment[29];
            comment = comment[..28];
        }
        string? year = V1Text(tag.Slice(93, 4));
        string? genre = GenreName(tag[127]);
        AudioTags tags = new()
        {
            Title = V1Text(tag.Slice(3, 30)),
            Artists = V1Text(tag.Slice(33, 30)) is { } artist ? [artist] : [],
            Album = V1Text(tag.Slice(63, 30)),
            Date = year,
            Year = AudioTags.ParseYear(year),
            Comment = V1Text(comment),
            TrackNumber = track,
            Genres = genre is null ? [] : [genre],
        };
        return tags.IsEmpty ? AudioTags.Empty : tags;
    }

    /// <summary>
    /// Reads the tags at the end of a seekable file: an ID3v1 tag, the Lyrics3 tag before it (id3.org "Lyrics3" and "Lyrics3 v2.00"), and
    /// before those an APEv2 (or APEv1) tag and an ID3v2.4 tag appended with a footer (id3.org "ID3 tag version 2.4.0 – Main Structure",
    /// section 3.5), in either order. The appended ID3v2 tag takes precedence, then the APE tag, then Lyrics3, then ID3v1. The stream position
    /// is restored.
    /// </summary>
    /// <param name="stream">The file.</param>
    /// <returns>The tags; <see cref="AudioTags.Empty"/> when there are none or the stream cannot seek.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    public static AudioTags ReadFileEnd(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek) return AudioTags.Empty;
        long saved = stream.Position;
        try
        {
            long end = stream.Length;
            AudioTags v1 = AudioTags.Empty;
            if (end >= V1Length)
            {
                byte[] last = ReadAt(stream, end - V1Length, V1Length);
                if (last.AsSpan().StartsWith("TAG"u8))
                {
                    v1 = ReadV1(last);
                    end -= V1Length;
                }
            }
            AudioTags lyrics = ReadLyrics3(stream, ref end);
            AudioTags ape = AudioTags.Empty, appended = AudioTags.Empty;
            for (int pass = 0; pass < 2; pass++)
            {
                if (ape.IsEmpty && end >= ApeTags.FooterLength)
                {
                    byte[] footer = ReadAt(stream, end - ApeTags.FooterLength, ApeTags.FooterLength);
                    long size = ApeTags.TagSize(footer);
                    if (size >= ApeTags.FooterLength && size <= end && size <= MaxTagBytes)
                    {
                        ape = ApeTags.Read(ReadAt(stream, end - size, (int)size));
                        end -= size;
                        continue;
                    }
                }
                if (appended.IsEmpty && end >= 20)
                {
                    // The footer repeats the header with "3DI"; the tag is the header, the frames and the footer.
                    byte[] footer = ReadAt(stream, end - 10, 10);
                    if (!footer.AsSpan().StartsWith("3DI"u8) || footer[3] != 4 || (footer[6] | footer[7] | footer[8] | footer[9]) >= 0x80) break;
                    long size = Syncsafe(footer.AsSpan(6)) + 20L;
                    if (size > end || size > MaxTagBytes) break;
                    byte[] tag = ReadAt(stream, end - size, (int)size);
                    if (!tag.AsSpan().StartsWith("ID3"u8)) break;
                    appended = ReadV2(tag);
                    end -= size;
                }
            }
            return appended.MergeWith(ape).MergeWith(lyrics).MergeWith(v1);
        }
        catch (IOException)
        {
            return AudioTags.Empty;
        }
        finally
        {
            stream.Position = saved;
        }
    }

    // The most lyrics a Lyrics3 v1 tag holds, and the most bytes a v2 tag may span (its size field has six decimal digits).
    private const int Lyrics3V1MaxBytes = 5100;
    private const int Lyrics3V2MaxBytes = 999_999;

    // A Lyrics3 tag ending at `end`, which moves to the tag's start. v2: "LYRICSBEGIN", fields of a three-letter ID, a five-digit size and
    // the text, then a six-digit size (from LYRICSBEGIN to the last field) and "LYRICS200". v1: "LYRICSBEGIN", the lyrics, "LYRICSEND".
    private static AudioTags ReadLyrics3(Stream stream, ref long end)
    {
        if (end < 20) return AudioTags.Empty;
        byte[] tail = ReadAt(stream, end - 15, 15);
        if (tail.AsSpan(6).SequenceEqual("LYRICS200"u8))
        {
            if (!int.TryParse(Encoding.ASCII.GetString(tail, 0, 6), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int size)
                || size < 11 || size > Lyrics3V2MaxBytes || size > end - 15) return AudioTags.Empty;
            byte[] tag = ReadAt(stream, end - 15 - size, size);
            if (!tag.AsSpan().StartsWith("LYRICSBEGIN"u8)) return AudioTags.Empty;
            end -= 15 + size;
            return Lyrics3V2Fields(tag.AsSpan(11));
        }
        if (!tail.AsSpan(6).SequenceEqual("LYRICSEND"u8)) return AudioTags.Empty;
        int span = (int)Math.Min(end - 9, Lyrics3V1MaxBytes + 11);
        byte[] before = ReadAt(stream, end - 9 - span, span);
        int begin = before.AsSpan().LastIndexOf("LYRICSBEGIN"u8);
        if (begin < 0) return AudioTags.Empty;
        string text = Encoding.Latin1.GetString(before.AsSpan(begin + 11)).Trim();
        end -= 9 + span - begin;
        return text.Length == 0 ? AudioTags.Empty : new AudioTags { Lyrics = text };
    }

    // LYR the lyrics, INF a comment, and the extended ETT title, EAR artist and EAL album (which ID3v1 cuts at 30 characters).
    private static AudioTags Lyrics3V2Fields(ReadOnlySpan<byte> fields)
    {
        Dictionary<string, string> values = new(StringComparer.Ordinal);
        while (fields.Length >= 8)
        {
            string id = Encoding.ASCII.GetString(fields[..3]);
            if (!int.TryParse(Encoding.ASCII.GetString(fields.Slice(3, 5)), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int size)
                || size > fields.Length - 8) break;
            string text = Encoding.Latin1.GetString(fields.Slice(8, size)).Trim();
            if (text.Length > 0) values.TryAdd(id, text);
            fields = fields[(8 + size)..];
        }
        AudioTags tags = new()
        {
            Title = values.GetValueOrDefault("ETT"),
            Artists = values.TryGetValue("EAR", out string? artist) ? [artist] : [],
            Album = values.GetValueOrDefault("EAL"),
            Comment = values.GetValueOrDefault("INF"),
            Lyrics = values.GetValueOrDefault("LYR"),
        };
        return tags.IsEmpty ? AudioTags.Empty : tags;
    }

    /// <summary>The genre an ID3v1 genre index names (the 80 genres of ID3v1 and the Winamp extensions up to 125, as id3.org lists them).</summary>
    /// <param name="index">The index.</param>
    /// <returns>The genre, or null for an index outside the list (255 means "none").</returns>
    public static string? GenreName(int index) => (uint)index < (uint)Genres.Length ? Genres[index] : null;

    private static readonly string[] Genres =
    [
        "Blues", "Classic Rock", "Country", "Dance", "Disco", "Funk", "Grunge", "Hip-Hop", "Jazz", "Metal", "New Age", "Oldies", "Other", "Pop",
        "R&B", "Rap", "Reggae", "Rock", "Techno", "Industrial", "Alternative", "Ska", "Death Metal", "Pranks", "Soundtrack", "Euro-Techno",
        "Ambient", "Trip-Hop", "Vocal", "Jazz+Funk", "Fusion", "Trance", "Classical", "Instrumental", "Acid", "House", "Game", "Sound Clip",
        "Gospel", "Noise", "AlternRock", "Bass", "Soul", "Punk", "Space", "Meditative", "Instrumental Pop", "Instrumental Rock", "Ethnic",
        "Gothic", "Darkwave", "Techno-Industrial", "Electronic", "Pop-Folk", "Eurodance", "Dream", "Southern Rock", "Comedy", "Cult", "Gangsta",
        "Top 40", "Christian Rap", "Pop/Funk", "Jungle", "Native American", "Cabaret", "New Wave", "Psychadelic", "Rave", "Showtunes", "Trailer",
        "Lo-Fi", "Tribal", "Acid Punk", "Acid Jazz", "Polka", "Retro", "Musical", "Rock & Roll", "Hard Rock",
        // Winamp extensions.
        "Folk", "Folk-Rock", "National Folk", "Swing", "Fast Fusion", "Bebob", "Latin", "Revival", "Celtic", "Bluegrass", "Avantgarde",
        "Gothic Rock", "Progressive Rock", "Psychedelic Rock", "Symphonic Rock", "Slow Rock", "Big Band", "Chorus", "Easy Listening", "Acoustic",
        "Humour", "Speech", "Chanson", "Opera", "Chamber Music", "Sonata", "Symphony", "Booty Bass", "Primus", "Porn Groove", "Satire",
        "Slow Jam", "Club", "Tango", "Samba", "Folklore", "Ballad", "Power Ballad", "Rhythmic Soul", "Freestyle", "Duet", "Punk Rock",
        "Drum Solo", "A capella", "Euro-House", "Dance Hall",
    ];

    private readonly record struct Frame(string Id, int Start, int Length, int Flags);

    private static int Syncsafe(ReadOnlySpan<byte> b) => (b[0] & 0x7F) << 21 | (b[1] & 0x7F) << 14 | (b[2] & 0x7F) << 7 | (b[3] & 0x7F);

    // Walks the frames; true when it ends cleanly (at the end of the body or at padding) rather than on a frame that does not fit.
    private static bool Walk(ReadOnlySpan<byte> body, int major, bool syncsafe, List<Frame> frames)
    {
        int idLength = major == 2 ? 3 : 4, headerLength = major == 2 ? 6 : 10;
        int position = 0;
        while (position + headerLength <= body.Length)
        {
            if (body[position] == 0) return true; // padding
            ReadOnlySpan<byte> id = body.Slice(position, idLength);
            foreach (byte c in id)
            {
                if (!char.IsAsciiLetterUpper((char)c) && !char.IsAsciiDigit((char)c)) return false;
            }
            ReadOnlySpan<byte> sizeBytes = body.Slice(position + idLength, idLength);
            long size;
            if (major == 2) size = sizeBytes[0] << 16 | sizeBytes[1] << 8 | sizeBytes[2];
            else if (syncsafe)
            {
                if ((sizeBytes[0] | sizeBytes[1] | sizeBytes[2] | sizeBytes[3]) >= 0x80) return false;
                size = Syncsafe(sizeBytes);
            }
            else size = BinaryPrimitives.ReadUInt32BigEndian(sizeBytes);
            int frameFlags = major == 2 ? 0 : body[position + 8] << 8 | body[position + 9];
            long start = position + headerLength;
            if (start + size > body.Length) return false;
            frames.Add(new Frame(Encoding.ASCII.GetString(id), (int)start, (int)size, frameFlags));
            position = (int)(start + size);
        }
        return position == body.Length || body[position..].IndexOfAnyExcept((byte)0) < 0;
    }

    // The frame's content once grouping, encryption, the data length indicator, unsynchronisation and compression are dealt with; null to skip it.
    private static byte[]? FrameData(ReadOnlySpan<byte> data, int major, int flags, bool allUnsynchronised)
    {
        bool compressed;
        if (major == 3)
        {
            compressed = (flags & 0x80) != 0;
            if ((flags & 0x40) != 0) return null; // encrypted
            int skip = (compressed ? 4 : 0) + ((flags & 0x20) != 0 ? 1 : 0);
            if (skip > data.Length) return null;
            data = data[skip..];
        }
        else if (major == 4)
        {
            compressed = (flags & 0x08) != 0;
            if ((flags & 0x04) != 0) return null; // encrypted
            int skip = ((flags & 0x40) != 0 ? 1 : 0) + ((flags & 0x01) != 0 ? 4 : 0);
            if (skip > data.Length) return null;
            data = data[skip..];
            if (allUnsynchronised || (flags & 0x02) != 0) data = Resynchronise(data);
        }
        else compressed = false;
        return compressed ? Inflate(data) : data.ToArray();
    }

    private static byte[]? Inflate(ReadOnlySpan<byte> data)
    {
        try
        {
            using ZLibStream zlib = new(new MemoryStream(data.ToArray()), CompressionMode.Decompress);
            using MemoryStream output = new();
            byte[] buffer = new byte[16 * 1024];
            int read;
            while ((read = zlib.Read(buffer)) > 0)
            {
                if (output.Length + read > MaxTagBytes) return null;
                output.Write(buffer, 0, read);
            }
            return output.ToArray();
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    // Unsynchronisation inserts a zero after every 0xFF; this removes it.
    private static byte[] Resynchronise(ReadOnlySpan<byte> data)
    {
        byte[] output = new byte[data.Length];
        int length = 0;
        for (int i = 0; i < data.Length; i++)
        {
            output[length++] = data[i];
            if (data[i] == 0xFF && i + 1 < data.Length && data[i + 1] == 0) i++;
        }
        return output[..length];
    }

    private static string FromV22(string id) => id switch
    {
        "TT2" => "TIT2",
        "TP1" => "TPE1",
        "TP2" => "TPE2",
        "TAL" => "TALB",
        "TCM" => "TCOM",
        "TCO" => "TCON",
        "TRK" => "TRCK",
        "TPA" => "TPOS",
        "TYE" => "TYER",
        "TDA" => "TDAT",
        "TCR" => "TCOP",
        "COM" => "COMM",
        "ULT" => "USLT",
        "PIC" => "PIC",
        "TXX" => "TXXX",
        _ => id,
    };

    private static string? V1Text(ReadOnlySpan<byte> field)
    {
        int end = field.IndexOf((byte)0);
        string text = Encoding.Latin1.GetString(end < 0 ? field : field[..end]).Trim();
        return text.Length == 0 ? null : text;
    }

    private static byte[] ReadAt(Stream stream, long position, int count)
    {
        stream.Position = position;
        byte[] buffer = new byte[count];
        stream.ReadExactly(buffer);
        return buffer;
    }

    // ---- text ----------------------------------------------------------------------------------------------------------------------------

    internal static string Decode(byte encoding, ReadOnlySpan<byte> bytes)
    {
        string text = encoding switch
        {
            0 => Encoding.Latin1.GetString(bytes),
            1 when bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF => Encoding.BigEndianUnicode.GetString(bytes[2..]),
            1 when bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE => Encoding.Unicode.GetString(bytes[2..]),
            1 => Encoding.Unicode.GetString(bytes),
            2 => Encoding.BigEndianUnicode.GetString(bytes),
            3 => Encoding.UTF8.GetString(bytes),
            _ => "",
        };
        return text.TrimStart('﻿');
    }

    // The length of a null-terminated string in this encoding and where what follows it starts.
    internal static (int Length, int Next) Terminated(byte encoding, ReadOnlySpan<byte> bytes)
    {
        if (encoding is 1 or 2)
        {
            for (int i = 0; i + 1 < bytes.Length; i += 2)
            {
                if (bytes[i] == 0 && bytes[i + 1] == 0) return (i, i + 2);
            }
            return (bytes.Length, bytes.Length);
        }
        int end = bytes.IndexOf((byte)0);
        return end < 0 ? (bytes.Length, bytes.Length) : (end, end + 1);
    }

    private static List<string> Values(byte encoding, ReadOnlySpan<byte> bytes)
    {
        List<string> values = [];
        while (bytes.Length > 0)
        {
            (int length, int next) = Terminated(encoding, bytes);
            values.Add(Decode(encoding, bytes[..length]));
            bytes = bytes[next..];
        }
        while (values.Count > 0 && values[^1].Length == 0) values.RemoveAt(values.Count - 1);
        return values;
    }

    private sealed class V2Builder
    {
        private readonly Dictionary<string, List<string>> text = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> user = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<AudioPicture> pictures = [];
        private string? comment, lyrics, soundCheck;

        public void Add(string id, byte[] data, int major)
        {
            if (data.Length == 0) return;
            byte encoding = data[0];
            if (encoding > 3) return;
            ReadOnlySpan<byte> rest = data.AsSpan(1);
            switch (id)
            {
                case "TXXX":
                    {
                        (int length, int next) = Terminated(encoding, rest);
                        string description = Decode(encoding, rest[..length]);
                        List<string> values = Values(encoding, rest[next..]);
                        if (values.Count > 0) user.TryAdd(description.Trim(), string.Join('\n', values));
                        break;
                    }
                case "COMM" or "USLT":
                    {
                        if (rest.Length < 3) return;
                        rest = rest[3..]; // language
                        (int length, int next) = Terminated(encoding, rest);
                        string description = Decode(encoding, rest[..length]);
                        (int textLength, _) = Terminated(encoding, rest[next..]);
                        string value = Decode(encoding, rest.Slice(next, textLength)).Trim();
                        if (value.Length == 0) return;
                        if (id == "USLT") lyrics ??= value;
                        // iTunes keeps its own data (iTunNORM, iTunSMPB…) in comments with a description.
                        else if (description.Length == 0) comment = value;
                        else if (description == "iTunNORM") soundCheck ??= value;
                        else if (!description.StartsWith("iTun", StringComparison.Ordinal)) comment ??= value;
                        break;
                    }
                case "APIC" or "PIC":
                    {
                        AudioPicture? picture = Picture(encoding, rest, id == "PIC");
                        if (picture is not null) pictures.Add(picture);
                        break;
                    }
                default:
                    if (id[0] == 'T' && !text.ContainsKey(id)) text[id] = Values(encoding, rest);
                    break;
            }
        }

        private static AudioPicture? Picture(byte encoding, ReadOnlySpan<byte> rest, bool v22)
        {
            string mediaType;
            if (v22)
            {
                if (rest.Length < 3) return null;
                string format = Encoding.Latin1.GetString(rest[..3]).Trim();
                mediaType = format.ToUpperInvariant() switch { "JPG" => "image/jpeg", "PNG" => "image/png", "-->" => "-->", _ => "image/" + format.ToLowerInvariant() };
                rest = rest[3..];
            }
            else
            {
                (int length, int next) = Terminated(0, rest);
                mediaType = Encoding.Latin1.GetString(rest[..length]).Trim();
                rest = rest[next..];
            }
            if (rest.Length < 1) return null;
            PictureType type = (PictureType)rest[0];
            rest = rest[1..];
            (int descriptionLength, int start) = Terminated(encoding, rest);
            string description = Decode(encoding, rest[..descriptionLength]);
            ReadOnlySpan<byte> data = rest[start..];
            if (data.Length == 0 || data.Length > AudioPicture.MaxPictureBytes) return null;
            if (mediaType.Length == 0 || !mediaType.Contains('/', StringComparison.Ordinal) && mediaType != "-->")
                mediaType = AudioPicture.GuessMediaType(data) ?? (mediaType.Length == 0 ? "image/" : "image/" + mediaType.ToLowerInvariant());
            return new AudioPicture(type, mediaType, description, 0, 0, 0, 0, data.ToArray());
        }

        private string? First(string id) => text.TryGetValue(id, out List<string>? values) ? values.Select(v => v.Trim()).FirstOrDefault(v => v.Length > 0) : null;

        private string[] All(string id) => text.TryGetValue(id, out List<string>? values) ? [.. values.Select(v => v.Trim()).Where(v => v.Length > 0)] : [];

        private string? User(params string[] names) => names.Select(n => user.GetValueOrDefault(n)?.Trim()).FirstOrDefault(v => !string.IsNullOrEmpty(v));

        public AudioTags Build()
        {
            (int track, int trackTotal) = AudioTags.ParseNumberPair(First("TRCK"));
            (int disc, int discTotal) = AudioTags.ParseNumberPair(First("TPOS"));
            string? date = First("TDRC") ?? YearAndDay(First("TYER"), First("TDAT")) ?? First("TDRL");
            AudioTags tags = new()
            {
                Title = First("TIT2"),
                Artists = All("TPE1"),
                Album = First("TALB"),
                AlbumArtist = First("TPE2") ?? User("ALBUM ARTIST", "ALBUMARTIST"),
                Composer = First("TCOM"),
                Genres = [.. All("TCON").SelectMany(ContentTypes).Distinct(StringComparer.Ordinal)],
                Comment = comment ?? User("comment"),
                Copyright = First("TCOP"),
                // FFmpeg writes its "lyrics" key as a TXXX frame described "USLT".
                Lyrics = lyrics ?? User("LYRICS", "UNSYNCEDLYRICS", "USLT"),
                TrackNumber = track,
                TrackTotal = trackTotal,
                DiscNumber = disc,
                DiscTotal = discTotal,
                Date = date,
                Year = AudioTags.ParseYear(date),
                Pictures = [.. pictures],
                ReplayGain = ReplayGain.FromFields(User("REPLAYGAIN_TRACK_GAIN"), User("REPLAYGAIN_TRACK_PEAK"),
                    User("REPLAYGAIN_ALBUM_GAIN"), User("REPLAYGAIN_ALBUM_PEAK")) is { IsEmpty: false } gain ? gain : ReplayGain.FromSoundCheck(soundCheck),
            };
            return tags.IsEmpty ? AudioTags.Empty : tags;
        }

        // TYER "1999" and TDAT "DDMM" (ID3v2.3) as an ISO 8601 date.
        private static string? YearAndDay(string? year, string? dayMonth)
        {
            if (year is null) return null;
            if (dayMonth is { Length: 4 } && dayMonth.All(char.IsAsciiDigit) && year.Length == 4) return $"{year}-{dayMonth[2..]}-{dayMonth[..2]}";
            return year;
        }

        // TCON: "Rock", "17", "(17)", "(17)Rock", "(RX)", "(CR)", or "((" for a name that starts with a parenthesis.
        private static IEnumerable<string> ContentTypes(string value)
        {
            List<string> genres = [];
            string rest = value;
            while (rest.StartsWith('(') && !rest.StartsWith("((", StringComparison.Ordinal))
            {
                int close = rest.IndexOf(')', StringComparison.Ordinal);
                if (close < 0) break;
                string code = rest[1..close];
                if (code == "RX") genres.Add("Remix");
                else if (code == "CR") genres.Add("Cover");
                else if (int.TryParse(code, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int index) && GenreName(index) is { } name) genres.Add(name);
                rest = rest[(close + 1)..];
            }
            if (rest.StartsWith("((", StringComparison.Ordinal)) rest = rest[1..];
            rest = rest.Trim();
            if (rest.Length > 0)
            {
                // A refinement after a code replaces the code's name.
                if (genres.Count > 0) genres.RemoveAt(genres.Count - 1);
                genres.Add(int.TryParse(rest, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int index) && GenreName(index) is { } name ? name : rest);
            }
            return genres;
        }
    }
}
