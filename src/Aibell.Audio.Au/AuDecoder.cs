using System.Buffers.Binary;

namespace Aibell.Audio.Au;

/// <summary>
/// Sun audio file reader (<c>.au</c>): μ-law and A-law, signed big-endian integer PCM of 8, 16, 24 and 32 bits, IEEE float of 32 and 64
/// bits, and CCITT G.721 and G.723 ADPCM (encodings 23, 25 and 26) decoded by ITU-T G.726. Works on forward-only streams (an unknown data size
/// runs to the end of the stream) and seeks exactly when the stream can seek (G.721 and G.723 from a decoder state saved while decoding).
/// Format reference: Sun Microsystems' <c>audio_filehdr.h</c> and audio file format manual page, as the Open Group publishes them; for the bit
/// order of the ADPCM codes, Sun's public-domain G.72x reference decoder (sample code, not a format specification); ITU-T G.711 and G.726
/// (with Annex A and Corrigendum 1).
/// </summary>
/// <remarks>
/// <para>
/// The header holds the data offset, the data size (<c>0xFFFFFFFF</c> when unknown, as when a file was written to a pipe), the encoding, the
/// sample rate and the channels, all big-endian. Between the 24-byte header and the data lies an annotation field whose contents the format
/// leaves undefined; <see cref="Annotation"/> exposes it.
/// </para>
/// <para>
/// G.721 and G.723 data is one channel of codes packed least significant bit first, as Sun's reference decoder reads them; no source says how
/// codes of several channels would interleave, so ADPCM files of more than one channel are refused. The ADPCM output is the 14-bit uniform
/// PCM of G.726 Annex A. Other encodings (G.722, and every encoding outside Sun's published list) throw <see cref="NotSupportedException"/>.
/// </para>
/// </remarks>
public sealed class AuDecoder : IAudioDecoder
{
    /// <summary>The longest header (data offset) accepted, annotation included.</summary>
    public const int MaxHeaderBytes = 1024 * 1024;

    /// <summary>The longest annotation kept in <see cref="Annotation"/>; a longer one is cut.</summary>
    public const int MaxAnnotationBytes = 64 * 1024;

    private const int HeaderBytes = 24;
    private const uint Magic = 0x2E736E64;
    private const uint UnknownSize = 0xFFFFFFFF;
    private const int RawBufferBytes = 32 * 1024;

    // A G.72x pseudo-block holds this many codes: a whole number of bytes for every code size, so each block starts on a code.
    private const int CodesPerBlock = 512;

    private readonly Stream stream;
    private readonly int blockAlign;
    private readonly SampleKind kind;
    private readonly byte[] raw;
    private readonly long dataStart;
    private readonly long dataLength;
    private readonly bool sizeKnown;
    private readonly bool canSeek;
    private readonly BlockCodec? codec;
    private long dataRemaining;
    private int rawLength;
    private int rawOffset;
    private bool disposed;

    private enum SampleKind { MuLaw, ALaw, Int8, Int16, Int24, Int32, Float32, Float64, Adpcm }

    private AuDecoder(Stream stream, int sampleRate, int channels, int encoding, SampleKind kind, int blockAlign, long dataStart, long dataLength,
        bool sizeKnown, long totalFrames, BlockCodec? codec, byte[] annotation)
    {
        this.stream = stream;
        SampleRate = sampleRate;
        Channels = channels;
        Encoding = encoding;
        this.kind = kind;
        this.blockAlign = blockAlign;
        this.dataStart = dataStart;
        this.dataLength = dataLength;
        dataRemaining = dataLength;
        this.sizeKnown = sizeKnown;
        this.codec = codec;
        TotalFrames = totalFrames;
        Annotation = annotation;
        raw = new byte[Math.Max(1, RawBufferBytes / blockAlign) * blockAlign];
        canSeek = StreamLength.TryGet(stream, out _);
    }

    /// <inheritdoc />
    public int SampleRate { get; }

    /// <inheritdoc />
    public int Channels { get; }

    /// <inheritdoc />
    public long TotalFrames { get; }

    /// <summary>The encoding field of the header (1 μ-law, 2 to 5 linear PCM, 6 and 7 float, 23 G.721, 25 and 26 G.723, 27 A-law).</summary>
    public int Encoding { get; }

    /// <summary>
    /// The annotation field between the header and the data, as stored (usually text ended by a zero byte, but the format leaves it undefined);
    /// empty when there is none, and cut to <see cref="MaxAnnotationBytes"/>.
    /// </summary>
    public ReadOnlyMemory<byte> Annotation { get; }

