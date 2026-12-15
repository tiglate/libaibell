using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Aibell.Audio.Spc;

/// <summary>Writes the emulator's state into a byte buffer, field after field; <see cref="SpcStateReader"/> reads it back in the same order.</summary>
internal ref struct SpcStateWriter(Span<byte> buffer)
{
    private readonly Span<byte> buffer = buffer;

    /// <summary>The bytes written so far.</summary>
    public int Length { get; private set; }

    public void Bytes(scoped ReadOnlySpan<byte> value)
    {
        value.CopyTo(buffer[Length..]);
        Length += value.Length;
    }

    public void Ints(scoped ReadOnlySpan<int> value) => Bytes(MemoryMarshal.AsBytes(value));

    public void Bools(scoped ReadOnlySpan<bool> value) => Bytes(MemoryMarshal.AsBytes(value));

    public void Int(int value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(buffer[Length..], value);
        Length += 4;
    }

    public void Bool(bool value) => Int(value ? 1 : 0);
}

/// <summary>Reads back what <see cref="SpcStateWriter"/> wrote.</summary>
internal ref struct SpcStateReader(ReadOnlySpan<byte> buffer)
{
    private readonly ReadOnlySpan<byte> buffer = buffer;
    private int position;

    public void Bytes(scoped Span<byte> value)
    {
        buffer.Slice(position, value.Length).CopyTo(value);
        position += value.Length;
    }

    public void Ints(scoped Span<int> value) => Bytes(MemoryMarshal.AsBytes(value));

    public void Bools(scoped Span<bool> value) => Bytes(MemoryMarshal.AsBytes(value));

    public int Int()
    {
        int value = BinaryPrimitives.ReadInt32LittleEndian(buffer[position..]);
        position += 4;
        return value;
    }

    public bool Bool() => Int() != 0;
}
