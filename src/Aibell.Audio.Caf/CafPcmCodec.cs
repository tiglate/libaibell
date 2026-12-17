using System.Buffers.Binary;

namespace Aibell.Audio.Caf;

/// <summary>
/// Uncompressed CAF audio (Core Audio Format Specification 1.0, the audio description): 'lpcm' signed integers of 1 to 4 bytes, high-aligned
/// in their container and either endianness, or 32 and 64-bit IEEE floats; and 'ulaw' and 'alaw' (ITU-T G.711). A packet here is a run of whole
/// frames; the channels come out in the order <c>order</c> gives (WAVE order, from the channel layout).
/// </summary>
internal sealed class CafPcmCodec : IPacketCodec
{
    private enum Kind { Int, Float, ULaw, ALaw }

    private readonly Kind kind;
    private readonly int bytes;
    private readonly bool littleEndian;
    private readonly int[] order;

    private CafPcmCodec(Kind kind, int bytes, bool littleEndian, int sampleRate, int channels, int maxPacketFrames, int[] order)
    {
        this.kind = kind;
        this.bytes = bytes;
        this.littleEndian = littleEndian;
        this.order = order;
        SampleRate = sampleRate;
        Channels = channels;
        MaxPacketFrames = maxPacketFrames;
    }

    /// <summary>The codec for the audio <paramref name="file"/> describes, or null when it is not uncompressed audio.</summary>
    public static CafPcmCodec? Create(CafFile file, int sampleRate, int maxPacketFrames, int[] order)
    {
        int channels = file.Channels;
        Kind kind;
        if (file.FormatId == CafFile.Code("lpcm")) kind = (file.FormatFlags & 1) != 0 ? Kind.Float : Kind.Int;
        else if (file.FormatId == CafFile.Code("ulaw")) kind = Kind.ULaw;
        else if (file.FormatId == CafFile.Code("alaw")) kind = Kind.ALaw;
        else return null;
        if (file.FramesPerPacket != 1 || file.BytesPerPacket <= 0 || file.BytesPerPacket % channels != 0)
            throw new InvalidDataException("The CAF audio description does not describe whole frames.");
        int bytes = file.BytesPerPacket / channels;
        bool supported = kind switch
        {
            Kind.Int => bytes is >= 1 and <= 4 && file.BitsPerChannel is > 0 and <= 32 && file.BitsPerChannel <= bytes * 8,
            Kind.Float => bytes * 8 == file.BitsPerChannel && bytes is 4 or 8,
            _ => bytes == 1,
        };
        if (!supported) throw new NotSupportedException($"CAF audio of {file.BitsPerChannel} bits in {bytes} bytes is not supported.");
        return new CafPcmCodec(kind, bytes, (file.FormatFlags & 2) != 0, sampleRate, channels, maxPacketFrames, order);
    }

    public int SampleRate { get; }

    public int Channels { get; }

    public int MaxPacketFrames { get; }

    public int PreRollPackets => 0;

    public int PreRollFrames => 0;

    public void Reset()
    {
    }

    public int Decode(ReadOnlySpan<byte> packet, Span<float> output)
    {
        int channels = Channels;
        int frameBytes = bytes * channels;
        int frames = Math.Min(packet.Length / frameBytes, MaxPacketFrames);
        for (int f = 0; f < frames; f++)
        {
            ReadOnlySpan<byte> frame = packet.Slice(f * frameBytes, frameBytes);
            Span<float> target = output.Slice(f * channels, channels);
            for (int c = 0; c < channels; c++) target[c] = Sample(frame.Slice(order[c] * bytes, bytes));
        }
        return frames;
    }

    private float Sample(ReadOnlySpan<byte> s) => kind switch
    {
        Kind.ULaw => G711.MuLaw[s[0]],
        Kind.ALaw => G711.ALaw[s[0]],
        Kind.Float => bytes == 4
            ? littleEndian ? BinaryPrimitives.ReadSingleLittleEndian(s) : BinaryPrimitives.ReadSingleBigEndian(s)
            : (float)(littleEndian ? BinaryPrimitives.ReadDoubleLittleEndian(s) : BinaryPrimitives.ReadDoubleBigEndian(s)),
        // A signed integer high-aligned in its container: read the container as the top bytes of an int.
        _ => Integer(s) / 2147483648f,
    };

    private int Integer(ReadOnlySpan<byte> s)
    {
        int value = 0;
        for (int i = 0; i < bytes; i++) value |= (littleEndian ? s[bytes - 1 - i] : s[i]) << (24 - 8 * i);
        return value;
    }
}
