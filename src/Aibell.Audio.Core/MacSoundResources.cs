using System.Buffers.Binary;

namespace Aibell.Audio;

/// <summary>An <c>'snd '</c> resource of a Classic Mac OS resource fork.</summary>
/// <param name="Id">The resource ID.</param>
/// <param name="Name">The resource name, or null when it has none. Characters outside ASCII (Mac OS Roman) read as U+FFFD.</param>
public sealed record MacSoundResource(short Id, string? Name);

/// <summary>
/// Plays the sampled sounds of Classic Mac OS <c>'snd '</c> resources (Inside Macintosh: Sound, chapter 2, "Sound Storage Formats" and
/// "Sound Header Records"): format 1 and format 2 resources whose first <c>soundCmd</c> or <c>bufferCmd</c> points into the resource at a
/// standard, extended or compressed sound header. Uncompressed samples and MACE 3:1 and 6:1 are decoded.
/// </summary>
/// <remarks>
/// <para>
/// Resource forks are rarely seen bare off a Mac. They are read from an AppleSingle or AppleDouble file (RFC 1740, Appendices A and B:
/// entry 2 is the resource fork), from a MacBinary file (the MacBinary II description: a 128-byte header, the data fork padded to a multiple
/// of 128 bytes, then the resource fork; the header CRC is not checked) or as a bare resource fork, whose layout is that of Inside Macintosh:
/// More Macintosh Toolbox, "Resource File Format" (a resource header, the resource data and the resource map with its type and reference
/// lists). <see cref="OpenResource"/> takes the bytes of one <c>'snd '</c> resource.
/// </para>
/// <para>
/// The book gives sound resource samples as offset binary at every width. Samples of 8 bits are read that way; wider ones (an extended
/// header's <c>sampleSize</c> of 9 to 32 bits) are read as big-endian two's complement, as the resources that use them are written, against
/// the book. A compressed header's <c>numFrames</c> is taken as a count of packets (one packet a channel), and no more are read than the
/// resource holds, so a count of samples gives the same result. Commands other than the first that carries sound (the square-wave
/// commands of a system beep, for instance) are not played, and a resource that has none is refused. The whole file is read into memory, up
/// to <see cref="MaxFileBytes"/>, and the stream is not kept: the caller still owns it.
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp">
/// // A System 7 sound file copied off a Mac as MacBinary.
/// using FileStream file = File.OpenRead("Wild Eep.bin");
/// foreach (MacSoundResource sound in MacSoundResources.List(file))
/// {
///     Console.WriteLine($"{sound.Id} {sound.Name}");
/// }
/// file.Position = 0;
/// using IAudioDecoder decoder = MacSoundResources.Open(file);
/// </code>
/// </example>
public static class MacSoundResources
{
    /// <summary>The largest file read: 64 MiB, more than the 16 MiB of resource data a resource fork can address.</summary>
    public const int MaxFileBytes = 64 << 20;

    private const uint SoundType = 0x736E6420; // 'snd '
    private const uint AppleSingleMagic = 0x00051600, AppleDoubleMagic = 0x00051607;
    private const int ResourceForkEntry = 2;
    private const int MacBinaryHeader = 128;
    private const int MaxMacBinaryFork = 0x007FFFFF;

    /// <summary>
    /// True when the bytes start an AppleSingle or AppleDouble file (RFC 1740) or a MacBinary header with a resource fork. A bare resource
    /// fork has no signature and is not recognized.
    /// </summary>
    /// <param name="head">The first bytes of the file; 128 are enough.</param>
    /// <returns>True when the bytes match; false says nothing about other formats.</returns>
    public static bool Sniff(ReadOnlySpan<byte> head) => IsAppleSingleOrDouble(head) || IsMacBinary(head);

    /// <summary>The <c>'snd '</c> resources of the file's resource fork, in the order of its reference list.</summary>
    /// <param name="stream">An AppleSingle, AppleDouble or MacBinary file, or a bare resource fork, positioned at its start. It is read, not disposed.</param>
    /// <returns>The sound resources; empty when the fork has none.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="InvalidDataException">The file holds no readable resource fork.</exception>
    /// <exception cref="NotSupportedException">The file is larger than <see cref="MaxFileBytes"/>.</exception>
    public static IReadOnlyList<MacSoundResource> List(Stream stream)
    {
        byte[] fork = ReadFork(stream, out int start, out int length);
        return [.. Sounds(fork.AsSpan(start, length)).Select(s => new MacSoundResource(s.Id, s.Name))];
    }

