namespace Aibell.Audio;

/// <summary>
/// G.726 codes (CCITT G.721 and G.723) packed as one continuous bit stream, in blocks that may start with auxiliary bytes, decoded by
/// <see cref="G726"/>. Two layouts use it:
/// <list type="bullet">
/// <item>WAVE format tags 0x0040 (G.721, 4-bit codes) and 0x0014 (G.723, 3- or 5-bit codes) as Antex Electronics registered them in
/// Microsoft's Multimedia Standards Update (rev. 3.0, April 1994): each block of <c>nBlockAlign</c> bytes starts with <c>nAuxBlockSize</c>
/// bytes of auxiliary data, then the codes in sub-blocks of 8 frames, most significant bit first, a stereo frame's left code before its right
/// one; taken together the sub-blocks are one bit stream with the codes in frame order. ITU-T I.366.2 Annex E packs G.726 the same way.</item>
/// <item>Sun audio files (encodings 23, 25 and 26): the codes of one channel, least significant bit first, as Sun Microsystems' public-domain
/// G.72x reference decoder (<c>decode.c</c>) reads them and RFC 3551 (§ 4.5.4) packs G.726 for RTP. The file has no blocks, so the reader
/// picks a block size that holds a whole number of codes.</item>
/// </list>
/// </summary>
/// <remarks>
/// The output is the 14-bit uniform PCM of G.726 Annex A (the reconstructed signal SR through its output limiter LIMO, scaled to 16 bits),
/// not the A-law or μ-law code of a telephone link: neither layout names a PCM law. Every code is valid, so nothing decodes as damaged. The decoder state carries from block to block and is never sent,
/// so a seek starts from a state saved while decoding (one every <c>interval</c> blocks) and decodes on to the target: seeks land on the same
/// samples as playing from the start.
/// </remarks>
internal sealed class G72xCodec : BlockCodec
{
    // The fewest frames between saved states, and the most states kept (a longer stream saves them further apart).
    private const int MinIntervalFrames = 16384;
    private const int MaxSaved = 4096;

    private readonly int bits;
    private readonly int aux;
    private readonly bool leastSignificantFirst;
    private readonly G726[] decoders;
    private readonly int[] saved;
    private readonly int interval;
    private int savedCount = 1;

    /// <summary>A codec for <paramref name="channels"/> channels of <paramref name="bits"/>-bit codes in blocks of <paramref name="blockAlign"/> bytes.</summary>
    /// <param name="channels">Channels of the stream: 1 or 2.</param>
    /// <param name="bits">Bits of each code: 2, 3, 4 or 5.</param>
    /// <param name="blockAlign">The bytes of a block, auxiliary data included.</param>
    /// <param name="aux">The bytes of auxiliary data at the start of each block.</param>
    /// <param name="bytes">The bytes of the data when known, to space the saved states and set aside room for them; -1 when unknown.</param>
    /// <param name="leastSignificantFirst">True when each code starts at the lowest unused bit of a byte (Sun, RFC 3551); false when at the highest (Antex, I.366.2).</param>
    public G72xCodec(int channels, int bits, int blockAlign, int aux, long bytes, bool leastSignificantFirst)
        : base(channels, FramesFor(blockAlign, aux, channels, bits))
    {
        this.bits = bits;
        this.aux = aux;
        this.leastSignificantFirst = leastSignificantFirst;
        decoders = new G726[channels];
        for (int c = 0; c < channels; c++) decoders[c] = new G726(bits);
        long blocks = bytes < 0 ? -1 : bytes / blockAlign + 1;
        int minInterval = (MinIntervalFrames + FramesPerBlock - 1) / FramesPerBlock;
        interval = blocks < 0 ? minInterval : (int)Math.Max(minInterval, (blocks + MaxSaved - 1) / MaxSaved);
        long slots = blocks < 0 ? 64 : blocks / interval + 1;
        saved = new int[(int)Math.Min(slots, MaxSaved) * channels * G726.StateLength];
        SaveTo(saved.AsSpan(0, channels * G726.StateLength));
    }

    /// <summary>The frames a block of <paramref name="blockAlign"/> bytes holds; 0 when it holds no whole frame after its auxiliary data.</summary>
    /// <param name="blockAlign">The bytes of the block.</param>
    /// <param name="aux">The bytes of auxiliary data at its start.</param>
    /// <param name="channels">Channels of the stream.</param>
    /// <param name="bits">Bits of each code.</param>
    /// <returns>The whole frames the block holds.</returns>
    public static int FramesFor(int blockAlign, int aux, int channels, int bits) => blockAlign <= aux ? 0 : (blockAlign - aux) * 8 / (bits * channels);

    /// <inheritdoc />
    public override int FramesIn(int bytes) => Math.Min(FramesPerBlock, FramesFor(bytes, aux, Channels, bits));

    /// <inheritdoc />
    protected override long StartBlock(long targetBlock)
    {
        int length = Channels * G726.StateLength;
        int slot = (int)Math.Min(Math.Max(0, targetBlock) / interval, savedCount - 1);
        ReadOnlySpan<int> state = saved.AsSpan(slot * length, length);
        for (int c = 0; c < Channels; c++) decoders[c].Restore(state.Slice(c * G726.StateLength, G726.StateLength));
        return (long)slot * interval;
    }

    /// <inheritdoc />
    protected override void BeforeBlock(long block)
    {
        // Blocks decode in order from a saved state, so the state at the next unsaved multiple of the interval is the right one.
        int length = Channels * G726.StateLength;
        if (block % interval != 0 || block / interval != savedCount || (savedCount + 1) * length > saved.Length) return;
        SaveTo(saved.AsSpan(savedCount * length, length));
        savedCount++;
    }

    /// <inheritdoc />
    protected override int Decode(ReadOnlySpan<byte> block, Span<short> output)
    {
        int frames = FramesIn(block.Length);
        int codes = frames * Channels;
        int mask = (1 << bits) - 1;
        int bitPos = aux * 8;
        for (int n = 0; n < codes; n++, bitPos += bits)
        {
            // A code spans at most two bytes; read them as one 16-bit window, the first byte high (most significant bit first) or low.
            int at = bitPos >> 3;
            int next = at + 1 < block.Length ? block[at + 1] : 0;
            int code = leastSignificantFirst
                ? (block[at] | next << 8) >> (bitPos & 7) & mask
                : (block[at] << 8 | next) >> (16 - bits - (bitPos & 7)) & mask;
            int sr = decoders[Channels == 1 ? 0 : n & 1].Decode(code);
            output[n] = (short)(G726.Limit(sr) << 2);
        }
        return frames;
    }

    private void SaveTo(Span<int> destination)
    {
        for (int c = 0; c < Channels; c++) decoders[c].Save(destination.Slice(c * G726.StateLength, G726.StateLength));
    }
}
