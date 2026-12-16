namespace Aibell.Archive.Rar.Tests;

/// <summary>
/// RAR 5 compression algorithm version 1 (written by RAR 7 for dictionaries over 4 GiB): 80 distance slots instead of 64, a fractional
/// dictionary size, and a flag that keeps the version 0 algorithm. RAR shrinks the dictionary to the data, so it writes no small
/// version 1 archive; these tests build the compressed stream bit by bit instead.
/// </summary>
[TestFixture]
public class RarVersion1Tests
{
    private const int Version1 = 1, VersionZeroAlgorithm = 0x100000, MethodNormal = 3 << 7;
    private static readonly byte[] Expected = "abcaab"u8.ToArray();

    [Test]
    public void Version1_ReadsEightyDistanceSlots()
    {
        RarArchive rar = RarArchive.Parse(Archive(Version1 | MethodNormal, distanceSlots: 80, distanceSlot: 3));

        Assert.That(rar.Extract(rar.Entries[0]), Is.EqualTo(Expected));
    }

    [Test]
    public void Version1_WithTheVersion0AlgorithmFlag_ReadsSixtyFourDistanceSlots()
    {
        RarArchive rar = RarArchive.Parse(Archive(Version1 | VersionZeroAlgorithm | MethodNormal, distanceSlots: 64, distanceSlot: 3));

        Assert.That(rar.Extract(rar.Entries[0]), Is.EqualTo(Expected));
    }

    [Test]
    public void Version0_ReadsSixtyFourDistanceSlots()
    {
        RarArchive rar = RarArchive.Parse(Archive(MethodNormal, distanceSlots: 64, distanceSlot: 3));

        Assert.That(rar.Extract(rar.Entries[0]), Is.EqualTo(Expected));
    }

    [Test]
    public void Version0_GivenEightyDistanceSlots_IsDamaged()
    {
        RarArchive rar = RarArchive.Parse(Archive(MethodNormal, distanceSlots: 80, distanceSlot: 3));

        Assert.Throws<InvalidDataException>(() => rar.Extract(rar.Entries[0]));
    }

    [Test]
    public void Version1_DistanceBeyondTheDictionary_IsDamaged()
    {
        // Slot 64 is a distance of at least 2^32 + 1, past any dictionary this reader keeps.
        RarArchive rar = RarArchive.Parse(Archive(Version1 | MethodNormal, distanceSlots: 80, distanceSlot: 64));

        Assert.Throws<InvalidDataException>(() => rar.Extract(rar.Entries[0]));
    }

    [Test]
    public void Version2_IsRefused()
    {
        RarArchive rar = RarArchive.Parse(Archive(2 | MethodNormal, distanceSlots: 80, distanceSlot: 3));

        Assert.Throws<NotSupportedException>(() => rar.Extract(rar.Entries[0]));
    }

    [TestCase(MethodNormal | 1 << 10, 0x40000L)]
    [TestCase(Version1 | MethodNormal | 1 << 10 | 16 << 15, 0x60000L)]
    [TestCase(Version1 | MethodNormal | 2 << 10 | 31 << 15, 0x80000L + 0x80000L * 31 / 32)]
    [TestCase(MethodNormal | 1 << 10 | 16 << 15, 0x40000L)]
    public void DictionarySize_AddsTheFractionForVersion1Only(int compressionInfo, long expected)
    {
        RarArchive rar = RarArchive.Parse(Archive(compressionInfo, distanceSlots: 64, distanceSlot: 3));

        Assert.That(rar.Entries[0].DictionarySize, Is.EqualTo(expected));
    }

    // --- Building the archive -------------------------------------------------------------------------------------------------

    private static byte[] Archive(int compressionInfo, int distanceSlots, int distanceSlot)
    {
        byte[] packed = Block(distanceSlots, distanceSlot);
        var output = new List<byte>();
        output.AddRange(new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01, 0x00 });
        output.AddRange(Header([.. Vint(1), .. Vint(0), .. Vint(0)]));

        var file = new List<byte>();
        file.AddRange(Vint(2));
        file.AddRange(Vint(0x02)); // data area present
        file.AddRange(Vint(packed.Length));
        file.AddRange(Vint(0x04)); // CRC present
        file.AddRange(Vint(Expected.Length));
        file.AddRange(Vint(0));
        file.AddRange(BitConverter.GetBytes(RarCrc32.Compute(Expected)));
        file.AddRange(Vint(compressionInfo));
        file.AddRange(Vint(1)); // Unix
        file.AddRange(Vint(1));
        file.Add((byte)'a');
        output.AddRange(Header([.. file]));
        output.AddRange(packed);

