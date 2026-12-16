using System.Buffers.Binary;

namespace Aibell.Audio;

/// <summary>
/// The encryption data of an MP4 audio track (ISO/IEC 23001-7): the protection of each sample entry and, for each sample in track order, its
/// sample auxiliary information (its initialization vector and its subsamples, the runs of clear and protected bytes). The auxiliary information
/// comes from the sample encryption box (<c>senc</c>) of the sample table or of each track fragment, else from the boxes that locate it
/// (<c>saiz</c>, <c>saio</c>). Samples are appended in track order: the sample table's first (<see cref="ReadSampleTable"/>), then each
/// fragment's (<see cref="Mp4Fragments.Read"/> with <see cref="Mp4FragmentSamples.Encryption"/> set).
/// </summary>
public sealed class Mp4TrackEncryption
{
    private const int MaxAuxiliaryBytes = 64 << 20;

    private static readonly uint Senc = Mp4AudioTrack.Tag("senc"), Saiz = Mp4AudioTrack.Tag("saiz"), Saio = Mp4AudioTrack.Tag("saio"),
        Sbgp = Mp4AudioTrack.Tag("sbgp"), Seig = Mp4AudioTrack.Tag("seig"), Uuid = Mp4AudioTrack.Tag("uuid");

    // PIFF's sample encryption box, a 'uuid' box (PIFF 1.1, 5.3.2): not read.
    private static readonly byte[] PiffSampleEncryption = Convert.FromHexString("a2394f525a9b4f14a2446c427c648df4");

    private readonly Mp4Protection?[] protections;
    // Per sample: whether auxiliary information was found, the IV's length (its bytes at 16 × sample, zero-padded), and its subsamples.
    private readonly List<bool> present = [];
    private readonly List<byte> ivLengths = [];
    private readonly List<byte> ivs = [];
    private readonly List<int> subsampleStarts = [];
    private readonly List<int> subsampleCounts = [];
    private readonly List<int> clearBytes = [];
    private readonly List<int> protectedBytes = [];

    /// <summary>Creates the encryption data of a track whose sample entries have the given protections.</summary>
    /// <param name="protections">The protection of each sample entry of the track's <c>stsd</c> box, in order; null for a clear entry.</param>
    /// <exception cref="ArgumentNullException"><paramref name="protections"/> is null.</exception>
    public Mp4TrackEncryption(IReadOnlyList<Mp4Protection?> protections)
    {
        ArgumentNullException.ThrowIfNull(protections);
        this.protections = [.. protections];
    }

    /// <summary>The protection of each sample entry, in order; null for a clear entry.</summary>
    public IReadOnlyList<Mp4Protection?> Protections => protections;

    /// <summary>The number of samples whose auxiliary information has been read (found or not).</summary>
    public int Count => present.Count;

    /// <summary>The encryption data of a track with these sample entries, or null when none of them is encrypted.</summary>
    /// <param name="protections">The protection of each sample entry; null for a clear entry.</param>
    /// <returns>The encryption data, or null.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="protections"/> is null.</exception>
    public static Mp4TrackEncryption? For(IReadOnlyList<Mp4Protection?> protections)
    {
        ArgumentNullException.ThrowIfNull(protections);
        return protections.Any(p => p is not null) ? new Mp4TrackEncryption(protections) : null;
    }

    /// <summary>
    /// Appends the auxiliary information of the samples of the sample table: one entry per element of <paramref name="descriptions"/> (the
    /// samples' 1-based sample description indices). It is read from the table's <c>senc</c> box, else from the auxiliary information that
    /// <c>saiz</c> and <c>saio</c> locate in <paramref name="stream"/>; samples it does not cover get none.
    /// </summary>
    /// <param name="stream">The file, seekable.</param>
    /// <param name="stbl">The content of the track's <c>stbl</c> box (after its header).</param>
    /// <param name="descriptions">The sample description index of each sample of the table.</param>
    /// <param name="fileLength">The length of the file.</param>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="NotSupportedException">Samples are mapped to encryption sample groups (<c>seig</c>, key rotation), the auxiliary
    /// information is split by chunk, or it is only in a PIFF <c>uuid</c> box.</exception>
    /// <exception cref="InvalidDataException">The auxiliary information is damaged.</exception>
    public void ReadSampleTable(Stream stream, ReadOnlySpan<byte> stbl, ReadOnlySpan<int> descriptions, long fileLength)
    {
        ArgumentNullException.ThrowIfNull(stream);
        int[] indices = descriptions.ToArray();
        ReadContainer(stream, stbl, 0, i => indices[i], indices.Length, fileLength, perChunkOffsets: true);
    }

