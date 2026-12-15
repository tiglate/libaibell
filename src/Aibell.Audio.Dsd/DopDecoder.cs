namespace Aibell.Audio.Dsd;

/// <summary>
/// DSD over PCM (DoP open standard 1.1): the DSD of a <see cref="DsdDecoder"/> packed into 24-bit PCM frames for a DAC that unpacks them. Each
/// frame carries 16 DSD samples per channel at 1/16 of the DSD rate (DSD64 → 176.4 kHz, DSD128 → 352.8 kHz, the standard's solution 1): the
/// marker in the 8 most significant bits, 0x05 and 0xFA alternating from frame to frame and the same on every channel, then the 16 samples
/// with the oldest in the most significant bit.
/// </summary>
/// <remarks>
/// <para>
/// A sample is the 24-bit word as a signed value divided by 2²³, which a 32-bit float holds exactly. The DAC sees DSD only if the samples reach
/// it untouched: no volume, resampling, dithering, mixing or conversion to fewer than 24 bits on the way. The markers keep alternating across
/// <see cref="Read"/> calls and seeks, so the output never has two equal markers in a row; the first frame has 0x05.
/// </para>
/// <para><see cref="Read"/> allocates nothing after the first call. The DoP decoder owns the DSD decoder and disposes it with itself.</para>
/// </remarks>
/// <example>
/// <code language="csharp">
/// using DopDecoder dop = new(DsfDecoder.Open(File.OpenRead("track.dsf")));
/// // Send dop.Read's samples to a DoP-capable DAC as 24-bit PCM at dop.SampleRate.
/// </code>
/// </example>
public sealed class DopDecoder : IAudioDecoder, IAudioTagSource
{
    /// <summary>The marker of the first frame and of every other one after it.</summary>
    public const byte FirstMarker = 0x05;

    /// <summary>The marker of the frames between those with <see cref="FirstMarker"/>.</summary>
    public const byte SecondMarker = 0xFA;

    private const float Scale = 1f / (1 << 23);

    private readonly DsdDecoder source;
    private readonly int channels;
    private byte[] bytes = [];
    private long position;
    private bool second;
    private bool disposed;

    /// <summary>Packs the DSD of <paramref name="source"/>, from its start, into DoP frames.</summary>
    /// <param name="source">The DSD decoder; the DoP decoder owns it from here and moves its DSD position (<see cref="DsdDecoder.ReadDsd"/>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is null.</exception>
    /// <exception cref="NotSupportedException">The DSD rate is not a multiple of 16.</exception>
    public DopDecoder(DsdDecoder source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.DsdRate % 16 != 0) throw new NotSupportedException($"A DSD rate of {source.DsdRate} Hz has no DoP rate.");
        this.source = source;
        channels = source.Channels;
        source.SeekDsd(0);
        TotalFrames = source.DsdBytesPerChannel / 2;
    }

    /// <summary>The PCM rate the frames are sent at: the DSD rate divided by 16.</summary>
    public int SampleRate => source.DsdRate / 16;

    /// <inheritdoc />
    public int Channels => channels;

    /// <inheritdoc />
    public int ChannelMask => ((IAudioDecoder)source).ChannelMask;

    /// <summary>The DoP frames: the DSD bytes per channel divided by 2 (an odd last byte is left out).</summary>
    public long TotalFrames { get; }

    /// <summary>The DSD file's tags.</summary>
    public AudioTags Tags => source.Tags;

    /// <summary>The DSD decoder being packed.</summary>
    public DsdDecoder Source => source;

    /// <inheritdoc />
    public int Read(Span<float> destination, int frames)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(frames);
        frames = (int)Math.Min(frames, TotalFrames - position);
        if (frames <= 0) return 0;
        if (destination.Length < (long)frames * channels) throw new ArgumentException("The destination is too small.", nameof(destination));
        if (bytes.Length < 2 * 1024 * channels) bytes = new byte[2 * 1024 * channels];
        int produced = 0;
        while (produced < frames)
        {
            int count = Math.Min(frames - produced, 1024);
            int got = source.ReadDsd(bytes, 2 * count) / 2;
            if (got == 0) break;
            for (int i = 0; i < got; i++)
            {
                int marker = second ? SecondMarker : FirstMarker;
                second = !second;
                for (int c = 0; c < channels; c++)
                {
                    // The older byte follows the marker: oldest sample in bit 15 of the data.
                    int word = marker << 16 | bytes[(2 * i) * channels + c] << 8 | bytes[(2 * i + 1) * channels + c];
                    destination[(produced + i) * channels + c] = (word << 8 >> 8) * Scale;
                }
            }
            produced += got;
        }
        position += produced;
        return produced;
    }

    /// <summary>Moves to DoP frame <paramref name="frame"/> (DSD sample 16 × frame); the markers carry on alternating from the last frame read.</summary>
    /// <param name="frame">The frame, from 0 to <see cref="TotalFrames"/>.</param>
    /// <returns>False when the frame is outside the stream.</returns>
    public bool Seek(long frame)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (frame < 0 || frame > TotalFrames || !source.SeekDsd(2 * frame)) return false;
        position = frame;
        return true;
    }

    /// <summary>Releases the decoder and the DSD decoder it packs.</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        source.Dispose();
    }
}