    /// <summary>True when the bytes start a Sun audio file: the <c>.snd</c> magic number and a data offset of at least 24.</summary>
    /// <param name="head">The first bytes of the file; 8 are enough.</param>
    /// <returns>True when the bytes match; false says nothing about other formats.</returns>
    public static bool Sniff(ReadOnlySpan<byte> head) =>
        head.Length >= 8 && BinaryPrimitives.ReadUInt32BigEndian(head) == Magic && BinaryPrimitives.ReadUInt32BigEndian(head[4..]) >= HeaderBytes;

    /// <summary>Reads the header and leaves the stream at the first sample.</summary>
    /// <param name="stream">The file, positioned at its start. On success the decoder owns it and disposes it with itself; when opening fails the caller still owns it.</param>
    /// <returns>A decoder positioned at the first frame.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="InvalidDataException">The stream is not a Sun audio file or its header is damaged.</exception>
    /// <exception cref="NotSupportedException">The file uses an encoding the decoder does not implement, or ADPCM of more than one channel.</exception>
    /// <example>
    /// <code language="csharp">
    /// using AuDecoder decoder = AuDecoder.Open(File.OpenRead(path));
    /// float[] buffer = new float[4096 * decoder.Channels];
    /// while (decoder.Read(buffer, 4096) is int frames and &gt; 0)
    /// {
    ///     // Use buffer[..(frames * decoder.Channels)].
    /// }
    /// </code>
    /// </example>
    public static AuDecoder Open(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        Span<byte> header = stackalloc byte[HeaderBytes];
        ReadExactly(stream, header);
        if (!Sniff(header)) throw new InvalidDataException("This is not a Sun audio file.");
        uint offset = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
        uint size = BinaryPrimitives.ReadUInt32BigEndian(header[8..]);
        uint encoding = BinaryPrimitives.ReadUInt32BigEndian(header[12..]);
        uint sampleRate = BinaryPrimitives.ReadUInt32BigEndian(header[16..]);
        uint channels = BinaryPrimitives.ReadUInt32BigEndian(header[20..]);
        if (offset > MaxHeaderBytes) throw new InvalidDataException("The Sun audio data offset is too large.");
        if (sampleRate is < 1 or > 768000 || channels is < 1 or > 64) throw new InvalidDataException("The Sun audio format is invalid.");

        (SampleKind kind, int width) = encoding switch
        {
            1 => (SampleKind.MuLaw, 1),
            2 => (SampleKind.Int8, 1),
            3 => (SampleKind.Int16, 2),
            4 => (SampleKind.Int24, 3),
            5 => (SampleKind.Int32, 4),
            6 => (SampleKind.Float32, 4),
            7 => (SampleKind.Float64, 8),
            23 => (SampleKind.Adpcm, 4),
            25 => (SampleKind.Adpcm, 3),
            26 => (SampleKind.Adpcm, 5),
            27 => (SampleKind.ALaw, 1),
            _ => throw new NotSupportedException($"Sun audio encoding {encoding} is not supported."),
        };
        if (kind == SampleKind.Adpcm && channels != 1) throw new NotSupportedException("G.721 and G.723 Sun audio files of more than one channel are not supported.");

        // The annotation: keep the first MaxAnnotationBytes and skip the rest.
        int annotationLength = (int)offset - HeaderBytes;
        byte[] annotation = new byte[Math.Min(annotationLength, MaxAnnotationBytes)];
        ReadExactly(stream, annotation);
        Skip(stream, annotationLength - annotation.Length);

        bool known = size != UnknownSize;
        long length = known ? size : long.MaxValue;
        if (StreamLength.TryGet(stream, out long streamLength))
        {
            long available = Math.Max(0, streamLength - offset);
            length = known ? Math.Min(length, available) : available;
            known = true;
        }

        if (kind == SampleKind.Adpcm)
        {
            int bits = width;
            int block = bits * CodesPerBlock / 8;
            long total = known ? length * 8 / bits : -1;
            G72xCodec g72x = new(1, bits, block, 0, known ? length : -1, leastSignificantFirst: true);
            return new AuDecoder(stream, (int)sampleRate, 1, (int)encoding, kind, block, offset, length, known, total, g72x, annotation);
        }
        int align = width * (int)channels;
        long frames = known ? length / align : -1;
        if (known) length = frames * align;
        return new AuDecoder(stream, (int)sampleRate, (int)channels, (int)encoding, kind, align, offset, length, known, frames, null, annotation);
    }

