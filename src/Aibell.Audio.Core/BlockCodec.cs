namespace Aibell.Audio;

/// <summary>
/// A codec that packs a fixed number of frames into each block of the container's block size, every block decodable on its own (the ADPCM
/// family). It keeps the frames of the last block it decoded; the WAVE and AIFF-C readers feed it whole blocks and take frames out, and seek by
/// starting at a block and skipping into it.
/// </summary>
public abstract class BlockCodec
{
    private readonly short[] pcm;
    private int frames;
    private int offset;
    private long pendingSkip;
    private long nextBlock;

    /// <summary>Sets up a codec with room for one block of decoded frames.</summary>
    /// <param name="channels">Channels of the stream, at least 1.</param>
    /// <param name="framesPerBlock">Frames a full block holds, at least 1.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="channels"/> or <paramref name="framesPerBlock"/> is less than 1.</exception>
    protected BlockCodec(int channels, int framesPerBlock)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(framesPerBlock, 1);
        Channels = channels;
        FramesPerBlock = framesPerBlock;
        pcm = new short[framesPerBlock * channels];
    }

    /// <summary>The channels of each frame; decoded samples are interleaved.</summary>
    public int Channels { get; }

    /// <summary>The frames a full block holds.</summary>
    public int FramesPerBlock { get; }

    /// <summary>
    /// Blocks to decode and drop before the one a seek lands in, for a codec whose state carries from block to block (0 for blocks that decode
    /// on their own).
    /// </summary>
    public virtual int PreRollBlocks => 0;

    /// <summary>Frames of the current block not taken yet.</summary>
    public int Available => frames - offset;

    /// <summary>The frames a block of <paramref name="bytes"/> bytes holds (a file's last block may be short); 0 when it is too short for its header.</summary>
    /// <param name="bytes">The size of the block in bytes.</param>
    /// <returns>The frames the block decodes to.</returns>
    public abstract int FramesIn(int bytes);

    /// <summary>Decodes one block into interleaved 16-bit samples (room for FramesIn(block.Length) frames) and returns the frame count.</summary>
    /// <param name="block">The bytes of one block, as the container stores it.</param>
    /// <param name="output">Room for the block's frames, interleaved.</param>
    /// <returns>The frames decoded; 0 when the block is too short for its header.</returns>
    protected abstract int Decode(ReadOnlySpan<byte> block, Span<short> output);

    /// <summary>
    /// Sets up a seek to <paramref name="frame"/> and returns the block the container reads from next: the target's block, or the codec's start
    /// before it (<see cref="StartBlock"/>). The frames before the target are dropped as they decode.
    /// </summary>
    /// <param name="frame">The frame to seek to, counted from the start of the data.</param>
    /// <returns>The index of the block to read and pass to <see cref="Load"/> next.</returns>
    public long Seek(long frame)
    {
        frames = offset = 0;
        OnReset();
        long block = Math.Clamp(StartBlock(frame / FramesPerBlock), 0, frame / FramesPerBlock);
        pendingSkip = frame - block * FramesPerBlock;
        nextBlock = block;
        return block;
    }

    /// <summary>
    /// The block a seek to block <paramref name="targetBlock"/> starts decoding at, after the codec's state was reset: by default the codec's
    /// pre-roll before it. A codec that can restore a saved state there sets it up here.
    /// </summary>
    /// <param name="targetBlock">The block that holds the seek target.</param>
    /// <returns>The block to start decoding at; it is clamped to between 0 and <paramref name="targetBlock"/>.</returns>
    protected virtual long StartBlock(long targetBlock) => targetBlock - PreRollBlocks;

    /// <summary>Called before block <paramref name="block"/> (counted from the start of the data) decodes.</summary>
    /// <param name="block">The index of the block about to decode.</param>
    protected virtual void BeforeBlock(long block)
    {
    }

    /// <summary>Forgets state carried from one block to the next (the next block is not the one after the last).</summary>
    protected virtual void OnReset()
    {
    }

    /// <summary>Decodes <paramref name="block"/>; false when it holds no frames (the data ended inside a block header).</summary>
    /// <param name="block">The bytes of the next block.</param>
    /// <returns>True when the block decoded to frames; false at the end of the data.</returns>
    public bool Load(ReadOnlySpan<byte> block)
    {
        BeforeBlock(nextBlock++);
        frames = Decode(block, pcm);
        offset = 0;
        if (frames == 0) return false;
        int skip = (int)Math.Min(pendingSkip, frames);
        offset = skip;
        pendingSkip -= skip;
        return true;
    }

    /// <summary>Copies up to <paramref name="maxFrames"/> frames of the current block to <paramref name="destination"/> as floats in ±1.</summary>
    /// <param name="destination">Room for <paramref name="maxFrames"/> interleaved frames.</param>
    /// <param name="maxFrames">The most frames to copy.</param>
    /// <returns>The frames copied: fewer than <paramref name="maxFrames"/> when the block runs out (see <see cref="Available"/>).</returns>
    public int Take(Span<float> destination, int maxFrames)
    {
        int count = Math.Min(maxFrames, Available);
        ReadOnlySpan<short> source = pcm.AsSpan(offset * Channels, count * Channels);
        for (int i = 0; i < source.Length; i++) destination[i] = source[i] * (1f / 32768f);
        offset += count;
        return count;
    }
}
