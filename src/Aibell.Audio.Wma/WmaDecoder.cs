namespace Aibell.Audio.Wma;

/// <summary>
/// Windows Media Audio Standard in ASF (.wma, .asf): WMA 1 (v1, tag 0x0160) and WMA 2 to 9 Standard (v2, tag 0x0161), mono or stereo, with the
/// bit reservoir and variable block sizes. Format reference: the independent "Windows Media Audio bitstream specification" (first edition,
/// revision 1) and Microsoft's ASF specification. WMA Professional, Lossless and Voice, and protected (DRM) files, are refused with
/// <see cref="NotSupportedException"/>.
/// </summary>
public sealed class WmaDecoder : IAudioDecoder, IAudioTagSource
{
    // Packets in a row that fail before the stream is taken as damaged beyond use.
    private const int MaxConsecutiveErrors = 8;

    private readonly Stream stream;
    private readonly AsfReader reader;
    private readonly WmaStandardDecoder codec;
    private readonly byte[] packet;

    // For reservoir streams: the index of the first new frame of each codec packet read so far (the running sum of the counts K, Table 12).
    private readonly List<long> firstFrames = [0];

    // For streams that send the block lengths only at their start: the block state at the start of each codec packet decoded so far.
    private readonly List<int> blockStates = [-1];

    private int outputOffset;
    private int discard;
    private bool ended;
    private bool disposed;

    private WmaDecoder(Stream stream, AsfReader reader)
    {
        this.stream = stream;
        this.reader = reader;
        codec = new WmaStandardDecoder(reader.Format);
        packet = new byte[reader.Format.BlockAlign];
        TotalFrames = reader.DurationFrames;
    }

    /// <inheritdoc />
    public int SampleRate => codec.SampleRate;

    /// <inheritdoc />
    public int Channels => codec.Channels;

    /// <inheritdoc />
    public long TotalFrames { get; }

    /// <summary>The descriptor of the stream being decoded.</summary>
    public WmaFormat Format => reader.Format;

    /// <summary>
    /// The tags of the ASF header: the Content Description Object (title, author, copyright, description), the Extended Content Description
    /// Object (<c>WM/AlbumTitle</c>, <c>WM/Genre</c>, <c>WM/TrackNumber</c>, <c>WM/Picture</c>, ReplayGain…) and the Metadata Library Object
    /// in the Header Extension Object, where encoders put large pictures.
    /// </summary>
    public AudioTags Tags => reader.Tags;

    /// <summary>The number of the ASF stream being decoded (1–127), as <see cref="AsfMetadataItem.StreamNumber"/> gives it.</summary>
    public int StreamNumber => reader.StreamNumber;

    /// <summary>
    /// The attributes of single streams from the Metadata Object and Metadata Library Object (such as <c>IsVBR</c> or <c>WM/Language</c>), for
    /// every stream of the file, in file order; those with <see cref="StreamNumber"/> describe the stream being decoded. Empty when there are none.
    /// </summary>
    public IReadOnlyList<AsfMetadataItem> StreamAttributes => reader.StreamAttributes;

    /// <summary>The named jump points of the Marker Object (FFmpeg writes chapters as markers), in file order; empty when there are none.</summary>
    public IReadOnlyList<AsfMarker> Markers => reader.Markers;

    /// <summary>True when the bytes start an ASF file.</summary>
    /// <param name="head">The first bytes of the file; a few dozen are enough.</param>
    /// <returns>True when the bytes match; false says nothing about other formats.</returns>
    public static bool Sniff(ReadOnlySpan<byte> head) => AsfReader.Sniff(head);

