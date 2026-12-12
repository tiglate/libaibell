using System.Buffers.Binary;

namespace Aibell.Audio.Wma;

/// <summary>The common waveform descriptor of a WMA stream (spec Table 4) and the Standard family's option word (Table 5).</summary>
public sealed class WmaFormat
{
    /// <summary>The format tag of WMA 1 (Standard v1), decoded.</summary>
    public const int TagStandardV1 = 0x0160;

    /// <summary>The format tag of WMA 2 to 9 Standard (v2), decoded.</summary>
    public const int TagStandardV2 = 0x0161;

    /// <summary>The format tag of WMA Professional, not decoded.</summary>
    public const int TagProfessional = 0x0162;

    /// <summary>The format tag of WMA Lossless, not decoded.</summary>
    public const int TagLossless = 0x0163;

    /// <summary>The format tag of WMA Voice, not decoded.</summary>
    public const int TagVoice = 0x000A;

    private WmaFormat(int tag, int channels, int sampleRate, int averageBytesPerSecond, int blockAlign, int bitsPerSample, byte[] extension)
    {
        Tag = tag;
        Channels = channels;
        SampleRate = sampleRate;
        AverageBytesPerSecond = averageBytesPerSecond;
        BlockAlign = blockAlign;
        BitsPerSample = bitsPerSample;
        Extension = extension;
    }

    /// <summary>The format tag (wFormatTag), one of the <c>Tag*</c> constants for WMA.</summary>
    public int Tag { get; }

    /// <summary>The number of channels.</summary>
    public int Channels { get; }

    /// <summary>The sample rate in hertz.</summary>
    public int SampleRate { get; }

    /// <summary>The average bit rate in bytes per second.</summary>
    public int AverageBytesPerSecond { get; }

    /// <summary>B: the size of one codec packet in bytes.</summary>
    public int BlockAlign { get; }

    /// <summary>The bits per sample the descriptor declares (16 for WMA Standard).</summary>
    public int BitsPerSample { get; }

    /// <summary>The codec-specific bytes after the descriptor (cbSize of them), empty when there are none.</summary>
    public byte[] Extension { get; }

    /// <summary>True for the Standard family (v1 or v2), which this library decodes.</summary>
    public bool IsStandard => Tag is TagStandardV1 or TagStandardV2;

    /// <summary>
    /// The Standard option word (Table 11): LE16 at extension offset 2 for v1 (at least four bytes), at offset 4 for v2 (at least six bytes),
    /// zero when missing. The v2 compatibility rule of 6.1 applies: an extension of eight bytes or more whose word is 0x000D means fixed blocks.
    /// </summary>
    public int Options
    {
        get
        {
            if (Tag == TagStandardV1) return Extension.Length >= 4 ? BinaryPrimitives.ReadUInt16LittleEndian(Extension.AsSpan(2)) : 0;
            if (Tag != TagStandardV2 || Extension.Length < 6) return 0;
            int options = BinaryPrimitives.ReadUInt16LittleEndian(Extension.AsSpan(4));
            return Extension.Length >= 8 && options == 0x000D ? options & ~0x0004 : options;
        }
    }

    /// <summary>Reads a WAVEFORMATEX-style descriptor (little-endian). Throws <see cref="InvalidDataException"/> when it is too short.</summary>
    public static WmaFormat Parse(ReadOnlySpan<byte> descriptor)
    {
        if (descriptor.Length < 16) throw new InvalidDataException("WMA: the waveform descriptor is too short.");
        int tag = BinaryPrimitives.ReadUInt16LittleEndian(descriptor);
        int channels = BinaryPrimitives.ReadUInt16LittleEndian(descriptor[2..]);
        uint rate = BinaryPrimitives.ReadUInt32LittleEndian(descriptor[4..]);
        uint average = BinaryPrimitives.ReadUInt32LittleEndian(descriptor[8..]);
        int block = BinaryPrimitives.ReadUInt16LittleEndian(descriptor[12..]);
        int bits = BinaryPrimitives.ReadUInt16LittleEndian(descriptor[14..]);
        byte[] extension = [];
        if (descriptor.Length >= 18)
        {
            int length = BinaryPrimitives.ReadUInt16LittleEndian(descriptor[16..]);
            // The extension must fit inside the type-specific data (clause 4); a short one is cut to what is there.
            extension = descriptor.Slice(18, Math.Min(length, descriptor.Length - 18)).ToArray();
        }
        if (rate > int.MaxValue || average > int.MaxValue / 8) throw new InvalidDataException("WMA: the descriptor's rates are out of range.");
        return new WmaFormat(tag, channels, (int)rate, (int)average, block, bits, extension);
    }
}
