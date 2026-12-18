namespace Aibell.Audio.Aac;

/// <summary>
/// Reads LATM multiplex elements (ISO/IEC 14496-3 subclause 1.7.3, AudioMuxElement() with in-band configuration, Tables 1.41 to 1.45): the
/// StreamMuxConfig() kept from one element to the next (useSameStreamMux), and where each element's access units lie. One program of one
/// layer with all streams on the same time framing is read, with payloads of variable (frameLengthType 0) or fixed (1) length, as carried by
/// DVB and MPEG-TS; several programs or layers, CELP and HVXC payloads and the reserved audioMuxVersionA 1 are refused. A configuration whose
/// AudioSpecificConfig differs from the one before it starts a new <see cref="ConfigVersion"/>.
/// </summary>
internal sealed class LatmParser
{
    private const int SyncExtension = 0x2B7;

    private bool configured;
    private int subFrames;
    private int frameLengthType;
    private int fixedPayloadBytes;
    private bool otherDataPresent;
    private long otherDataBits;

    /// <summary>The AudioSpecificConfig of the most recent StreamMuxConfig, or null before the first one.</summary>
    public AudioSpecificConfig? Config { get; private set; }

    /// <summary>The bits of that AudioSpecificConfig, realigned to start on a byte, its unused last bits zero.</summary>
    public byte[] ConfigBytes { get; private set; } = [];

    /// <summary>The bit length of <see cref="ConfigBytes"/>.</summary>
    public int ConfigBits { get; private set; }

    /// <summary>How many AudioSpecificConfigs the stream has given so far: 0 before the first, and one more each time it changes.</summary>
    public int ConfigVersion { get; private set; }

    /// <summary>
    /// Reads one AudioMuxElement(1) (<paramref name="element"/>, as LOAS frames it) and adds where its access units lie to
    /// <paramref name="payloads"/>: bit offsets from the element's start and byte lengths. Returns false, adding nothing, for an element that
    /// reuses a configuration before any was given (a stream joined mid-way). Throws <see cref="InvalidDataException"/> for a damaged element
    /// and <see cref="NotSupportedException"/> for a multiplex this parser does not read.
    /// </summary>
    public bool Read(ReadOnlySpan<byte> element, List<(int Bit, int Bytes)> payloads)
    {
        BitReader reader = new(element);
        if (!reader.ReadFlag()) ReadStreamMuxConfig(ref reader, element);
        else if (!configured) return false;
        // PayloadLengthInfo() then PayloadMux() for each sub-frame (Table 1.41).
        int before = payloads.Count;
        for (int i = 0; i <= subFrames; i++)
        {
            int bytes = fixedPayloadBytes;
            if (frameLengthType == 0)
            {
                bytes = 0;
                uint part;
                do
                {
                    part = reader.ReadBits(8);
                    bytes += (int)part;
                }
                while (part == 255 && !reader.Overrun);
            }
            if (reader.Overrun || bytes * 8L > reader.BitsLeft) break;
            payloads.Add((reader.BitPosition, bytes));
            reader.Skip(bytes * 8);
        }
        if (payloads.Count - before != subFrames + 1)
        {
            payloads.RemoveRange(before, payloads.Count - before);
            throw new InvalidDataException("A LATM element is shorter than its payloads.");
        }
        // otherDataBit (Table 1.41) follows; nothing is read from it.
        if (otherDataPresent && otherDataBits > reader.BitsLeft) throw new InvalidDataException("A LATM element is shorter than its other data.");
        return true;
    }