    /// <summary>
    /// Reads the ASF header from the stream's current position (the stream must seek) and prepares the first WMA Standard audio stream.
    /// Throws <see cref="InvalidDataException"/> or <see cref="NotSupportedException"/>.
    /// </summary>
    /// <param name="stream">The file, positioned at its start. On success the decoder owns it and disposes it with itself; when opening fails the caller still owns it.</param>
    /// <returns>A decoder positioned at the first frame.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="InvalidDataException">The stream is not an ASF file or its headers are damaged.</exception>
    /// <exception cref="NotSupportedException">The stream cannot seek, the file is protected (DRM), or it holds no WMA Standard stream (WMA Professional, Lossless and Voice).</exception>
    /// <example>
    /// <code language="csharp">
    /// using WmaDecoder decoder = WmaDecoder.Open(File.OpenRead(path));
    /// float[] buffer = new float[4096 * decoder.Channels];
    /// while (decoder.Read(buffer, 4096) is int frames and &gt; 0)
    /// {
    ///     // Use buffer[..(frames * decoder.Channels)].
    /// }
    /// </code>
    /// </example>
    public static WmaDecoder Open(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek) throw new NotSupportedException("WMA: the stream cannot seek.");
        AsfReader reader = AsfReader.Open(stream);
        return new WmaDecoder(stream, reader);
    }

    /// <inheritdoc />
    public int Read(Span<float> destination, int frames)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        int channels = codec.Channels;
        if (destination.Length < frames * channels) throw new ArgumentException("The destination is too small.", nameof(destination));
        int produced = 0;
        while (produced < frames)
        {
            int available = codec.OutputFrames * codec.FrameLength - outputOffset;
            if (available <= 0)
            {
                if (ended || !DecodeNext()) break;
                continue;
            }
            if (discard > 0)
            {
                int skip = Math.Min(discard, available);
                outputOffset += skip;
                discard -= skip;
                continue;
            }
            int take = Math.Min(available, frames - produced);
            float[][] output = codec.Output;
            if (channels == 1)
            {
                output[0].AsSpan(outputOffset, take).CopyTo(destination[produced..]);
            }
            else
            {
                float[] left = output[0], right = output[1];
                Span<float> target = destination.Slice(produced * 2, take * 2);
                for (int i = 0; i < take; i++)
                {
                    target[2 * i] = left[outputOffset + i];
                    target[2 * i + 1] = right[outputOffset + i];
                }
            }
            outputOffset += take;
            produced += take;
        }
        return produced;
    }

    // Decodes the next codec packet into the codec's output; false at the end of the stream.
    private bool DecodeNext()
    {
        int errors = 0;
        while (true)
        {
            long index = reader.CodecPacketIndex;
            if (!reader.ReadCodecPacket(packet))
            {
                ended = true;
                outputOffset = 0;
                return codec.Drain();
            }
            RecordFrames(index, packet);
            if (reader.Discontinuity)
            {
                reader.Discontinuity = false;
                codec.Reset(codec.CarriesBlockState ? codec.BlockState : -1);
            }
            outputOffset = 0;
            try
            {
                codec.DecodePacket(packet);
                RecordBlockState(index);
                return true;
            }
            catch (InvalidDataException)
            {
                // A damaged packet: drop what it carried and start again cleanly from the next one (keeping the block lengths where they carry).
                codec.Reset(codec.CarriesBlockState ? codec.BlockState : -1);
                RecordBlockState(index);
                if (++errors >= MaxConsecutiveErrors) throw;
            }
        }
    }

    private void RecordBlockState(long index)
    {
        if (codec.CarriesBlockState && index == blockStates.Count - 1) blockStates.Add(codec.BlockState);
    }

    // Decodes forward from the last packet whose block state is known until packet target's is (or the data ends).
    private void LearnBlockStates(long target)
    {
        int start = blockStates.Count - 1;
        if (!reader.SeekToCodecPacket(start, packet)) return;
        codec.Reset(blockStates[start]);
        while (blockStates.Count - 1 < target)
        {
            long index = reader.CodecPacketIndex;
            if (!reader.ReadCodecPacket(packet)) return;
            try
            {
                codec.DecodePacket(packet);
            }
            catch (InvalidDataException)
            {
                codec.Reset(codec.BlockState);
            }
            RecordBlockState(index);
        }
    }

    private void RecordFrames(long index, ReadOnlySpan<byte> data)
    {
        if (!codec.UsesReservoir || index != firstFrames.Count - 1) return;
        firstFrames.Add(firstFrames[^1] + codec.CompletedFrames(data));
    }

    /// <inheritdoc />
    public bool Seek(long frame)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (frame < 0) return false;
        long target = frame / codec.FrameLength;
        long packetIndex;
        if (!codec.UsesReservoir)
        {
            packetIndex = target;
            if (codec.CarriesBlockState && blockStates.Count - 1 < packetIndex) LearnBlockStates(packetIndex);
        }
        else
        {
            // Learn the frame counts of packets up to the one holding the target frame, reading packet headers only.
            if (firstFrames[^1] <= target)
            {
                if (!reader.SeekToCodecPacket(firstFrames.Count - 1, packet)) return false;
                while (firstFrames[^1] <= target)
                {
                    long index = reader.CodecPacketIndex;
                    if (!reader.ReadCodecPacket(packet)) break;
                    RecordFrames(index, packet);
                }
            }
            // The last packet whose first new frame is not after the target.
            int low = 0, high = firstFrames.Count - 2;
            if (high < 0) return false;
            while (low < high)
            {
                int middle = (low + high + 1) / 2;
                if (firstFrames[middle] <= target) low = middle;
                else high = middle - 1;
            }
            packetIndex = low;
        }
        if (!reader.SeekToCodecPacket(packetIndex, packet))
        {
            // Past the end: nothing more to read.
            codec.Reset();
            outputOffset = 0;
            discard = 0;
            ended = true;
            return true;
        }
        long first = codec.UsesReservoir ? firstFrames[(int)packetIndex] : packetIndex;
        codec.Reset(codec.CarriesBlockState && packetIndex < blockStates.Count ? blockStates[(int)packetIndex] : -1);
        outputOffset = 0;
        // After a reset the codec drops its first frames again, so its output starts at the first new frame's own start.
        discard = (int)Math.Min(int.MaxValue, frame - first * codec.FrameLength);
        ended = false;
        return true;
    }

    /// <summary>Releases the decoder and disposes the stream it reads.</summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        stream.Dispose();
    }
}
