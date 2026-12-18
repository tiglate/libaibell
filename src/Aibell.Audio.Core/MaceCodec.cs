namespace Aibell.Audio;

/// <summary>
/// MACE, Apple's Macintosh Audio Compression and Expansion ('MAC3' 3:1 and 'MAC6' 6:1 in AIFF-C and CAF): a backward-adaptive coder that
/// turns 6 frames of each channel into one packet, 2 bytes (3:1) or 1 byte (6:1), with no headers. A block is one packet per channel in turn.
/// Each byte carries three symbols of 3, 2 and 3 bits: low bits first in 3:1, high bits first in 6:1. A 3:1 symbol gives one sample through a
/// leaky integrator; a 6:1 symbol gives two, through a sign-correlated predictor and a 2:1 interpolator. Samples come out as 8-bit values
/// widened to 16 bits by repeating the byte.
/// </summary>
/// <remarks>
/// Every byte is valid MACE, so nothing decodes as damaged. The state carries from the first packet to the last and is never sent, so a
/// seek starts from a state saved while decoding (one every <c>interval</c> blocks, room for them set aside up front) and decodes on to the
/// target: seeks land on the same samples as playing from the start.
/// </remarks>
internal sealed class MaceCodec : BlockCodec
{
    public const int FramesPerPacket = 6;

    /// <summary>The blocks between saved states when a container does not ask for another spacing (24 576 frames).</summary>
    public const int DefaultInterval = 4096;

    // Saved states beyond this many are not kept; a seek past the last one decodes on from it.
    private const int MaxSaved = 1 << 16;

    // Per channel: step index, predictor level, slope factor (6:1) and the two interpolator delays (6:1).
    private const int Registers = 5;

    private readonly bool sixToOne;
    private readonly short[] state;
    private readonly short[] saved;
    private readonly int interval;
    private int savedCount = 1;

    /// <summary>A codec for <paramref name="channels"/> channels of MACE 3:1 or 6:1.</summary>
    /// <param name="channels">Channels of the stream.</param>
    /// <param name="sixToOne">True for MACE 6:1 ('MAC6'), false for 3:1 ('MAC3').</param>
    /// <param name="blocks">The blocks of the stream when known, to set aside room for the saved states; -1 when unknown.</param>
    /// <param name="interval">The blocks between saved states.</param>
    public MaceCodec(int channels, bool sixToOne, long blocks, int interval = DefaultInterval)
        : base(channels, FramesPerPacket)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(interval, 1);
        this.sixToOne = sixToOne;
        this.interval = interval;
        state = new short[channels * Registers];
        long slots = blocks < 0 ? 64 : blocks / interval + 1;
        saved = new short[(int)Math.Min(slots, MaxSaved) * state.Length];
    }

    /// <summary>The bytes of one block: a packet per channel.</summary>
    public int BlockBytes => (sixToOne ? 1 : 2) * Channels;

    /// <summary>The shorts <see cref="SaveState"/> writes: five registers per channel.</summary>
    public int StateLength => state.Length;

    /// <summary>Copies the decoder's registers to <paramref name="destination"/>, for a container that saves states itself.</summary>
    /// <param name="destination">Room for <see cref="StateLength"/> shorts.</param>
    public void SaveState(Span<short> destination) => state.CopyTo(destination);

    /// <summary>Sets the decoder's registers from a state <see cref="SaveState"/> wrote.</summary>
    /// <param name="source">The saved registers.</param>
    public void RestoreState(ReadOnlySpan<short> source) => source[..state.Length].CopyTo(state);

    private long ResumeBlock(long targetBlock) => Math.Min(Math.Max(0, targetBlock) / interval, savedCount - 1) * interval;

    /// <inheritdoc />
    public override int FramesIn(int bytes) => bytes >= BlockBytes ? FramesPerPacket : 0;

    /// <inheritdoc />
    protected override long StartBlock(long targetBlock)
    {
        long block = ResumeBlock(targetBlock);
        int slot = (int)(block / interval);
        if (slot == 0) state.AsSpan().Clear();
        else saved.AsSpan(slot * state.Length, state.Length).CopyTo(state);
        return block;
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
        if (block.Length < BlockBytes) return 0;
        int channels = Channels;
        for (int c = 0; c < channels; c++)
        {
            Span<short> registers = state.AsSpan(c * Registers, Registers);
            if (sixToOne)
            {
                int b = block[c];
                Decode6(registers, b >> 5, true, output, 0, c, channels);
                Decode6(registers, (b >> 3) & 3, false, output, 2, c, channels);
                Decode6(registers, b & 7, true, output, 4, c, channels);
            }
            else
            {
                for (int k = 0; k < 2; k++)
                {
                    int b = block[2 * c + k];
                    output[(3 * k) * channels + c] = Decode3(registers, b & 7, true);
                    output[(3 * k + 1) * channels + c] = Decode3(registers, (b >> 3) & 3, false);
                    output[(3 * k + 2) * channels + c] = Decode3(registers, b >> 5, true);
                }
            }
        }
        return FramesPerPacket;
    }

    // Registers: [0] step index, [1] level, [2] factor, [3] first delay, [4] second delay.
    private static short Decode3(Span<short> registers, int symbol, bool wide)
    {
        int delta = Residual(registers, symbol, wide);
        int u = Saturate(delta + registers[1]);
        registers[1] = (short)(u - (u >> 3));
        return Expand(u);
    }

    private static void Decode6(Span<short> registers, int symbol, bool wide, Span<short> output, int frame, int channel, int channels)
    {
        int delta = Residual(registers, symbol, wide);
        int previous = registers[3], before = registers[4];
        int factor = registers[2];
        factor = (previous ^ delta) >= 0 ? Math.Min(factor + 506, 32767) : Saturate(factor - 314);
        registers[2] = (short)factor;
        int u = Saturate(delta + registers[1]);
        registers[1] = (short)((u * factor) >> 15);
        int half = u >> 1;
        int d = (before - half) >> 2;
        output[frame * channels + channel] = Expand(previous + before - d);
        output[(frame + 1) * channels + channel] = Expand(previous + half + d);
        registers[4] = (short)previous;
        registers[3] = (short)half;
    }

    // The signed level of a symbol at the current step, then the step index's update.
    private static int Residual(Span<short> registers, int symbol, bool wide)
    {
        int index = registers[0];
        int row = (index & 0x7F0) >> 4;
        int delta;
        int adapt;
        if (wide)
        {
            ReadOnlySpan<short> q = MaceTables.Q3.AsSpan(row * 4, 4);
            delta = symbol < 4 ? q[symbol] : -1 - q[7 - symbol];
            adapt = MaceTables.Adapt3[symbol];
        }
        else
        {
            ReadOnlySpan<short> q = MaceTables.Q2.AsSpan(row * 2, 2);
            delta = symbol < 2 ? q[symbol] : -1 - q[3 - symbol];
            adapt = MaceTables.Adapt2[symbol];
        }
        // The leak (index / 32) keeps the index at or below 7104, whatever the symbols.
        registers[0] = (short)Math.Max(0, index + adapt - (index >> 5));
        return delta;
    }

    // Clamps to 16 bits, except that sums below −32768 become −32767.
    private static int Saturate(int value) => value > 32767 ? 32767 : value < -32768 ? -32767 : value;

    // The top byte of the value, repeated in both bytes of the sample.
    private static short Expand(int value)
    {
        int high = value >> 8;
        return (short)((high << 8) | (high & 0xFF));
    }
}
