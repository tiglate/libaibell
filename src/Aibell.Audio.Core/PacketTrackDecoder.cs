namespace Aibell.Audio;

/// <summary>A codec that turns the packets of one track into interleaved float PCM, packet by packet.</summary>
/// <remarks>
/// Implement this to add a codec to the containers built on <see cref="PacketTrackDecoder"/> (MP4, Matroska): the container finds the packets,
/// the codec decodes them.
/// </remarks>
public interface IPacketCodec
{
    /// <summary>The sample rate of the decoded audio in hertz.</summary>
    int SampleRate { get; }

    /// <summary>The number of interleaved channels the codec produces.</summary>
    int Channels { get; }

    /// <summary>The most frames one packet can produce.</summary>
    int MaxPacketFrames { get; }

    /// <summary>Packets to decode and drop before a seek target's packet, at the least.</summary>
    int PreRollPackets { get; }

    /// <summary>Frames to decode and drop before a seek target, at the least (the codec's convergence time).</summary>
    int PreRollFrames { get; }

    /// <summary>Forgets the state carried between packets (after a seek).</summary>
    void Reset();

    /// <summary>Decodes a packet into <paramref name="output"/> (interleaved). Returns the frames produced, or a negative number for a damaged packet.</summary>
    /// <param name="packet">The packet's bytes.</param>
    /// <param name="output">Room for <see cref="MaxPacketFrames"/> × <see cref="Channels"/> floats.</param>
    /// <returns>The frames written to <paramref name="output"/>; a negative number when the packet is damaged.</returns>
    int Decode(ReadOnlySpan<byte> packet, Span<float> output);
}

/// <summary>A packet codec that can start a seek exactly at an earlier packet, from a state it saved while decoding (GSM 06.10).</summary>
public interface IResumablePacketCodec : IPacketCodec
{
    /// <summary>
    /// After <see cref="IPacketCodec.Reset"/>, for a seek whose target is in packet <paramref name="target"/>: the packet to decode from, the
    /// codec's state set up for it, or -1 to back off by the pre-roll instead.
    /// </summary>
    /// <param name="target">The index of the packet holding the seek target.</param>
    /// <returns>The index of the packet to decode from, at most <paramref name="target"/>; or -1.</returns>
    int ResumeAt(int target);

    /// <summary>Called before packet <paramref name="index"/> decodes.</summary>
    /// <param name="index">The index of the packet about to decode.</param>
    void BeforePacket(int index);
}

/// <summary>
/// Plays a track whose packets are all known in advance (an MP4 sample table, the blocks of a Matroska file): packet i is at
/// <c>offsets[i]</c>, <c>sizes[i]</c> bytes long, and its audio covers media frames [<c>starts[i]</c>, <c>starts[i + 1]</c>). The presentation
/// is the media frames [<c>presentStart</c>, <c>presentStart + presentLength</c>). Seeking decodes the codec's pre-roll before the target, so it
/// lands on the same samples as playing from the start (exactly for codecs whose state converges within it), or, for an
/// <see cref="IResumablePacketCodec"/>, decodes on from the earlier packet where the codec restores a saved state. A damaged packet becomes silence
/// of its length. An encrypted track decrypts each packet with its <see cref="Decryptor"/> before the codec sees it. Decoding allocates nothing
/// once the decoder is made.
/// </summary>
/// <example>
/// Playing a codec of your own from a packet table you have built:
/// <code language="csharp">
/// long[] offsets = [44, 1068, 2092];
/// int[] sizes = [1024, 1024, 980];
/// long[] starts = [0, 1152, 2304, 3456]; // one more entry than packets
/// using PacketTrackDecoder decoder = new(stream, myCodec, offsets, sizes, starts, presentStart: 0, presentLength: 3456);
/// </code>
/// </example>
public sealed class PacketTrackDecoder : IAudioDecoder, IAudioTagSource
{
    private readonly Stream stream;
    private readonly IPacketCodec codec;
    private readonly IResumablePacketCodec? resumable;
    private readonly long[] offsets;
    private readonly int[] sizes;
    private readonly long[] starts;
    private readonly byte[] prefix;
    private readonly long presentStart;
    private readonly byte[] packet;
    private readonly float[] pcm;
    private int next;
    private int pcmStart;
    private int pcmEnd;
    private long position;
    private bool disposed;

