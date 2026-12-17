namespace Aibell.Archive.Rar;

/// <summary>
/// The RAR 2.x decompressor (unpack versions 20 and 26): LZ77 with canonical Huffman codes, and a multimedia (audio) mode that codes
/// each of up to four interleaved channels as the error of an adaptive linear predictor. A block of either kind can follow the other, and
/// both write to the same sliding window. The window, the code lengths, the distance history and the predictors persist between the files
/// of a solid archive.
/// </summary>
internal sealed class Rar20Decoder
{
    private const int MainSize = 298, DistanceSize = 48, RepeatSize = 28, LzTableSize = MainSize + DistanceSize + RepeatSize;
    private const int AudioSize = 257, MaxChannels = 4, PrecodeSize = 19;

    // Match lengths: slots 0-7 are the slot itself; slot s from 8 is (4 + s mod 4) << k plus k more bits, with k = s/4 - 1.
    private static readonly byte[] LengthBases = [0, 1, 2, 3, 4, 5, 6, 7, 8, 10, 12, 14, 16, 20, 24, 28, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224];
    private static readonly byte[] LengthBits = [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5];

    // Distances: four slots without extra bits, two slots for each width 1-15, fourteen of width 16; each base follows the one before it.
    private static readonly byte[] DistanceBits = MakeDistanceBits();
    private static readonly int[] DistanceBases = MakeBases(DistanceBits);

    // Length-two matches: eight short distances.
    private static readonly byte[] ShortBits = [2, 2, 3, 4, 5, 6, 6, 6];
    private static readonly int[] ShortBases = MakeBases(ShortBits);

    private readonly byte[] window;
    private readonly int mask;
    private readonly byte[] lengths = new byte[AudioSize * MaxChannels];
    private readonly RarHuffman mainCode = new(), distanceCode = new(), repeatCode = new();
    private readonly RarHuffman[] audioCodes = [new(), new(), new(), new()];
    private readonly Channel[] channels = [new(), new(), new(), new()];
    private readonly int[] history = new int[4];
    private int historyNext, lastDistance, lastLength;
    private bool audioMode, needTables = true;
    private int channelCount = 1, channel, channelDelta;
    private long position;

    public Rar20Decoder(int windowSize)
    {
        if (windowSize < 1 << 16 || (windowSize & windowSize - 1) != 0) throw new ArgumentOutOfRangeException(nameof(windowSize));
        window = new byte[windowSize];
        mask = windowSize - 1;
    }

    // The predictor of one audio channel.
    private sealed class Channel
    {
        public readonly int[] Coefficients = new int[5];
        public readonly int[] Features = new int[4];
        public readonly int[] Errors = new int[11];
        public int LastByte, LastDelta, Count;

        public void Reset()
        {
            Array.Clear(Coefficients);
            Array.Clear(Features);
            Array.Clear(Errors);
            LastByte = LastDelta = Count = 0;
        }
    }

    private static byte[] MakeDistanceBits()
    {
        var bits = new byte[DistanceSize];
        for (int i = 4; i < 34; i++) bits[i] = (byte)((i - 2) / 2);
        for (int i = 34; i < DistanceSize; i++) bits[i] = 16;
        return bits;
    }

    private static int[] MakeBases(byte[] bits)
    {
        var bases = new int[bits.Length];
        bases[0] = 1;
        for (int i = 1; i < bits.Length; i++) bases[i] = bases[i - 1] + (1 << bits[i - 1]);
        return bases;
    }

    /// <summary>Forgets everything a previous file left behind (a file that does not continue a solid archive).</summary>
    private void Reset()
    {
        Array.Clear(window);
        Array.Clear(lengths);
        Array.Clear(history);
        foreach (Channel state in channels) state.Reset();
        historyNext = lastDistance = lastLength = 0;
        audioMode = false;
        needTables = true;
        channelCount = 1;
        channel = channelDelta = 0;
        position = 0;
    }

