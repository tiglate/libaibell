namespace Aibell.Audio.Wav;

/// <summary>
/// DSP Group TrueSpeech 8.5 (WAVE format tag 0x0022, registered in RFC 2361): mono 8 kHz speech in 32-byte frames of 240 samples. Each frame
/// carries eight reflection coefficients and an interpolation flag, a coarse pitch for each half and, for each of its four 60-sample
/// subframes, a two-tap pitch predictor and seven signed pulses (three in the first 30 samples, four in the last). The decoder rebuilds the
/// excitation from the pitch history and the pulses, then runs it through an order-8 all-pole synthesis filter, a weighted FIR, an order-8
/// recursive postfilter and a first-order tilt, all in exact integer arithmetic.
/// </summary>
/// <remarks>
/// <para>
/// The decoder state (146 samples of excitation history, the previous frame's coefficients and three filter histories) carries from frame
/// to frame and is never sent, so a seek starts from a state saved while decoding (one every <c>interval</c> frames) and decodes on to the
/// target: seeks land on the same samples as playing from the start.
/// </para>
/// <para>
/// A frame whose pulse positions are out of range, or whose pitch delay is longer than the history, is damaged: it plays as 240 samples of
/// silence and leaves the state as it was.
/// </para>
/// <para>
/// The default arithmetic follows the Windows decoder. <c>legacy</c> selects the variant older FFmpeg releases (6.1, for one) decode (subframe interpolation
/// weighted the other way round, and the pitch history taking an eighth of the predicted rather than the pulse excitation off), which the
/// tests use to compare with FFmpeg.
/// </para>
/// </remarks>
internal sealed class TrueSpeechCodec : BlockCodec
{
    /// <summary>The bytes of a frame.</summary>
    public const int FrameBytes = 32;

    /// <summary>The samples a frame decodes to.</summary>
    public const int FrameSamples = 240;

    private const int SubframeSamples = 60;
    private const int HistoryLength = 146;
    private const int MaxDelay = 145;
    private const int NoPitch = 127;
    private const int StateLength = HistoryLength + 4 * 8;

    // The pulse position ranks: C(30, 3) subsets of three in the first half (12 bits), C(30, 4) of four in the second (15 bits).
    private const int FirstHalfRanks = 4060;
    private const int SecondHalfRanks = 27405;

    // The fewest frames between saved states (about 16 s), and the most states kept (a longer stream saves them further apart).
    private const int MinIntervalFrames = 512;
    private const int MaxSaved = 4096;

    // Reflection coefficients (Q15) of each of the eight codebooks, indexed by the frame's 5-, 5-, 4-, 4-, 4-, 3-, 3- and 3-bit fields.
    private static readonly short[][] Reflection =
    [
        [-32192, -31900, -31538, -31139, -30715, -30242, -29737, -29196, -28591, -27934, -27170, -26353, -25471, -24455, -23220, -21806,
         -20086, -18166, -16092, -13876, -11463, -8749, -5674, -1901, 2415, 6858, 10732, 14367, 17913, 21610, 25539, 29621],
        [-24731, -19093, -14973, -11407, -8168, -5196, -2532, -167, 2139, 4358, 6482, 8522, 10441, 12280, 14054, 15762,
         17375, 18875, 20294, 21607, 22832, 23971, 25068, 26105, 27092, 27994, 28830, 29613, 30315, 30960, 31578, 32165],
        [-26888, -23628, -20667, -17837, -15183, -12596, -10129, -7650, -5133, -2496, 247, 3104, 6273, 9882, 14187, 19808],
        [-14764, -8462, -4182, -620, 2410, 5183, 7803, 10284, 12662, 14985, 17311, 19618, 21887, 24144, 26392, 28557],
        [-21529, -17496, -14308, -11482, -8946, -6700, -4574, -2536, -472, 1615, 3767, 6072, 8618, 11659, 15266, 19961],
        [-10981, -3794, 1070, 5063, 8800, 12571, 16606, 21381],
        [-19120, -14299, -9856, -5737, -1917, 1874, 6161, 11800],
        [-12560, -6919, -2373, 1606, 5365, 9215, 13679, 19085],
    ];

    // The two pitch taps (Q14) of each pair, older sample first; a subframe's 7-bit index picks the pair (index mod 25) and adds its quotient
    // to the delay.
    private static readonly short[] PitchTaps =
    [
        -4817, 21049, 21745, -6999, 9760, -4546, 2518, 11328, -4171, 11232, 16353, 13113, 17455, -6402, 17496, -1569, -3535, 17371,
        15792, -2299, 20347, -261, 9901, 3292, 13250, 1849, 4798, 17314, 7135, 7998, 529, 1942, 10987, 5695, 1293, 14904, 3358, 3448,
        5391, 13126, 14500, 2941, 11613, 8159, 6583, 10274, 3481, 7954, 6476, 3302,
    ];

