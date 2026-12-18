namespace Aibell.Audio.Qcelp;

/// <summary>
/// QCELP 13K packets holding one or more frames back to back, each a rate octet followed by the frame's bytes (RFC 2658 section 3.2): the data
/// of a .qcp file (RFC 3625) and the samples of an MP4 / 3G2 track (3GPP2 C.S0050-B section 8.4.6). 8 kHz mono, 160 samples a frame. A frame
/// with a rate octet the standard does not define, or cut short, ends the packet, which is then damaged and plays as silence. Seeking decodes
/// <see cref="SeekPreRollFrames"/> before the target.
/// </summary>
public sealed class QcelpPacketCodec : IPacketCodec
{
    /// <summary>
    /// Frames decoded and dropped before a seek target: 1 s (50 frames), after which the decoder's state (the filter memories, the smoothed LSP
    /// frequencies and gains, the postfilter's gain) matches that of a decode from the start to within 2^-16 on the test signals.
    /// </summary>
    public const int SeekPreRollFrames = 50 * QcelpFrameDecoder.FrameSamples;

    private readonly QcelpFrameDecoder decoder = new();
    private readonly int frameStride;

    /// <param name="maxPacketFrames">The most QCELP frames one packet holds; any after them are not decoded.</param>
    /// <param name="frameStride">For fixed-rate data, the bytes every frame takes with its rate octet (a .qcp file's packet-size); 0 when each
    /// frame takes its rate's size.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxPacketFrames"/> is less than 1, or <paramref name="frameStride"/> is negative.</exception>
    public QcelpPacketCodec(int maxPacketFrames, int frameStride = 0)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxPacketFrames, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(frameStride);
        MaxPacketFrames = maxPacketFrames * QcelpFrameDecoder.FrameSamples;
        this.frameStride = frameStride;
    }

    /// <inheritdoc />
    /// <value>Always 8000.</value>
    public int SampleRate => 8000;

    /// <inheritdoc />
    /// <value>Always 1.</value>
    public int Channels => 1;

    /// <inheritdoc />
    public int MaxPacketFrames { get; }

    /// <inheritdoc />
    public int PreRollPackets => 1;

    /// <inheritdoc />
    /// <value><see cref="SeekPreRollFrames"/>.</value>
    public int PreRollFrames => SeekPreRollFrames;

    /// <inheritdoc />
    public void Reset() => decoder.Reset();

    /// <summary>The bytes a frame takes in a packet, its rate octet included, or -1 when the octet is not a rate the standard defines.</summary>
    /// <param name="rate">The rate octet.</param>
    /// <returns>35, 17, 8, 4 or 1 byte (8 for the reserved octet 5); -1 otherwise.</returns>
    public static int FrameSize(byte rate) => QcelpFrameDecoder.FrameBytes(rate) is int bytes and >= 0 ? bytes + 1 : -1;

    /// <inheritdoc />
    public int Decode(ReadOnlySpan<byte> packet, Span<float> output)
    {
        int frames = 0, limit = MaxPacketFrames / QcelpFrameDecoder.FrameSamples;
        while (packet.Length > 0 && frames < limit)
        {
            int size = FrameSize(packet[0]);
            int stride = frameStride > 0 ? frameStride : size;
            if (size < 0 || stride < size || packet.Length < size) return -1;
            decoder.Decode((QcelpRate)packet[0], packet[1..size], output.Slice(frames * QcelpFrameDecoder.FrameSamples, QcelpFrameDecoder.FrameSamples));
            packet = packet[Math.Min(stride, packet.Length)..];
            frames++;
        }
        return frames * QcelpFrameDecoder.FrameSamples;
    }
}