    /// <summary>Decompresses one file of <paramref name="unpackedSize"/> bytes from the packed bytes.</summary>
    /// <exception cref="InvalidDataException">The data is damaged or truncated.</exception>
    public byte[] Unpack(byte[] packed, int offset, int length, long unpackedSize, bool solid)
    {
        if (!solid) Reset();
        var reader = new RarBitReader(packed, offset, length);
        var output = new byte[unpackedSize];
        if (length == 0 && unpackedSize == 0) return output;
        if (needTables)
        {
            ReadTables(reader);
            needTables = false;
        }

        int produced = 0;
        while (produced < unpackedSize)
        {
            if (reader.Overrun) throw new InvalidDataException("The RAR data is truncated.");
            if (audioMode)
            {
                int symbol = audioCodes[channel].Decode(reader);
                if (symbol == 256)
                {
                    ReadTables(reader);
                    continue;
                }
                Put(output, ref produced, DecodeSample(symbol));
                if (++channel >= channelCount) channel = 0;
                continue;
            }

            int main = mainCode.Decode(reader);
            if (main < 256)
            {
                Put(output, ref produced, (byte)main);
            }
            else if (main == 256)
            {
                Copy(output, ref produced, lastDistance, lastLength);
            }
            else if (main < 261)
            {
                int distance = history[historyNext - 1 - (main - 257) & 3];
                int slot = repeatCode.Decode(reader);
                int matchLength = 2 + LengthBases[slot] + (int)reader.Read(LengthBits[slot]);
                if (distance >= 0x101) matchLength++;
                if (distance >= 0x2000) matchLength++;
                if (distance >= 0x40000) matchLength++;
                Copy(output, ref produced, distance, matchLength);
            }
            else if (main < 269)
            {
                int slot = main - 261;
                Copy(output, ref produced, ShortBases[slot] + (int)reader.Read(ShortBits[slot]), 2);
            }
            else if (main == 269)
            {
                ReadTables(reader);
            }
            else
            {
                int slot = main - 270;
                int matchLength = 3 + LengthBases[slot] + (int)reader.Read(LengthBits[slot]);
                int distanceSlot = distanceCode.Decode(reader);
                int distance = DistanceBases[distanceSlot] + (int)reader.Read(DistanceBits[distanceSlot]);
                if (distance >= 0x2000) matchLength++;
                if (distance >= 0x40000) matchLength++;
                Copy(output, ref produced, distance, matchLength);
            }
        }
        if (reader.Overrun) throw new InvalidDataException("The RAR data is truncated.");
        ReadTrailingTables(reader);
        return output;
    }

    // After the last byte of a file, a solid archive's encoder can already change tables for the next file: whole bytes still left hold
    // the table-change symbol and the new tables. Anything else there is padding, and the tables stay as they were.
    private void ReadTrailingTables(RarBitReader reader)
    {
        if (reader.BitsLeft < 8) return;
        byte[] savedLengths = (byte[])lengths.Clone();
        (bool savedAudio, int savedCount, int savedChannel) = (audioMode, channelCount, channel);
        try
        {
            int symbol = audioMode ? audioCodes[channel].Decode(reader) : mainCode.Decode(reader);
            if (symbol == (audioMode ? 256 : 269))
            {
                ReadTables(reader);
                if (!reader.Overrun) return;
            }
            else return;
        }
        catch (InvalidDataException)
        {
            // Not a complete table: fall back to the tables the file was decoded with.
        }
        savedLengths.CopyTo(lengths, 0);
        (audioMode, channelCount, channel) = (savedAudio, savedCount, savedChannel);
        BuildCodes();
    }

