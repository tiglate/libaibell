using System.Buffers.Binary;
using System.Text;

namespace Aibell.Audio.Caf;

/// <summary>What a CAF marker marks (Core Audio Format Specification 1.0, marker types; the values are their four-character codes).</summary>
public enum CafMarkerType
{
    /// <summary>A position with no particular meaning (0).</summary>
    Generic = 0,

    /// <summary>The start of the program ('pbeg').</summary>
    ProgramStart = 0x70626567,

    /// <summary>The end of the program ('pend').</summary>
    ProgramEnd = 0x70656E64,

    /// <summary>The start of a track ('tbeg').</summary>
    TrackStart = 0x74626567,

    /// <summary>The end of a track ('tend').</summary>
    TrackEnd = 0x74656E64,

    /// <summary>An index ('indx').</summary>
    Index = 0x696E6478,

    /// <summary>The start of a region ('rbeg').</summary>
    RegionStart = 0x72626567,

    /// <summary>The end of a region ('rend').</summary>
    RegionEnd = 0x72656E64,

    /// <summary>A region's synchronization point ('rsyc').</summary>
    RegionSyncPoint = 0x72737963,

    /// <summary>The start of a selection ('sbeg').</summary>
    SelectionStart = 0x73626567,

    /// <summary>The end of a selection ('send').</summary>
    SelectionEnd = 0x73656E64,

    /// <summary>The start of an edit's source ('cbeg').</summary>
    EditSourceBegin = 0x63626567,

    /// <summary>The end of an edit's source ('cend').</summary>
    EditSourceEnd = 0x63656E64,

    /// <summary>The start of an edit's destination ('dbeg').</summary>
    EditDestinationBegin = 0x64626567,

    /// <summary>The end of an edit's destination ('dend').</summary>
    EditDestinationEnd = 0x64656E64,

    /// <summary>The start of a sustain loop ('slbg').</summary>
    SustainLoopStart = 0x736C6267,

    /// <summary>The end of a sustain loop ('slen').</summary>
    SustainLoopEnd = 0x736C656E,

    /// <summary>The start of a release loop ('rlbg').</summary>
    ReleaseLoopStart = 0x726C6267,

    /// <summary>The end of a release loop ('rlen').</summary>
    ReleaseLoopEnd = 0x726C656E,
}

/// <summary>The frame rate of SMPTE time stamps.</summary>
public enum CafSmpteTimeType
{
    /// <summary>No time stamps.</summary>
    None = 0,

    /// <summary>24 frames a second (film).</summary>
    Fps24 = 1,

    /// <summary>25 frames a second (PAL, SECAM).</summary>
    Fps25 = 2,

    /// <summary>30 frames a second, drop frame.</summary>
    Fps30Drop = 3,

    /// <summary>30 frames a second.</summary>
    Fps30 = 4,

    /// <summary>29.97 frames a second (NTSC).</summary>
    Fps2997 = 5,

    /// <summary>29.97 frames a second, drop frame.</summary>
    Fps2997Drop = 6,

    /// <summary>60 frames a second.</summary>
    Fps60 = 7,

    /// <summary>59.94 frames a second.</summary>
    Fps5994 = 8,
}

/// <summary>A SMPTE time stamp.</summary>
/// <param name="Type">The frame rate.</param>
/// <param name="Hours">The hours.</param>
/// <param name="Minutes">The minutes.</param>
/// <param name="Seconds">The seconds.</param>
/// <param name="Frames">The video frames.</param>
/// <param name="SubFrameSampleOffset">The audio samples into the video frame, at the file's sample rate.</param>
public sealed record CafSmpteTime(CafSmpteTimeType Type, int Hours, int Minutes, int Seconds, int Frames, uint SubFrameSampleOffset);

/// <summary>A marker of a CAF file: a typed position, alone in the marker chunk or one of a region's.</summary>
/// <param name="Type">What the marker marks.</param>
/// <param name="Frame">The position in the decoder's frames (counted after the priming frames the decoder drops).</param>
/// <param name="Id">The marker's identifier, which names it in the strings chunk; 0 when it has none.</param>
/// <param name="Label">The marker's name from the strings chunk, or null.</param>
/// <param name="Channel">The channel it applies to, from 1; 0 for all channels.</param>
/// <param name="SmpteTime">Its SMPTE time stamp, or null.</param>
public sealed record CafMarker(CafMarkerType Type, long Frame, uint Id, string? Label, int Channel, CafSmpteTime? SmpteTime);

