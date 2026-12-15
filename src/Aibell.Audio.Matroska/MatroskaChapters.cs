namespace Aibell.Audio.Matroska;

/// <summary>A chapter of a Matroska or WebM file (RFC 9559, section 5.1.7: Chapters / EditionEntry / ChapterAtom).</summary>
/// <param name="Uid">The ChapterUID.</param>
/// <param name="Start">ChapterTimeStart: where the chapter starts on the Segment's timeline.</param>
/// <param name="End">ChapterTimeEnd, where the chapter ends (that instant excluded); null when the file gives none.</param>
/// <param name="Title">The ChapString of the first ChapterDisplay, or null when the chapter has no display.</param>
/// <param name="Language">The language of that display: its ChapLanguageBCP47, else its ChapLanguage (whose default is <c>eng</c>); null without a display.</param>
/// <param name="Depth">0 for a chapter of the edition, 1 for a chapter nested in one, and so on.</param>
public sealed record MatroskaChapter(ulong Uid, TimeSpan Start, TimeSpan? End, string? Title, string? Language, int Depth);

/// <summary>Reads the chapters of a Matroska or WebM file.</summary>
/// <example>
/// <code language="csharp">
/// using FileStream file = File.OpenRead("audiobook.mka");
/// foreach (MatroskaChapter chapter in MatroskaChapters.Read(file))
/// {
///     Console.WriteLine($"{chapter.Start:h\\:mm\\:ss}  {chapter.Title}");
/// }
/// </code>
/// </example>
public static class MatroskaChapters
{
    private const long Chapters = 0x1043A770, EditionEntry = 0x45B9, EditionFlagDefault = 0x45DB, ChapterAtom = 0xB6, ChapterUid = 0x73C4;
    private const long ChapterTimeStart = 0x91, ChapterTimeEnd = 0x92, ChapterFlagHidden = 0x98, ChapterDisplay = 0x80, ChapString = 0x85;
    private const long ChapLanguage = 0x437C, ChapLanguageBcp47 = 0x437D;
    private const int MaxChaptersBytes = 16 << 20;
    private const int MaxChapters = 10_000;
    private const int MaxDepth = 16;

    /// <summary>
    /// The chapters of the file's default edition (the first EditionEntry with EditionFlagDefault set, else the first one), in storage order,
    /// each followed by the chapters nested in it. Hidden chapters (ChapterFlagHidden), which the RFC keeps from the user interface, are left
    /// out; chapters nested in them are not. The times are those stored: an ordered edition, which plays its chapters as a timeline of its own,
    /// is listed but not played in that order by <see cref="MatroskaDecoder"/>. A damaged chapter list gives the chapters read before the damage.
    /// </summary>
    /// <param name="stream">The file, seekable and positioned at its start. It is read, not disposed.</param>
    /// <returns>The chapters; empty when the file has none.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="NotSupportedException">The stream cannot seek, or it is not a Matroska file.</exception>
    /// <exception cref="InvalidDataException">The file starts with bytes that are not an EBML element ID (a zero byte, as in an MP4 file).</exception>
    public static IReadOnlyList<MatroskaChapter> Read(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        foreach (byte[] chapters in MatroskaPictures.ReadTopLevel(stream, Chapters, MaxChaptersBytes, "chapter"))
        {
            if (DefaultEdition(chapters) is not var (start, end)) continue;
            // Damage ends the list of children where it starts, so the chapters before it are kept.
            List<MatroskaChapter> found = [];
            ReadAtoms(chapters.AsSpan(start, end - start), 0, found);
            return found;
        }
        return [];
    }

    private static (int Start, int End)? DefaultEdition(byte[] chapters)
    {
        (int, int)? first = null;
        foreach (var (id, start, end) in Children(chapters))
        {
            if (id != EditionEntry) continue;
            first ??= (start, end);
            foreach (var (childId, s, e) in Children(chapters.AsSpan(start, end - start)))
            {
                if (childId == EditionFlagDefault && EbmlReader.UInt(chapters.AsSpan(start + s, e - s)) == 1) return (start, end);
            }
        }
        return first;
    }

    private static void ReadAtoms(ReadOnlySpan<byte> parent, int depth, List<MatroskaChapter> found)
    {
        if (depth >= MaxDepth) return;
        foreach (var (id, start, end) in Children(parent))
        {
            if (found.Count >= MaxChapters) return;
            if (id != ChapterAtom) continue;
            ReadOnlySpan<byte> atom = parent[start..end];
            ulong uid = 0, timeStart = ulong.MaxValue;
            ulong? timeEnd = null;
            bool hidden = false;
            string? title = null, language = null;
            bool hasDisplay = false;
            foreach (var (childId, s, e) in Children(atom))
            {
                ReadOnlySpan<byte> value = atom[s..e];
                if (childId == ChapterUid) uid = EbmlReader.UInt(value);
                else if (childId == ChapterTimeStart) timeStart = EbmlReader.UInt(value);
                else if (childId == ChapterTimeEnd) timeEnd = EbmlReader.UInt(value);
                else if (childId == ChapterFlagHidden) hidden = EbmlReader.UInt(value) == 1;
                else if (childId == ChapterDisplay && !hasDisplay)
                {
                    hasDisplay = true;
                    (title, language) = ReadDisplay(value);
                }
            }
            // ChapterTimeStart is mandatory; times are Matroska Ticks (nanoseconds), not scaled by TimestampScale.
            if (!hidden && timeStart <= long.MaxValue)
            {
                TimeSpan? endTime = timeEnd is { } t && t <= long.MaxValue && t >= timeStart ? Nanoseconds(t) : null;
                found.Add(new MatroskaChapter(uid, Nanoseconds(timeStart), endTime, title, language, depth));
            }
            ReadAtoms(atom, depth + 1, found);
        }
    }

    private static (string? Title, string? Language) ReadDisplay(ReadOnlySpan<byte> display)
    {
        string? title = null, language = null, bcp47 = null;
        foreach (var (id, start, end) in Children(display))
        {
            ReadOnlySpan<byte> value = display[start..end];
            if (id == ChapString) title = Text(value);
            else if (id == ChapLanguage) language ??= Text(value);
            else if (id == ChapLanguageBcp47) bcp47 ??= Text(value);
        }
        return (string.IsNullOrEmpty(title) ? null : title, NullIfEmpty(bcp47) ?? NullIfEmpty(language) ?? "eng");
    }

    private static TimeSpan Nanoseconds(ulong value) => TimeSpan.FromTicks((long)(value / 100));

    private static string Text(ReadOnlySpan<byte> value) => System.Text.Encoding.UTF8.GetString(value).TrimEnd('\0').Trim();

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    private static List<(long Id, int Start, int End)> Children(ReadOnlySpan<byte> body) => EbmlReader.Children(body);
}