    /// <summary>Opens the first <c>'snd '</c> resource of the file's resource fork that holds a sampled sound.</summary>
    /// <param name="stream">An AppleSingle, AppleDouble or MacBinary file, or a bare resource fork, positioned at its start. It is read, not disposed.</param>
    /// <returns>A decoder positioned at the first frame.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="InvalidDataException">The file holds no readable resource fork, or the sound is damaged.</exception>
    /// <exception cref="NotSupportedException">No sound resource holds a sampled sound this class decodes, or the file is too large.</exception>
    public static IAudioDecoder Open(Stream stream)
    {
        byte[] fork = ReadFork(stream, out int start, out int length);
        Exception? first = null;
        foreach ((_, _, int at, int size) in Sounds(fork.AsSpan(start, length)))
        {
            try
            {
                return OpenResource(fork.AsSpan(start + at, size));
            }
            catch (Exception exception) when (exception is NotSupportedException or InvalidDataException)
            {
                first ??= exception;
            }
        }
        throw first ?? new NotSupportedException("The resource fork holds no 'snd ' resource.");
    }

    /// <summary>Opens the <c>'snd '</c> resource with ID <paramref name="id"/> of the file's resource fork.</summary>
    /// <param name="stream">An AppleSingle, AppleDouble or MacBinary file, or a bare resource fork, positioned at its start. It is read, not disposed.</param>
    /// <param name="id">The resource ID (<see cref="MacSoundResource.Id"/>).</param>
    /// <returns>A decoder positioned at the first frame.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="ArgumentException">The fork has no <c>'snd '</c> resource with that ID.</exception>
    /// <exception cref="InvalidDataException">The file holds no readable resource fork, or the sound is damaged.</exception>
    /// <exception cref="NotSupportedException">The resource holds no sampled sound this class decodes, or the file is too large.</exception>
    public static IAudioDecoder Open(Stream stream, short id)
    {
        byte[] fork = ReadFork(stream, out int start, out int length);
        foreach ((short soundId, _, int at, int size) in Sounds(fork.AsSpan(start, length)))
        {
            if (soundId == id) return OpenResource(fork.AsSpan(start + at, size));
        }
        throw new ArgumentException($"The resource fork has no 'snd ' resource {id}.", nameof(id));
    }

    /// <summary>Opens one <c>'snd '</c> resource from its bytes (the resource's data, as a resource editor exports it).</summary>
    /// <param name="resource">The resource data, from its format word. It is copied.</param>
    /// <returns>A decoder positioned at the first frame.</returns>
    /// <exception cref="InvalidDataException">The resource is damaged.</exception>
    /// <exception cref="NotSupportedException">The resource is not of format 1 or 2, holds no sampled sound, keeps its samples outside the
    /// resource, or uses a compression other than MACE.</exception>
    public static IAudioDecoder OpenResource(ReadOnlySpan<byte> resource)
    {
        if (resource.Length < 4) throw new InvalidDataException("The 'snd ' resource is too short.");
        int format = BinaryPrimitives.ReadUInt16BigEndian(resource);
        int at;
        if (format == 1) at = 4 + 6 * BinaryPrimitives.ReadUInt16BigEndian(resource[2..]); // data types: a type and an initialization option
        else if (format == 2) at = 4; // a reference count
        else throw new NotSupportedException($"'snd ' resources of format {format} are not supported.");
        if (at + 2 > resource.Length) throw new InvalidDataException("The 'snd ' resource is cut off.");
        int commands = BinaryPrimitives.ReadUInt16BigEndian(resource[at..]);
        at += 2;
        long header = -1;
        for (int i = 0; i < commands && header < 0; i++, at += 8)
        {
            if (at + 8 > resource.Length) throw new InvalidDataException("The 'snd ' resource's commands are cut off.");
            int command = BinaryPrimitives.ReadUInt16BigEndian(resource[at..]);
            // soundCmd (80) and bufferCmd (81), with the data offset bit set: param2 is the header's offset in the resource.
            if ((command & 0x7FFF) is 80 or 81 && (command & 0x8000) != 0) header = BinaryPrimitives.ReadUInt32BigEndian(resource[(at + 4)..]);
        }
        if (header < 0) throw new NotSupportedException("The 'snd ' resource holds no sampled sound (no soundCmd or bufferCmd into the resource).");
        if (header + 22 > resource.Length) throw new InvalidDataException("The sound header lies outside the 'snd ' resource.");
        return OpenHeader(resource[(int)header..]);
    }

