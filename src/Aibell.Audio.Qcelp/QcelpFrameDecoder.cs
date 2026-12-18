namespace Aibell.Audio.Qcelp;

/// <summary>The packet types of QCELP 13K (3GPP2 C.S0020-0 / TIA/EIA/IS-733 section 2.3.2.2), numbered as the rate octet of RFC 2658 and RFC 3625.</summary>
public enum QcelpRate
{
    /// <summary>A blank packet: no data, the decoder repeats the previous frame's parameters (section 2.4.8.7.2).</summary>
    Blank = 0,

    /// <summary>Rate 1/8: 20 bits, background noise.</summary>
    Eighth = 1,

    /// <summary>Rate 1/4: 54 bits.</summary>
    Quarter = 2,

    /// <summary>Rate 1/2: 124 bits.</summary>
    Half = 3,

    /// <summary>Rate 1: 266 bits.</summary>
    Full = 4,

    /// <summary>Insufficient frame quality: the frame was lost (section 2.4.8.7.1).</summary>
    Erasure = 14,
}

/// <summary>
/// The receiving speech decoder of QCELP 13K, Qualcomm PureVoice (3GPP2 C.S0020-0, TIA/EIA/IS-733 "High Rate Speech Service Option 17",
/// section 2.4): each 20 ms frame of 160 samples at 8 kHz is rebuilt from its packet. Every rate, blank and erasure packets are decoded, with the
/// pitch pre-filter and the adaptive postfilter of the receiving codec (sections 2.4.8.3 and 2.4.8.6), and a packet the standard declares
/// bad (reserved bits set, an all-ones Rate 1/8 packet, an invalid fractional lag, or LSP and gain codes outside the bounds of section 2.4.8.7.3)
/// is decoded as an erasure. Decoding allocates nothing.
/// </summary>
/// <remarks>
/// <para>The standard works on 14-bit samples (section 2.4.2.1.1); the output is scaled by 2^-13 to the range −1 to +1 and clipped there.</para>
/// <para>
/// The decoder follows the equations as printed. Its output is close to FFmpeg's <c>qcelp</c> decoder but not identical, because FFmpeg
/// departs from them in four places: its anti-tilt filter is 1 − 0.3z^-1 rather than the 1/(1 + 0.3z^-1) of Equation 2.4.8.6-2; it smooths
/// the postfilter's gain every sample rather than once per 40-sample subframe (Equation 2.4.8.6-7); its postfilter uses the frame's final LPC
/// coefficients rather than the interpolated ones of section 2.4.8.4; and it does not round the Rate 1/4 and Rate 1/8 excitation to integers
/// (sections 2.4.8.1.2 and 2.4.8.1.3). FFmpeg also does not clip its output.
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp">
/// QcelpFrameDecoder decoder = new();
/// float[] speech = new float[QcelpFrameDecoder.FrameSamples];
/// // packet: one RFC 2658 frame, the rate octet followed by the frame's bytes.
/// decoder.Decode((QcelpRate)packet[0], packet.AsSpan(1), speech);
/// </code>
/// </example>
public sealed class QcelpFrameDecoder
{
    /// <summary>Samples in a frame: 20 ms at 8 kHz.</summary>
    public const int FrameSamples = 160;

    private const int Order = 10;
    private const int Subframe = 40;
    // The longest pitch lag reaches back 143 samples (PLAG 127 + 16); the fractional filter of a lag up to 139.5 reaches 143 too.
    private const int History = 144;
    private const double Bandwidth = 0.9883;
    private const double LspPredictor = 0.90625;
    private const double MinimumLspSpacing = 0.02;
    private const double OutputScale = 1.0 / 8192;

    // Equation 2.4.5.2-3 at i + 0.5 for i = -4 to 3: the taps of the fractional pitch interpolation.
    private static readonly double[] Interpolation = BuildInterpolation();

