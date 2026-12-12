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
public sealed record WavSampler(int UnityNote, uint PitchFraction, IReadOnlyList<AudioLoop> Loops);

// The metadata chunks of a WAVE file: LIST/INFO and LIST/adtl ("Multimedia Programming Interface and Data Specifications 1.0"), "id3 ",
// "bext", "cue " and "smpl". Each chunk is untrusted: a short or damaged one is ignored.
internal sealed class WavMetadata
{
    public const int MaxChunkBytes = 16 << 20;

    private AudioTags info = AudioTags.Empty, id3 = AudioTags.Empty;
    private readonly List<(int Id, long Frame)> cues = [];
    private readonly Dictionary<int, string> labels = [];

    public WavBroadcastExtension? Broadcast { get; private set; }

    public WavSampler? Sampler { get; private set; }

    public AudioTags Tags => id3.MergeWith(info);

    public IReadOnlyList<AudioCuePoint> CuePoints => [.. cues.Select(c => new AudioCuePoint(c.Id, c.Frame, labels.GetValueOrDefault(c.Id)))];

    public static bool Wants(ReadOnlySpan<byte> id) =>
        id.SequenceEqual("LIST"u8) || id.SequenceEqual("id3 "u8) || id.SequenceEqual("ID3 "u8) || id.SequenceEqual("bext"u8)
        || id.SequenceEqual("cue "u8) || id.SequenceEqual("smpl"u8);

    public void Add(ReadOnlySpan<byte> id, byte[] data)
    {
        if (id.SequenceEqual("LIST"u8)) List(data);
        else if (id.SequenceEqual("bext"u8)) Broadcast ??= ReadBroadcast(data);
        else if (id.SequenceEqual("cue "u8)) Cues(data);
        else if (id.SequenceEqual("smpl"u8)) Sampler ??= ReadSampler(data);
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
        return new WavSampler((int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(data[12..]), 127), BinaryPrimitives.ReadUInt32LittleEndian(data[16..]), loops);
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
