using System.Buffers.Binary;
using System.Text;

namespace Aibell.Audio.Wav;

/// <summary>
/// The Broadcast Wave <c>bext</c> chunk (EBU Tech 3285, versions 0 to 2). Text fields are trimmed of their padding; the loudness values
/// (version 2) are null when the file does not give them.
/// </summary>
/// <param name="Description">A free description of the sound.</param>
/// <param name="Originator">The name of the originator.</param>
/// <param name="OriginatorReference">The originator's reference for the sound.</param>
/// <param name="OriginationDate">The date of creation, <c>yyyy-mm-dd</c>.</param>
/// <param name="OriginationTime">The time of creation, <c>hh-mm-ss</c>.</param>
/// <param name="TimeReference">The first sample's position, in samples since midnight.</param>
/// <param name="Version">The chunk version.</param>
/// <param name="IntegratedLoudness">The integrated loudness in LUFS (version 2), or null.</param>
/// <param name="LoudnessRange">The loudness range in LU (version 2), or null.</param>
/// <param name="MaxTruePeakLevel">The maximum true peak level in dBTP (version 2), or null.</param>
/// <param name="MaxMomentaryLoudness">The highest momentary loudness in LUFS (version 2), or null.</param>
/// <param name="MaxShortTermLoudness">The highest short-term loudness in LUFS (version 2), or null.</param>
/// <param name="CodingHistory">The coding history lines.</param>
public sealed record WavBroadcastExtension(
    string Description, string Originator, string OriginatorReference, string OriginationDate, string OriginationTime, long TimeReference,
    int Version, double? IntegratedLoudness, double? LoudnessRange, double? MaxTruePeakLevel, double? MaxMomentaryLoudness,
    double? MaxShortTermLoudness, string CodingHistory);

/// <summary>The sampler chunk <c>smpl</c>: the MIDI note the sound plays at its own pitch, and its loops.</summary>
/// <param name="UnityNote">The MIDI note (0–127) at which the sound plays unchanged.</param>
/// <param name="PitchFraction">The fraction of a semitone above <paramref name="UnityNote"/>, in units of 1/2³² semitone.</param>
/// <param name="Loops">The loops, in file order.</param>
public sealed record WavSampler(int UnityNote, uint PitchFraction, IReadOnlyList<AudioLoop> Loops)
{
    /// <summary>The MIDI Manufacturers Association code of the sampler the chunk was made for; 0 when it is for no particular one.</summary>
    public uint Manufacturer { get; init; }

    /// <summary>The manufacturer's product code for that sampler; 0 when it is for no particular one.</summary>
    public uint Product { get; init; }

    /// <summary>The duration of one sample in nanoseconds, as the file gives it.</summary>
    public uint SamplePeriod { get; init; }

    /// <summary>The SMPTE format: 0 for none, else 24, 25, 29 (30 drop frame) or 30 frames per second.</summary>
    public uint SmpteFormat { get; init; }

    /// <summary>The SMPTE time of the first sample, packed as hours, minutes, seconds and frames, one byte each from the most significant.</summary>
    public uint SmpteOffset { get; init; }

    /// <summary>The sampler-specific data after the loops (empty when there is none), whose meaning only the sampler knows.</summary>
    public ReadOnlyMemory<byte> SamplerData { get; init; }
}

/// <summary>
/// The instrument chunk <c>inst</c>: how a sampler should map the sound across notes and velocities ("New Multimedia Data Types and Data
/// Techniques", Microsoft, 1994).
/// </summary>
/// <param name="UnshiftedNote">The MIDI note (0–127) at which the sound plays at its own pitch.</param>
/// <param name="FineTune">The pitch adjustment in cents (−50 to +50) to apply when playing it.</param>
/// <param name="Gain">The gain in decibels to apply when playing it.</param>
/// <param name="LowNote">The lowest MIDI note the sound should play for.</param>
/// <param name="HighNote">The highest MIDI note the sound should play for.</param>
/// <param name="LowVelocity">The lowest MIDI velocity the sound should play for.</param>
/// <param name="HighVelocity">The highest MIDI velocity the sound should play for.</param>
public sealed record WavInstrument(int UnshiftedNote, int FineTune, int Gain, int LowNote, int HighNote, int LowVelocity, int HighVelocity);