    private readonly int[] codes = new int[QcelpCodes.Count];
    private readonly double[] lspQuantized = new double[Order + 2];
    private readonly double[] lspFiltered = new double[Order];
    private readonly double[] lspPrevious = new double[Order];
    private readonly double[] lspState = new double[Order];
    private readonly double[] lspInterpolated = new double[Order];
    private readonly double[] lpc = new double[4 * Order];
    private readonly double[] polynomialP = new double[Order + 2];
    private readonly double[] polynomialQ = new double[Order + 2];
    private readonly double[] gainHistory = new double[3];
    private readonly double[] quarterGains = new double[5];
    private readonly double[] excitation = new double[FrameSamples];
    private readonly double[] pitchLag = new double[4];
    private readonly double[] pitchGain = new double[4];
    private readonly double[] pitch = new double[History + FrameSamples];
    private readonly double[] prefilter = new double[History + FrameSamples];
    private readonly double[] noise = new double[20 + FrameSamples];
    private readonly double[] formant = new double[Order + FrameSamples];
    private readonly double[] postPole = new double[Order + FrameSamples];
    private readonly double[] speech = new double[FrameSamples];

    private int eighthRun;
    private double lastGain;
    private double lastLag;
    private double lastPitchGain;
    private bool lastHadPitch;
    private int erasures;
    private double tilt;
    private double scale;
    private ushort erasureSeed;

    /// <summary>A decoder in the initial state of section 2.4.9.</summary>
    public QcelpFrameDecoder() => Reset();

    /// <summary>The bytes after the rate octet of a packet of <paramref name="rate"/> (RFC 2658 section 3.2), or -1 for a rate octet with no packet.</summary>
    /// <param name="rate">The rate octet.</param>
    /// <returns>34, 16, 7, 3 or 0 bytes; 7 for the reserved octet 5, which RFC 2658 sizes but which decodes as an erasure; -1 otherwise.</returns>
    public static int FrameBytes(int rate) => rate switch
    {
        4 => 34,
        3 => 16,
        2 => 7,
        1 => 3,
        0 or 14 => 0,
        5 => 7,
        _ => -1,
    };

    /// <summary>Returns the decoder to the initial state of section 2.4.9.</summary>
    public void Reset()
    {
        for (int i = 0; i < Order; i++)
        {
            lspFiltered[i] = (i + 1) / (Order + 1.0);
            lspState[i] = 0;
        }
        Array.Clear(gainHistory);
        Array.Clear(pitch);
        Array.Clear(prefilter);
        Array.Clear(noise);
        Array.Clear(formant);
        Array.Clear(postPole);
        eighthRun = 0;
        lastGain = 0;
        lastLag = 0;
        lastPitchGain = 0;
        lastHadPitch = false;
        erasures = 0;
        tilt = 0;
        scale = 1;
        erasureSeed = 0;
    }

    /// <summary>
    /// Decodes one frame into <paramref name="output"/>. A packet shorter than its rate needs, or a rate the standard does not define, is decoded as
    /// an erasure.
    /// </summary>
    /// <param name="rate">The packet type (the rate octet).</param>
    /// <param name="frame">The packet's bytes after the rate octet: 34, 16, 7 or 3 for Rate 1 to 1/8, none for blank and erasure packets.</param>
    /// <param name="output">Room for <see cref="FrameSamples"/> samples.</param>
    /// <exception cref="ArgumentException"><paramref name="output"/> is shorter than <see cref="FrameSamples"/>.</exception>
    public void Decode(QcelpRate rate, ReadOnlySpan<byte> frame, Span<float> output)
    {
        if (output.Length < FrameSamples) throw new ArgumentException("The output holds less than a frame.", nameof(output));
        int bytes = FrameBytes((int)rate);
        bool valid = rate is QcelpRate.Blank or QcelpRate.Eighth or QcelpRate.Quarter or QcelpRate.Half or QcelpRate.Full && frame.Length >= bytes;
        if (!valid) rate = QcelpRate.Erasure;
        else if (rate != QcelpRate.Blank && !Unpack(rate, frame[..bytes])) rate = QcelpRate.Erasure;
        int subframes;
        switch (rate)
        {
            case QcelpRate.Full:
            case QcelpRate.Half:
                if (!DecodeLspVectors(rate))
                {
                    rate = QcelpRate.Erasure;
                    goto case QcelpRate.Erasure;
                }
                DecodePitch();
                DecodeCodebook(rate);
                subframes = 4;
                break;
            case QcelpRate.Quarter:
                if (!DecodeLspVectors(rate) || !QuarterGainsValid())
                {
                    rate = QcelpRate.Erasure;
                    goto case QcelpRate.Erasure;
                }
                SetNoPitch();
                DecodeQuarterExcitation(frame);
                subframes = 4;
                break;
            case QcelpRate.Eighth:
                DecodeEighthLsp();
                SetNoPitch();
                DecodeEighthExcitation(frame);
                subframes = 1;
                break;
            case QcelpRate.Blank:
                DecodeBlank();
                subframes = 1;
                break;
            case QcelpRate.Erasure:
            default:
                DecodeErasure();
                subframes = 1;
                break;
        }
        if (rate != QcelpRate.Erasure) erasures = 0;
        Synthesize(rate, subframes);
        for (int n = 0; n < FrameSamples; n++) output[n] = (float)Math.Clamp(speech[n] * OutputScale, -1.0, 1.0);
    }

