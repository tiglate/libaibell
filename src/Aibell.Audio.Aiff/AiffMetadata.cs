using System.Buffers.Binary;
using System.Text;

namespace Aibell.Audio.Aiff;

/// <summary>
/// The Instrument chunk <c>INST</c> (Apple's AIFF 1.3, section 8): how a sampler maps the sound to notes, and its sustain and release loops
/// with their marker positions resolved.
/// </summary>
/// <param name="BaseNote">The MIDI note (0–127) at which the sound plays unchanged.</param>
/// <param name="Detune">The detuning in cents (−50 to +50).</param>
/// <param name="LowNote">The lowest MIDI note to play the sound for.</param>
/// <param name="HighNote">The highest MIDI note to play the sound for.</param>
/// <param name="LowVelocity">The lowest MIDI velocity to play the sound for.</param>
/// <param name="HighVelocity">The highest MIDI velocity to play the sound for.</param>
/// <param name="Gain">The gain in decibels.</param>
/// <param name="SustainLoop">The loop played while the note is held, or null.</param>
/// <param name="ReleaseLoop">The loop played after the note is released, or null.</param>
public sealed record AiffInstrument(int BaseNote, int Detune, int LowNote, int HighNote, int LowVelocity, int HighVelocity, int Gain,
    AudioLoop? SustainLoop, AudioLoop? ReleaseLoop);

/// <summary>An Application Specific chunk <c>APPL</c> (AIFF 1.3, section 11): data that only the named application understands.</summary>
/// <param name="Signature">The application's four-character signature, such as <c>pdos</c> or <c>stoc</c>.</param>
/// <param name="Data">The data after the signature.</param>
public sealed record AiffApplicationData(string Signature, ReadOnlyMemory<byte> Data);

// The metadata chunks of an AIFF or AIFF-C file (AIFF 1.3: NAME, AUTH, "(c) ", ANNO, COMT, MARK, INST, APPL, MIDI, AESD) and the "ID3 " chunk most taggers
// add. Each chunk is untrusted: a short or damaged one is ignored.
internal sealed class AiffMetadata
{
    public const int MaxChunkBytes = 16 << 20;

    // A cap on the APPL and MIDI chunks kept, together, so a file of many large chunks cannot exhaust memory.
    private const long MaxDataBytes = 64 << 20;

    private AudioTags id3 = AudioTags.Empty;
    private string? name, author, copyright;
    private readonly List<string> annotations = [];
    private readonly List<string> comments = [];
    private readonly List<AudioCuePoint> markers = [];
    private byte[]? instrument;
    private readonly List<AiffApplicationData> applications = [];
    private readonly List<ReadOnlyMemory<byte>> midi = [];
    private long keptBytes;

    public static bool Wants(ReadOnlySpan<byte> id) =>
        id.SequenceEqual("NAME"u8) || id.SequenceEqual("AUTH"u8) || id.SequenceEqual("(c) "u8) || id.SequenceEqual("ANNO"u8)
        || id.SequenceEqual("COMT"u8) || id.SequenceEqual("MARK"u8) || id.SequenceEqual("INST"u8) || id.SequenceEqual("ID3 "u8)
        || id.SequenceEqual("id3 "u8) || id.SequenceEqual("APPL"u8) || id.SequenceEqual("MIDI"u8) || id.SequenceEqual("AESD"u8);

    public AudioTags Tags
    {
        get
        {
            string? comment = annotations.Count > 0 ? string.Join('\n', annotations) : comments.Count > 0 ? string.Join('\n', comments) : null;
            AudioTags text = new() { Title = name, Artists = author is null ? [] : [author], Copyright = copyright, Comment = comment };
            return id3.MergeWith(text.IsEmpty ? AudioTags.Empty : text);
        }
    }

    public IReadOnlyList<AudioCuePoint> Markers => markers;

    public IReadOnlyList<AiffApplicationData> Applications => applications;

    public IReadOnlyList<ReadOnlyMemory<byte>> Midi => midi;

    public ReadOnlyMemory<byte> AesChannelStatus { get; private set; }

    public AiffInstrument? Instrument => instrument is null ? null : ReadInstrument(instrument);