/// <summary>
/// A <c>LIST/adtl</c> <c>ltxt</c> entry: text attached to a region that starts at a cue point ("Multimedia Programming Interface and Data
/// Specifications 1.0").
/// </summary>
/// <param name="CueId">The identifier of the cue point where the region starts.</param>
/// <param name="Length">The region's length in sample frames.</param>
/// <param name="Purpose">The four-character purpose of the text, such as <c>rgn </c> for a region name or <c>scrp</c> for a script.</param>
/// <param name="Country">The country code (0 when unspecified).</param>
/// <param name="Language">The language code (0 when unspecified).</param>
/// <param name="Dialect">The dialect code (0 when unspecified).</param>
/// <param name="CodePage">The code page of the text (0 when unspecified).</param>
/// <param name="Text">The text, decoded as UTF-8 (which covers ASCII), or empty when there is none.</param>
public sealed record WavLabeledText(int CueId, long Length, string Purpose, int Country, int Language, int Dialect, int CodePage, string Text);

// The metadata chunks of a WAVE file: LIST/INFO and LIST/adtl ("Multimedia Programming Interface and Data Specifications 1.0"), "id3 ",
// "bext", "cue ", "smpl" and "inst" ("New Multimedia Data Types and Data Techniques"). Each chunk is untrusted: a short or damaged one is ignored.
internal sealed class WavMetadata
{
    public const int MaxChunkBytes = 16 << 20;

    // A cap on ltxt entries, so a damaged list cannot grow without bound (the chunk-size cap bounds it too).
    private const int MaxLabeledTexts = 1 << 16;

    private AudioTags info = AudioTags.Empty, id3 = AudioTags.Empty;
    private readonly List<(int Id, long Frame)> cues = [];
    private readonly Dictionary<int, string> labels = [], notes = [];
    private readonly List<WavLabeledText> texts = [];

    public WavBroadcastExtension? Broadcast { get; private set; }

    public WavSampler? Sampler { get; private set; }

    public WavInstrument? Instrument { get; private set; }

    public IReadOnlyList<WavLabeledText> LabeledTexts => texts;

    public AudioTags Tags => id3.MergeWith(info);

    public IReadOnlyList<AudioCuePoint> CuePoints => [.. cues.Select(c => new AudioCuePoint(c.Id, c.Frame, labels.GetValueOrDefault(c.Id)) { Note = notes.GetValueOrDefault(c.Id) })];

    public static bool Wants(ReadOnlySpan<byte> id) =>
        id.SequenceEqual("LIST"u8) || id.SequenceEqual("id3 "u8) || id.SequenceEqual("ID3 "u8) || id.SequenceEqual("bext"u8)
        || id.SequenceEqual("cue "u8) || id.SequenceEqual("smpl"u8) || id.SequenceEqual("inst"u8);

    public void Add(ReadOnlySpan<byte> id, byte[] data)
    {
        if (id.SequenceEqual("LIST"u8)) List(data);
        else if (id.SequenceEqual("bext"u8)) Broadcast ??= ReadBroadcast(data);
        else if (id.SequenceEqual("cue "u8)) Cues(data);
        else if (id.SequenceEqual("smpl"u8)) Sampler ??= ReadSampler(data);
        else if (id.SequenceEqual("inst"u8)) Instrument ??= ReadInstrument(data);
        else if (id3.IsEmpty) id3 = Id3Tags.ReadV2(data);
    }

