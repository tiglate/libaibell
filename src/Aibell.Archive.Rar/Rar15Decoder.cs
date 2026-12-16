namespace Aibell.Archive.Rar;

/// <summary>
/// The RAR 1.3-1.5 decompressor: an LZ77 coder over a 64 KiB window whose literals, long distances and operation flags are coded as ranks
/// in self-adjusting tables (each table keeps its symbols ordered by how often they were used), with fixed rank codes picked by running means
/// of the data, a four-entry history of recent distances, and a "static" mode for long runs of literals. The model persists between the
/// files of a solid archive.
/// </summary>
internal sealed class Rar15Decoder
{
    private const int WindowSize = 1 << 16, WindowMask = WindowSize - 1;

    // Rank codes: how many codes each length 2..12 has; a rank is a symbol's position in code order. The H tables have 257 ranks.
    private static readonly RankCode L1 = new([2, 1, 2, 2, 4, 5, 4, 4, 8, 0, 224]);
    private static readonly RankCode L2 = new([0, 5, 2, 2, 4, 5, 4, 4, 8, 2, 220]);
    private static readonly RankCode H0 = new([0, 0, 8, 8, 8, 9, 0, 0, 0, 0, 224]);
    private static readonly RankCode H1 = new([0, 0, 0, 4, 40, 16, 16, 4, 0, 47, 130]);
    private static readonly RankCode H2 = new([0, 0, 0, 2, 5, 46, 64, 116, 24, 0, 0]);
    private static readonly RankCode H3 = new([0, 0, 0, 0, 2, 14, 202, 33, 6, 0, 0]);
    private static readonly RankCode H4 = new([0, 0, 0, 0, 0, 0, 255, 2, 0, 0, 0]);

    // Short matches: the prefix of each index 0-14 (bits, then length) when the short-length mean is below 37 and when it is not. The code of
    // index 1 (low mean) or 3 (high mean) gains a 0 bit while the toggle is set.
    private static readonly (int Bits, int Length)[] ShortLow =
    [
        (0b0, 1), (0b101, 3), (0b1101, 4), (0b1110, 4), (0b11110, 5), (0b111110, 6), (0b1111110, 7), (0b11111110, 8), (0b11111111, 8),
        (0b1100, 4), (0b1000, 4), (0b10010, 5), (0b100110, 6), (0b100111, 6), (0b1011, 4),
    ];

    private static readonly (int Bits, int Length)[] ShortHigh =
    [
        (0b00, 2), (0b010, 3), (0b011, 3), (0b101, 3), (0b1101, 4), (0b1110, 4), (0b11110, 5), (0b111110, 6), (0b111111, 6),
        (0b1100, 4), (0b1000, 4), (0b10010, 5), (0b100110, 6), (0b100111, 6), (0b1011, 4),
    ];

    private readonly byte[] window = new byte[WindowSize];
    private int position;

    // The rank tables: A holds small distances; B (long distance high bytes), C (flag bytes) and H (literals) hold a symbol in the high byte
    // and a use count in the low byte, with a map from count to the rank where the next symbol of that count moves.
    private readonly ushort[] a = new ushort[256], b = new ushort[256], c = new ushort[256], h = new ushort[256];
    private readonly int[] nextB = new int[256], nextC = new int[256], nextH = new int[256];

    private readonly int[] history = new int[4];
    private int historyIndex, lastDistance, lastLength;
    private int longWeight, literalWeight, literalMean, distanceMean, shortLengthMean, longLengthMean, balance, threshold;
    private bool toggle;
    private int literalRun;

    // Per file.
    private int flags, flagBits, shortRepeats;
    private bool staticMode;

    private RarBitReader reader = null!;
    private byte[] output = [];
    private int produced;

    private sealed class RankCode
    {
        private readonly int[] first = new int[13], count = new int[13], offset = new int[13];

        public RankCode(ReadOnlySpan<int> counts)
        {
            int code = 0, index = 0;
            for (int length = 2; length <= 12; length++)
            {
                code <<= 1;
                first[length] = code;
                count[length] = counts[length - 2];
                offset[length] = index;
                code += count[length];
                index += count[length];
            }
        }

        public int Decode(RarBitReader reader)
        {
            uint bits = reader.Peek(16);
            for (int length = 2; length <= 12; length++)
            {
                int diff = (int)(bits >> 16 - length) - first[length];
                if (diff >= 0 && diff < count[length])
                {
                    reader.Skip(length);
                    return offset[length] + diff;
                }
            }
            throw new InvalidDataException("Invalid rank code in the RAR bit stream.");
        }
    }