    // A SoundHeader, ExtSoundHeader or CmpSoundHeader (Inside Macintosh: Sound, "Sound Header Records") and the samples after it.
    private static MacSoundDecoder OpenHeader(ReadOnlySpan<byte> h)
    {
        if (BinaryPrimitives.ReadUInt32BigEndian(h) != 0) throw new NotSupportedException("The sound's samples are outside the resource (samplePtr is not NIL).");
        uint second = BinaryPrimitives.ReadUInt32BigEndian(h[4..]);
        // Fixed, with the top bit worth 32 768 rather than a sign.
        int rate = (int)Math.Round(BinaryPrimitives.ReadUInt32BigEndian(h[8..]) / 65536.0);
        if (rate is < 1 or > 768000) throw new InvalidDataException("The sound's sample rate is invalid.");
        byte encode = h[20];
        if (encode == 0x00)
        {
            // stdSH: mono 8-bit offset binary; `second` is the number of bytes.
            ReadOnlySpan<byte> data = h[22..];
            return MacSoundDecoder.Pcm(rate, 1, 1, false, data[..(int)Math.Min(second, (uint)data.Length)]);
        }
        if (encode is not (0xFF or 0xFE)) throw new NotSupportedException($"Sound header encoding {encode} is not supported.");
        if (h.Length < 64) throw new InvalidDataException("The extended sound header is cut off.");
        if (second is < 1 or > 32) throw new InvalidDataException("The sound's channel count is invalid.");
        int channels = (int)second;
        uint numFrames = BinaryPrimitives.ReadUInt32BigEndian(h[22..]);
        ReadOnlySpan<byte> samples = h[64..];
        if (encode == 0xFF) return Uncompressed(rate, channels, BinaryPrimitives.ReadUInt16BigEndian(h[48..]), numFrames, samples);

        // cmpSH: the compression comes from compressionID, or from the format field when it is fixedCompression (−1).
        uint type = BinaryPrimitives.ReadUInt32BigEndian(h[40..]);
        short compression = BinaryPrimitives.ReadInt16BigEndian(h[56..]);
        int sampleSize = BinaryPrimitives.ReadUInt16BigEndian(h[62..]);
        bool? sixToOne = compression switch
        {
            3 => false,
            4 => true,
            0 => null,
            -1 => type switch
            {
                0x4D414333 => false, // 'MAC3'
                0x4D414336 => true,  // 'MAC6'
                0x4E4F4E45 => null,  // 'NONE'
                _ => throw new NotSupportedException($"Sound compression '{Tag(type)}' is not supported.")
            },
            _ => throw new NotSupportedException($"Sound compression ID {compression} is not supported.")
        };
        if (sixToOne is not { } six) return Uncompressed(rate, channels, sampleSize, numFrames, samples);
        if (channels > 2) throw new NotSupportedException("MACE of more than two channels is not supported.");
        int blockBytes = (six ? 1 : 2) * channels;
        long blocks = samples.Length / blockBytes;
        if (numFrames != 0) blocks = Math.Min(blocks, numFrames);
        return MacSoundDecoder.Mace(rate, channels, six, samples[..(int)(blocks * blockBytes)]);
    }

    private static MacSoundDecoder Uncompressed(int rate, int channels, int sampleSize, uint numFrames, ReadOnlySpan<byte> samples)
    {
        if (sampleSize is < 1 or > 32) throw new InvalidDataException($"A sample size of {sampleSize} bits is invalid.");
        int bytes = (sampleSize + 7) / 8;
        long frames = Math.Min(numFrames, samples.Length / (bytes * channels));
        return MacSoundDecoder.Pcm(rate, channels, bytes, bytes > 1, samples[..(int)(frames * bytes * channels)]);
    }

    private static string Tag(uint type) => string.Create(4, type, static (span, t) =>
    {
        for (int i = 0; i < 4; i++) span[i] = (char)(byte)(t >> (24 - 8 * i));
    });

