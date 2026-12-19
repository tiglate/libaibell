namespace Aibell.Audio.Wav;

/// <summary>
/// Yamaha ADPCM (WAVE format tag 0x0020, the ADPCM of Yamaha's Y8950, YM2608 and YMZ280B chips). Microsoft's Multimedia Standards Update
/// (rev. 3.0, April 1994) gives the format chunk: 4 bits per sample, mono or stereo, no extra format bytes. The algorithm is the
/// synthesis recurrence of Yamaha's Y8950 Application Manual (§I-4, "Outline of ADPCM Voice Analysis/Synthesis", and Table I-2):
/// <c>X(n+1) = X(n) ± (L3 + L2/2 + L1/4 + 1/8)·Δ(n)</c> and <c>Δ(n+1) = f(L3, L2, L1)·Δ(n)</c>, where L4 is the code's sign bit and
/// L3 to L1 its magnitude. Here that is <c>((2·magnitude + 1)·Δ) &gt;&gt; 3</c>, with the change rates 0.90, 1.20, 1.60, 2.0 and 2.40
/// as 230, 307, 409, 512 and 614 / 256. Δ stays between 127 and 24 576 and the sample within 16 bits.
/// </summary>
/// <remarks>
/// The data has no headers: the predictor starts at 0 and Δ at 127, and both carry from the first code to the last. Each byte holds two
/// codes, low nibble first; in stereo the codes alternate left and right. These are the conventions of OxideAV's MIT-licensed decoder
/// (oxideav-adpcm), as no Yamaha document describes the WAVE layout. The format chunk's block size is not used: the codec reads its own
/// blocks of 1024 frames. Every byte is valid, so nothing decodes as damaged. A seek starts from a state saved while decoding (one every
/// <c>interval</c> blocks) and decodes on to the target, so seeks land on the same samples as playing from the start.
/// </remarks>
internal sealed class YamahaAdpcmCodec : BlockCodec
{
    /// <summary>The frames of one block of the codec.</summary>
    public const int BlockFrames = 1024;

    /// <summary>The fewest blocks between saved states (16 384 frames).</summary>
    public const int DefaultInterval = 16;

    // Saved states beyond this many are not kept; a longer stream saves them further apart.
    private const int MaxSaved = 1 << 16;

    private const int MinStep = 127, MaxStep = 24576;

    // Per channel: the predictor and the step size Δ.
    private const int Registers = 2;

    private static readonly int[] ChangeRate = [230, 230, 230, 230, 307, 409, 512, 614];

    private readonly short[] state;
    private readonly short[] saved;
    private readonly int interval;
    private int savedCount = 1;

    /// <summary>A codec for <paramref name="channels"/> channels (1 or 2) of Yamaha ADPCM.</summary>
    /// <param name="channels">Channels of the stream: 1 or 2.</param>
    /// <param name="bytes">The bytes of the data when known, to space the saved states and set aside room for them; -1 when unknown.</param>
    public YamahaAdpcmCodec(int channels, long bytes) : base(channels, BlockFrames)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(channels, 2);
        state = new short[channels * Registers];
        long blocks = bytes < 0 ? -1 : bytes / BlockBytes + 1;
        interval = blocks < 0 ? DefaultInterval : (int)Math.Max(DefaultInterval, (blocks + MaxSaved - 1) / MaxSaved);
        long slots = blocks < 0 ? 64 : blocks / interval + 1;
        saved = new short[(int)Math.Min(slots, MaxSaved) * state.Length];
        Reset(state);
        state.CopyTo(saved, 0);
    }

    /// <summary>The bytes of one full block: two codes a byte.</summary>
    public int BlockBytes => BlockFrames * Channels / 2;

    /// <inheritdoc />
    public override int FramesIn(int bytes) => Math.Min(BlockFrames, bytes * 2 / Channels);

    /// <inheritdoc />
    protected override long StartBlock(long targetBlock)
    {
        int slot = (int)Math.Min(Math.Max(0, targetBlock) / interval, savedCount - 1);
        saved.AsSpan(slot * state.Length, state.Length).CopyTo(state);
        return (long)slot * interval;
    }

    /// <inheritdoc />
    protected override void BeforeBlock(long block)
    {
        // Blocks decode in order from a saved state, so the state at the next unsaved multiple of the interval is the right one.
        if (block % interval != 0 || block / interval != savedCount || (savedCount + 1) * state.Length > saved.Length) return;
        state.CopyTo(saved.AsSpan(savedCount * state.Length));
        savedCount++;
    }

    /// <inheritdoc />
    protected override int Decode(ReadOnlySpan<byte> block, Span<short> output)
    {
        int frames = FramesIn(block.Length);
        int channels = Channels;
        int codes = frames * channels;
        Span<short> registers = state;
        for (int n = 0; n < codes; n++)
        {
            int code = (n & 1) == 0 ? block[n >> 1] & 0xF : block[n >> 1] >> 4;
            int c = channels == 1 ? 0 : n & 1;
            output[n] = Step(ref registers[c * Registers], ref registers[c * Registers + 1], code);
        }
        return frames;
    }

    // One code of the Y8950 recurrence: the difference ((2·magnitude + 1)·Δ) >> 3, signed by bit 3, then Δ scaled by the change rate.
    private static short Step(ref short predictor, ref short step, int code)
    {
        int magnitude = code & 7;
        int difference = (2 * magnitude + 1) * step >> 3;
        int value = Math.Clamp((code & 8) != 0 ? predictor - difference : predictor + difference, short.MinValue, short.MaxValue);
        predictor = (short)value;
        step = (short)Math.Clamp(step * ChangeRate[magnitude] >> 8, MinStep, MaxStep);
        return (short)value;
    }

    private static void Reset(Span<short> registers)
    {
        for (int c = 0; c < registers.Length; c += Registers)
        {
            registers[c] = 0;
            registers[c + 1] = MinStep;
        }
    }
}