    /// <summary>Appends the auxiliary information of the <paramref name="sampleCount"/> samples of a track fragment (<c>traf</c> content).</summary>
    internal void ReadTrackFragment(Stream stream, ReadOnlySpan<byte> traf, long baseOffset, int description, int sampleCount, long fileLength) =>
        ReadContainer(stream, traf, baseOffset, _ => description, sampleCount, fileLength, perChunkOffsets: false);

    /// <summary>
    /// A decryptor for the samples of the track, sample i using sample entry <paramref name="descriptions"/>[i]; null when no sample uses an
    /// encrypted entry. Throws <see cref="AudioKeyException"/> when <paramref name="keys"/> has no key for an entry the samples use.
    /// </summary>
    /// <param name="descriptions">The 1-based sample description index of every sample of the track, in order.</param>
    /// <param name="keys">The keys the caller holds, or null.</param>
    /// <returns>The decryptor (dispose it with the decoder), or null.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="descriptions"/> is null.</exception>
    /// <exception cref="AudioKeyException">A key the samples need is missing.</exception>
    public Mp4SampleDecryptor? CreateDecryptor(int[] descriptions, AudioDecryptionKeys? keys)
    {
        ArgumentNullException.ThrowIfNull(descriptions);
        bool any = false;
        foreach (int used in Mp4SampleDescriptions.Used(descriptions))
        {
            if (used < 1 || used > protections.Length || protections[used - 1] is not { IsProtected: true } protection) continue;
            any = true;
            if (keys is null || !keys.TryGetKey(protection.KeyId.Span, out _)) throw new AudioKeyException(protection.KeyId.Span);
        }
        if (!any) return null;
        // Samples with no entry here (none read) have no auxiliary information.
        int count = descriptions.Length;
        bool[] found = new bool[count];
        byte[] lengths = new byte[count];
        byte[] vectors = new byte[count * 16];
        int[] starts = new int[count], counts = new int[count];
        for (int i = 0; i < Math.Min(count, present.Count); i++)
        {
            found[i] = present[i];
            lengths[i] = ivLengths[i];
            starts[i] = subsampleStarts[i];
            counts[i] = subsampleCounts[i];
        }
        ivs.CopyTo(0, vectors, 0, Math.Min(vectors.Length, ivs.Count));
        return new Mp4SampleDecryptor(protections, descriptions, keys!, found, lengths, vectors, starts, counts, [.. clearBytes], [.. protectedBytes]);
    }

    private int IvSizeOf(int description) =>
        description >= 1 && description <= protections.Length && protections[description - 1] is { IsProtected: true } p ? p.PerSampleIvSize : 0;

    private void ReadContainer(Stream stream, ReadOnlySpan<byte> container, long baseOffset, Func<int, int> descriptionOf, int sampleCount, long fileLength, bool perChunkOffsets)
    {
        List<(uint Type, int Start, int End)> boxes = Mp4Protection.Children(container);
        CheckSampleGroups(container, boxes);
        int target = Count + sampleCount;
        if (boxes.FirstOrDefault(b => b.Type == Senc) is { End: > 0 } senc)
        {
            ReadSenc(container[senc.Start..senc.End], descriptionOf, sampleCount);
        }
        else if (FindAuxiliary(container, boxes, Saiz) is { } saiz && FindAuxiliary(container, boxes, Saio) is { } saio)
        {
            ReadLocated(stream, container[saiz.Start..saiz.End], container[saio.Start..saio.End], baseOffset, descriptionOf, sampleCount, fileLength, perChunkOffsets);
        }
        else
        {
            foreach ((uint type, int start, int end) in boxes)
            {
                if (type == Uuid && end - start >= 16 && container.Slice(start, 16).SequenceEqual(PiffSampleEncryption))
                    throw new NotSupportedException("MP4 encryption information in a PIFF 'uuid' box is not supported.");
            }
        }
        while (Count > target) RemoveLast();
        while (Count < target) AddMissing();
    }