    // Q15 bandwidth expansions: of the frame's coefficients, of the FIR stage's taps and of the recursive postfilter's taps.
    private static readonly short[] Damping = [32571, 32376, 32182, 31989, 31797, 31606, 31416, 31228];
    private static readonly short[] FirWeights = [18022, 9912, 5452, 2998, 1649, 907, 499, 274];
    private static readonly short[] PostWeights = [24576, 18432, 13824, 10368, 7776, 5832, 4374, 3281];

    // The base pulse magnitude of each 4-bit gain index; a pulse is ±1 or ±3 times it.
    private static readonly short[] PulseMagnitude = [2, 4, 6, 10, 16, 25, 40, 64, 101, 161, 256, 406, 645, 1024, 1625, 2580];

    // Subsets[k - 1][i]: the k-pulse subsets of positions i..29 that start at i, C(29 - i, k - 1), for unranking pulse positions.
    private static readonly int[][] Subsets = BuildSubsets();

    private readonly bool legacy;

    // The state: excitation history (oldest first), the previous frame's coefficients, and the three filter histories (newest first).
    private readonly short[] history = new short[HistoryLength];
    private readonly short[] previous = new short[8];
    private readonly int[] synthesis = new int[8];
    private readonly int[] fir = new int[8];
    private readonly int[] post = new int[8];

    // Scratch for one frame.
    private readonly int[] work = new int[HistoryLength + SubframeSamples];
    private readonly int[] pulses = new int[SubframeSamples];
    private readonly int[] order = new int[8];
    private readonly int[] lower = new int[8];
    private readonly short[] current = new short[8];
    private readonly short[] filter = new short[4 * 8];
    private readonly int[] positions = new int[7];
    private readonly int[] indices = new int[8];
    private readonly int[] delay = new int[4];
    private readonly int[] pitchIndex = new int[4];
    private readonly int[] gain = new int[4];
    private readonly int[] rank = new int[4];
    private readonly int[] symbols = new int[4];

    private readonly short[] saved;
    private readonly int interval;
    private int savedCount = 1;

    /// <summary>A codec for a stream of <paramref name="bytes"/> bytes of TrueSpeech frames.</summary>
    /// <param name="bytes">The bytes of the data when known, to space the saved states and set aside room for them; -1 when unknown.</param>
    /// <param name="legacy">True to decode as older FFmpeg releases do rather than as the Windows decoder.</param>
    public TrueSpeechCodec(long bytes, bool legacy = false)
        : base(1, FrameSamples)
    {
        this.legacy = legacy;
        long blocks = bytes < 0 ? -1 : bytes / FrameBytes + 1;
        interval = blocks < 0 ? MinIntervalFrames : (int)Math.Max(MinIntervalFrames, (blocks + MaxSaved - 1) / MaxSaved);
        long slots = blocks < 0 ? 64 : blocks / interval + 1;
        saved = new short[(int)Math.Min(slots, MaxSaved) * StateLength];
        SaveTo(saved.AsSpan(0, StateLength));
    }

    /// <inheritdoc />
    public override int FramesIn(int bytes) => bytes >= FrameBytes ? FrameSamples : 0;

    /// <inheritdoc />
    protected override long StartBlock(long targetBlock)
    {
        int slot = (int)Math.Min(Math.Max(0, targetBlock) / interval, savedCount - 1);
        RestoreFrom(saved.AsSpan(slot * StateLength, StateLength));
        return (long)slot * interval;
    }

    /// <inheritdoc />
    protected override void BeforeBlock(long block)
    {
        // Frames decode in order from a saved state, so the state at the next unsaved multiple of the interval is the right one.
        if (block % interval != 0 || block / interval != savedCount || (savedCount + 1) * StateLength > saved.Length) return;
        SaveTo(saved.AsSpan(savedCount * StateLength, StateLength));
        savedCount++;
    }

    /// <inheritdoc />
    protected override int Decode(ReadOnlySpan<byte> block, Span<short> output)
    {
        if (block.Length < FrameBytes) return 0;
        Span<short> samples = output[..FrameSamples];
        if (!Parse(block, out bool interpolate))
        {
            samples.Clear();
            return FrameSamples;
        }
        short r0 = Coefficients();
        Interpolate(interpolate);
        for (int j = 0; j < 4; j++) Subframe(j, r0, samples.Slice(j * SubframeSamples, SubframeSamples));
        current.CopyTo(previous, 0);
        return FrameSamples;
    }