    // StreamMuxConfig() (Table 1.42) for one program of one layer.
    private void ReadStreamMuxConfig(ref BitReader reader, ReadOnlySpan<byte> element)
    {
        int version = reader.ReadBit();
        int versionA = version == 1 ? reader.ReadBit() : 0;
        if (versionA != 0) throw new NotSupportedException("LATM with audioMuxVersionA 1 (reserved) is not supported.");
        if (version == 1) LatmGetValue(ref reader); // taraBufferFullness
        bool sameTimeFraming = reader.ReadFlag();
        int newSubFrames = (int)reader.ReadBits(6);
        int programs = (int)reader.ReadBits(4);
        int layers = (int)reader.ReadBits(3);
        if (reader.Overrun) throw new InvalidDataException("A LATM configuration is cut off.");
        if (programs != 0 || layers != 0) throw new NotSupportedException("LATM streams of several programs or layers are not supported.");
        if (!sameTimeFraming) throw new NotSupportedException("LATM streams whose payloads do not share one time framing are not supported.");

        // Program 0, layer 0: the AudioSpecificConfig is always present (useSameConfig is not sent).
        int start = reader.BitPosition;
        int available = element.Length * 8 - start;
        if (available <= 0) throw new InvalidDataException("A LATM configuration is cut off.");
        byte[] bits;
        AudioSpecificConfig config;
        int used;
        if (version == 1)
        {
            // ascLen counts the configuration and its fill bits.
            long length = LatmGetValue(ref reader);
            if (reader.Overrun || length <= 0 || length > reader.BitsLeft) throw new InvalidDataException("A LATM configuration length is invalid.");
            bits = Realign(element, reader.BitPosition, (int)length);
            config = AudioSpecificConfig.Parse(bits, (int)length, out used);
            used = (int)length;
            reader.Skip(used);
        }
        else
        {
            bits = Realign(element, start, available);
            // Without a length, the configuration ends where its fields do. The backward-compatible SBR signalling (sync 0x2B7) is looked for
            // only right there, as the AudioSpecificConfig syntax places it (Table 1.15).
            config = AudioSpecificConfig.Parse(bits, null, out used);
            if (available - used >= 16 && new BitReader(bits, used, available, soft: true).Peek(11) == SyncExtension)
                config = AudioSpecificConfig.Parse(bits, available, out used);
            reader.Skip(used);
        }
        if (config.CoreObjectType is not (1 or 2 or 4)) throw new NotSupportedException($"AAC object type {config.CoreObjectType} is not supported in LATM.");

        int lengthType = (int)reader.ReadBits(3);
        int payloadBytes = 0;
        if (lengthType == 0) reader.Skip(8); // latmBufferFullness; coreFrameOffset is sent only without common time framing
        else if (lengthType == 1) payloadBytes = (int)reader.ReadBits(9) + 20; // 8 × (frameLength + 20) bits
        else throw new NotSupportedException($"LATM frame length type {lengthType} (CELP, HVXC or reserved) is not supported.");

        bool other = reader.ReadFlag();
        long otherBits = 0;
        if (other)
        {
            if (version == 1) otherBits = LatmGetValue(ref reader);
            else
            {
                bool escape;
                do
                {
                    escape = reader.ReadFlag();
                    otherBits = otherBits << 8 | reader.ReadBits(8);
                }
                while (escape && !reader.Overrun && otherBits < 1L << 40);
            }
        }
        if (reader.ReadFlag()) reader.Skip(8); // crcCheckSum (not checked)
        if (reader.Overrun) throw new InvalidDataException("A LATM configuration is cut off.");

        // A configuration changes the format only when its AudioSpecificConfig does: a repeated one leaves the version as it is.
        int byteCount = (used + 7) / 8;
        byte[] configBytes = bits[..Math.Min(byteCount, bits.Length)];
        if (used % 8 != 0) configBytes[^1] &= (byte)(0xFF << (8 - used % 8));
        if (!configured || used != ConfigBits || !configBytes.AsSpan().SequenceEqual(ConfigBytes)) ConfigVersion++;

        configured = true;
        subFrames = newSubFrames;
        frameLengthType = lengthType;
        fixedPayloadBytes = payloadBytes;
        otherDataPresent = other;
        otherDataBits = otherBits;
        Config = config;
        ConfigBytes = configBytes;
        ConfigBits = used;
    }

    // LatmGetValue() (Table 1.43): 2 bits giving 1 to 4 bytes, most significant first.
    private static long LatmGetValue(ref BitReader reader)
    {
        int count = (int)reader.ReadBits(2) + 1;
        long value = 0;
        for (int i = 0; i < count; i++) value = value << 8 | reader.ReadBits(8);
        return value;
    }

    /// <summary>The <paramref name="bitCount"/> bits of <paramref name="data"/> from bit <paramref name="bitOffset"/>, moved to start on a byte.</summary>
    internal static byte[] Realign(ReadOnlySpan<byte> data, long bitOffset, int bitCount)
    {
        byte[] result = new byte[(bitCount + 7) / 8];
        CopyBits(data, bitOffset, result);
        if (bitCount % 8 != 0) result[^1] &= (byte)(0xFF << (8 - bitCount % 8));
        return result;
    }

    /// <summary>Copies <c>destination.Length</c> bytes of <paramref name="source"/> starting at bit <paramref name="bitOffset"/>; bits past its end read as zero.</summary>
    internal static void CopyBits(ReadOnlySpan<byte> source, long bitOffset, Span<byte> destination)
    {
        int first = (int)(bitOffset >> 3);
        int shift = (int)(bitOffset & 7);
        for (int i = 0; i < destination.Length; i++)
        {
            int at = first + i;
            int high = at < source.Length ? source[at] : 0;
            int low = shift == 0 || at + 1 >= source.Length ? 0 : source[at + 1];
            destination[i] = (byte)(high << shift | low >> (8 - shift));
        }
    }
}