    // Samples mapped to an encryption sample group ('seig', ISO/IEC 23001-7 6) take their key, IV size and protection from the group: not
    // supported. A mapping to group 0 (no group) changes nothing.
    private static void CheckSampleGroups(ReadOnlySpan<byte> container, List<(uint Type, int Start, int End)> boxes)
    {
        foreach ((uint type, int start, int end) in boxes)
        {
            if (type != Sbgp || end - start < 12) continue;
            ReadOnlySpan<byte> data = container[start..end];
            if (BinaryPrimitives.ReadUInt32BigEndian(data[4..]) != Seig) continue;
            int at = data[0] == 1 ? 12 : 8;
            if (data.Length < at + 4) continue;
            long entries = Math.Min(BinaryPrimitives.ReadUInt32BigEndian(data[at..]), (data.Length - at - 4) / 8);
            for (int i = 0; i < entries; i++)
            {
                if (BinaryPrimitives.ReadUInt32BigEndian(data[(at + 8 + i * 8)..]) != 0)
                    throw new NotSupportedException("The MP4 audio uses encryption sample groups (key rotation), which are not supported.");
            }
        }
    }

    // A saiz or saio box that describes Common Encryption information: without aux_info_type (flags bit 0), or with one of the supported schemes.
    private static (int Start, int End)? FindAuxiliary(ReadOnlySpan<byte> container, List<(uint Type, int Start, int End)> boxes, uint type)
    {
        foreach ((uint boxType, int start, int end) in boxes)
        {
            if (boxType != type || end - start < 4) continue;
            ReadOnlySpan<byte> data = container[start..end];
            if ((data[3] & 1) == 0) return (start, end);
            if (data.Length >= 8 && BinaryPrimitives.ReadUInt32BigEndian(data[4..]) is uint aux && (aux == Mp4Protection.Cenc || aux == Mp4Protection.Cbcs)) return (start, end);
        }
        return null;
    }

    // senc: FullBox; sample_count; per sample the IV (of the entry's size) and, with flags bit 1, subsample_count and its runs. Flags bit 0
    // (the PIFF form) carries an AlgorithmID, an IV size and a KID that apply to every sample.
    private void ReadSenc(ReadOnlySpan<byte> data, Func<int, int> descriptionOf, int sampleCount)
    {
        if (data.Length < 8) throw new InvalidDataException("The sample encryption box is damaged.");
        int flags = data[1] << 16 | data[2] << 8 | data[3];
        long count = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
        int p = 8, overrideIv = -1;
        if ((flags & 1) != 0)
        {
            if (data.Length < 28) throw new InvalidDataException("The sample encryption box is damaged.");
            overrideIv = data[11];
            p = 28;
        }
        for (int i = 0; i < count && i < sampleCount; i++)
        {
            int ivSize = overrideIv >= 0 ? overrideIv : IvSizeOf(descriptionOf(i));
            if (ivSize is not (0 or 8 or 16) || data.Length - p < ivSize) throw new InvalidDataException("The sample encryption box is truncated.");
            ReadOnlySpan<byte> iv = data.Slice(p, ivSize);
            p += ivSize;
            int subsamples = 0;
            if ((flags & 2) != 0)
            {
                if (data.Length - p < 2) throw new InvalidDataException("The sample encryption box is truncated.");
                subsamples = BinaryPrimitives.ReadUInt16BigEndian(data[p..]);
                p += 2;
                if (data.Length - p < subsamples * 6) throw new InvalidDataException("The sample encryption box is truncated.");
            }
            Add(iv, data.Slice(p, subsamples * 6), subsamples);
            p += subsamples * 6;
        }
    }