/// <summary>How a CAF region plays.</summary>
[Flags]
public enum CafRegionPlayback
{
    /// <summary>No flag.</summary>
    None = 0,

    /// <summary>The region loops (in the directions the other flags give).</summary>
    LoopEnable = 1,

    /// <summary>The region plays forward.</summary>
    PlayForward = 2,

    /// <summary>The region plays backward; with <see cref="PlayForward"/>, the loop alternates.</summary>
    PlayBackward = 4,
}

/// <summary>A region of a CAF file: a set of markers, usually a start and an end.</summary>
/// <param name="Id">The region's identifier, which names it in the strings chunk and which instruments refer to.</param>
/// <param name="Label">The region's name from the strings chunk, or null.</param>
/// <param name="Playback">How the region plays.</param>
/// <param name="Markers">The region's markers.</param>
public sealed record CafRegion(uint Id, string? Label, CafRegionPlayback Playback, IReadOnlyList<CafMarker> Markers);

/// <summary>A CAF instrument chunk: how a sampler plays the file.</summary>
/// <param name="BaseNote">The MIDI note of the recorded pitch, with a fraction (60 is middle C, 60.5 halfway to 61).</param>
/// <param name="LowNote">The lowest MIDI note to play it for.</param>
/// <param name="HighNote">The highest MIDI note to play it for.</param>
/// <param name="LowVelocity">The lowest MIDI velocity to play it for.</param>
/// <param name="HighVelocity">The highest MIDI velocity to play it for.</param>
/// <param name="GainDecibels">The gain to apply, in decibels.</param>
/// <param name="StartRegion">The region of the start stage, or null.</param>
/// <param name="SustainRegion">The region of the sustain stage, or null.</param>
/// <param name="ReleaseRegion">The region of the release stage, or null.</param>
/// <param name="Name">The instrument's name from the strings chunk, or null.</param>
public sealed record CafInstrument(float BaseNote, int LowNote, int HighNote, int LowVelocity, int HighVelocity, float GainDecibels,
    CafRegion? StartRegion, CafRegion? SustainRegion, CafRegion? ReleaseRegion, string? Name);

/// <summary>
/// Reads the marker ('mark'), region ('regn'), strings ('strg') and instrument ('inst') chunks (Core Audio Format Specification 1.0). Marker
/// positions count frames from the first frame of the file; they are moved to the decoder's frames. A damaged chunk gives what comes before the
/// damage.
/// </summary>
internal sealed class CafMetadata
{
    private const int MarkerBytes = 28;
    private const int InstrumentBytes = 28;

    public static readonly CafMetadata Empty = new();

    public IReadOnlyList<CafMarker> Markers { get; private init; } = [];

    public IReadOnlyList<CafRegion> Regions { get; private init; } = [];

    public IReadOnlyList<CafInstrument> Instruments { get; private init; } = [];

    public ReadOnlyMemory<byte> Midi { get; private init; }