    private void Reset()
    {
        Array.Clear(window);
        position = 0;
        for (int i = 0; i < 256; i++)
        {
            a[i] = (ushort)i;
            b[i] = h[i] = (ushort)(i << 8);
            c[i] = (ushort)((-i & 0xFF) << 8);
        }
        Array.Clear(nextB);
        Array.Clear(nextC);
        Array.Clear(nextH);
        Renormalize(b, nextB);
        Array.Clear(history);
        historyIndex = lastDistance = lastLength = 0;
        longWeight = literalWeight = 0x80;
        literalMean = 0x3500;
        threshold = 0x2001;
        distanceMean = shortLengthMean = longLengthMean = balance = 0;
        toggle = false;
        literalRun = 0;
    }

    // Keeps the order and gives the 32 ranks of each group counts 7, 6, ... 0, pointing each count at the first rank of its group.
    private static void Renormalize(ushort[] table, int[] next)
    {
        for (int group = 0; group < 8; group++)
        {
            for (int i = 0; i < 32; i++)
            {
                int rank = group * 32 + i;
                table[rank] = (ushort)(table[rank] & 0xFF00 | 7 - group);
            }
        }
        Array.Clear(next);
        for (int group = 0; group < 8; group++) next[7 - group] = group * 32;
    }

    // Moves the symbol at rank up to where symbols of its new count go, and returns it as it was before. When the new count would exceed
    // limit (255 for B and C, 161 for H), the table is renormalized first.
    private static ushort Adapt(ushort[] table, int[] next, int rank, int limit)
    {
        while (true)
        {
            ushort entry = table[rank];
            int count = entry & 0xFF;
            if (count + 1 > limit)
            {
                Renormalize(table, next);
                continue;
            }
            int target = next[count]++;
            table[rank] = table[target];
            table[target] = (ushort)(entry + 1);
            return entry;
        }
    }

    public byte[] Unpack(byte[] packed, int offset, int length, long unpackedSize, bool solid)
    {
        if (!solid) Reset();
        flags = flagBits = shortRepeats = 0;
        staticMode = false;
        reader = new RarBitReader(packed, offset, length);
        output = new byte[unpackedSize];
        produced = 0;

        while (produced < output.Length)
        {
            if (reader.Overrun) throw new InvalidDataException("The RAR data is truncated.");
            if (staticMode)
            {
                Literal();
                continue;
            }
            bool longFirst = longWeight > literalWeight;
            if (FlagBit())
            {
                if (longFirst) LongMatch();
                else Literal();
            }
            else if (FlagBit())
            {
                if (longFirst) Literal();
                else LongMatch();
            }
            else ShortMatch();
        }
        byte[] result = output;
        output = [];
        reader = null!;
        return result;
    }

    private bool FlagBit()
    {
        if (flagBits == 0)
        {
            int rank = H2.Decode(reader);
            if (rank < 256) flags = Adapt(c, nextC, rank, 255) >> 8;
            flagBits = 8;
        }
        flagBits--;
        return (flags >> flagBits & 1) != 0;
    }

    private void Literal()
    {
        uint lookahead = reader.Peek(16);
        RankCode code = literalMean > 0x75FF ? H4 : literalMean > 0x5DFF ? H3 : literalMean > 0x35FF ? H2 : literalMean > 0x0DFF ? H1 : H0;
        int rank = code.Decode(reader);
        if (staticMode)
        {
            if (rank == 0 && lookahead > 0x0FFF) rank = 256;
            rank--;
            if (rank == -1)
            {
                if (reader.Read(1) != 0)
                {
                    staticMode = false;
                    literalRun = 0;
                    return;
                }
                int length = reader.Read(1) != 0 ? 4 : 3;
                int distance = H2.Decode(reader) << 5 | (int)reader.Read(5);
                Copy(distance, length);
                return;
            }
        }
        else if (literalRun++ >= 16 && flagBits == 0) staticMode = true;

        rank &= 0xFF;
        literalMean += rank;
        literalMean -= literalMean >> 8;
        literalWeight += 16;
        if (literalWeight > 0xFF)
        {
            literalWeight = 0x90;
            longWeight >>= 1;
        }
        Put((byte)(Adapt(h, nextH, rank, 161) >> 8));
    }

