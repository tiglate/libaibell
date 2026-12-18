using System.Buffers.Binary;

namespace Aibell.Audio.Core.Tests;

/// <summary>
/// Builds Classic Mac OS sound resources and the files that carry them, from the layouts of Inside Macintosh: Sound ('snd ' resources and
/// sound headers), Inside Macintosh: More Macintosh Toolbox (resource forks), RFC 1740 (AppleSingle and AppleDouble) and the MacBinary II
/// description. No resource made by a Mac is at hand, so these are the test data.
/// </summary>
internal static class MacResourceBuilder
{
    public const uint Rate22k = 0x56EE8BA3; // 22 254.545 Hz, rate22khz

    private static byte[] U16(int value) => [(byte)(value >> 8), (byte)value];

    private static byte[] U32(long value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private static byte[] Tag(string tag) => System.Text.Encoding.ASCII.GetBytes(tag);

    /// <summary>A format 1 resource: one data type (sampled sound, initMono), then the commands, then the header.</summary>
    public static byte[] Format1(byte[] header, int command = 0x8051, byte[][]? before = null)
    {
        List<byte[]> commands = [.. before ?? [], [.. U16(command), 0, 0, .. U32(0)]];
        int headerAt = 4 + 6 + 2 + 8 * commands.Count;
        commands[^1] = [.. U16(command), 0, 0, .. U32(headerAt)];
        return [.. U16(1), .. U16(1), .. U16(5), .. U32(0x80), .. U16(commands.Count), .. commands.SelectMany(c => c), .. header];
    }

    /// <summary>A format 2 resource: a reference count, one bufferCmd, then the header.</summary>
    public static byte[] Format2(byte[] header) => [.. U16(2), .. U16(0), .. U16(1), .. U16(0x8051), 0, 0, .. U32(14), .. header];

    /// <summary>A format 1 resource of square-wave commands only, as the System's Simple Beep.</summary>
    public static byte[] Beep() => [.. U16(1), .. U16(1), .. U16(1), .. U32(0), .. U16(2), .. U16(0x2C), 0, 0x5A, .. U32(0), .. U16(0x2A), 0, 0, .. U32(69)];

    /// <summary>A standard sound header (stdSH): mono 8-bit offset binary.</summary>
    public static byte[] Standard(byte[] samples, uint rate = Rate22k, long samplePtr = 0) =>
        [.. U32(samplePtr), .. U32(samples.Length), .. U32(rate), .. U32(0), .. U32(0), 0x00, 0x3C, .. samples];

    /// <summary>An extended sound header (extSH).</summary>
    public static byte[] Extended(int channels, int sampleSize, long numFrames, byte[] samples, uint rate = Rate22k) =>
        [.. U32(0), .. U32(channels), .. U32(rate), .. U32(0), .. U32(0), 0xFF, 0x3C, .. U32(numFrames), .. new byte[10], .. U32(0), .. U32(0), .. U32(0),
         .. U16(sampleSize), .. U16(0), .. U32(0), .. U32(0), .. U32(0), .. samples];

    /// <summary>A compressed sound header (cmpSH).</summary>
    public static byte[] Compressed(int channels, long numFrames, string format, int compressionId, byte[] data, int sampleSize = 8, uint rate = Rate22k) =>
        [.. U32(0), .. U32(channels), .. U32(rate), .. U32(0), .. U32(0), 0xFE, 0x00, .. U32(numFrames), .. new byte[10], .. U32(0), .. Tag(format),
         .. U32(0), .. U32(0), .. U32(0), .. U16(compressionId), .. U16(0), .. U16(0), .. U16(sampleSize), .. data];

    /// <summary>A resource fork holding <paramref name="resources"/> (type, ID, name or null, data), its data at offset 256 as the Resource Manager writes it.</summary>
    public static byte[] Fork(params (string Type, short Id, string? Name, byte[] Data)[] resources)
    {
        const int dataStart = 256;
        List<byte> data = [];
        List<int> offsets = [];
        foreach ((_, _, _, byte[] bytes) in resources)
        {
            offsets.Add(data.Count);
            data.AddRange(U32(bytes.Length));
            data.AddRange(bytes);
        }
        string[] types = [.. resources.Select(r => r.Type).Distinct()];
        List<byte> names = [];
        List<byte> references = [];
        List<byte> typeList = [.. U16(types.Length - 1)];
        int referencesAt = 2 + 8 * types.Length;
        foreach (string type in types)
        {
            int[] indices = [.. Enumerable.Range(0, resources.Length).Where(i => resources[i].Type == type)];
            typeList.AddRange([.. Tag(type), .. U16(indices.Length - 1), .. U16(referencesAt + references.Count)]);
            foreach (int i in indices)
            {
                int nameAt = 0xFFFF;
                if (resources[i].Name is { } name)
                {
                    nameAt = names.Count;
                    names.Add((byte)name.Length);
                    names.AddRange(System.Text.Encoding.Latin1.GetBytes(name));
                }
                references.AddRange([.. U16(resources[i].Id), .. U16(nameAt), 0, (byte)(offsets[i] >> 16), (byte)(offsets[i] >> 8), (byte)offsets[i], .. U32(0)]);
            }
        }
        int mapStart = dataStart + data.Count;
        byte[] list = [.. typeList, .. references];
        byte[] map = [.. new byte[16], .. U32(0), .. U16(0), .. U16(0), .. U16(28), .. U16(28 + list.Length), .. list, .. names];
        byte[] header = [.. U32(dataStart), .. U32(mapStart), .. U32(data.Count), .. U32(map.Length)];
        return [.. header, .. new byte[dataStart - 16], .. data, .. map];
    }

    /// <summary>An AppleDouble header file (RFC 1740, Appendix B) holding only the resource fork, or an AppleSingle file with a data fork first.</summary>
    public static byte[] AppleFile(byte[] fork, bool single = false)
    {
        byte[] dataFork = single ? [.. Enumerable.Range(0, 300).Select(i => (byte)i)] : [];
        int entries = single ? 2 : 1;
        int at = 26 + 12 * entries;
        List<byte> head = [.. U32(single ? 0x00051600 : 0x00051607), .. U32(0x00020000), .. new byte[16], .. U16(entries)];
        if (single) head.AddRange([.. U32(1), .. U32(at), .. U32(dataFork.Length)]);
        head.AddRange([.. U32(2), .. U32(at + dataFork.Length), .. U32(fork.Length)]);
        return [.. head, .. dataFork, .. fork];
    }

    /// <summary>A MacBinary II file: the 128-byte header, a data fork padded to 128 bytes, then the resource fork.</summary>
    public static byte[] MacBinary(byte[] fork, int dataForkBytes = 200, string name = "Wild Eep")
    {
        byte[] header = new byte[128];
        header[1] = (byte)name.Length;
        System.Text.Encoding.ASCII.GetBytes(name).CopyTo(header, 2);
        Tag("sfil").CopyTo(header, 65);
        Tag("movr").CopyTo(header, 69);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(83), (uint)dataForkBytes);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(87), (uint)fork.Length);
        header[122] = 129;
        header[123] = 129;
        int padded = (dataForkBytes + 127) / 128 * 128;
        return [.. header, .. Enumerable.Repeat((byte)0x55, dataForkBytes), .. new byte[padded - dataForkBytes], .. fork];
    }
}
