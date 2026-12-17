using System.Buffers.Binary;

namespace Aibell.Audio.Midi;

/// <summary>One channel message, or with a status of 0xF1 or above one of the system messages of <see cref="MidiSysEx"/>, at a tick of its track.</summary>
internal readonly record struct RawEvent(long Tick, byte Status, byte Data1, byte Data2);

/// <summary>A message placed on the sample timeline.</summary>
internal readonly record struct TimedEvent(long Frame, byte Status, byte Data1, byte Data2);

internal sealed class MidiTrack
{
    public List<RawEvent> Events { get; } = [];

    public List<(long Tick, int MicrosPerQuarter)> Tempos { get; } = [];

    public long EndTick { get; set; }
}

/// <summary>
/// A Standard MIDI File (formats 0, 1 and 2, also inside an RMID wrapper): header, tracks with running status, variable-length
/// times, tempo meta events, the text meta events of <see cref="Tags"/>, and the GM, GS and XG system-exclusive messages of
/// <see cref="MidiSysEx"/>. Format reference: the MIDI 1.0 Detailed Specification and the Standard MIDI Files 1.0 specification (RP-001); for
/// the RMID wrapper's <c>LIST/INFO</c> chunk, the Multimedia Programming Interface and Data Specifications 1.0. Damage inside a track ends that
/// track instead of failing the file.
/// </summary>
public sealed class MidiFile
{
    /// <summary>Largest file read into memory.</summary>
    public const int MaxFileBytes = 32 * 1024 * 1024;

    // The most text kept from the text events of the first track, in characters.
    private const int MaxCommentChars = 4096;

    private MidiFile(int format, int division, double ticksPerSecond, List<MidiTrack> tracks, MetaText text, AudioTags info)
    {
        Format = format;
        Division = division;
        TicksPerSecond = ticksPerSecond;
        Tracks = tracks;
        Title = text.Title;
        AudioTags meta = new()
        {
            Title = text.Title,
            Copyright = text.Copyright,
            Comment = text.Comment.Length == 0 ? null : text.Comment.ToString(),
        };
        Tags = (meta.IsEmpty ? AudioTags.Empty : meta).MergeWith(info);
    }

    /// <summary>The file format: 0 (one track), 1 (simultaneous tracks) or 2 (independent sequences).</summary>
    public int Format { get; }

    /// <summary>The number of tracks read.</summary>
    public int TrackCount => Tracks.Count;

    /// <summary>Ticks per quarter note, or 0 when the file counts SMPTE time.</summary>
    public int Division { get; }

    /// <summary>Ticks per second for SMPTE time, or 0 when the file counts quarter notes (tempo applies).</summary>
    public double TicksPerSecond { get; }

    /// <summary>The first track name meta event, if any.</summary>
    public string? Title { get; }

    /// <summary>
    /// The file's tags: the sequence name (the first track's first sequence/track name meta event, 0x03) as the title, the first copyright notice
    /// (0x02) and the first track's text events (0x01, one per line) as the comment; gaps are filled from an RMID file's <c>LIST/INFO</c> chunk
    /// (<c>INAM</c>, <c>IART</c>, <c>IPRD</c>, <c>IGNR</c>, <c>ICMT</c>, <c>ICOP</c>, <c>ICRD</c>). Lyric events (0x05) are timed syllables, not
    /// unsynchronised lyrics, and are not read. Text is read as Latin-1. <see cref="AudioTags.Empty"/> when there is none.
    /// </summary>
    public AudioTags Tags { get; }

    internal List<MidiTrack> Tracks { get; }