    /// <param name="stream">The file, seekable; disposed with the decoder.</param>
    /// <param name="codec">The track's codec.</param>
    /// <param name="offsets">File offset of each packet.</param>
    /// <param name="sizes">Size of each packet.</param>
    /// <param name="starts">Media frame where each packet's audio starts, followed by the end of the media (one more entry than packets).</param>
    /// <param name="presentStart">The first media frame presented.</param>
    /// <param name="presentLength">The number of frames presented (cut to the media).</param>
    /// <param name="prefix">Bytes the container stripped from the start of every packet (Matroska header stripping), or null.</param>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> or <paramref name="codec"/> is null.</exception>
    /// <exception cref="NotSupportedException"><paramref name="stream"/> cannot seek.</exception>
    /// <exception cref="ArgumentException">The lengths of the packet tables do not match.</exception>
    public PacketTrackDecoder(Stream stream, IPacketCodec codec, long[] offsets, int[] sizes, long[] starts, long presentStart, long presentLength, byte[]? prefix = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(codec);
        if (!stream.CanSeek) throw new NotSupportedException("This decoder needs a seekable stream.");
        if (sizes.Length != offsets.Length || starts.Length != offsets.Length + 1) throw new ArgumentException("The packet tables do not match.");
        this.stream = stream;
        this.codec = codec;
        resumable = codec as IResumablePacketCodec;
        this.offsets = offsets;
        this.sizes = sizes;
        this.starts = starts;
        this.prefix = prefix ?? [];
        long mediaEnd = starts[^1];
        this.presentStart = Math.Clamp(presentStart, 0, mediaEnd);
        TotalFrames = Math.Clamp(presentLength, 0, mediaEnd - this.presentStart);
        packet = new byte[this.prefix.Length + (sizes.Length == 0 ? 1 : Math.Max(1, sizes.Max()))];
        this.prefix.CopyTo(packet, 0);
        pcm = new float[codec.MaxPacketFrames * codec.Channels];
        Seek(0);
    }

    /// <inheritdoc />
    public int SampleRate => codec.SampleRate;

    /// <inheritdoc />
    public int Channels => codec.Channels;

    /// <inheritdoc />
    public long TotalFrames { get; }

    /// <summary>The tags of the file the track came from, as the container reader set them; <see cref="AudioTags.Empty"/> by default.</summary>
    public AudioTags Tags { get; init; } = AudioTags.Empty;

    /// <summary>
    /// Decrypts each packet (after the stripped prefix) before it is decoded, for an encrypted track; null for a clear one. A packet it cannot
    /// decrypt is damaged. Disposed with the decoder when it is <see cref="IDisposable"/>.
    /// </summary>
    public IPacketDecryptor? Decryptor { get; init; }

    /// <inheritdoc />
    public int Read(Span<float> destination, int frames)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        int channels = codec.Channels;
        int produced = 0;
        while (produced < frames && position < TotalFrames)
        {
            if (pcmStart >= pcmEnd && !DecodeNext()) break;
            int take = (int)Math.Min(Math.Min(frames - produced, pcmEnd - pcmStart), TotalFrames - position);
            pcm.AsSpan(pcmStart * channels, take * channels).CopyTo(destination[(produced * channels)..]);
            pcmStart += take;
            produced += take;
            position += take;
        }
        return produced;
    }

    /// <inheritdoc />
    public bool Seek(long frame)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (frame < 0 || frame > TotalFrames) return false;
        position = frame;
        pcmStart = pcmEnd = 0;
        codec.Reset();
        if (offsets.Length == 0) return true;
        long target = presentStart + frame;
        int index = PacketAt(target);
        if (resumable?.ResumeAt(index) is int from and >= 0)
        {
            next = Math.Min(from, index);
            return true;
        }
        // Back off by the codec's pre-roll: so many packets, and so many frames, before the target's packet.
        int first = Math.Max(0, index - codec.PreRollPackets);
        while (first > 0 && target - starts[first] < codec.PreRollFrames) first--;
        next = first;
        return true;
    }

    /// <summary>Disposes the codec and the <see cref="Decryptor"/> (when they are <see cref="IDisposable"/>) and the stream.</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        (codec as IDisposable)?.Dispose();
        (Decryptor as IDisposable)?.Dispose();
        stream.Dispose();
    }

    // The packet whose audio holds media frame `frame` (the last one when it is past the end).
    private int PacketAt(long frame)
    {
        int low = 0, high = offsets.Length - 1;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (starts[middle] <= frame) low = middle;
            else high = middle - 1;
        }
        return low;
    }

    // Decodes the next packet, dropping what precedes the wanted frame. False at the end of the packets.
    private bool DecodeNext()
    {
        while (next < offsets.Length)
        {
            int index = next++;
            int expected = (int)Math.Clamp(starts[index + 1] - starts[index], 0, codec.MaxPacketFrames);
            int frames;
            try
            {
                int size = sizes[index];
                resumable?.BeforePacket(index);
                if (stream.Position != offsets[index]) stream.Seek(offsets[index], SeekOrigin.Begin);
                stream.ReadExactly(packet.AsSpan(prefix.Length, size));
                frames = Decryptor is null || Decryptor.TryDecrypt(index, packet.AsSpan(prefix.Length, size)) ? codec.Decode(packet.AsSpan(0, prefix.Length + size), pcm) : -1;
            }
            catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException or IndexOutOfRangeException or ArgumentException)
            {
                frames = -1;
            }
            if (frames < 0)
            {
                // A damaged packet: silence of the length the index gives it.
                frames = expected;
                pcm.AsSpan(0, frames * codec.Channels).Clear();
            }
            // A packet's audio ends where the next one's starts (the first packet after a reset gives less, or nothing: its overlap is missing);
            // a packet that gives more than its share (a last sample the table shortens) starts where it starts.
            long outputStart = frames <= expected ? starts[index + 1] - frames : starts[index];
            long wanted = presentStart + position;
            pcmStart = (int)Math.Clamp(wanted - outputStart, 0, frames);
            pcmEnd = frames;
            if (pcmStart < pcmEnd) return true;
        }
        return false;
    }
}