    // The chunks after the data chunk, on a seekable stream; the position is restored.
    public void ReadTrailing(Stream stream, long from, long end)
    {
        long saved = stream.Position;
        try
        {
            Span<byte> chunk = stackalloc byte[8];
            for (long position = from; position + 8 <= end;)
            {
                stream.Position = position;
                stream.ReadExactly(chunk);
                long size = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
                long start = position + 8;
                if (start + size > end) break;
                if (Wants(chunk[..4]) && size <= MaxChunkBytes)
                {
                    byte[] data = new byte[size];
                    stream.ReadExactly(data);
                    Add(chunk[..4], data);
                }
                position = start + size + (size & 1);
            }
        }
        catch (EndOfStreamException)
        {
            // A truncated trailing chunk: the chunks before it stand.
        }
        finally
        {
            stream.Position = saved;
        }
    }

    private void List(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4) return;
        bool isInfo = data[..4].SequenceEqual("INFO"u8), isAdtl = data[..4].SequenceEqual("adtl"u8);
        if (!isInfo && !isAdtl) return;
        Dictionary<string, string> fields = [];
        for (ReadOnlySpan<byte> rest = data[4..]; rest.Length >= 8;)
        {
            int size = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(rest[4..]), int.MaxValue);
            if (size > rest.Length - 8) break;
            ReadOnlySpan<byte> id = rest[..4], body = rest.Slice(8, size);
            if (isInfo) fields.TryAdd(Encoding.ASCII.GetString(id), Text(body));
            else if (id.SequenceEqual("labl"u8) && body.Length >= 4) labels.TryAdd(BinaryPrimitives.ReadInt32LittleEndian(body), Text(body[4..]));
            else if (id.SequenceEqual("note"u8) && body.Length >= 4 && Text(body[4..]) is { Length: > 0 } note) notes.TryAdd(BinaryPrimitives.ReadInt32LittleEndian(body), note);
            else if (id.SequenceEqual("ltxt"u8) && body.Length >= 20 && texts.Count < MaxLabeledTexts) texts.Add(ReadLabeledText(body));
            rest = rest[(int)Math.Min(rest.Length, 8L + size + (size & 1))..];
        }
        if (!isInfo || !info.IsEmpty) return;
        string? Field(string name) => fields.TryGetValue(name, out string? value) && value.Length > 0 ? value : null;
        // ITRK and IPRT (track number) are not in the RIFF specification but FFmpeg and most taggers write them.
        (int track, int total) = AudioTags.ParseNumberPair(Field("ITRK") ?? Field("IPRT"));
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
            TrackNumber = track,
            TrackTotal = total,
        };
        info = tags.IsEmpty ? AudioTags.Empty : tags;
    }

    // A count, then 24-byte points: ID, play position, chunk ID, chunk start, block start, sample offset.
    private void Cues(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 || cues.Count > 0) return;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(data);
        for (int i = 0; i < count && 4 + 24 * (i + 1) <= data.Length; i++)
        {
            ReadOnlySpan<byte> point = data.Slice(4 + 24 * i, 24);
            cues.Add((BinaryPrimitives.ReadInt32LittleEndian(point), BinaryPrimitives.ReadUInt32LittleEndian(point[20..])));
        }
    }

    // Cue point ID, sample length, purpose, country, language, dialect, code page, then the text.
    private static WavLabeledText ReadLabeledText(ReadOnlySpan<byte> body) => new(
        BinaryPrimitives.ReadInt32LittleEndian(body), BinaryPrimitives.ReadUInt32LittleEndian(body[4..]), Encoding.ASCII.GetString(body.Slice(8, 4)),
        BinaryPrimitives.ReadUInt16LittleEndian(body[12..]), BinaryPrimitives.ReadUInt16LittleEndian(body[14..]),
        BinaryPrimitives.ReadUInt16LittleEndian(body[16..]), BinaryPrimitives.ReadUInt16LittleEndian(body[18..]), Text(body[20..]));

    // Unshifted note, fine tune and gain (signed), low and high note, low and high velocity: one byte each.
    private static WavInstrument? ReadInstrument(ReadOnlySpan<byte> data) => data.Length < 7 ? null
        : new WavInstrument(Math.Min(data[0], (byte)127), (sbyte)data[1], (sbyte)data[2], Math.Min(data[3], (byte)127), Math.Min(data[4], (byte)127),
            Math.Min(data[5], (byte)127), Math.Min(data[6], (byte)127));

    // Manufacturer, product, sample period, unity note, pitch fraction, SMPTE format and offset, loop count, sampler data size, then the
    // 24-byte loops and the sampler data.
    private static WavSampler? ReadSampler(ReadOnlySpan<byte> data)
    {
        if (data.Length < 36) return null;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(data[28..]);
        List<AudioLoop> loops = [];
        for (int i = 0; i < count && 36 + 24 * (i + 1) <= data.Length; i++)
        {
            ReadOnlySpan<byte> loop = data.Slice(36 + 24 * i, 24);
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(loop[4..]);
            uint start = BinaryPrimitives.ReadUInt32LittleEndian(loop[8..]), end = BinaryPrimitives.ReadUInt32LittleEndian(loop[12..]);
            if (end < start) continue;
            AudioLoopMode mode = type switch { 1 => AudioLoopMode.Alternating, 2 => AudioLoopMode.Backward, _ => AudioLoopMode.Forward };
            // The end is the last sample played.
            loops.Add(new AudioLoop(start, end + 1L, mode, (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(loop[20..]), int.MaxValue)));
        }
        long dataStart = 36 + 24L * count;
        uint dataSize = BinaryPrimitives.ReadUInt32LittleEndian(data[32..]);
        byte[] samplerData = dataStart < data.Length ? data[(int)dataStart..(int)Math.Min(data.Length, dataStart + dataSize)].ToArray() : [];
        return new WavSampler((int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(data[12..]), 127), BinaryPrimitives.ReadUInt32LittleEndian(data[16..]), loops)
        {
            Manufacturer = BinaryPrimitives.ReadUInt32LittleEndian(data),
            Product = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]),
            SamplePeriod = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]),
            SmpteFormat = BinaryPrimitives.ReadUInt32LittleEndian(data[20..]),
            SmpteOffset = BinaryPrimitives.ReadUInt32LittleEndian(data[24..]),
            SamplerData = samplerData,
        };
    }

    private static WavBroadcastExtension? ReadBroadcast(ReadOnlySpan<byte> data)
    {
        // Description 256, Originator 32, OriginatorReference 32, OriginationDate 10, OriginationTime 8, TimeReference 8, Version 2,
        // UMID 64, five loudness values of 2 bytes, 180 reserved bytes, then the coding history.
        const int Fixed = 602;
        if (data.Length < 348) return null;
        int version = BinaryPrimitives.ReadUInt16LittleEndian(data[346..]);
        return new WavBroadcastExtension(Text(data[..256]), Text(data.Slice(256, 32)), Text(data.Slice(288, 32)), Text(data.Slice(320, 10)),
            Text(data.Slice(330, 8)), (long)Math.Min(BinaryPrimitives.ReadUInt64LittleEndian(data[338..]), long.MaxValue), version,
            Loudness(data, version, 412), Loudness(data, version, 414), Loudness(data, version, 416),
            Loudness(data, version, 418), Loudness(data, version, 420), data.Length > Fixed ? Text(data[Fixed..]) : "");
    }

    // A loudness value in hundredths (version 2); 0x7FFF means it was not measured.
    private static double? Loudness(ReadOnlySpan<byte> data, int version, int offset)
    {
        if (version < 2 || data.Length < offset + 2) return null;
        short value = BinaryPrimitives.ReadInt16LittleEndian(data[offset..]);
        return value == 0x7FFF ? null : value / 100.0;
    }

    private static string Text(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? bytes : bytes[..end]).Trim();
    }
}