    /// <summary>True when the bytes start a Standard MIDI File or an RMID wrapper around one.</summary>
    /// <param name="head">The first bytes of the file; a few dozen are enough.</param>
    /// <returns>True when the bytes match; false says nothing about other formats.</returns>
    public static bool Sniff(ReadOnlySpan<byte> head) =>
        head.Length >= 4 && head[..4].SequenceEqual("MThd"u8)
        || head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8) && head.Slice(8, 4).SequenceEqual("RMID"u8);

    /// <summary>Parses a whole file. Throws <see cref="InvalidDataException"/> when there is no usable header or track.</summary>
    public static MidiFile Parse(ReadOnlySpan<byte> data)
    {
        data = Unwrap(data, out AudioTags info);
        if (data.Length < 14 || !data[..4].SequenceEqual("MThd"u8)) throw new InvalidDataException("This is not a MIDI file.");
        uint headerLength = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
        if (headerLength < 6 || headerLength > data.Length - 8) throw new InvalidDataException("The MIDI header is damaged.");
        int format = BinaryPrimitives.ReadUInt16BigEndian(data[8..]);
        int declared = BinaryPrimitives.ReadUInt16BigEndian(data[10..]);
        short rawDivision = BinaryPrimitives.ReadInt16BigEndian(data[12..]);
        if (format > 2) throw new InvalidDataException($"MIDI format {format} is not defined.");
        if (format == 0 && declared > 1) declared = 1;
        int division = 0;
        double ticksPerSecond = 0;
        if (rawDivision > 0)
        {
            division = rawDivision;
        }
        else
        {
            int fps = -(rawDivision >> 8);
            int perFrame = rawDivision & 0xFF;
            if (fps is not (24 or 25 or 29 or 30) || perFrame == 0) throw new InvalidDataException("The MIDI time division is invalid.");
            ticksPerSecond = (fps == 29 ? 29.97 : fps) * perFrame;
        }

        var tracks = new List<MidiTrack>();
        MetaText text = new();
        int position = 8 + (int)headerLength;
        while (position + 8 <= data.Length)
        {
            ReadOnlySpan<byte> id = data.Slice(position, 4);
            uint length = BinaryPrimitives.ReadUInt32BigEndian(data[(position + 4)..]);
            position += 8;
            int available = (int)Math.Min(length, (uint)(data.Length - position));
            if (id.SequenceEqual("MTrk"u8) && tracks.Count < Math.Max(declared, 1) + 1024)
            {
                tracks.Add(ParseTrack(data.Slice(position, available), tracks.Count == 0, text));
            }
            if (length > available) break;
            position += available;
        }
        if (tracks.Count == 0) throw new InvalidDataException("The MIDI file has no tracks.");
        return new MidiFile(format, division, ticksPerSecond, tracks, text, info);
    }

    // An RMID file is RIFF with a "data" chunk that holds the SMF, and may have a LIST/INFO chunk of tags before or after it.
    private static ReadOnlySpan<byte> Unwrap(ReadOnlySpan<byte> data, out AudioTags info)
    {
        info = AudioTags.Empty;
        if (data.Length < 12 || !data[..4].SequenceEqual("RIFF"u8) || !data.Slice(8, 4).SequenceEqual("RMID"u8)) return data;
        int position = 12;
        ReadOnlySpan<byte> smf = default;
        bool found = false;
        while (position + 8 <= data.Length)
        {
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(data[(position + 4)..]);
            int body = position + 8;
            ReadOnlySpan<byte> content = data[body..(int)Math.Min(data.Length, body + (long)size)];
            if (data.Slice(position, 4).SequenceEqual("data"u8) && !found)
            {
                smf = content;
                found = true;
            }
            else if (data.Slice(position, 4).SequenceEqual("LIST"u8) && info.IsEmpty)
            {
                info = ReadInfo(content);
            }
            long next = body + (long)size + (size & 1);
            if (next > data.Length) break;
            position = (int)next;
        }
        if (!found) throw new InvalidDataException("The RMID file has no MIDI data.");
        return smf;
    }

    // A LIST chunk of type INFO: sub-chunks of NUL-terminated text, each ID once (the first is kept).
    private static AudioTags ReadInfo(ReadOnlySpan<byte> list)
    {
        if (list.Length < 4 || !list[..4].SequenceEqual("INFO"u8)) return AudioTags.Empty;
        Dictionary<string, string> fields = [];
        for (ReadOnlySpan<byte> rest = list[4..]; rest.Length >= 8;)
        {
            int size = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(rest[4..]), int.MaxValue);
            if (size > rest.Length - 8) break;
            if (Text(rest.Slice(8, size)) is { } value) fields.TryAdd(System.Text.Encoding.ASCII.GetString(rest[..4]), value);
            rest = rest[(int)Math.Min(rest.Length, 8L + size + (size & 1))..];
        }
        string? Field(string name) => fields.GetValueOrDefault(name);
        string? date = Field("ICRD");
        AudioTags tags = new()
        {
            Title = Field("INAM"),
            Artists = Field("IART") is { } artist ? [artist] : [],
            Album = Field("IPRD"),
            Genres = Field("IGNR") is { } genre ? [genre] : [],
            Comment = Field("ICMT"),
            Copyright = Field("ICOP"),
            Date = date,
            Year = AudioTags.ParseYear(date),
        };
        return tags.IsEmpty ? AudioTags.Empty : tags;
    }

    // Latin-1 text up to its first NUL, trimmed; null when nothing is left.
    private static string? Text(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        string text = System.Text.Encoding.Latin1.GetString(end < 0 ? bytes : bytes[..end]).Trim();
        return text.Length == 0 ? null : text;
    }

    private static MidiTrack ParseTrack(ReadOnlySpan<byte> data, bool first, MetaText text)
    {
        var track = new MidiTrack();
        int p = 0;
        long tick = 0;
        int running = 0;
        while (p < data.Length)
        {
            if (!TryReadVlq(data, ref p, out uint delta)) break;
            tick += delta;
            track.EndTick = tick;
            if (p >= data.Length) break;
            int status = data[p];
            if (status < 0x80)
            {
                if (running == 0) break;
                status = running;
            }
            else
            {
                p++;
                running = status < 0xF0 ? status : 0;
            }

            if (status == 0xFF)
            {
                if (p >= data.Length) break;
                int type = data[p++];
                if (!TryReadVlq(data, ref p, out uint metaLength) || metaLength > data.Length - p) break;
                ReadOnlySpan<byte> body = data.Slice(p, (int)metaLength);
                p += (int)metaLength;
                if (type == 0x2F) break;
                if (type == 0x51 && body.Length == 3)
                {
                    int micros = body[0] << 16 | body[1] << 8 | body[2];
                    if (micros > 0) track.Tempos.Add((tick, micros));
                }
                else if (type == 0x03 && first && text.Title is null)
                {
                    text.Title = Text(body);
                }
                else if (type == 0x02 && text.Copyright is null)
                {
                    text.Copyright = Text(body);
                }
                else if (type == 0x01 && first && Text(body) is { } line && text.Comment.Length + line.Length < MaxCommentChars)
                {
                    if (text.Comment.Length > 0) text.Comment.Append('\n');
                    text.Comment.Append(line);
                }
            }
            else if (status is 0xF0 or 0xF7)
            {
                if (!TryReadVlq(data, ref p, out uint sysexLength) || sysexLength > data.Length - p) break;
                ReadOnlySpan<byte> body = data.Slice(p, (int)sysexLength);
                p += (int)sysexLength;
                // An F7 escape carries arbitrary bytes, not a message: only F0 messages are read.
                if (status == 0xF0) MidiSysEx.Parse(body, tick, track.Events);
            }
            else if (status >= 0xF1)
            {
                break;
            }
            else
            {
                int kind = status & 0xF0;
                int count = kind is 0xC0 or 0xD0 ? 1 : 2;
                if (p + count > data.Length) break;
                byte d1 = (byte)(data[p] & 0x7F);
                byte d2 = count == 2 ? (byte)(data[p + 1] & 0x7F) : (byte)0;
                p += count;
                if (kind is 0x80 or 0x90 or 0xB0 or 0xC0 or 0xE0) track.Events.Add(new RawEvent(tick, (byte)status, d1, d2));
            }
        }
        return track;
    }

    private static bool TryReadVlq(ReadOnlySpan<byte> data, ref int p, out uint value)
    {
        value = 0;
        for (int i = 0; i < 4; i++)
        {
            if (p >= data.Length) return false;
            byte b = data[p++];
            value = value << 7 | (uint)(b & 0x7F);
            if ((b & 0x80) == 0) return true;
        }
        return false;
    }

    // The text meta events gathered while the tracks are read.
    private sealed class MetaText
    {
        public string? Title { get; set; }

        public string? Copyright { get; set; }

        public System.Text.StringBuilder Comment { get; } = new();
    }
}
