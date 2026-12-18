using System.Globalization;

namespace Aibell.Audio.Matroska;

/// <summary>
/// The library fields <see cref="MatroskaTagWriter"/> can change. A null field is left as it is; an empty text (or 0 for a number) removes it.
/// </summary>
/// <param name="Title">The new TITLE.</param>
/// <param name="Artist">The new ARTIST.</param>
/// <param name="Album">The new album title.</param>
/// <param name="AlbumArtist">The new ALBUM_ARTIST.</param>
/// <param name="Genre">The new GENRE.</param>
/// <param name="Composer">The new COMPOSER.</param>
/// <param name="Comment">The new COMMENT.</param>
/// <param name="Year">The new year (DATE).</param>
/// <param name="TrackNumber">The new track number (PART_NUMBER).</param>
/// <param name="DiscNumber">The new disc number (DISC).</param>
/// <param name="Artwork">A change to the pictures, or null to leave them.</param>
public sealed record MatroskaTagEdit(
    string? Title = null,
    string? Artist = null,
    string? Album = null,
    string? AlbumArtist = null,
    string? Genre = null,
    string? Composer = null,
    string? Comment = null,
    int? Year = null,
    int? TrackNumber = null,
    int? DiscNumber = null,
    MatroskaArtworkEdit? Artwork = null);

/// <summary>
/// A change to the pictures of a Matroska file. <see cref="Index"/> is a position in <see cref="MatroskaPictures.Read"/>'s list: that picture is
/// replaced by <see cref="ImageData"/> (JPEG or PNG), or removed when it is null; a null index adds the image, as the normal cover ("cover.jpg"
/// or "cover.png", first in storage order) when the file has none, else as another picture.
/// </summary>
/// <param name="Index">The picture to replace or remove, or null to add one.</param>
/// <param name="ImageData">The JPEG or PNG bytes, or null to remove the picture at <paramref name="Index"/>.</param>
public sealed record MatroskaArtworkEdit(int? Index, byte[]? ImageData);

/// <summary>
/// Writes library fields into the tags of a Matroska or WebM file (RFC 9559: Tags / Tag / SimpleTag), as FFmpeg lays them out: one Tag without a
/// target holds TITLE, ARTIST, ALBUM, ALBUM_ARTIST, GENRE, COMPOSER, COMMENT, DATE, PART_NUMBER and DISC. A changed field replaces every
/// SimpleTag of the same meaning in the Tags that describe the audio track (the names <see cref="MatroskaTags"/> reads for it), so it reads back
/// as written; every other Tag and SimpleTag is kept byte for byte (CRC-32 elements of a rewritten Tags or SeekHead are dropped). The audio is never moved: the new Tags element takes the place of the old
/// one when it fits there (with the room of following Void elements; the rest becomes a Void) or when the old one ends the file, and otherwise
/// the old one becomes a Void and the new one is appended, with the Segment size and the SeekHead's entry for the Tags brought up to date.
/// A Segment of unknown size (written live) ends at the end of the file, and any other top-level element of unknown size, a Cluster or another
/// master element, where the next top-level element starts (RFC 8794 section 6.2), so elements appended to such a file end the last one.
/// Data after a Segment of known size is kept: it moves behind appended elements, a piece at a time, however long it is. A top-level Void or
/// CRC-32 of unknown size, or an element of unknown size inside one of unknown size, cannot be measured and is refused. Pictures are
/// attachments (Attachments / AttachedFile, RFC 9559 section 5.1.6) and are placed the same way; other attached files are kept byte for byte.
/// WebM has no attachments, so its pictures cannot be changed.
/// </summary>
/// <example>
/// <code language="csharp">
/// File.Copy("song.mka", "song.tagged.mka", overwrite: true);
/// using FileStream file = new("song.tagged.mka", FileMode.Open, FileAccess.ReadWrite);
/// if (MatroskaTagWriter.Restriction(file) is string reason) throw new NotSupportedException(reason);
/// file.Position = 0;
/// MatroskaTagWriter.Write(file, new MatroskaTagEdit(Title: "New title", Year: 2026,
///     Artwork: new MatroskaArtworkEdit(null, File.ReadAllBytes("cover.jpg"))));
/// </code>
/// </example>
public static class MatroskaTagWriter
{
    private const long EbmlHeader = 0x1A45DFA3, Segment = 0x18538067, SeekHead = 0x114D9B74, Seek = 0x4DBB, SeekIdElement = 0x53AB, SeekPosition = 0x53AC;
    private const long Tracks = 0x1654AE6B, TrackEntry = 0xAE, TrackType = 0x83, TrackUid = 0x73C5, Void = 0xEC, Crc32 = 0xBF;
    private const long TagsElement = 0x1254C367, Tag = 0x7373, Targets = 0x63C0, TargetTypeValue = 0x68CA, TagTrackUid = 0x63C5;
    private const long TagEditionUid = 0x63C9, TagChapterUid = 0x63C4, TagAttachmentUid = 0x63C6, SimpleTag = 0x67C8, TagName = 0x45A3, TagString = 0x4487;
    private const long DocType = 0x4282, Attachments = MatroskaPictures.Attachments, AttachedFile = MatroskaPictures.AttachedFile;
    private const int MaxElementBytes = 16 << 20;