    // Reads the transmission codes from the packet (Tables 2.4.7.1-1 to 2.4.7.4-1); false when the standard declares the packet an erasure:
    // reserved bits set (section 2.4.7), an all-ones Rate 1/8 packet, or a fractional lag of 140.5 or more (section 2.4.5.1.3).
    private bool Unpack(QcelpRate rate, ReadOnlySpan<byte> frame)
    {
        ReadOnlySpan<ushort> packing = rate switch
        {
            QcelpRate.Full => QcelpTables.Rate1Packing,
            QcelpRate.Half => QcelpTables.Rate2Packing,
            QcelpRate.Quarter => QcelpTables.Rate4Packing,
            _ => QcelpTables.Rate8Packing,
        };
        Array.Clear(codes);
        for (int k = 0; k < packing.Length; k++)
        {
            int bit = frame[k >> 3] >> (7 - (k & 7)) & 1;
            codes[packing[k] >> 3] |= bit << (packing[k] & 7);
        }
        if (codes[QcelpCodes.Reserved] != 0) return false;
        if (rate == QcelpRate.Eighth && (frame[0] << 8 | frame[1]) == 0xFFFF) return false;
        if (rate is QcelpRate.Full or QcelpRate.Half)
        {
            for (int i = 0; i < 4; i++)
            {
                if (codes[QcelpCodes.Pfrac + i] != 0 && codes[QcelpCodes.Plag + i] + 16 >= 140) return false;
            }
        }
        return true;
    }

    // Section 2.4.3.3.1 for Rate 1, 1/2 and 1/4: the five differential vectors; then the bounds of section 2.4.8.7.3. False for a bad packet,
    // which leaves the LSP state as it was.
    private bool DecodeLspVectors(QcelpRate rate)
    {
        double previous = 0;
        for (int v = 0; v < 5; v++)
        {
            ReadOnlySpan<short> table = v switch
            {
                0 => QcelpTables.LspVq1,
                1 => QcelpTables.LspVq2,
                2 => QcelpTables.LspVq3,
                3 => QcelpTables.LspVq4,
                _ => QcelpTables.LspVq5,
            };
            int index = codes[QcelpCodes.Lspv + v];
            previous += table[2 * index] / 16384.0;
            lspQuantized[2 * v + 1] = previous;
            previous += table[2 * index + 1] / 16384.0;
            lspQuantized[2 * v + 2] = previous;
        }
        // wq(1) to wq(10) are lspQuantized[1..10].
        if (rate is QcelpRate.Full or QcelpRate.Half)
        {
            if (lspQuantized[10] <= 0.66 || lspQuantized[10] >= 0.985) return false;
            for (int n = 5; n < 11; n++)
            {
                if (Math.Abs(lspQuantized[n] - lspQuantized[n - 4]) < 0.0931) return false;
            }
        }
        else
        {
            if (lspQuantized[10] <= 0.70 || lspQuantized[10] >= 0.97) return false;
            for (int n = 4; n < 11; n++)
            {
                if (Math.Abs(lspQuantized[n] - lspQuantized[n - 3]) < 0.08) return false;
            }
        }
        // Section 2.4.3.2.6.2: the state of the LSP predictor follows the decoded frequencies, without the bias the predictor's loop adds back
        // (Figure 2.4.3.3.1-1).
        for (int i = 0; i < Order; i++) lspState[i] = lspQuantized[i + 1] - Bias(i);
        eighthRun = 0;
        UpdateFilteredLsp(0);
        return true;
    }

    // Rate 1/8 (Figure 2.4.3.3.1-1, Equation 2.4.3.3.1-1): one bit per frequency steps it ±0.02 around the predicted value, then the ordering
    // and spacing of section 2.4.3.3.2 are enforced.
    private void DecodeEighthLsp()
    {
        for (int i = 0; i < Order; i++)
        {
            lspState[i] = (codes[QcelpCodes.Lsp + i] != 0 ? 0.02 : -0.02) + LspPredictor * lspState[i];
            lspQuantized[i + 1] = lspState[i] + Bias(i);
        }
        EnforceSpacing();
        eighthRun++;
        UpdateFilteredLsp(eighthRun < 10 ? 0.125 : 0.9);
    }