    // saiz gives each sample's auxiliary information size, saio where it starts (one offset: back to back; or, in a sample table, one per chunk).
    private void ReadLocated(Stream stream, ReadOnlySpan<byte> saiz, ReadOnlySpan<byte> saio, long baseOffset, Func<int, int> descriptionOf, int sampleCount,
        long fileLength, bool perChunkOffsets)
    {
        int z = (saiz[3] & 1) != 0 ? 12 : 4;
        if (saiz.Length < z + 5) throw new InvalidDataException("The sample auxiliary information sizes box is damaged.");
        int defaultSize = saiz[z];
        long count = Math.Min(BinaryPrimitives.ReadUInt32BigEndian(saiz[(z + 1)..]), sampleCount);
        if (defaultSize == 0 && saiz.Length - z - 5 < count) throw new InvalidDataException("The sample auxiliary information sizes box is truncated.");
        int o = (saio[3] & 1) != 0 ? 12 : 4;
        if (saio.Length < o + 4) throw new InvalidDataException("The sample auxiliary information offsets box is damaged.");
        uint entries = BinaryPrimitives.ReadUInt32BigEndian(saio[o..]);
        if (entries == 0 || count == 0) return;
        if (entries != 1)
            throw new NotSupportedException(perChunkOffsets ? "MP4 encryption information split by chunk is not supported." : "MP4 encryption information split by track run is not supported.");
        int width = saio[0] == 1 ? 8 : 4;
        if (saio.Length < o + 4 + width) throw new InvalidDataException("The sample auxiliary information offsets box is truncated.");
        long offset = baseOffset + (width == 8 ? (long)BinaryPrimitives.ReadUInt64BigEndian(saio[(o + 4)..]) : BinaryPrimitives.ReadUInt32BigEndian(saio[(o + 4)..]));
        long total = 0;
        for (int i = 0; i < count; i++) total += defaultSize != 0 ? defaultSize : saiz[z + 5 + i];
        if (total > MaxAuxiliaryBytes || offset < 0 || offset + total > fileLength) throw new InvalidDataException("The sample auxiliary information lies outside the file.");
        byte[] info = new byte[total];
        long position = stream.Position;
        stream.Seek(offset, SeekOrigin.Begin);
        stream.ReadExactly(info);
        stream.Seek(position, SeekOrigin.Begin);
        int p = 0;
        for (int i = 0; i < count; i++)
        {
            int size = defaultSize != 0 ? defaultSize : saiz[z + 5 + i];
            ReadOnlySpan<byte> entry = info.AsSpan(p, size);
            p += size;
            int ivSize = IvSizeOf(descriptionOf(i));
            if (entry.Length < ivSize) throw new InvalidDataException("The sample auxiliary information is truncated.");
            int subsamples = 0;
            if (entry.Length > ivSize)
            {
                if (entry.Length < ivSize + 2) throw new InvalidDataException("The sample auxiliary information is truncated.");
                subsamples = BinaryPrimitives.ReadUInt16BigEndian(entry[ivSize..]);
                if (entry.Length - ivSize - 2 < subsamples * 6) throw new InvalidDataException("The sample auxiliary information is truncated.");
            }
            Add(entry[..ivSize], subsamples == 0 ? default : entry.Slice(ivSize + 2, subsamples * 6), subsamples);
        }
    }

    private void Add(ReadOnlySpan<byte> iv, ReadOnlySpan<byte> runs, int subsamples)
    {
        present.Add(true);
        ivLengths.Add((byte)iv.Length);
        for (int i = 0; i < 16; i++) ivs.Add(i < iv.Length ? iv[i] : (byte)0);
        subsampleStarts.Add(clearBytes.Count);
        subsampleCounts.Add(subsamples);
        for (int i = 0; i < subsamples; i++)
        {
            clearBytes.Add(BinaryPrimitives.ReadUInt16BigEndian(runs[(i * 6)..]));
            protectedBytes.Add((int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(runs[(i * 6 + 2)..]), int.MaxValue));
        }
    }

    private void AddMissing()
    {
        present.Add(false);
        ivLengths.Add(0);
        for (int i = 0; i < 16; i++) ivs.Add(0);
        subsampleStarts.Add(clearBytes.Count);
        subsampleCounts.Add(0);
    }

    private void RemoveLast()
    {
        int last = present.Count - 1;
        int start = subsampleStarts[last];
        clearBytes.RemoveRange(start, clearBytes.Count - start);
        protectedBytes.RemoveRange(start, protectedBytes.Count - start);
        present.RemoveAt(last);
        ivLengths.RemoveAt(last);
        ivs.RemoveRange(last * 16, 16);
        subsampleStarts.RemoveAt(last);
        subsampleCounts.RemoveAt(last);
    }
}