    // Reads the frame's fields as eight little-endian 32-bit words; false when the frame is damaged.
    private bool Parse(ReadOnlySpan<byte> block, out bool interpolate)
    {
        Span<uint> w = stackalloc uint[8];
        for (int m = 0; m < 8; m++) w[m] = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(block[(4 * m)..]);
        interpolate = (w[0] & 1) != 0;
        indices[0] = (int)(w[0] >> 1) & 31;
        indices[1] = (int)(w[0] >> 6) & 31;
        indices[2] = (int)(w[0] >> 11) & 15;
        indices[3] = (int)(w[0] >> 15) & 15;
        indices[4] = (int)(w[0] >> 19) & 15;
        indices[5] = (int)(w[0] >> 23) & 7;
        indices[6] = (int)(w[0] >> 26) & 7;
        indices[7] = (int)(w[0] >> 29) & 7;
        // The first half's coarse pitch is split: its high nibble in word 1, one low bit in the top of each of words 4 to 7.
        int pitch0 = (int)(w[1] >> 28) << 4;
        for (int j = 0; j < 4; j++) pitch0 |= (int)(w[4 + j] >> 31) << j;
        int pitch1 = (int)(w[2] >> 28) | (int)(w[3] >> 28) << 4;
        for (int j = 0; j < 4; j++)
        {
            pitchIndex[j] = (int)(w[1] >> (7 * j)) & 127;
            gain[j] = (int)w[4 + j] & 15;
            rank[j] = (int)(w[4 + j] >> 4) & 0x7FFFFFF;
            symbols[j] = (int)(w[2 + j / 2] >> (14 * (j & 1))) & 0x3FFF;
            if (rank[j] >> 15 >= FirstHalfRanks || (rank[j] & 0x7FFF) >= SecondHalfRanks) return false;
            if (pitchIndex[j] != NoPitch)
            {
                delay[j] = (j < 2 ? pitch0 : pitch1) + 18 + pitchIndex[j] / 25;
                if (delay[j] > MaxDelay) return false;
            }
        }
        return true;
    }

    // The frame's direct-form coefficients (Q12) from its reflection coefficients, into current; returns the first reflection coefficient.
    private short Coefficients()
    {
        int[] d = order;
        for (int m = 0; m < 8; m++)
        {
            int r = Reflection[m][indices[m]];
            Array.Copy(d, lower, m);
            for (int i = 0; i < m; i++) d[i] = (short)(lower[i] + ((r * lower[m - 1 - i] + (1 << 14)) >> 15));
            d[m] = (8 - r) >> 3;
        }
        for (int i = 0; i < 8; i++) current[i] = (short)((d[i] * Damping[i]) >> 15);
        return Reflection[0][indices[0]];
    }

    // The coefficients of each subframe: the first half blends the previous frame's with this one's, the second half uses this one's.
    private void Interpolate(bool interpolate)
    {
        for (int i = 0; i < 8; i++)
        {
            int p = previous[i], c = current[i];
            if (interpolate)
            {
                int a = (21846 * p + 10923 * c + (1 << 14)) >> 15;
                int b = (10923 * p + 21846 * c + (1 << 14)) >> 15;
                filter[i] = (short)(legacy ? b : a);
                filter[8 + i] = (short)(legacy ? a : b);
            }
            else
            {
                filter[i] = (short)p;
                filter[8 + i] = (short)(legacy ? p : c);
            }
            filter[16 + i] = filter[24 + i] = (short)c;
        }
    }