    private void EnforceSpacing()
    {
        lspQuantized[0] = 0;
        int i = 0;
        for (; i < Order; i++)
        {
            if (lspQuantized[i + 1] - lspQuantized[i] < MinimumLspSpacing) lspQuantized[i + 1] = lspQuantized[i] + MinimumLspSpacing;
        }
        lspQuantized[Order + 1] = 1.0;
        for (; i > 0; i--)
        {
            if (lspQuantized[i + 1] - lspQuantized[i] < MinimumLspSpacing) lspQuantized[i] = lspQuantized[i + 1] - MinimumLspSpacing;
        }
    }

    // Equation 2.4.3.3.3-1: the low-pass filtered frequencies, keeping the previous frame's for the interpolation.
    private void UpdateFilteredLsp(double smoothing)
    {
        for (int i = 0; i < Order; i++)
        {
            lspPrevious[i] = lspFiltered[i];
            lspFiltered[i] = smoothing * lspFiltered[i] + (1 - smoothing) * lspQuantized[i + 1];
        }
    }

    private static double Bias(int i) => (i + 1) / (Order + 1.0);

    // Section 2.4.5.2: the pitch gain and lag of the four pitch subframes.
    private void DecodePitch()
    {
        for (int i = 0; i < 4; i++)
        {
            int lag = codes[QcelpCodes.Plag + i];
            pitchGain[i] = lag == 0 ? 0 : (codes[QcelpCodes.Pgain + i] + 1) / 4.0;
            pitchLag[i] = lag == 0 ? 0 : lag + 16 + 0.5 * codes[QcelpCodes.Pfrac + i];
        }
        lastLag = pitchLag[3];
        lastPitchGain = pitchGain[3];
        lastHadPitch = true;
    }

    private void SetNoPitch()
    {
        Array.Clear(pitchGain);
        Array.Clear(pitchLag);
        lastPitchGain = 0;
        lastHadPitch = false;
    }

    // Sections 2.4.6.2.1 and 2.4.8.1.1: Rate 1 has 16 codebook subframes of 10 samples, every fourth with its gain coded differentially
    // (Equations 2.4.6.1.4-4 and -5, Tables 2.4.6.1.4-2 and -4); Rate 1/2 has 4 of 40.
    private void DecodeCodebook(QcelpRate rate)
    {
        bool full = rate == QcelpRate.Full;
        int count = full ? 16 : 4, length = FrameSamples / count;
        ReadOnlySpan<short> codebook = full ? QcelpTables.Rate1Codebook : QcelpTables.Rate2Codebook;
        for (int s = 0; s < count; s++)
        {
            int log;
            if (full && s % 4 == 3)
            {
                int predicted = (int)Math.Floor((gainHistory[0] + gainHistory[1] + gainHistory[2]) / 3);
                log = 4 * codes[QcelpCodes.Cbgain + s] - 6 + Math.Clamp(predicted, 6, 38);
            }
            else
            {
                log = 4 * codes[QcelpCodes.Cbgain + s];
            }
            log = Math.Clamp(log, 0, 60);
            PushGain(log);
            double gain = QcelpTables.LinearGain[log] / 8.0;
            int index = codes[QcelpCodes.Cbindex + s];
            if (codes[QcelpCodes.Cbsign + s] != 0)
            {
                gain = -gain;
                index = (index - 89) & 127;
            }
            for (int n = 0; n < length; n++) excitation[s * length + n] = gain * codebook[(n - index) & 127] / 8192.0;
            lastGain = Math.Abs(gain);
        }
    }

    // The log gain history the codebook gain predictor reads (x(n - 1), x(n - 2), x(n - 3)), most recent first.
    private void PushGain(double log)
    {
        gainHistory[2] = gainHistory[1];
        gainHistory[1] = gainHistory[0];
        gainHistory[0] = log;
    }