    /// <summary>Reads the chunks of <paramref name="file"/>; a position p of the file is frame p × <paramref name="scale"/> − <paramref name="shift"/>.</summary>
    public static CafMetadata Read(CafFile file, double scale, long shift)
    {
        if (file.MarkerChunk is null && file.RegionChunk is null && file.InstrumentChunks.Count == 0 && file.MidiChunk is null) return Empty;
        Dictionary<uint, string> strings = Strings(file.StringsChunk);
        List<CafMarker> markers = [];
        if (file.MarkerChunk is { Length: >= 8 } mark)
        {
            CafSmpteTimeType smpte = (CafSmpteTimeType)BinaryPrimitives.ReadUInt32BigEndian(mark);
            uint count = BinaryPrimitives.ReadUInt32BigEndian(mark.AsSpan(4));
            ReadOnlySpan<byte> data = mark.AsSpan(8);
            for (uint i = 0; i < count && data.Length >= MarkerBytes; i++, data = data[MarkerBytes..])
                markers.Add(Marker(data, smpte, strings, scale, shift));
        }

        List<CafRegion> regions = [];
        if (file.RegionChunk is { Length: >= 8 } regn)
        {
            CafSmpteTimeType smpte = (CafSmpteTimeType)BinaryPrimitives.ReadUInt32BigEndian(regn);
            uint count = BinaryPrimitives.ReadUInt32BigEndian(regn.AsSpan(4));
            ReadOnlySpan<byte> data = regn.AsSpan(8);
            for (uint i = 0; i < count && data.Length >= 12; i++)
            {
                uint id = BinaryPrimitives.ReadUInt32BigEndian(data);
                CafRegionPlayback playback = (CafRegionPlayback)(BinaryPrimitives.ReadUInt32BigEndian(data[4..]) & 7);
                uint number = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
                data = data[12..];
                List<CafMarker> regionMarkers = [];
                for (uint m = 0; m < number && data.Length >= MarkerBytes; m++, data = data[MarkerBytes..])
                    regionMarkers.Add(Marker(data, smpte, strings, scale, shift));
                regions.Add(new CafRegion(id, Label(strings, id), playback, regionMarkers));
                if (regionMarkers.Count < number) break; // cut off
            }
        }

        List<CafInstrument> instruments = [];
        foreach (byte[] inst in file.InstrumentChunks)
        {
            if (inst.Length < InstrumentBytes) continue;
            ReadOnlySpan<byte> data = inst;
            CafRegion? Region(int at)
            {
                uint id = BinaryPrimitives.ReadUInt32BigEndian(inst.AsSpan(at));
                return id == 0 ? null : regions.Find(r => r.Id == id);
            }
            instruments.Add(new CafInstrument(
                BinaryPrimitives.ReadSingleBigEndian(data), Math.Min(data[4], (byte)127), Math.Min(data[5], (byte)127),
                Math.Min(data[6], (byte)127), Math.Min(data[7], (byte)127), BinaryPrimitives.ReadSingleBigEndian(data[8..]),
                Region(12), Region(16), Region(20), Label(strings, BinaryPrimitives.ReadUInt32BigEndian(data[24..]))));
        }

        return new CafMetadata { Markers = markers, Regions = regions, Instruments = instruments, Midi = file.MidiChunk ?? ReadOnlyMemory<byte>.Empty };
    }

    // CAFMarker: its type, its Float64 frame position, its string ID, its SMPTE time and its channel.
    private static CafMarker Marker(ReadOnlySpan<byte> data, CafSmpteTimeType smpte, Dictionary<uint, string> strings, double scale, long shift)
    {
        double position = BinaryPrimitives.ReadDoubleBigEndian(data[4..]);
        long frame = double.IsFinite(position) ? (long)Math.Clamp(Math.Round(position * scale) - shift, -(double)(1L << 53), 1L << 53) : 0;
        uint id = BinaryPrimitives.ReadUInt32BigEndian(data[12..]);
        ReadOnlySpan<byte> time = data.Slice(16, 8);
        // A time stamp of all 0xFF bytes is no time stamp.
        CafSmpteTime? smpteTime = smpte == CafSmpteTimeType.None || !time.ContainsAnyExcept((byte)0xFF) ? null
            : new CafSmpteTime(smpte, (sbyte)time[0], (sbyte)time[1], (sbyte)time[2], (sbyte)time[3], BinaryPrimitives.ReadUInt32BigEndian(time[4..]));
        int channel = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(data[24..]), int.MaxValue);
        return new CafMarker((CafMarkerType)BinaryPrimitives.ReadUInt32BigEndian(data), frame, id, Label(strings, id), channel, smpteTime);
    }

    private static string? Label(Dictionary<uint, string> strings, uint id) => id != 0 && strings.TryGetValue(id, out string? label) ? label : null;

    // CAFStrings: a count, that many (ID, Int64 offset) pairs, then the null-terminated UTF-8 strings the offsets point into.
    private static Dictionary<uint, string> Strings(byte[]? chunk)
    {
        Dictionary<uint, string> strings = [];
        if (chunk is null || chunk.Length < 4) return strings;
        uint count = BinaryPrimitives.ReadUInt32BigEndian(chunk);
        if (count > (chunk.Length - 4) / 12) return strings;
        ReadOnlySpan<byte> text = chunk.AsSpan(4 + (int)count * 12);
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> entry = chunk.AsSpan(4 + i * 12, 12);
            long offset = BinaryPrimitives.ReadInt64BigEndian(entry[4..]);
            if (offset < 0 || offset >= text.Length) continue;
            ReadOnlySpan<byte> rest = text[(int)offset..];
            int end = rest.IndexOf((byte)0);
            strings.TryAdd(BinaryPrimitives.ReadUInt32BigEndian(entry), Encoding.UTF8.GetString(end < 0 ? rest : rest[..end]));
        }
        return strings;
    }
}