        output.AddRange(Header([.. Vint(5), .. Vint(0), .. Vint(0)]));
        return [.. output];
    }

    private static byte[] Header(byte[] body)
    {
        byte[] sized = [.. Vint(body.Length), .. body];
        return [.. BitConverter.GetBytes(RarCrc32.Compute(sized)), .. sized];
    }

    private static byte[] Vint(long value)
    {
        var bytes = new List<byte>();
        do
        {
            byte b = (byte)(value & 0x7F);
            value >>= 7;
            bytes.Add(value != 0 ? (byte)(b | 0x80) : b);
        }
        while (value != 0);
        return [.. bytes];
    }

    /// <summary>One block with code tables: literals a, b, c, a, then a match of length 2 coded with <paramref name="distanceSlot"/>.</summary>
    private static byte[] Block(int distanceSlots, int distanceSlot)
    {
        const int MainSize = 306, LowDistanceSize = 16, RepeatSize = 44;
        var table = new byte[MainSize + distanceSlots + LowDistanceSize + RepeatSize];
        foreach (int symbol in new[] { 'a', 'b', 'c', 262 }) table[symbol] = 2;
        table[MainSize + distanceSlot] = 1;
        table[MainSize + distanceSlots] = 1; // low distance 0
        int[] mainCodes = CanonicalCodes(table.AsSpan(0, MainSize));

        // The code-length code: every length symbol 0-15 and the zero runs 18 and 19, all five bits long.
        var bitLengths = new byte[20];
        for (int i = 0; i < 16; i++) bitLengths[i] = 5;
        bitLengths[18] = bitLengths[19] = 5;
        int[] bitLengthCodes = CanonicalCodes(bitLengths);

        var bits = new BitWriter();
        foreach (byte length in bitLengths) bits.Write(length, 4);
        // Zero runs are used in the main table only. The rest is coded entry by entry, so a reader that expects another table size
        // loses step with the stream instead of having a zero run clipped to fit.
        for (int i = 0; i < table.Length;)
        {
            int run = 0;
            while (i + run < MainSize && table[i + run] == 0 && run < 138) run++;
            if (run >= 11)
            {
                bits.Write(bitLengthCodes[19], 5);
                bits.Write(run - 11, 7);
                i += run;
            }
            else if (run >= 3)
            {
                bits.Write(bitLengthCodes[18], 5);
                bits.Write(run - 3, 3);
                i += run;
            }
            else
            {
                bits.Write(bitLengthCodes[table[i]], 5);
                i++;
            }
        }

        foreach (char c in "abca") bits.Write(mainCodes[c], 2);
        bits.Write(mainCodes[262], 2); // length slot 0: length 2
        bits.Write(0, 1); // the only distance code
        int extra = distanceSlot < 4 ? 0 : distanceSlot / 2 - 1;
        if (extra >= 4)
        {
            // Zeros for the high extra bits, then the low distance (0).
            for (int left = extra - 4; left > 0; left -= Math.Min(left, 16)) bits.Write(0, Math.Min(left, 16));
            bits.Write(0, 1);
        }
        else bits.Write(0, extra);

        byte[] payload = bits.ToArray(out int validBitsInLastByte);
        int flags = 0x80 | 0x40 | validBitsInLastByte - 1 | (payload.Length > 255 ? 1 : 0) << 3;
        byte[] size = payload.Length > 255 ? [(byte)payload.Length, (byte)(payload.Length >> 8)] : [(byte)payload.Length];
        int checksum = 0x5A ^ flags;
        foreach (byte b in size) checksum ^= b;
        return [(byte)flags, (byte)checksum, .. size, .. payload];
    }

    private static int[] CanonicalCodes(ReadOnlySpan<byte> lengths)
    {
        var codes = new int[lengths.Length];
        int code = 0;
        for (int length = 1; length <= 15; length++)
        {
            for (int symbol = 0; symbol < lengths.Length; symbol++)
            {
                if (lengths[symbol] == length) codes[symbol] = code++;
            }
            code <<= 1;
        }
        return codes;
    }

    private sealed class BitWriter
    {
        private readonly List<byte> bytes = [];
        private int bitCount;

        public void Write(int value, int count)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                if (bitCount % 8 == 0) bytes.Add(0);
                if ((value >> i & 1) != 0) bytes[^1] |= (byte)(0x80 >> bitCount % 8);
                bitCount++;
            }
        }

        public byte[] ToArray(out int validBitsInLastByte)
        {
            validBitsInLastByte = bitCount % 8 == 0 ? 8 : bitCount % 8;
            return [.. bytes];
        }
    }
}