    private readonly record struct Element(long Id, long Start, long DataStart, long End);

    // SegmentEnd is where the Segment ends: the end of the file, or where the data that follows it starts.
    private sealed record Layout(long SegmentSizeAt, int SegmentSizeWidth, bool SegmentSizeKnown, long SegmentData, long SegmentEnd, List<Element> Elements, ulong AudioUid, bool WebM);

    // The piece of the data after the Segment moved at a time.
    private const int MoveChunkBytes = 1 << 20;

    /// <summary>Why the file cannot be tagged by <see cref="Write"/>, or null when it can.</summary>
    public static string? Restriction(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        try
        {
            ReadLayout(stream);
            return null;
        }
        catch (NotSupportedException exception)
        {
            return exception.Message;
        }
        catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException)
        {
            return "The Matroska file is damaged: " + exception.Message;
        }
    }

    /// <summary>Why the pictures of the file cannot be changed by <see cref="Write"/>, or null when they can.</summary>
    public static string? ArtworkRestriction(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        try
        {
            return ReadLayout(stream).WebM ? WebMArtwork : null;
        }
        catch (NotSupportedException exception)
        {
            return exception.Message;
        }
        catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException)
        {
            return "The Matroska file is damaged: " + exception.Message;
        }
    }

    private const string WebMArtwork = "WebM files cannot hold cover art.";

    /// <summary>
    /// Applies <paramref name="edit"/> to the file in <paramref name="stream"/> (readable, writable and seekable). Throws
    /// <see cref="NotSupportedException"/> for a file it cannot tag (see <see cref="Restriction"/>) and <see cref="InvalidDataException"/> for a
    /// damaged one. Every check that reads the file runs before anything is written, but a change of both the tags and the pictures places them one
    /// after the other: when the second no longer fits the SeekHead or the Segment size, the first is already written. Callers write to a copy.
    /// </summary>
    public static void Write(Stream stream, MatroskaTagEdit edit)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(edit);
        if (!stream.CanRead || !stream.CanWrite || !stream.CanSeek) throw new NotSupportedException("Matroska tag writing needs a readable, writable, seekable stream.");
        Layout layout = ReadLayout(stream);
        List<(string Name, string[] Aliases, string? Value)> changes = Changes(edit, layout, stream);
        byte[]? newAttachments = null;
        if (edit.Artwork is { } artwork)
        {
            if (layout.WebM) throw new NotSupportedException(WebMArtwork);
            newAttachments = NewAttachments(stream, layout, artwork);
        }
        if (changes.Count > 0) WriteTags(stream, layout, changes);
        if (newAttachments is not null)
        {
            // The tags may have moved; the old attachments have not, but the end of the file and the SeekHead may have.
            stream.Flush();
            layout = ReadLayout(stream);
            Place(stream, layout, [.. layout.Elements.Where(e => e.Id == Attachments)], newAttachments, Attachments);
        }
        stream.Flush();
    }

    private static void WriteTags(Stream stream, Layout layout, List<(string Name, string[] Aliases, string? Value)> changes)
    {
        // Every Tag of every Tags element, in order; the first that describes the track without a target is where new values go.
        List<Element> oldTags = [.. layout.Elements.Where(e => e.Id == TagsElement)];
        List<byte[]> tags = [];
        foreach (Element element in oldTags)
        {
            byte[] body = ReadRange(stream, element.DataStart, element.End);
            foreach (var (id, start, end) in EbmlReader.Children(body))
            {
                if (id == Tag) tags.Add(body[start..end]);
            }
        }
        HashSet<string> removed = new(changes.SelectMany(c => c.Aliases.Prepend(c.Name)), StringComparer.OrdinalIgnoreCase);
        int primary = -1;
        for (int i = 0; i < tags.Count; i++)
        {
            (bool describesTrack, bool untargeted) = Describes(tags[i], layout.AudioUid);
            if (!describesTrack) continue;
            tags[i] = Without(tags[i], removed);
            if (primary < 0 && untargeted) primary = i;
        }
        List<byte> added = [];
        foreach ((string name, _, string? value) in changes)
        {
            if (!string.IsNullOrWhiteSpace(value))
                added.AddRange(Encode(SimpleTag, [.. Encode(TagName, Utf8(name)), .. Encode(TagString, Utf8(value.Trim()))]));
        }
        if (primary >= 0) tags[primary] = [.. tags[primary], .. added];
        else if (added.Count > 0) tags.Add([.. Encode(Targets, []), .. added]);
        tags.RemoveAll(tag => !HasSimpleTags(tag));
        byte[] newTags = tags.Count == 0 ? [] : Encode(TagsElement, [.. tags.SelectMany(t => Encode(Tag, t))]);

        Place(stream, layout, oldTags, newTags, TagsElement);
    }

    // The Attachments element with the picture change made (empty when no attached file is left).
    private static byte[] NewAttachments(Stream stream, Layout layout, MatroskaArtworkEdit artwork)
    {
        List<byte[]> files = [];
        foreach (Element element in layout.Elements.Where(e => e.Id == Attachments))
        {
            byte[] body = ReadRange(stream, element.DataStart, element.End, MatroskaPictures.MaxAttachmentsBytes);
            foreach (var (id, start, end) in EbmlReader.Children(body))
            {
                if (id == AttachedFile) files.Add(body[start..end]);
            }
        }
        List<int> pictures = [.. Enumerable.Range(0, files.Count).Where(i => MatroskaPictures.Parse(files[i]) is not null)];
        string? type = artwork.ImageData is null ? null : MediaType(artwork.ImageData);
        if (artwork.Index is { } index)
        {
            if (index < 0 || index >= pictures.Count) throw new ArgumentOutOfRangeException(nameof(artwork), "The Matroska file has no such picture.");
            int slot = pictures[index];
            if (artwork.ImageData is null) files.RemoveAt(slot);
            else files[slot] = Replaced(files[slot], artwork.ImageData, type!);
        }
        else
        {
            if (artwork.ImageData is null) throw new ArgumentException("Choose an image to add.", nameof(artwork));
            string extension = type == "image/png" ? ".png" : ".jpg";
            bool hasCover = pictures.Any(i => MatroskaPictures.Parse(files[i])!.IsFrontCover);
            string name = hasCover ? FreeName(files, extension) : "cover" + extension;
            byte[] file = [.. Encode(MatroskaPictures.FileName, Utf8(name)), .. Encode(MatroskaPictures.FileMediaType, Utf8(type!)),
                .. Encode(MatroskaPictures.FileData, artwork.ImageData), .. Encode(MatroskaPictures.FileUid, UnsignedBytes(NewUid()))];
            // The normal cover is stored first (the Matroska cover art convention).
            if (hasCover) files.Add(file);
            else files.Insert(0, file);
        }
        return files.Count == 0 ? [] : Encode(Attachments, [.. files.SelectMany(f => Encode(AttachedFile, f))]);
    }

    private static string MediaType(byte[] image) =>
        image.Length >= 8 && image[0] == 0x89 && image[1] == 'P' && image[2] == 'N' && image[3] == 'G' ? "image/png"
        : image.Length >= 3 && image[0] == 0xFF && image[1] == 0xD8 && image[2] == 0xFF ? "image/jpeg"
        : throw new NotSupportedException("Matroska cover art must be a JPEG or PNG image.");

    // An AttachedFile with new data and media type; its name takes the new type's extension, and its UID and description are kept.
    private static byte[] Replaced(byte[] file, byte[] image, string type)
    {
        List<byte> result = [];
        int position = 0;
        foreach (var (id, start, end) in EbmlReader.Children(file))
        {
            int headerStart = position;
            position = end;
            if (id == MatroskaPictures.FileData) result.AddRange(Encode(id, image));
            else if (id == MatroskaPictures.FileMediaType) result.AddRange(Encode(id, Utf8(type)));
            else if (id == MatroskaPictures.FileName)
            {
                string name = System.Text.Encoding.UTF8.GetString(file.AsSpan(start, end - start)).TrimEnd('\0');
                string extension = Path.GetExtension(name).ToLowerInvariant();
                if (extension is ".jpg" or ".jpeg" or ".png") name = name[..^extension.Length] + (type == "image/png" ? ".png" : ".jpg");
                result.AddRange(Encode(id, Utf8(name)));
            }
            else result.AddRange(file.AsSpan(headerStart, end - headerStart).ToArray());
        }
        return [.. result];
    }

    private static string FreeName(List<byte[]> files, string extension)
    {
        HashSet<string> names = [];
        foreach (byte[] file in files)
        {
            foreach (var (id, start, end) in EbmlReader.Children(file))
            {
                if (id == MatroskaPictures.FileName) names.Add(System.Text.Encoding.UTF8.GetString(file.AsSpan(start, end - start)).TrimEnd('\0'));
            }
        }
        for (int n = 2; ; n++)
        {
            string name = $"picture{n}{extension}";
            if (!names.Contains(name)) return name;
        }
    }

    private static ulong NewUid()
    {
        Span<byte> bytes = stackalloc byte[8];
        ulong uid;
        do
        {
            System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
            uid = System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(bytes);
        }
        while (uid == 0);
        return uid;
    }

    // The changes as (name written, names of the same meaning removed, value); a number keeps the "/total" the old value had.
    private static List<(string, string[], string?)> Changes(MatroskaTagEdit edit, Layout layout, Stream stream)
    {
        List<(string, string[], string?)> changes = [];
        void Text(string? value, string name, params string[] aliases)
        {
            if (value is not null) changes.Add((name, aliases, value));
        }
        Text(edit.Title, "TITLE");
        Text(edit.Artist, "ARTIST");
        Text(edit.Album, "ALBUM");
        Text(edit.AlbumArtist, "ALBUM_ARTIST", "ALBUMARTIST");
        Text(edit.Genre, "GENRE");
        Text(edit.Composer, "COMPOSER");
        Text(edit.Comment, "COMMENT", "DESCRIPTION");
        if (edit.Year is { } year)
        {
            if (year is < 0 or > 9999) throw new ArgumentOutOfRangeException(nameof(edit), "The year must be between 0 and 9999.");
            changes.Add(("DATE", ["DATE_RELEASED", "DATE_RECORDED", "YEAR"], year == 0 ? null : year.ToString(CultureInfo.InvariantCulture)));
        }
        Dictionary<string, string>? current = null;
        string? Numbered(int number, params string[] names)
        {
            if (number < 0) throw new ArgumentOutOfRangeException(nameof(edit), "Track and disc numbers cannot be negative.");
            if (number == 0) return null;
            current ??= TrackValues(stream, layout);
            string? old = names.Select(n => current.GetValueOrDefault(n)).FirstOrDefault(v => v is not null);
            int slash = old?.IndexOf('/', StringComparison.Ordinal) ?? -1;
            return number.ToString(CultureInfo.InvariantCulture) + (slash >= 0 ? old![slash..].Trim() : "");
        }
        if (edit.TrackNumber is { } track)
            changes.Add(("PART_NUMBER", ["TRACKNUMBER", "TRACK_NUMBER", "TRACK"], Numbered(track, "PART_NUMBER", "TRACKNUMBER", "TRACK_NUMBER", "TRACK")));
        if (edit.DiscNumber is { } disc) changes.Add(("DISC", ["DISCNUMBER", "DISC_NUMBER"], Numbered(disc, "DISC", "DISCNUMBER", "DISC_NUMBER")));
        return changes;
    }

    // The first value of each name in the Tags that describe the track.
    private static Dictionary<string, string> TrackValues(Stream stream, Layout layout)
    {
        Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);
        foreach (Element element in layout.Elements.Where(e => e.Id == TagsElement))
        {
            byte[] body = ReadRange(stream, element.DataStart, element.End);
            foreach (var (id, start, end) in EbmlReader.Children(body))
            {
                if (id != Tag || !Describes(body.AsSpan(start, end - start), layout.AudioUid).Track) continue;
                ReadOnlySpan<byte> tag = body.AsSpan(start, end - start);
                foreach (var (childId, s, e) in EbmlReader.Children(tag))
                {
                    if (childId == SimpleTag && NameAndValue(tag[s..e]) is ({ } name, { } value)) values.TryAdd(name, value);
                }
            }
        }
        return values;
    }

    // Whether a Tag describes the audio track (level 30 or none, no target but the track itself) and whether it has no target at all.
    private static (bool Track, bool Untargeted) Describes(ReadOnlySpan<byte> tag, ulong audioUid)
    {
        ulong level = 0;
        bool applies = true, untargeted = true;
        foreach (var (id, start, end) in EbmlReader.Children(tag))
        {
            if (id != Targets) continue;
            ReadOnlySpan<byte> targets = tag[start..end];
            foreach (var (targetId, s, e) in EbmlReader.Children(targets))
            {
                ulong value = EbmlReader.UInt(targets[s..e]);
                if (targetId == TargetTypeValue) level = value;
                else if (targetId == TagTrackUid && value != 0)
                {
                    untargeted = false;
                    if (value != audioUid) applies = false;
                }
                else if (targetId is TagEditionUid or TagChapterUid or TagAttachmentUid && value != 0) applies = false;
            }
        }
        bool track = applies && level is 0 or 30;
        return (track, track && untargeted);
    }

    // A Tag body without the SimpleTags whose name is in `names` (other children kept byte for byte).
    private static byte[] Without(byte[] tag, HashSet<string> names)
    {
        List<byte> result = [];
        int position = 0;
        foreach (var (id, start, end) in EbmlReader.Children(tag))
        {
            int headerStart = position;
            position = end;
            if (id == SimpleTag && NameAndValue(tag.AsSpan(start, end - start)).Name is { } name && names.Contains(name)) continue;
            result.AddRange(tag.AsSpan(headerStart, end - headerStart).ToArray());
        }
        return [.. result];
    }

    private static bool HasSimpleTags(byte[] tag) => EbmlReader.Children(tag).Any(c => c.Id == SimpleTag);

    private static (string? Name, string? Value) NameAndValue(ReadOnlySpan<byte> simple)
    {
        string? name = null, value = null;
        foreach (var (id, start, end) in EbmlReader.Children(simple))
        {
            if (id == TagName) name = System.Text.Encoding.UTF8.GetString(simple[start..end]).TrimEnd('\0').Trim();
            else if (id == TagString) value = System.Text.Encoding.UTF8.GetString(simple[start..end]).TrimEnd('\0').Trim();
        }
        return (name, value);
    }

    // Puts a new top-level element (Tags or Attachments) in the file in place of the old ones, without moving anything else (see the class summary).
    private static void Place(Stream stream, Layout layout, List<Element> oldTags, byte[] newTags, long elementId)
    {
        long fileEnd = layout.SegmentEnd;
        List<Element> elements = layout.Elements;
        if (oldTags.Count == 1)
        {
            Element old = oldTags[0];
            int index = elements.IndexOf(old);
            bool last = elements.Skip(index + 1).All(e => e.Id == Void);
            if (last)
            {
                CheckSegmentSize(layout, old.Start + newTags.Length);
                SetEnd(stream, layout, old.Start, newTags);
                return;
            }
            long room = old.End;
            for (int i = index + 1; i < elements.Count && elements[i].Id == Void; i++) room = elements[i].End;
            long spare = room - old.Start - newTags.Length;
            if (spare == 0 || spare >= 2)
            {
                WriteAt(stream, old.Start, [.. newTags, .. VoidElement(spare)]);
                return;
            }
        }
        if (newTags.Length == 0)
        {
            foreach (Element old in oldTags) WriteAt(stream, old.Start, VoidElement(old.End - old.Start));
            return;
        }
        // Appended: the SeekHead's entry must point at the new place, so it is rewritten first (or the write is refused before anything changes).
        long position = fileEnd - layout.SegmentData;
        byte[]? seekHead = null;
        long seekHeadAt = 0;
        if (elements.FirstOrDefault(e => e.Id == SeekHead) is { End: > 0 } head)
        {
            long room = head.End;
            int index = elements.IndexOf(head);
            for (int i = index + 1; i < elements.Count && elements[i].Id == Void; i++) room = elements[i].End;
            seekHead = RebuildSeekHead(ReadRange(stream, head.DataStart, head.End), elementId, position, room - head.Start)
                ?? throw new NotSupportedException(elementId == TagsElement ? "The Matroska file's SeekHead has no room for the new place of its tags."
                    : "The Matroska file's SeekHead has no room for the new place of its attachments.");
            seekHeadAt = head.Start;
        }
        CheckSegmentSize(layout, fileEnd + newTags.Length);
        foreach (Element old in oldTags) WriteAt(stream, old.Start, VoidElement(old.End - old.Start));
        if (seekHead is not null) WriteAt(stream, seekHeadAt, seekHead);
        SetEnd(stream, layout, fileEnd, newTags);
    }

    // The SeekHead with its entry for `elementId` set to `position` (added when missing), padded with a Void to exactly `room` bytes; null when
    // it cannot fit.
    private static byte[]? RebuildSeekHead(byte[] body, long elementId, long position, long room)
    {
        List<byte> entries = [];
        bool found = false;
        byte[] tagsEntry = Encode(Seek, [.. Encode(SeekIdElement, Id(elementId)), .. Encode(SeekPosition, UnsignedBytes((ulong)position))]);
        foreach (var (id, start, end) in EbmlReader.Children(body))
        {
            // A CRC-32 of the old SeekHead would no longer match: it is left out, as the Tags' own is.
            if (id == Crc32) continue;
            if (id == Seek)
            {
                ulong target = 0;
                foreach (var (childId, s, e) in EbmlReader.Children(body.AsSpan(start, end - start)))
                {
                    if (childId == SeekIdElement) target = EbmlReader.UInt(body.AsSpan(start + s, e - s));
                }
                if (target == (ulong)elementId)
                {
                    if (!found) entries.AddRange(tagsEntry);
                    found = true;
                    continue;
                }
            }
            entries.AddRange(Encode(id, body[start..end]));
        }
        if (!found) entries.AddRange(tagsEntry);
        for (int width = 1; width <= 8; width++)
        {
            if ((ulong)entries.Count >= (1UL << (7 * width)) - 1) continue;
            byte[] element = [.. Id(SeekHead), .. Size(entries.Count, width), .. entries];
            long spare = room - element.Length;
            if (spare == 0 || spare >= 2) return [.. element, .. VoidElement(spare)];
        }
        return null;
    }

    private static void CheckSegmentSize(Layout layout, long end)
    {
        if (layout.SegmentSizeKnown && (ulong)(end - layout.SegmentData) >= (1UL << (7 * layout.SegmentSizeWidth)) - 1)
            throw new NotSupportedException("The Matroska segment size has no room for the new elements.");
    }

    // Ends the Segment with `tail` written at `at`, moves the data that followed the Segment behind it, ends the file there and makes the Segment
    // size say so (CheckSegmentSize has passed). The data after the Segment is moved first, so that `tail` never overwrites what is still to move.
    private static void SetEnd(Stream stream, Layout layout, long at, byte[] tail)
    {
        long trailing = stream.Length - layout.SegmentEnd;
        long end = at + tail.Length;
        Move(stream, layout.SegmentEnd, end, trailing);
        WriteAt(stream, at, tail);
        stream.SetLength(end + trailing);
        if (layout.SegmentSizeKnown) WriteAt(stream, layout.SegmentSizeAt, Size(end - layout.SegmentData, layout.SegmentSizeWidth));
    }

    // Copies `length` bytes from `from` to `to` a piece at a time: from the last piece back when moving towards the end, so that no byte is
    // overwritten before it is read, and from the first piece on when moving towards the start.
    private static void Move(Stream stream, long from, long to, long length)
    {
        if (length == 0 || from == to) return;
        byte[] buffer = new byte[(int)Math.Min(length, MoveChunkBytes)];
        for (long done = 0; done < length;)
        {
            int count = (int)Math.Min(buffer.Length, length - done);
            long offset = to > from ? length - done - count : done;
            stream.Seek(from + offset, SeekOrigin.Begin);
            stream.ReadExactly(buffer, 0, count);
            WriteAt(stream, to + offset, buffer.AsSpan(0, count));
            done += count;
        }
    }

    private static Layout ReadLayout(Stream stream)
    {
        if (!stream.CanSeek) throw new NotSupportedException("Matroska tag writing needs a seekable stream.");
        EbmlReader reader = new(stream, 0);
        if (reader.ReadId() != EbmlHeader) throw new NotSupportedException("This is not a Matroska file.");
        long headerSize = reader.ReadSize();
        if (headerSize < 0 || headerSize > 4096) throw new InvalidDataException("The EBML header has no valid size.");
        byte[] header = reader.ReadBody(headerSize, 4096);
        bool webM = EbmlReader.Children(header).Any(c => c.Id == DocType && header.AsSpan(c.Start, c.End - c.Start).TrimEnd((byte)0).SequenceEqual("webm"u8));
        long id;
        while ((id = reader.ReadId()) != Segment)
        {
            if (id < 0) throw new NotSupportedException("The Matroska file has no segment.");
            long size = reader.ReadSize();
            if (size < 0) throw new InvalidDataException("A Matroska element has no size.");
            reader.Skip(size);
        }
        long sizeAt = reader.Position;
        int sizeWidth = EbmlReader.LeadingLength(ReadByteAt(stream, sizeAt));
        long segmentSize = reader.ReadSize();
        long data = reader.Position;
        if (segmentSize >= 0 && data + segmentSize > reader.Length) throw new InvalidDataException("The Matroska file is cut off.");
        long segmentEnd = segmentSize >= 0 ? data + segmentSize : reader.Length;
        List<Element> elements = [];
        ulong audioUid = 0;
        while (reader.Position < segmentEnd)
        {
            long start = reader.Position;
            long elementId = reader.ReadId();
            if (elementId < 0) break;
            long size = reader.ReadSize();
            long bodyStart = reader.Position;
            long elementEnd;
            if (size < 0)
            {
                // An element written live ends where the next top-level element starts (RFC 8794 section 6.2), which only a master element's
                // children can show.
                elementEnd = elementId is Void or Crc32 ? -1 : reader.UnknownSizeEnd(bodyStart, segmentEnd);
                if (elementEnd < 0) throw new NotSupportedException("The Matroska file was written live and an element of unknown size cannot be measured; its tags cannot be rewritten.");
            }
            else
            {
                if (bodyStart + size > segmentEnd) throw new InvalidDataException("The Matroska file is cut off.");
                elementEnd = bodyStart + size;
            }
            elements.Add(new Element(elementId, start, bodyStart, elementEnd));
            if (elementId == Tracks && audioUid == 0)
            {
                reader.Seek(bodyStart);
                audioUid = AudioUid(reader.ReadBody(elementEnd - bodyStart, MaxElementBytes));
            }
            reader.Seek(elementEnd);
        }
        if (elements.Count(e => e.Id == SeekHead) > 1) throw new NotSupportedException("The Matroska file has several SeekHeads.");
        return new Layout(sizeAt, sizeWidth, segmentSize >= 0, data, segmentEnd, elements, audioUid, webM);
    }

    private static ulong AudioUid(byte[] tracks)
    {
        foreach (var (id, start, end) in EbmlReader.Children(tracks))
        {
            if (id != TrackEntry) continue;
            ulong type = 0, uid = 0;
            foreach (var (childId, s, e) in EbmlReader.Children(tracks.AsSpan(start, end - start)))
            {
                ReadOnlySpan<byte> value = tracks.AsSpan(start + s, e - s);
                if (childId == TrackType) type = EbmlReader.UInt(value);
                else if (childId == TrackUid) uid = EbmlReader.UInt(value);
            }
            if (type == 2) return uid;
        }
        return 0;
    }

    private static int ReadByteAt(Stream stream, long position)
    {
        stream.Seek(position, SeekOrigin.Begin);
        return stream.ReadByte();
    }

    private static byte[] ReadRange(Stream stream, long start, long end, int limit = MaxElementBytes)
    {
        if (end - start > limit) throw new InvalidDataException("A Matroska element is too large.");
        byte[] data = new byte[end - start];
        stream.Seek(start, SeekOrigin.Begin);
        stream.ReadExactly(data);
        return data;
    }

    private static void WriteAt(Stream stream, long position, ReadOnlySpan<byte> data)
    {
        stream.Seek(position, SeekOrigin.Begin);
        stream.Write(data);
    }

    private static byte[] Utf8(string text) => System.Text.Encoding.UTF8.GetBytes(text);

    private static byte[] UnsignedBytes(ulong value)
    {
        int length = Math.Max(1, (64 - System.Numerics.BitOperations.LeadingZeroCount(value) + 7) / 8);
        return [.. Enumerable.Range(0, length).Select(i => (byte)(value >> (8 * (length - 1 - i))))];
    }

    private static byte[] Id(long id)
    {
        int length = id > 0xFFFFFF ? 4 : id > 0xFFFF ? 3 : id > 0xFF ? 2 : 1;
        return [.. Enumerable.Range(0, length).Select(i => (byte)(id >> (8 * (length - 1 - i))))];
    }

    // An element size as a variable-size integer of `width` bytes.
    private static byte[] Size(long size, int width)
    {
        byte[] bytes = new byte[width];
        for (int i = 0; i < width; i++) bytes[i] = (byte)(size >> (8 * (width - 1 - i)));
        bytes[0] |= (byte)(0x80 >> (width - 1));
        return bytes;
    }

    private static byte[] Encode(long id, byte[] body)
    {
        int width = 1;
        while ((ulong)body.Length >= (1UL << (7 * width)) - 1) width++;
        return [.. Id(id), .. Size(body.Length, width), .. body];
    }

    // A Void element exactly `total` bytes long (nothing for 0; `total` is never 1).
    private static byte[] VoidElement(long total)
    {
        if (total == 0) return [];
        for (int width = 1; width <= 8; width++)
        {
            long body = total - 1 - width;
            if (body >= 0 && (ulong)body < (1UL << (7 * width)) - 1) return [0xEC, .. Size(body, width), .. new byte[body]];
        }
        throw new InvalidOperationException("No Void element has that length.");
    }
}