    // Section 2.4.8.7.3: the five Rate 1/4 gains, in dB, must not jump.
    private bool QuarterGainsValid()
    {
        for (int i = 0; i < 4; i++)
        {
            if (Math.Abs(4 * (codes[QcelpCodes.Cbgain + i + 1] - codes[QcelpCodes.Cbgain + i])) > 40) return false;
        }
        for (int i = 0; i < 3; i++)
        {
            int second = codes[QcelpCodes.Cbgain + i + 2] - 2 * codes[QcelpCodes.Cbgain + i + 1] + codes[QcelpCodes.Cbgain + i];
            if (Math.Abs(4 * second) > 48) return false;
        }
        return true;
    }

    // Sections 2.4.6.2.2 and 2.4.8.1.2: band-passed pseudorandom noise seeded from 16 bits of the packet (Table 2.4.6.1.5-1), its gain
    // interpolated over 20-sample segments (Equation 2.4.6.2.2-1).
    private void DecodeQuarterExcitation(ReadOnlySpan<byte> frame)
    {
        for (int i = 0; i < 5; i++)
        {
            int log = 4 * codes[QcelpCodes.Cbgain + i];
            PushGain(log);
            quarterGains[i] = QcelpTables.LinearGain[log] / 8.0;
        }
        int seed = 0;
        foreach (byte bit in QcelpTables.Rate4Seed)
        {
            int k = 53 - bit;
            seed = seed << 1 | frame[k >> 3] >> (7 - (k & 7)) & 1;
        }
        Noise(seed, noise.AsSpan(20));
        ReadOnlySpan<double> h = QcelpTables.BandPass;
        for (int n = 0; n < FrameSamples; n++)
        {
            double sum = 0;
            for (int k = 0; k < h.Length; k++) sum += h[k] * noise[20 + n - k];
            double gain = (n / 20) switch
            {
                0 => quarterGains[0],
                1 => 0.6 * quarterGains[0] + 0.4 * quarterGains[1],
                2 => quarterGains[1],
                3 => 0.2 * quarterGains[1] + 0.8 * quarterGains[2],
                4 => 0.8 * quarterGains[2] + 0.2 * quarterGains[3],
                5 => quarterGains[3],
                6 => 0.4 * quarterGains[3] + 0.6 * quarterGains[4],
                _ => quarterGains[4],
            };
            excitation[n] = Math.Round(gain * sum, MidpointRounding.AwayFromZero);
        }
        // The filter's state is the noise of the last Rate 1/4 frame.
        noise.AsSpan(FrameSamples, 20).CopyTo(noise);
        lastGain = quarterGains[4];
    }

    // Sections 2.4.6.2.3 and 2.4.8.1.3: unfiltered pseudorandom noise seeded from the packet's first 16 bits, its gain predicted from the
    // last two log gains (Equations 2.4.6.1.6-2 and -3, Table 2.4.6.1.6-2), smoothed (Equation 2.4.6.2.3-1) and interpolated over 20-sample
    // segments from the previous codebook subframe's gain (Equation 2.4.6.2.3-2).
    private void DecodeEighthExcitation(ReadOnlySpan<byte> frame)
    {
        // "Rounding to the closest integer" of Equation 2.4.6.1.6-2 leaves halves open; they round down.
        int predicted = (int)Math.Floor((gainHistory[0] + gainHistory[1]) / 2);
        predicted = predicted <= 4 ? 4 : predicted >= 59 ? 58 : predicted - 1;
        int log = Math.Clamp(2 * (codes[QcelpCodes.Cbgain] & 3) - 4 + predicted, 0, 60);
        PushGain(log);
        double previous = lastGain;
        double current = 0.5 * previous + 0.5 * QcelpTables.LinearGain[log] / 8.0;
        Noise(frame[0] << 8 | frame[1], excitation);
        for (int n = 0; n < FrameSamples; n++)
        {
            double weight = Math.Min(1.0, (n / 20 + 1) / 8.0);
            excitation[n] = Math.Round(((1 - weight) * previous + weight * current) * excitation[n], MidpointRounding.AwayFromZero);
        }
        lastGain = current;
    }

    // The pseudorandom sequence of section 2.4.8.1.2.
    private static void Noise(int seed, Span<double> output)
    {
        int state = seed & 0xFFFF;
        for (int i = 0; i < FrameSamples; i++)
        {
            state = (521 * state + 259) & 0xFFFF;
            output[i] = Math.Sqrt(1.887) * (short)state / 32768.0;
        }
    }

