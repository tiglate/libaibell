using System.Globalization;

namespace Aibell.Audio.Wav.Tests;

/// <summary>
/// The G.726 decoder against the digital test sequences of G.726 Appendix II (ITU-T, "G.726 Appendix II" software, not committed here): all
/// four rates, from reset and after the homing sequence, including the cross-vectors. Set AIBELL_G726_VECTORS to the folder that holds the
/// DISK1 (μ-law) and DISK2 (A-law) folders. The sequences give the decoder's log PCM output SD, so the tests finish each step with the
/// Recommendation's COMPRESS and SYNC blocks (§ 4.2.8), which the library leaves out.
/// </summary>
public class G726VectorTests
{
    private static string VectorFolder()
    {
        string? folder = Environment.GetEnvironmentVariable("AIBELL_G726_VECTORS");
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) Assert.Ignore("Set AIBELL_G726_VECTORS to the G.726 Appendix II test sequences.");
        return folder!;
    }

    // Every test sequence file: two-digit hex values, 32 to a line, the last line often shorter, and the checksum (the sum of the values
    // modulo 255) as the last two digits of the file.
    private static byte[] ReadSequence(string path)
    {
        string digits = string.Concat(File.ReadLines(path).Select(line => line.Trim().TrimEnd('\x1A')));
        Assert.That(digits.Length % 2, Is.Zero, path);
        byte[] all = Convert.FromHexString(digits);
        byte[] values = all[..^1];
        Assert.That(values.Sum(v => v) % 255, Is.EqualTo(all[^1]), $"checksum of {path}");
        return values;
    }

    // Every sequence of the two disks: each rate; the ADPCM input of the normal (N) and overload (V) PCM, or the i-input (I) words; decoded
    // from reset or after the homing sequence; with the output in the input's own law or, for N and V, in the other law (the cross-vectors).
    private static IEnumerable<TestCaseData> Sequences()
    {
        foreach (bool homing in new[] { false, true })
            foreach (bool aLaw in new[] { false, true })
                foreach (int bits in new[] { 2, 3, 4, 5 })
                    foreach (string kind in new[] { "N", "V", "I" })
                        foreach (bool cross in new[] { false, true })
                        {
                            if (cross && kind == "I") continue;
                            yield return new TestCaseData(bits, aLaw, kind, homing, cross);
                        }
    }

    [TestCaseSource(nameof(Sequences))]
    public void Decoder_MatchesTheTestSequence(int bits, bool aLaw, string kind, bool homing, bool cross)
    {
        string root = VectorFolder();
        string rate = (bits * 8).ToString(CultureInfo.InvariantCulture);
        string disk = Path.Combine(root, aLaw ? "DISK2" : "DISK1");
        string set = Path.Combine(disk, homing ? "HOMING" : "RESET", rate);
        char prefix = homing ? 'H' : 'R';
        char law = aLaw ? 'A' : 'M';
        char outputSuffix = !cross ? law : aLaw ? 'X' : 'C';
        string input = kind == "I" ? Path.Combine(disk, "INPUT", "I" + rate) : Path.Combine(set, $"{prefix}{kind}{rate}F{law}.I");
        string output = Path.Combine(set, $"{prefix}{kind}{rate}F{outputSuffix}.O");
        bool outputALaw = aLaw != cross;
        byte[] codes = ReadSequence(input);
        byte[] expected = ReadSequence(output);
        Assert.That(codes, Has.Length.EqualTo(expected.Length));

        // The homing sequence belongs to the output's law: the cross-vectors start from the other disk's.
        G726 decoder = new(bits);
        if (homing)
        {
            string homingDisk = Path.Combine(root, outputALaw ? "DISK2" : "DISK1");
            foreach (byte code in ReadSequence(Path.Combine(homingDisk, "HOMING", rate, $"I_INI_{rate}.{(outputALaw ? 'A' : 'M')}"))) decoder.Decode(code);
        }

        for (int k = 0; k < codes.Length; k++)
        {
            int sr = decoder.Decode(codes[k]);
            int sp = LogPcm.Compress(sr & 65535, outputALaw);
            int sd = LogPcm.Sync(codes[k], bits, sp, decoder.SignalEstimate, decoder.ScaleFactor, outputALaw);
            if (sd != expected[k]) Assert.Fail($"Sample {k}: SD {sd:X2} instead of {expected[k]:X2} (SP {sp:X2})");
        }
    }
}

/// <summary>The log PCM blocks of G.726 § 4.2.8 and the parts of § 4.2.1 and § 4.2.2 they use, for the Appendix II sequences.</summary>
internal static class LogPcm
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

    // QUAN: Tables 7 to 10 (and Tables 16 to 19 of SYNC, which repeat them): the code for DLNX and DSX.
    private static int Quantize(int dln, int ds, int bits)
    {
        int m;
        switch (bits)
        {
            case 2:
                // The even-level quantizer of 16 kbit/s has no zero code: DLN 261-2047 is the outer level, the rest the inner one.
                bool outer = dln >= 261 && dln < 2048;
                return ds == 0 ? (outer ? 1 : 0) : (outer ? 2 : 3);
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
