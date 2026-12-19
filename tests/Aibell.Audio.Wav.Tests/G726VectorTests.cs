using System.Globalization;

namespace Aibell.Audio.Wav.Tests;

/// <summary>
/// The G.726 decoder against the digital test sequences of G.726 Appendix II (ITU-T, "G.726 Appendix II" software, not committed here). Set
/// AIBELL_G726_VECTORS to the folder that holds the DISK1 (μ-law) and DISK2 (A-law) folders. The sequences give the decoder's log PCM output
/// SD, so the tests finish each step with the Recommendation's COMPRESS and SYNC blocks (§ 4.2.8), which the library leaves out.
/// </summary>
public class G726VectorTests
{
    private static string VectorFolder()
    {
        string? folder = Environment.GetEnvironmentVariable("AIBELL_G726_VECTORS");
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) Assert.Ignore("Set AIBELL_G726_VECTORS to the G.726 Appendix II test sequences.");
        return folder!;
    }

    // Every test sequence file: lines of 32 two-digit hex values, then a line with the checksum.
    private static byte[] ReadSequence(string path)
    {
        List<byte> values = [];
        foreach (string raw in File.ReadLines(path))
        {
            string line = raw.Trim().TrimEnd('\x1A');
            if (line.Length != 64) continue;
            for (int i = 0; i < 64; i += 2) values.Add(byte.Parse(line.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        }
        return [.. values];
    }

    // The reset sequences: the ADPCM input of the normal (N) and overload (V) PCM, and the i-input (I) words, each with the decoder output.
    [TestCase(3, false, "N"), TestCase(3, false, "V"), TestCase(3, false, "I")]
    [TestCase(4, false, "N"), TestCase(4, false, "V"), TestCase(4, false, "I")]
    [TestCase(5, false, "N"), TestCase(5, false, "V"), TestCase(5, false, "I")]
    [TestCase(3, true, "N"), TestCase(3, true, "V"), TestCase(3, true, "I")]
    [TestCase(4, true, "N"), TestCase(4, true, "V"), TestCase(4, true, "I")]
    [TestCase(5, true, "N"), TestCase(5, true, "V"), TestCase(5, true, "I")]
    public void Decoder_MatchesTheResetSequence(int bits, bool aLaw, string kind)
    {
        string root = VectorFolder();
        int rate = bits * 8;
        char law = aLaw ? 'A' : 'M';
        string folder = Path.Combine(root, aLaw ? "DISK2" : "DISK1");
        string input = kind == "I"
            ? Path.Combine(folder, "INPUT", $"I{rate}")
            : Path.Combine(folder, "RESET", rate.ToString(CultureInfo.InvariantCulture), $"R{kind}{rate}F{law}.I");
        string output = Path.Combine(folder, "RESET", rate.ToString(CultureInfo.InvariantCulture), $"R{kind}{rate}F{law}.O");
        byte[] codes = ReadSequence(input);
        byte[] expected = ReadSequence(output);
        Assert.That(codes, Has.Length.EqualTo(expected.Length));

        G726 decoder = new(bits);
        for (int k = 0; k < codes.Length; k++)
        {
            int sr = decoder.Decode(codes[k]);
            int sp = G711.Compress(sr & 65535, aLaw);
            int sd = G711.Sync(codes[k], bits, sp, decoder.SignalEstimate, decoder.ScaleFactor, aLaw);
            if (sd != expected[k]) Assert.Fail($"Sample {k}: SD {sd:X2} instead of {expected[k]:X2} (SP {sp:X2})");
        }
    }
}

/// <summary>The log PCM blocks of G.726 § 4.2.8 and the parts of § 4.2.1 and § 4.2.2 they use, for the Appendix II sequences.</summary>
internal static class G711
{
    // COMPRESS: SR (16-bit two's complement) to an A-law (after even bit inversion) or μ-law code by the decision values of G.711.
    public static int Compress(int sr, bool aLaw)
    {
        int sign = sr >> 15;
        int im = sign == 0 ? sr : (65536 - sr) & 32767;
        if (!aLaw)
        {
            int biased = Math.Min(im, 8158) + 33;
            int exp = 0;
            while (biased >= 64 << exp) exp++;
            int mant = (biased >> (exp + 1)) & 15;
            return ~((sign == 0 ? 0 : 0x80) | (exp << 4) | mant) & 0xFF;
        }
        // A negative IMAG on a decision value belongs to the interval below it (Table 15/G.726: IMAG 1 and 2 give the same code).
        int imag = Math.Min(sign == 0 ? im >> 1 : Math.Max(((im + 1) >> 1) - 1, 0), 4095);
        int seg = imag < 32 ? 0 : 31 - System.Numerics.BitOperations.LeadingZeroCount((uint)imag) - 4;
        int mantissa = seg == 0 ? imag >> 1 : (imag >> seg) & 15;
        return ((sign == 0 ? 0x80 : 0) | (seg << 4) | mantissa) ^ 0x55;
    }

    // EXPAND: a code to SLX, 14-bit two's complement on the 14-bit scale (A-law magnitudes doubled).
    public static int Expand(int code, bool aLaw)
    {
        int sign, magnitude;
        if (!aLaw)
        {
            int c = ~code & 0xFF;
            sign = c >> 7;
            int exp = (c >> 4) & 7;
            magnitude = (((c & 15) * 2 + 33) << exp) - 33;
        }
        else
        {
            int x = code ^ 0x55;
            sign = (x & 0x80) == 0 ? 1 : 0;
            int seg = (x >> 4) & 7;
            int mant = x & 15;
            magnitude = (seg == 0 ? (mant << 1) + 1 : ((mant << 1) + 33) << (seg - 1)) << 1;
        }
        return sign == 0 ? magnitude : (16384 - magnitude) & 16383;
    }

    // SYNC: re-quantize SP and move it one PCM level toward the received code when the two disagree.
    public static int Sync(int code, int bits, int sp, int se, int y, bool aLaw)
    {
        // SUBTA, LOG and SUBTB on the expanded output.
        int slx = Expand(sp, aLaw);
        int sli = slx >> 13 == 0 ? slx : 49152 + slx;
        int sei = se >> 14 == 0 ? se : 32768 + se;
        int dx = (sli + 65536 - sei) & 65535;
        int dsx = dx >> 15;
        int dqm = dsx == 0 ? dx : (65536 - dx) & 32767;
        int exp = 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)dqm) - 1;
        if (exp < 0) exp = 0;
        int dlx = (exp << 7) + (((dqm << 7) >> exp) & 127);
        int dlnx = (dlx + 4096 - (y >> 2)) & 4095;

        int id = Order(Quantize(dlnx, dsx, bits), bits);
        int im = Order(code & ((1 << bits) - 1), bits);
        if (id < im) return Step(sp, aLaw, up: true);
        if (id > im) return Step(sp, aLaw, up: false);
        return sp;
    }

    // IM and ID of SYNC: negative codes first (I & mask), positive ones after (I + half), so the order follows the decision intervals.
    private static int Order(int i, int bits)
    {
        int half = 1 << (bits - 1);
        return (i & half) != 0 ? i & (half - 1) : i + half;
    }

    // QUAN: Tables 7, 8 and 9 (and Table 16 for 40 kbit/s): the code for DLNX and DSX.
    private static int Quantize(int dln, int ds, int bits)
    {
        int m;
        switch (bits)
        {
            case 3:
                m = dln >= 2048 ? 0 : Count(dln, [8, 218, 331]);
                break;
            case 4:
                m = dln >= 3972 ? 1 : dln >= 2048 ? 0 : 1 + Count(dln, [80, 178, 246, 300, 349, 400]);
                break;
            default:
                m = dln >= 4080 ? 2 : dln >= 3974 ? 1 : dln >= 2048 ? 0 : 2 + Count(dln, [68, 139, 198, 250, 298, 339, 378, 413, 445, 475, 502, 528, 553]);
                break;
        }
        int full = (1 << bits) - 1;
        return ds == 0 && m > 0 ? m : full - m;
    }

    private static int Count(int value, int[] thresholds)
    {
        int n = 0;
        foreach (int t in thresholds) if (value >= t) n++;
        return n;
    }

    // SP+ and SP−: the code of the next more positive or more negative output level, staying at the ends.
    private static int Step(int sp, bool aLaw, bool up)
    {
        if (!aLaw)
        {
            bool positive = (sp & 0x80) != 0;
            if (up) return positive ? (sp == 0x80 ? sp : sp - 1) : (sp == 0x7F ? 0xFE : sp + 1);
            return positive ? (sp == 0xFF ? 0x7E : sp + 1) : (sp == 0x00 ? sp : sp - 1);
        }
        int x = sp ^ 0x55;
        bool pos = (x & 0x80) != 0;
        int next = up ? (pos ? (x == 0xFF ? x : x + 1) : (x == 0x00 ? 0x80 : x - 1))
                      : (pos ? (x == 0x80 ? 0x00 : x - 1) : (x == 0x7F ? x : x + 1));
        return next ^ 0x55;
    }
}
