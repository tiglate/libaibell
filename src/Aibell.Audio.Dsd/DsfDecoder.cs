using System.Buffers.Binary;

namespace Aibell.Audio.Dsd;

/// <summary>
/// DSD Stream Files (.dsf, Sony's DSF specification 1.01): little-endian chunks "DSD ", "fmt " and "data"; each channel's bits are stored in
/// blocks (4096 bytes per channel) that alternate between channels, least significant bit first (or most significant first for the 8-bit form).
/// </summary>
public sealed class DsfDecoder : DsdDecoder
{
    private const int HeaderChunkSize = 28;
    private const int FormatChunkSize = 52;

    private readonly Stream stream;
    private readonly long dataStart;
    private readonly int blockSize;
    private readonly bool lsbFirst;

    private DsfDecoder(Stream stream, int rate, int channels, long sampleCount, long dataStart, int blockSize, bool lsbFirst)
        : base(rate, channels, sampleCount)
    {
        this.stream = stream;
        this.dataStart = dataStart;
        this.blockSize = blockSize;
        this.lsbFirst = lsbFirst;
    }

    /// <summary>True when the bytes start a DSF file.</summary>
    /// <param name="head">The first bytes of the file; a few dozen are enough.</param>
    /// <returns>True when the bytes match; false says nothing about other formats.</returns>
    public static bool Sniff(ReadOnlySpan<byte> head) =>
        head.Length >= 32 && head[..4].SequenceEqual("DSD "u8) && head.Slice(28, 4).SequenceEqual("fmt "u8);

    /// <summary>Reads the headers and prepares the filter; the PCM rate is the DSD rate / 32.</summary>
    /// <param name="stream">The file, seekable and positioned at its start. On success the decoder owns it and disposes it with itself; when opening fails the caller still owns it.</param>
    /// <returns>A decoder positioned at the first frame.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="InvalidDataException">The stream is not a DSF file or its headers are damaged.</exception>
    /// <exception cref="NotSupportedException">The stream cannot seek, or the file uses a rate, channel count or feature the decoder does not implement.</exception>
    /// <example>
    /// <code language="csharp">
    /// using DsfDecoder decoder = DsfDecoder.Open(File.OpenRead(path));
    /// Console.WriteLine($"DSD{decoder.DsdRate / 44100} → {decoder.SampleRate} Hz PCM");
    /// </code>
    /// </example>
    public static DsfDecoder Open(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek) throw new NotSupportedException("DSF decoding needs a seekable stream.");
        long origin = stream.Position;
        Span<byte> header = stackalloc byte[HeaderChunkSize + FormatChunkSize + 12];
        stream.ReadExactly(header);
        if (!Sniff(header)) throw new InvalidDataException("This is not a DSF file.");
        if (BinaryPrimitives.ReadInt64LittleEndian(header[4..]) != HeaderChunkSize) throw new InvalidDataException("The DSF header chunk has the wrong size.");
        Span<byte> format = header[HeaderChunkSize..];
        if (BinaryPrimitives.ReadInt64LittleEndian(format[4..]) != FormatChunkSize) throw new InvalidDataException("The DSF format chunk has the wrong size.");
        if (BinaryPrimitives.ReadUInt32LittleEndian(format[12..]) != 1) throw new NotSupportedException("This DSF format version is not supported.");
        if (BinaryPrimitives.ReadUInt32LittleEndian(format[16..]) != 0) throw new NotSupportedException("Only raw DSD is supported in DSF files.");
        int channels = (int)BinaryPrimitives.ReadUInt32LittleEndian(format[24..]);
        int rate = (int)BinaryPrimitives.ReadUInt32LittleEndian(format[28..]);
        uint bits = BinaryPrimitives.ReadUInt32LittleEndian(format[32..]);
        long sampleCount = BinaryPrimitives.ReadInt64LittleEndian(format[36..]);
        int blockSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(format[44..]);
        if (bits is not (1 or 8)) throw new InvalidDataException("The DSF bits per sample must be 1 or 8.");
        if (blockSize is <= 0 or > 1 << 20) throw new InvalidDataException("The DSF block size is invalid.");
        Span<byte> data = format[FormatChunkSize..];
        if (!data[..4].SequenceEqual("data"u8)) throw new InvalidDataException("The DSF data chunk is missing.");
        long dataStart = origin + HeaderChunkSize + FormatChunkSize + 12;
        long available = BinaryPrimitives.ReadInt64LittleEndian(data[4..]) - 12;
        if (channels > 0 && available >= 0)
        {
            // A truncated file plays as far as its whole blocks go.
            long blocks = Math.Min(available, stream.Length - dataStart) / ((long)blockSize * channels);
            sampleCount = Math.Min(sampleCount, blocks * blockSize * 8);
        }
        // The "DSD " chunk's metadata pointer: the offset of an ID3v2 tag at the end of the file, or 0.
        long metadata = BinaryPrimitives.ReadInt64LittleEndian(header[20..]);
        AudioTags tags = metadata > 0 ? ReadId3v2At(stream, origin + metadata, stream.Length) : AudioTags.Empty;
        return new DsfDecoder(stream, rate, channels, sampleCount, dataStart, blockSize, bits == 1) { Tags = tags };
    }

    /// <inheritdoc />
    protected override void ReadBytes(long index, int count, byte[][] destination, int offset)
    {
        int channels = Channels;
        while (count > 0)
        {
            long blockNumber = index / blockSize;
            int within = (int)(index % blockSize);
            int run = Math.Min(count, blockSize - within);
            for (int c = 0; c < channels; c++)
            {
                stream.Position = dataStart + (blockNumber * channels + c) * blockSize + within;
                stream.ReadExactly(destination[c], offset, run);
                if (lsbFirst) Reverse(destination[c].AsSpan(offset, run));
            }
            index += run;
            offset += run;
            count -= run;
        }
    }

    /// <inheritdoc />
    protected override void DisposeStream() => stream.Dispose();

    private static void Reverse(Span<byte> bytes)
    {
        for (int i = 0; i < bytes.Length; i++)
        {
            uint b = bytes[i];
            b = (b & 0xF0) >> 4 | (b & 0x0F) << 4;
            b = (b & 0xCC) >> 2 | (b & 0x33) << 2;
            b = (b & 0xAA) >> 1 | (b & 0x55) << 1;
            bytes[i] = (byte)b;
        }
    }
}