    private void Subframe(int j, short r0, Span<short> output)
    {
        // The pitch prediction reads the history and the samples it has just predicted.
        int[] a = work;
        for (int i = 0; i < HistoryLength; i++) a[i] = history[i];
        if (pitchIndex[j] == NoPitch)
        {
            Array.Clear(a, HistoryLength, SubframeSamples);
        }
        else
        {
            int t = 2 * (pitchIndex[j] % 25);
            long older = PitchTaps[t], newer = PitchTaps[t + 1];
            int d = delay[j];
            for (int n = 0; n < SubframeSamples; n++)
                a[HistoryLength + n] = (short)((older * a[HistoryLength - 1 - d + n] + newer * a[HistoryLength - d + n] + (1 << 13)) >> 14);
        }

        // Seven pulses: three among positions 0..29, four among 30..59, each ±1 or ±3 times the gain's magnitude, earliest first.
        Array.Clear(pulses);
        Unrank(rank[j] >> 15, 3, 0, positions.AsSpan(0, 3));
        Unrank(rank[j] & 0x7FFF, 4, 30, positions.AsSpan(3, 4));
        int magnitude = PulseMagnitude[gain[j]];
        for (int m = 0; m < 7; m++)
        {
            int symbol = symbols[j] >> (2 * (6 - m)) & 3;
            pulses[positions[m]] = ((symbol & 1) != 0 ? 3 * magnitude : magnitude) * ((symbol & 2) != 0 ? -1 : 1);
        }

        // The history moves on by the subframe, keeping the excitation less an eighth of one of its parts.
        Array.Copy(history, SubframeSamples, history, 0, HistoryLength - SubframeSamples);
        for (int n = 0; n < SubframeSamples; n++)
        {
            int g = a[HistoryLength + n] + pulses[n];
            history[HistoryLength - SubframeSamples + n] = (short)(g - ((legacy ? a[HistoryLength + n] : pulses[n]) >> 3));
        }

        ReadOnlySpan<short> f = filter.AsSpan(8 * j, 8);
        Span<int> fN = stackalloc int[8];
        Span<int> fD = stackalloc int[8];
        for (int i = 0; i < 8; i++)
        {
            fN[i] = (FirWeights[i] * f[i]) >> 15;
            fD[i] = (PostWeights[i] * f[i]) >> 15;
        }
        int k0 = r0 - (r0 >> 2);
        for (int n = 0; n < SubframeSamples; n++)
        {
            int e = (short)(a[HistoryLength + n] + pulses[n]);
            unchecked
            {
                // All-pole synthesis.
                int sum = 0;
                for (int i = 0; i < 8; i++) sum += f[i] * synthesis[i];
                int u = Saturate(e + ((sum + (1 << 11)) >> 12));
                Shift(synthesis, u);

                // Weighted FIR over the synthesis output.
                sum = 0;
                for (int i = 0; i < 8; i++) sum += fN[i] * fir[i];
                int v = (short)(u + (-sum >> 12));
                Shift(fir, u);

                // Recursive postfilter, then the tilt from its previous output and the gain of 7/8.
                int q = 4096 * v;
                for (int i = 0; i < 8; i++) q += fD[i] * post[i];
                int last = post[0];
                Shift(post, Saturate((q + (1 << 11)) >> 12));
                int q1 = q + ((last * k0) >> 4);
                int q2 = q1 - (q1 >> 3);
                output[n] = (short)Saturate((q2 + (1 << 11)) >> 12);
            }
        }
    }

    // The positions (plus offset) of the count-pulse subset of 0..29 with lexicographic rank value, in ascending order.
    private static void Unrank(int value, int count, int offset, Span<int> destination)
    {
        int k = count, m = 0;
        for (int i = 0; i < 30 && k > 0; i++)
        {
            int subsets = Subsets[k - 1][i];
            if (value < subsets)
            {
                destination[m++] = i + offset;
                k--;
            }
            else
            {
                value -= subsets;
            }
        }
    }

    private static int Saturate(int x) => Math.Clamp(x, -32766, 32766);

    private static void Shift(int[] memory, int value)
    {
        Array.Copy(memory, 0, memory, 1, memory.Length - 1);
        memory[0] = value;
    }

    private static int Combinations(int n, int k)
    {
        if (k < 0 || k > n) return 0;
        long c = 1;
        for (int i = 0; i < k; i++) c = c * (n - i) / (i + 1);
        return (int)c;
    }

    private static int[][] BuildSubsets()
    {
        int[][] table = new int[4][];
        for (int k = 1; k <= 4; k++)
        {
            table[k - 1] = new int[30];
            for (int i = 0; i < 30; i++) table[k - 1][i] = Combinations(29 - i, k - 1);
        }
        return table;
    }

    private void SaveTo(Span<short> destination)
    {
        history.CopyTo(destination);
        previous.CopyTo(destination[HistoryLength..]);
        for (int i = 0; i < 8; i++)
        {
            destination[HistoryLength + 8 + i] = (short)synthesis[i];
            destination[HistoryLength + 16 + i] = (short)fir[i];
            destination[HistoryLength + 24 + i] = (short)post[i];
        }
    }

    private void RestoreFrom(ReadOnlySpan<short> source)
    {
        source[..HistoryLength].CopyTo(history);
        source.Slice(HistoryLength, 8).CopyTo(previous);
        for (int i = 0; i < 8; i++)
        {
            synthesis[i] = source[HistoryLength + 8 + i];
            fir[i] = source[HistoryLength + 16 + i];
            post[i] = source[HistoryLength + 24 + i];
        }
    }
}