    // The 'snd ' resources of a resource fork (More Macintosh Toolbox, "Resource File Format"): ID, name, and where the data lies in the fork.
    private static List<(short Id, string? Name, int At, int Length)> Sounds(ReadOnlySpan<byte> fork)
    {
        if (fork.Length < 16) throw new InvalidDataException("The resource fork is too short.");
        uint dataStart = BinaryPrimitives.ReadUInt32BigEndian(fork), mapStart = BinaryPrimitives.ReadUInt32BigEndian(fork[4..]);
        uint dataLength = BinaryPrimitives.ReadUInt32BigEndian(fork[8..]), mapLength = BinaryPrimitives.ReadUInt32BigEndian(fork[12..]);
        if (dataStart < 16 || mapStart < 16 || mapLength < 30 || (ulong)dataStart + dataLength > (ulong)fork.Length || (ulong)mapStart + mapLength > (ulong)fork.Length)
            throw new InvalidDataException("The resource fork header is invalid.");
        ReadOnlySpan<byte> map = fork.Slice((int)mapStart, (int)mapLength);
        ReadOnlySpan<byte> data = fork.Slice((int)dataStart, (int)dataLength);
        int typeList = BinaryPrimitives.ReadUInt16BigEndian(map[24..]);
        int nameList = BinaryPrimitives.ReadUInt16BigEndian(map[26..]);
        if (typeList + 2 > map.Length) throw new InvalidDataException("The resource map's type list is outside it.");
        // The type list starts with its count minus 1; the reference list offsets are counted from that count.
        int types = (BinaryPrimitives.ReadUInt16BigEndian(map[typeList..]) + 1) & 0xFFFF;
        List<(short, string?, int, int)> found = [];
        for (int t = 0; t < types; t++)
        {
            int item = typeList + 2 + 8 * t;
            if (item + 8 > map.Length) throw new InvalidDataException("The resource map's type list is cut off.");
            if (BinaryPrimitives.ReadUInt32BigEndian(map[item..]) != SoundType) continue;
            int count = BinaryPrimitives.ReadUInt16BigEndian(map[(item + 4)..]) + 1;
            int references = typeList + BinaryPrimitives.ReadUInt16BigEndian(map[(item + 6)..]);
            for (int r = 0; r < count; r++)
            {
                int entry = references + 12 * r;
                if (entry + 12 > map.Length) throw new InvalidDataException("The resource map's reference list is cut off.");
                short id = BinaryPrimitives.ReadInt16BigEndian(map[entry..]);
                int nameAt = BinaryPrimitives.ReadUInt16BigEndian(map[(entry + 2)..]);
                int offset = map[entry + 5] << 16 | map[entry + 6] << 8 | map[entry + 7];
                if (offset + 4 > data.Length) throw new InvalidDataException($"'snd ' resource {id} lies outside the resource data.");
                uint size = BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);
                if (size > (uint)(data.Length - offset - 4)) throw new InvalidDataException($"'snd ' resource {id} runs past the resource data.");
                found.Add((id, nameAt == 0xFFFF ? null : Name(map, nameList + nameAt), (int)dataStart + offset + 4, (int)size));
            }
        }
        return found;
    }

    private static string? Name(ReadOnlySpan<byte> map, int at)
    {
        if (at >= map.Length) return null;
        int length = Math.Min(map[at], map.Length - at - 1);
        return string.Create(length, map.Slice(at + 1, length).ToArray(), static (span, bytes) =>
        {
            for (int i = 0; i < span.Length; i++) span[i] = bytes[i] < 0x80 ? (char)bytes[i] : '�';
        });
    }

    // The whole file in memory, and where its resource fork lies in it.
    private static byte[] ReadFork(Stream stream, out int start, out int length)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using MemoryStream copy = new();
        byte[] chunk = new byte[81920];
        int read;
        while ((read = stream.Read(chunk)) > 0)
        {
            if (copy.Length + read > MaxFileBytes) throw new NotSupportedException($"The file is larger than {MaxFileBytes} bytes.");
            copy.Write(chunk, 0, read);
        }
        byte[] file = copy.ToArray();
        ReadOnlySpan<byte> span = file;
        if (IsAppleSingleOrDouble(span))
        {
            int entries = BinaryPrimitives.ReadUInt16BigEndian(span[24..]);
            for (int i = 0; i < entries; i++)
            {
                int at = 26 + 12 * i;
                if (at + 12 > span.Length) break;
                if (BinaryPrimitives.ReadUInt32BigEndian(span[at..]) != ResourceForkEntry) continue;
                uint offset = BinaryPrimitives.ReadUInt32BigEndian(span[(at + 4)..]), size = BinaryPrimitives.ReadUInt32BigEndian(span[(at + 8)..]);
                if ((ulong)offset + size > (ulong)span.Length) throw new InvalidDataException("The AppleSingle/AppleDouble resource fork runs past the file.");
                (start, length) = ((int)offset, (int)size);
                return file;
            }
            throw new InvalidDataException("The AppleSingle/AppleDouble file has no resource fork.");
        }
        if (IsMacBinary(span))
        {
            uint dataLength = BinaryPrimitives.ReadUInt32BigEndian(span[83..]), forkLength = BinaryPrimitives.ReadUInt32BigEndian(span[87..]);
            int secondary = BinaryPrimitives.ReadUInt16BigEndian(span[120..]);
            long at = MacBinaryHeader + Padded(secondary) + Padded(dataLength);
            if (at + forkLength > span.Length) throw new InvalidDataException("The MacBinary resource fork runs past the file.");
            (start, length) = ((int)at, (int)forkLength);
            return file;
        }
        (start, length) = (0, file.Length);
        return file;
    }

    private static long Padded(long bytes) => (bytes + MacBinaryHeader - 1) / MacBinaryHeader * MacBinaryHeader;

    private static bool IsAppleSingleOrDouble(ReadOnlySpan<byte> head) => head.Length >= 26
        && BinaryPrimitives.ReadUInt32BigEndian(head) is AppleSingleMagic or AppleDoubleMagic
        && BinaryPrimitives.ReadUInt32BigEndian(head[4..]) == 0x00020000;

    // The MacBinary II recognition rules: bytes 0, 74 and 82 zero, a name of 1 to 63 characters, fork lengths up to $007FFFFF. A file without
    // a resource fork has no sound for this class.
    private static bool IsMacBinary(ReadOnlySpan<byte> head)
    {
        if (head.Length < MacBinaryHeader || head[0] != 0 || head[74] != 0 || head[82] != 0 || head[1] is < 1 or > 63) return false;
        uint dataLength = BinaryPrimitives.ReadUInt32BigEndian(head[83..]), forkLength = BinaryPrimitives.ReadUInt32BigEndian(head[87..]);
        return dataLength <= MaxMacBinaryFork && forkLength is > 0 and <= MaxMacBinaryFork;
    }
}