    /// <inheritdoc />
    public int Read(Span<float> destination, int frames)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (codec is not null) return ReadBlocks(destination, frames);
        int produced = 0;
        while (produced < frames)
        {
            if (rawLength - rawOffset < blockAlign && !Refill()) break;
            int count = Math.Min((rawLength - rawOffset) / blockAlign, frames - produced);
            Convert(raw.AsSpan(rawOffset, count * blockAlign), destination.Slice(produced * Channels, count * Channels));
            rawOffset += count * blockAlign;
            produced += count;
        }
        return produced;
    }

    /// <inheritdoc />
    public bool Seek(long frame)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!canSeek || frame < 0) return false;
        if (TotalFrames >= 0 && frame > TotalFrames) frame = TotalFrames;
        long bytes = codec is not null ? codec.Seek(frame) * blockAlign : frame * blockAlign;
        stream.Seek(dataStart + bytes, SeekOrigin.Begin);
        dataRemaining = Math.Max(0, dataLength - bytes);
        rawLength = rawOffset = 0;
        return true;
    }

    /// <summary>Releases the decoder and the stream it reads.</summary>
    public void Dispose()
    {
        disposed = true;
        stream.Dispose();
    }

    // Reads the next bytes of the data into the buffer: whole frames for PCM, and for ADPCM whole blocks except the data's last, shorter one.
    private bool Refill()
    {
        rawOffset = rawLength = 0;
        if (dataRemaining <= 0) return false;
        int want = (int)Math.Min(raw.Length, dataRemaining);
        int total = 0;
        while (total < want)
        {
            int read = stream.Read(raw, total, want - total);
            if (read <= 0) break;
            total += read;
        }
        if (codec is null) total -= total % blockAlign;
        if (total < want) dataRemaining = 0;
        else if (sizeKnown) dataRemaining -= total;
        if (total == 0)
        {
            dataRemaining = 0;
            return false;
        }
        rawLength = total;
        return true;
    }

    private int ReadBlocks(Span<float> destination, int frames)
    {
        BlockCodec blocks = codec!;
        int produced = 0;
        while (produced < frames)
        {
            if (blocks.Available == 0)
            {
                if (rawOffset >= rawLength && !Refill()) break;
                int length = Math.Min(blockAlign, rawLength - rawOffset);
                bool loaded = blocks.Load(raw.AsSpan(rawOffset, length));
                rawOffset += length;
                if (!loaded) break;
                continue;
            }
            produced += blocks.Take(destination[(produced * Channels)..], frames - produced);
        }
        return produced;
    }

    private void Convert(ReadOnlySpan<byte> source, Span<float> destination)
    {
        int samples = destination.Length;
        switch (kind)
        {
            case SampleKind.MuLaw:
                for (int i = 0; i < samples; i++) destination[i] = G711.MuLaw[source[i]];
                break;
            case SampleKind.ALaw:
                for (int i = 0; i < samples; i++) destination[i] = G711.ALaw[source[i]];
                break;
            case SampleKind.Int8:
                for (int i = 0; i < samples; i++) destination[i] = (sbyte)source[i] * (1f / 128f);
                break;
            case SampleKind.Int16:
                for (int i = 0; i < samples; i++) destination[i] = BinaryPrimitives.ReadInt16BigEndian(source[(2 * i)..]) * (1f / 32768f);
                break;
            case SampleKind.Int24:
                for (int i = 0; i < samples; i++) destination[i] = ((sbyte)source[3 * i] << 16 | source[3 * i + 1] << 8 | source[3 * i + 2]) * (1f / 8388608f);
                break;
            case SampleKind.Int32:
                for (int i = 0; i < samples; i++) destination[i] = BinaryPrimitives.ReadInt32BigEndian(source[(4 * i)..]) * (1f / 2147483648f);
                break;
            case SampleKind.Float32:
                for (int i = 0; i < samples; i++)
                {
                    float v = BinaryPrimitives.ReadSingleBigEndian(source[(4 * i)..]);
                    destination[i] = float.IsFinite(v) ? v : 0f;
                }
                break;
            default:
                for (int i = 0; i < samples; i++)
                {
                    double v = BinaryPrimitives.ReadDoubleBigEndian(source[(8 * i)..]);
                    destination[i] = double.IsFinite(v) ? (float)v : 0f;
                }
                break;
        }
    }

    private static void ReadExactly(Stream stream, Span<byte> buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int read = stream.Read(buffer[total..]);
            if (read <= 0) throw new InvalidDataException("The Sun audio file ends inside its header.");
            total += read;
        }
    }

    private static void Skip(Stream stream, long count)
    {
        if (count <= 0) return;
        if (StreamLength.TryGet(stream, out _))
        {
            stream.Seek(count, SeekOrigin.Current);
            return;
        }
        Span<byte> trash = stackalloc byte[512];
        while (count > 0)
        {
            int read = stream.Read(trash[..(int)Math.Min(count, trash.Length)]);
            if (read <= 0) throw new InvalidDataException("The Sun audio file ends inside its header.");
            count -= read;
        }
    }
}
