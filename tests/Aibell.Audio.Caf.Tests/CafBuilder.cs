using System.Buffers.Binary;
using System.Text;

namespace Aibell.Audio.Caf.Tests;

/// <summary>Writes CAF files as the Core Audio Format Specification 1.0 lays them out, for tests.</summary>
internal sealed class CafBuilder
{
    private readonly List<byte> bytes = [.. "caff\0\x01\0\0"u8.ToArray()];

    public CafBuilder Chunk(string type, ReadOnlySpan<byte> data, long? size = null)
    {
        Span<byte> header = stackalloc byte[12];
        Encoding.ASCII.GetBytes(type).CopyTo(header);
        BinaryPrimitives.WriteInt64BigEndian(header[4..], size ?? data.Length);
        bytes.AddRange(header.ToArray());
        bytes.AddRange(data.ToArray());
        return this;
    }

    public CafBuilder Desc(string format, double rate, uint flags, int bytesPerPacket, int framesPerPacket, int channels, int bits)
    {
        byte[] desc = new byte[32];
        BinaryPrimitives.WriteDoubleBigEndian(desc, rate);
        Encoding.ASCII.GetBytes(format).CopyTo(desc, 8);
        BinaryPrimitives.WriteUInt32BigEndian(desc.AsSpan(12), flags);
        BinaryPrimitives.WriteUInt32BigEndian(desc.AsSpan(16), (uint)bytesPerPacket);
        BinaryPrimitives.WriteUInt32BigEndian(desc.AsSpan(20), (uint)framesPerPacket);
        BinaryPrimitives.WriteUInt32BigEndian(desc.AsSpan(24), (uint)channels);
        BinaryPrimitives.WriteUInt32BigEndian(desc.AsSpan(28), (uint)bits);
        return Chunk("desc", desc);
    }

    public CafBuilder Layout(uint tag, uint bitmap = 0, params int[] labels)
    {
        byte[] chan = new byte[12 + labels.Length * 20];
        BinaryPrimitives.WriteUInt32BigEndian(chan, tag);
        BinaryPrimitives.WriteUInt32BigEndian(chan.AsSpan(4), bitmap);
        BinaryPrimitives.WriteUInt32BigEndian(chan.AsSpan(8), (uint)labels.Length);
        for (int i = 0; i < labels.Length; i++) BinaryPrimitives.WriteUInt32BigEndian(chan.AsSpan(12 + i * 20), (uint)labels[i]);
        return Chunk("chan", chan);
    }

    public CafBuilder PacketTable(long packets, long valid, int priming, int remainder, IEnumerable<long>? entries = null)
    {
        List<byte> pakt = [.. new byte[24]];
        byte[] header = new byte[24];
        BinaryPrimitives.WriteInt64BigEndian(header, packets);
        BinaryPrimitives.WriteInt64BigEndian(header.AsSpan(8), valid);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(16), priming);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(20), remainder);
        for (int i = 0; i < 24; i++) pakt[i] = header[i];
        foreach (long entry in entries ?? []) pakt.AddRange(Varint(entry));
        return Chunk("pakt", [.. pakt]);
    }

    public CafBuilder Info(params (string Key, string Value)[] entries)
    {
        List<byte> info = [0, 0, 0, (byte)entries.Length];
        foreach ((string key, string value) in entries) info.AddRange([.. Encoding.UTF8.GetBytes(key), 0, .. Encoding.UTF8.GetBytes(value), 0]);
        return Chunk("info", [.. info]);
    }

    public CafBuilder Data(ReadOnlySpan<byte> audio, bool unknownSize = false) => Chunk("data", [0, 0, 0, 0, .. audio], unknownSize ? -1 : null);

    public byte[] ToArray() => [.. bytes];

    /// <summary>The chunks of a CAF file, after its 8-byte header.</summary>
    public static List<(string Type, byte[] Body)> Chunks(byte[] caf)
    {
        List<(string, byte[])> chunks = [];
        for (int at = 8; at + 12 <= caf.Length;)
        {
            int size = (int)BinaryPrimitives.ReadInt64BigEndian(caf.AsSpan(at + 4));
            chunks.Add((Encoding.ASCII.GetString(caf, at, 4), caf.AsSpan(at + 12, size).ToArray()));
            at += 12 + size;
        }
        return chunks;
    }

    /// <summary>A CAF file of these chunks.</summary>
    public static byte[] Join(IEnumerable<(string Type, byte[] Body)> chunks)
    {
        CafBuilder builder = new();
        foreach ((string type, byte[] body) in chunks) builder.Chunk(type, body);
        return builder.ToArray();
    }

    public MemoryStream ToStream() => new(ToArray());

    private static byte[] Varint(long value)
    {
        List<byte> groups = [(byte)(value & 0x7F)];
        for (value >>= 7; value > 0; value >>= 7) groups.Insert(0, (byte)(0x80 | value & 0x7F));
        return [.. groups];
    }
}