/// <summary>The samples of one sound resource, held in memory: PCM, or MACE packets decoded as they are read.</summary>
internal sealed class MacSoundDecoder : IAudioDecoder
{
    private readonly byte[] data;
    private readonly int bytesPerSample;
    private readonly bool signed;
    private readonly MaceCodec? mace;
    private readonly int blockBytes;
    private long position;
    private long block;

    private MacSoundDecoder(int rate, int channels, long frames, byte[] data, int bytesPerSample, bool signed, MaceCodec? mace, int blockBytes)
    {
        SampleRate = rate;
        Channels = channels;
        TotalFrames = frames;
        this.data = data;
        this.bytesPerSample = bytesPerSample;
        this.signed = signed;
        this.mace = mace;
        this.blockBytes = blockBytes;
        if (mace is not null) block = mace.Seek(0);
    }

    public static MacSoundDecoder Pcm(int rate, int channels, int bytesPerSample, bool signed, ReadOnlySpan<byte> samples) =>
        new(rate, channels, samples.Length / (bytesPerSample * channels), samples.ToArray(), bytesPerSample, signed, null, 0);

    public static MacSoundDecoder Mace(int rate, int channels, bool sixToOne, ReadOnlySpan<byte> packets)
    {
        int blockBytes = (sixToOne ? 1 : 2) * channels;
        long blocks = packets.Length / blockBytes;
        return new(rate, channels, blocks * MaceCodec.FramesPerPacket, packets.ToArray(), 0, false, new MaceCodec(channels, sixToOne, blocks), blockBytes);
    }

    public int SampleRate { get; }

    public int Channels { get; }

    public long TotalFrames { get; }

    public int Read(Span<float> destination, int frames)
    {
        int count = (int)Math.Min(frames, TotalFrames - position);
        if (count <= 0) return 0;
        if (mace is null)
        {
            ReadOnlySpan<byte> source = data.AsSpan((int)(position * Channels * bytesPerSample), count * Channels * bytesPerSample);
            for (int i = 0; i < count * Channels; i++) destination[i] = Sample(source.Slice(i * bytesPerSample, bytesPerSample));
            position += count;
            return count;
        }
        int produced = 0;
        while (produced < count)
        {
            if (mace.Available == 0)
            {
                if ((block + 1) * blockBytes > data.Length || !mace.Load(data.AsSpan((int)(block * blockBytes), blockBytes))) break;
                block++;
                continue;
            }
            produced += mace.Take(destination[(produced * Channels)..], count - produced);
        }
        position += produced;
        return produced;
    }

    // 8-bit samples are offset binary ($80 is silence); wider ones big-endian two's complement.
    private float Sample(ReadOnlySpan<byte> bytes)
    {
        if (!signed) return (bytes[0] - 128) / 128f;
        int value = (sbyte)bytes[0];
        for (int i = 1; i < bytes.Length; i++) value = value << 8 | bytes[i];
        return value / (float)(1L << (8 * bytes.Length - 1));
    }

    public bool Seek(long frame)
    {
        if (frame < 0 || frame > TotalFrames) return false;
        position = frame;
        if (mace is not null) block = mace.Seek(frame);
        return true;
    }

    public void Dispose()
    {
    }
}