    // Section 2.4.8.7.2: no excitation; the last pitch subframe's lag and gain (at most 1); the previous frame's filtered frequencies.
    private void DecodeBlank()
    {
        Array.Clear(excitation);
        double gain = Math.Min(lastPitchGain, 1.0);
        for (int i = 0; i < 4; i++)
        {
            pitchLag[i] = lastLag;
            pitchGain[i] = gain;
        }
        lastPitchGain = gain;
        for (int i = 0; i < Order; i++) lspPrevious[i] = lspFiltered[i];
    }

    // Section 2.4.8.7.1: the log gain decays (Table 2.4.8.7.1-1) and is smoothed as at Rate 1/8 but interpolated over 40-sample segments
    // (Equation 2.4.8.7.1-2); a random codebook index excites the Rate 1 codebook; the pitch repeats with a saturated gain after Rate 1 and 1/2
    // (Table 2.4.8.7.1-2); the LSP predictor decays (Table 2.4.8.7.1-3). The standard leaves the random index's generator open: this decoder
    // uses the generator of Equation 2.4.6.1.6-4.
    private void DecodeErasure()
    {
        erasures++;
        int decrement = erasures switch { 1 => 0, 2 => 1, 3 => 2, _ => 6 };
        int log = Math.Max(0, (int)gainHistory[0] - decrement);
        PushGain(log);
        double previous = lastGain;
        double current = 0.5 * previous + 0.5 * QcelpTables.LinearGain[log] / 8.0;
        erasureSeed = (ushort)(521 * erasureSeed + 259);
        int index = erasureSeed >> 9;
        ReadOnlySpan<short> codebook = QcelpTables.Rate1Codebook;
        for (int n = 0; n < FrameSamples; n++)
        {
            double weight = Math.Min(1.0, (n / 40 + 1) / 4.0);
            excitation[n] = ((1 - weight) * previous + weight * current) * codebook[(n - index) & 127] / 8192.0;
        }
        lastGain = current;
        double saturation = erasures switch { 1 => 0.9, 2 => 0.6, 3 => 0.3, _ => 0.0 };
        double gain = lastHadPitch ? Math.Min(lastPitchGain, saturation) : 0;
        double lag = lastHadPitch ? lastLag : 0;
        for (int i = 0; i < 4; i++)
        {
            pitchLag[i] = lag;
            pitchGain[i] = gain;
        }
        lastPitchGain = gain;
        double decay = erasures switch { 1 => 1.0, 2 or 3 => 0.9, _ => 0.7 };
        for (int i = 0; i < Order; i++)
        {
            lspState[i] *= decay;
            lspQuantized[i + 1] = lspState[i] + Bias(i);
        }
        UpdateFilteredLsp(0.875);
    }

    // Sections 2.4.8.2 to 2.4.8.6: pitch synthesis, pitch pre-filter with gain control, formant synthesis and the adaptive postfilter.
    private void Synthesize(QcelpRate rate, int subframes)
    {
        // The LPC coefficients of each 40-sample subframe (Table 2.4.3.3.4-1).
        if (subframes == 4)
        {
            for (int s = 0; s < 4; s++) Interpolate(0.25 * (s + 1), s);
        }
        else
        {
            Interpolate(rate == QcelpRate.Eighth ? 0.625 : 0.0, 0);
            for (int s = 1; s < 4; s++) lpc.AsSpan(0, Order).CopyTo(lpc.AsSpan(s * Order));
        }
        for (int s = 0; s < 4; s++)
        {
            int start = s * Subframe;
            double lag = pitchLag[s], gain = pitchGain[s];
            double pre = rate is QcelpRate.Full or QcelpRate.Half or QcelpRate.Erasure ? 0.5 * Math.Min(gain, 1.0) : 0;
            double inputEnergy = 0, outputEnergy = 0;
            for (int n = start; n < start + Subframe; n++)
            {
                double p = excitation[n] + gain * Delayed(pitch, History + n, lag);
                pitch[History + n] = p;
                double q = p + pre * Delayed(prefilter, History + n, lag);
                prefilter[History + n] = q;
                inputEnergy += p * p;
                outputEnergy += q * q;
            }
            double control = pre != 0 && outputEnergy > 0 ? Math.Sqrt(inputEnergy / outputEnergy) : 1;
            ReadOnlySpan<double> a = lpc.AsSpan(s * Order, Order);
            double formantEnergy = 0, postEnergy = 0;
            for (int n = start; n < start + Subframe; n++)
            {
                double y = control * prefilter[History + n];
                for (int i = 0; i < Order; i++) y += a[i] * formant[Order + n - 1 - i];
                formant[Order + n] = y;
                // PF(z) = B(z) A(z/0.625) / A(z/0.775), B(z) = 1 / (1 + 0.3 z^-1) (Equations 2.4.8.6-1 and -2).
                double zero = y, pole = 0;
                double sw = 1, pw = 1;
                for (int i = 0; i < Order; i++)
                {
                    sw *= 0.625;
                    pw *= 0.775;
                    zero -= a[i] * sw * formant[Order + n - 1 - i];
                    pole += a[i] * pw * postPole[Order + n - 1 - i];
                }
                double v = zero + pole;
                postPole[Order + n] = v;
                double f = v - 0.3 * tilt;
                tilt = f;
                speech[n] = f;
                formantEnergy += y * y;
                postEnergy += f * f;
            }
            // Equations 2.4.8.6-5 to -7: the postfilter's gain control, smoothed from subframe to subframe.
            if (postEnergy > 0) scale = 0.9375 * scale + 0.0625 * Math.Sqrt(formantEnergy / postEnergy);
            for (int n = start; n < start + Subframe; n++) speech[n] *= scale;
        }
        pitch.AsSpan(FrameSamples, History).CopyTo(pitch);
        prefilter.AsSpan(FrameSamples, History).CopyTo(prefilter);
        formant.AsSpan(FrameSamples, Order).CopyTo(formant);
        postPole.AsSpan(FrameSamples, Order).CopyTo(postPole);
    }