    public void Add(ReadOnlySpan<byte> id, byte[] data)
    {
        if (id.SequenceEqual("NAME"u8)) name ??= Text(data);
        else if (id.SequenceEqual("AUTH"u8)) author ??= Text(data);
        else if (id.SequenceEqual("(c) "u8)) copyright ??= Text(data);
        else if (id.SequenceEqual("ANNO"u8) && Text(data) is { } annotation) annotations.Add(annotation);
        else if (id.SequenceEqual("COMT"u8)) ReadComments(data);
        else if (id.SequenceEqual("MARK"u8) && markers.Count == 0) ReadMarkers(data);
        else if (id.SequenceEqual("INST"u8)) instrument ??= data;
        // AESD holds the 24 bytes of AES channel status data; a short one is ignored.
        else if (id.SequenceEqual("AESD"u8)) { if (AesChannelStatus.IsEmpty && data.Length >= 24) AesChannelStatus = data.AsMemory(0, 24); }
        else if (id.SequenceEqual("APPL"u8)) { if (data.Length >= 4 && Keep(data.Length)) applications.Add(new AiffApplicationData(Encoding.Latin1.GetString(data, 0, 4), data.AsMemory(4))); }
        else if (id.SequenceEqual("MIDI"u8)) { if (data.Length > 0 && Keep(data.Length)) midi.Add(data); }
        else if (id3.IsEmpty) id3 = Id3Tags.ReadV2(data);
    }

    // The chunks after the sound data, on a stream of known length; the position is restored.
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
                long size = BinaryPrimitives.ReadUInt32BigEndian(chunk[4..]);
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

    private bool Keep(int bytes)
    {
        if (keptBytes + bytes > MaxDataBytes) return false;
        keptBytes += bytes;
        return true;
    }

    // numMarkers, then per marker: an ID, a position in sample frames and a Pascal string padded to an even length.
    private void ReadMarkers(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2) return;
        int count = BinaryPrimitives.ReadUInt16BigEndian(data);
        data = data[2..];
        for (int i = 0; i < count && data.Length >= 7; i++)
        {
            int length = data[6];
            if (7 + length > data.Length) break;
            string? label = Text(data.Slice(7, length));
            markers.Add(new AudioCuePoint(BinaryPrimitives.ReadInt16BigEndian(data), BinaryPrimitives.ReadUInt32BigEndian(data[2..]), label));
            data = data[Math.Min(data.Length, 7 + length + ((length + 1) & 1))..];
        }
    }

    // numComments, then per comment: a time stamp, a marker ID, a count and the text padded to an even length.
    private void ReadComments(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2) return;
        int count = BinaryPrimitives.ReadUInt16BigEndian(data);
        data = data[2..];
        for (int i = 0; i < count && data.Length >= 8; i++)
        {
            int length = BinaryPrimitives.ReadUInt16BigEndian(data[6..]);
            if (8 + length > data.Length) break;
            if (Text(data.Slice(8, length)) is { } text) comments.Add(text);
            data = data[Math.Min(data.Length, 8 + length + (length & 1))..];
        }
    }

    // baseNote, detune, lowNote, highNote, lowVelocity, highVelocity (signed bytes), gain, then two loops of playMode, beginLoop, endLoop
    // (16-bit, the loop ends naming markers).
    private AiffInstrument? ReadInstrument(ReadOnlySpan<byte> data)
    {
        if (data.Length < 20) return null;
        AudioLoop? Loop(ReadOnlySpan<byte> loop)
        {
            int mode = BinaryPrimitives.ReadInt16BigEndian(loop);
            int beginId = BinaryPrimitives.ReadInt16BigEndian(loop[2..]), endId = BinaryPrimitives.ReadInt16BigEndian(loop[4..]);
            AudioCuePoint? begin = markers.Find(m => m.Id == beginId);
            AudioCuePoint? end = markers.Find(m => m.Id == endId);
            if (mode is not (1 or 2) || begin is null || end is null || end.Frame <= begin.Frame) return null;
            return new AudioLoop(begin.Frame, end.Frame, mode == 1 ? AudioLoopMode.Forward : AudioLoopMode.Alternating, 0);
        }
        return new AiffInstrument((sbyte)data[0], (sbyte)data[1], (sbyte)data[2], (sbyte)data[3], (sbyte)data[4], (sbyte)data[5],
            BinaryPrimitives.ReadInt16BigEndian(data[6..]), Loop(data[8..14]), Loop(data[14..20]));
    }

    private static string? Text(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        string text = Encoding.UTF8.GetString(end < 0 ? bytes : bytes[..end]).Trim();
        return text.Length == 0 ? null : text;
    }
}
