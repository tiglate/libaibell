using System.Buffers.Binary;
using System.Text;

namespace Aibell.Audio.Core.Tests;

/// <summary>
/// Writes QuickTime movies with one MACE sound track, laid out as the QuickTime File Format describes: a version 0 sound sample description,
/// and a sample table that either gives each sample's bytes (a sample of whole packets per chunk) or, as QuickTime itself writes compressed
/// sound, counts frames (sample size 1, one tick each).
/// </summary>
internal static class QuickTimeMaceBuilder
{
    /// <param name="tag">'MAC3' or 'MAC6' (either case).</param>
    /// <param name="channels">Channels of the sample description.</param>
    /// <param name="rate">The sample rate, also the media time scale.</param>
    /// <param name="data">The packets, back to back.</param>
    /// <param name="countFrames">True for QuickTime's frame-counted table, false for one sized sample per chunk.</param>
    /// <param name="chunkBytes">The bytes of a chunk (the last may be shorter).</param>
    /// <param name="edit">A single media edit (start in media ticks, duration in movie ticks), or null for none.</param>
    /// <param name="ftyp">False for a movie without an ftyp box (older QuickTime files).</param>
    public static byte[] Build(string tag, int channels, int rate, byte[] data, bool countFrames, int chunkBytes, (long Media, long Duration)? edit = null,
        bool ftyp = true)
    {
        int block = (tag is "MAC6" or "mac6" ? 1 : 2) * channels;
        byte[] head = ftyp ? Box("ftyp", Ascii("qt  "), U32(0x20050300), Ascii("qt  ")) : Box("wide");
        long dataStart = head.Length + 8;
        List<long> offsets = [];
        List<int> sizes = [];
        for (int at = 0; at < data.Length; at += chunkBytes)
        {
            offsets.Add(dataStart + at);
            sizes.Add(Math.Min(chunkBytes, data.Length - at));
        }
        int frames = data.Length / block * 6;

        byte[] entry = Box(tag, new byte[6], U16(1), U16(0), U16(0), U32(0), U16((ushort)channels), U16(8), U16(0xFFFE), U16(0), U32((uint)rate << 16));
        byte[] stsd = Box("stsd", U32(0), U32(1), entry);
        byte[] stts, stsc, stsz;
        if (countFrames)
        {
            stts = Box("stts", U32(0), U32(1), U32((uint)frames), U32(1));
            int perChunk = chunkBytes / block * 6;
            int last = sizes[^1] / block * 6;
            stsc = last == perChunk || sizes.Count == 1
                ? Box("stsc", U32(0), U32(1), U32(1), U32((uint)(sizes.Count == 1 ? last : perChunk)), U32(1))
                : Box("stsc", U32(0), U32(2), U32(1), U32((uint)perChunk), U32(1), U32((uint)sizes.Count), U32((uint)last), U32(1));
            stsz = Box("stsz", U32(0), U32(1), U32((uint)frames));
        }
        else
        {
            List<byte[]> runs = [.. sizes.Select(size => (byte[])[.. U32(1), .. U32((uint)(size / block * 6))])];
            stts = Box("stts", [.. U32(0), .. U32((uint)runs.Count), .. runs.SelectMany(r => r)]);
            stsc = Box("stsc", U32(0), U32(1), U32(1), U32(1), U32(1));
            stsz = Box("stsz", [.. U32(0), .. U32(0), .. U32((uint)sizes.Count), .. sizes.SelectMany(s => U32((uint)s))]);
        }
        byte[] stco = Box("stco", [.. U32(0), .. U32((uint)offsets.Count), .. offsets.SelectMany(o => U32((uint)o))]);
        byte[] stbl = Box("stbl", stsd, stts, stsc, stsz, stco);
        byte[] minf = Box("minf", Box("smhd", new byte[8]), stbl);
        byte[] mdia = Box("mdia", Box("mdhd", U32(0), U32(0), U32(0), U32((uint)rate), U32((uint)frames), U32(0)),
            Box("hdlr", U32(0), U32(0x6D686C72), Ascii("soun"), new byte[12], [0]), minf);
        List<byte[]> trak = [Box("tkhd", U32(3), U32(0), U32(0), U32(1), U32(0), U32((uint)frames), new byte[60])];
        if (edit is { } e) trak.Add(Box("edts", Box("elst", U32(0), U32(1), U32((uint)e.Duration), U32((uint)e.Media), U32(0x10000))));
        trak.Add(mdia);
        byte[] moov = Box("moov", Box("mvhd", U32(0), U32(0), U32(0), U32((uint)rate), U32((uint)frames), new byte[80]), Box("trak", [.. trak]));
        return [.. head, .. Box("mdat", data), .. moov];
    }

    private static byte[] Box(string type, params byte[][] parts)
    {
        byte[] content = [.. parts.SelectMany(p => p)];
        return [.. U32((uint)(content.Length + 8)), .. Ascii(type), .. content];
    }

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

    private static byte[] U16(ushort value)
    {
        byte[] bytes = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] U32(uint value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }
}