    private void LongMatch()
    {
        literalRun = 0;
        longWeight += 16;
        if (longWeight > 0xFF)
        {
            longWeight = 0x90;
            literalWeight >>= 1;
        }

        int oldLengthMean = longLengthMean;
        int length;
        if (longLengthMean >= 122) length = L2.Decode(reader);
        else if (longLengthMean >= 64) length = L1.Decode(reader);
        else
        {
            uint lookahead = reader.Peek(16);
            if (lookahead < 0x100)
            {
                length = (int)lookahead;
                reader.Skip(16);
            }
            else
            {
                length = 0;
                while ((lookahead << length & 0x8000) == 0) length++;
                reader.Skip(length + 1);
            }
        }
        longLengthMean += length;
        longLengthMean -= longLengthMean >> 5;

        RankCode code = distanceMean > 0x28FF ? H2 : distanceMean > 0x06FF ? H1 : H0;
        int rank = code.Decode(reader) & 0xFF;
        int high = Adapt(b, nextB, rank, 255) >> 8;
        int distance = high << 7 | (int)reader.Read(7);
        distanceMean += rank;
        distanceMean -= distanceMean >> 8;

        int oldBalance = balance;
        if (length != 1 && length != 4)
        {
            if (length == 0 && distance <= threshold)
            {
                balance++;
                balance -= balance >> 8;
            }
            else if (balance > 0) balance--;
        }
        length += 3;
        if (distance >= threshold) length++;
        if (distance <= 256) length += 8;
        threshold = oldBalance > 0xB0 || literalMean >= 0x2A00 && oldLengthMean < 64 ? 0x7F00 : 0x2001;
        NewMatch(distance, length, pushHistory: true);
    }

    private void ShortMatch()
    {
        literalRun = 0;
        if (shortRepeats == 2)
        {
            if (reader.Read(1) != 0)
            {
                Copy(lastDistance, lastLength);
                return;
            }
            shortRepeats = 0;
        }

        int index = ShortIndex();
        if (index == 9)
        {
            shortRepeats++;
            Copy(lastDistance, lastLength);
            return;
        }
        shortRepeats = 0;

        if (index < 9)
        {
            shortLengthMean += index;
            shortLengthMean -= shortLengthMean >> 4;
            int rank = H2.Decode(reader) & 0xFF;
            int distance = a[rank] + 1;
            if (rank > 0) (a[rank - 1], a[rank]) = (a[rank], a[rank - 1]);
            NewMatch(distance, index + 2, pushHistory: true);
            return;
        }
        if (index < 14)
        {
            int distance = history[historyIndex - (index - 9) & 3];
            int length = L1.Decode(reader) + 2;
            if (length == 257 && index == 10)
            {
                toggle = !toggle;
                return;
            }
            if (distance > 256) length++;
            if (distance >= threshold) length++;
            NewMatch(distance, length, pushHistory: true);
            return;
        }
        int farLength = L2.Decode(reader) + 5;
        int farDistance = 0x8000 + (int)reader.Read(15);
        NewMatch(farDistance, farLength, pushHistory: false);
    }

    private int ShortIndex()
    {
        (int Bits, int Length)[] codes = shortLengthMean < 37 ? ShortLow : ShortHigh;
        int toggled = shortLengthMean < 37 ? 1 : 3;
        uint bits = reader.Peek(16);
        for (int index = 0; index < codes.Length; index++)
        {
            (int code, int length) = codes[index];
            if (index == toggled && toggle)
            {
                code <<= 1;
                length++;
            }
            if (bits >> 16 - length == code)
            {
                reader.Skip(length);
                return index;
            }
        }
        throw new InvalidDataException("Invalid short match code in the RAR bit stream.");
    }

    private void NewMatch(int distance, int length, bool pushHistory)
    {
        if (pushHistory)
        {
            history[historyIndex] = distance;
            historyIndex = historyIndex + 1 & 3;
        }
        lastDistance = distance;
        lastLength = length;
        Copy(distance, length);
    }

    private void Copy(int distance, int length)
    {
        for (int i = 0; i < length && produced < output.Length; i++) Put(window[position - distance & WindowMask]);
    }

    private void Put(byte value)
    {
        if (produced >= output.Length) return;
        window[position & WindowMask] = value;
        position++;
        output[produced++] = value;
    }
}