    // p(n - L) of Equations 2.4.5.2-1 and -2: a whole lag reads the memory, a half lag interpolates eight samples around it.
    private static double Delayed(double[] memory, int n, double lag)
    {
        if (lag == 0) return 0;
        int whole = (int)lag;
        if (whole == lag) return memory[n - whole];
        double sum = 0;
        for (int i = -4; i < 4; i++) sum += Interpolation[i + 4] * memory[n + i - whole];
        return sum;
    }

    private static double[] BuildInterpolation()
    {
        double[] taps = new double[8];
        for (int i = -4; i < 4; i++)
        {
            double x = i + 0.5;
            taps[i + 4] = Math.Sin(Math.PI * x) / (Math.PI * x) * (0.5 + 0.46 * Math.Cos(Math.PI * x / 4));
        }
        return taps;
    }

    // Sections 2.4.3.3.4 to 2.4.3.3.6: the frequencies weighted towards the current frame's, converted to LPC coefficients (Equations
    // 2.4.3.3.5-1 to -4) and bandwidth expanded (Equation 2.4.3.3.6-1), into lpc[slot].
    private void Interpolate(double current, int slot)
    {
        for (int i = 0; i < Order; i++) lspInterpolated[i] = (1 - current) * lspPrevious[i] + current * lspFiltered[i];
        Product(polynomialP, 0, 1);
        Product(polynomialQ, 1, -1);
        double expansion = 1;
        for (int i = 1; i <= Order; i++)
        {
            expansion *= Bandwidth;
            lpc[slot * Order + i - 1] = -0.5 * (polynomialP[i] + polynomialQ[i]) * expansion;
        }
    }

    // (1 + sign z^-1) times the product over j of (1 - 2 cos(pi w) z^-1 + z^-2), for the frequencies first, first + 2, ...
    private void Product(double[] polynomial, int first, int sign)
    {
        Array.Clear(polynomial);
        polynomial[0] = 1;
        polynomial[1] = sign;
        int degree = 1;
        for (int j = first; j < Order; j += 2)
        {
            double c = -2 * Math.Cos(Math.PI * lspInterpolated[j]);
            for (int k = degree + 2; k >= 2; k--) polynomial[k] += c * polynomial[k - 1] + polynomial[k - 2];
            polynomial[1] += c * polynomial[0];
            degree += 2;
        }
    }
}

/// <summary>The transmission codes of Table 2.4.1-2, numbered as scripts/generate-qcelp-tables.py numbers them in the packing tables.</summary>
internal static class QcelpCodes
{
    public const int Lspv = 0;
    public const int Lsp = 5;
    public const int Plag = 15;
    public const int Pfrac = 19;
    public const int Pgain = 23;
    public const int Cbindex = 27;
    public const int Cbgain = 43;
    public const int Cbsign = 59;
    public const int Cbseed = 75;
    public const int Reserved = 76;
    public const int Count = 77;
}