    private void ReadTables(RarBitReader reader)
    {
        bool audio = reader.Read(1) != 0;
        if (reader.Read(1) == 0) Array.Clear(lengths);
        if (audio)
        {
            channelCount = (int)reader.Read(2) + 1;
            if (channel >= channelCount) channel = 0;
        }
        audioMode = audio;
        int size = audio ? AudioSize * channelCount : LzTableSize;

        Span<byte> precodeLengths = stackalloc byte[PrecodeSize];
        for (int i = 0; i < PrecodeSize; i++) precodeLengths[i] = (byte)reader.Read(4);
        var precode = new RarHuffman();
        precode.Build(precodeLengths);

        for (int i = 0; i < size;)
        {
            if (reader.Overrun) throw new InvalidDataException("The RAR data is truncated.");
            int value = precode.Decode(reader);
            if (value < 16)
            {
                lengths[i] = (byte)(lengths[i] + value & 0xF);
                i++;
            }
            else if (value == 16)
            {
                if (i == 0) throw new InvalidDataException("Bad RAR code table.");
                int count = 3 + (int)reader.Read(2);
                for (int j = 0; j < count && i < size; j++, i++) lengths[i] = lengths[i - 1];
            }
            else
            {
                int count = value == 17 ? 3 + (int)reader.Read(3) : 11 + (int)reader.Read(7);
                for (int j = 0; j < count && i < size; j++) lengths[i++] = 0;
            }
        }
        if (reader.Overrun) throw new InvalidDataException("The RAR data is truncated.");
        BuildCodes();
    }

    private void BuildCodes()
    {
        if (audioMode)
        {
            for (int c = 0; c < channelCount; c++) audioCodes[c].Build(lengths.AsSpan(c * AudioSize, AudioSize));
        }
        else
        {
            mainCode.Build(lengths.AsSpan(0, MainSize));
            distanceCode.Build(lengths.AsSpan(MainSize, DistanceSize));
            repeatCode.Build(lengths.AsSpan(MainSize + DistanceSize, RepeatSize));
        }
    }

    // Reconstructs one sample from its coded delta and adapts the channel's predictor.
    private byte DecodeSample(int delta)
    {
        Channel state = channels[channel];
        int[] d = state.Features, k = state.Coefficients, errors = state.Errors;
        d[3] = d[2];
        d[2] = d[1];
        d[1] = state.LastDelta - d[0];
        d[0] = state.LastDelta;
        int predicted = 8 * state.LastByte + k[0] * d[0] + k[1] * d[1] + k[2] * d[2] + k[3] * d[3] + k[4] * channelDelta >> 3 & 0xFF;
        byte value = (byte)(predicted - delta);

        int error = (sbyte)delta << 3;
        errors[0] += Math.Abs(error);
        for (int i = 0; i < 4; i++)
        {
            errors[1 + 2 * i] += Math.Abs(error - d[i]);
            errors[2 + 2 * i] += Math.Abs(error + d[i]);
        }
        errors[9] += Math.Abs(error - channelDelta);
        errors[10] += Math.Abs(error + channelDelta);

        state.LastDelta = channelDelta = (sbyte)(value - state.LastByte);
        state.LastByte = value;

        // After every 32 samples of the channel, nudge the coefficient whose adjustment would have erred least.
        if ((++state.Count & 0x1F) == 0)
        {
            int best = 0;
            for (int i = 1; i < errors.Length; i++)
            {
                if (errors[i] < errors[best]) best = i;
            }
            Array.Clear(errors);
            if (best != 0)
            {
                int coefficient = (best - 1) / 2;
                if ((best & 1) != 0)
                {
                    if (k[coefficient] >= -16) k[coefficient]--;
                }
                else if (k[coefficient] < 16) k[coefficient]++;
            }
        }
        return value;
    }

    private void Put(byte[] output, ref int produced, byte value)
    {
        window[position++ & mask] = value;
        output[produced++] = value;
    }

    private void Copy(byte[] output, ref int produced, int distance, int length)
    {
        if (distance <= 0 || distance > position || distance > window.Length) throw new InvalidDataException("A RAR match reaches before the data.");
        history[historyNext++ & 3] = distance;
        historyNext &= 3;
        lastDistance = distance;
        lastLength = length;
        int count = (int)Math.Min(length, output.Length - produced);
        for (int i = 0; i < count; i++) Put(output, ref produced, window[position - distance & mask]);
    }
}
