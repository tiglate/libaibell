using System.Buffers.Binary;

namespace Aibell.Audio;

/// <summary>
/// The encryption data of an MP4 audio track (ISO/IEC 23001-7): the protection of each sample entry and, for each sample in track order, its
/// protection and its sample auxiliary information (its initialization vector and its subsamples, the runs of clear and protected bytes).
/// <list type="bullet">
/// <item>The auxiliary information comes from the sample encryption box (<c>senc</c>) of the sample table or of each track fragment, else from
/// PIFF's sample encryption box (a <c>uuid</c> box of the same layout, PIFF 1.1 5.3.2), else from the boxes that locate it (<c>saiz</c> and
/// <c>saio</c>: one offset for all the samples, or in a sample table one per chunk, in a track fragment one per track run).</item>
/// <item>A sample takes the protection of its sample entry, unless a sample-to-group box (<c>sbgp</c>) maps it to an encryption sample group
/// (<c>seig</c>, ISO/IEC 23001-7 6), whose description (<c>sgpd</c>, in the sample table or, for indices above 0x10000, in the track
/// fragment) gives its key ID, IV size, constant IV and pattern: key rotation.</item>
/// </list>
/// Samples are appended in track order: the sample table's first (<see cref="ReadSampleTable"/>), then each fragment's
/// (<see cref="Mp4Fragments.Read"/> with <see cref="Mp4FragmentSamples.Encryption"/> set).
/// </summary>
public sealed class Mp4TrackEncryption
{
    private const int MaxAuxiliaryBytes = 64 << 20;
    // The most distinct protections (sample entries and encryption groups) a track may use, each a cipher.
    private const int MaxProtections = 4096;
    // sbgp indices above this refer to the sample group description box of the track fragment.
    private const uint FragmentGroupBase = 0x10000;

    private static readonly uint Senc = Mp4AudioTrack.Tag("senc"), Saiz = Mp4AudioTrack.Tag("saiz"), Saio = Mp4AudioTrack.Tag("saio"),
        Sbgp = Mp4AudioTrack.Tag("sbgp"), Sgpd = Mp4AudioTrack.Tag("sgpd"), Seig = Mp4AudioTrack.Tag("seig"), Uuid = Mp4AudioTrack.Tag("uuid"),
        Stsc = Mp4AudioTrack.Tag("stsc"), Stco = Mp4AudioTrack.Tag("stco"), Co64 = Mp4AudioTrack.Tag("co64"), Trun = Mp4AudioTrack.Tag("trun");

    // PIFF's sample encryption box, a 'uuid' box with this extended type (PIFF 1.1, 5.3.2).
    private static readonly byte[] PiffSampleEncryption = Convert.FromHexString("a2394f525a9b4f14a2446c427c648df4");

    private readonly Mp4Protection?[] entries;
    // Every protection samples use: the entries' first (index = sample description index − 1), then those of encryption groups.
    private readonly List<Mp4Protection?> all;
    private readonly Dictionary<(int Entry, string Group), int> groupIndices = [];
    // The seig entries of the sample table's sample group description box, by 1-based group index.
    private List<byte[]?> movieGroups = [];
    // Per sample: its protection (index into `all`, −1 for none), whether auxiliary information was found, the IV's length (its bytes at
    // 16 × sample, zero-padded), and its subsamples.
    private readonly List<int> sampleProtections = [];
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
        entries = [.. protections];
        all = [.. protections];
    }

    /// <summary>The protection of each sample entry, in order; null for a clear entry.</summary>
    public IReadOnlyList<Mp4Protection?> Protections => entries;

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
    /// Appends the encryption data of the samples of the sample table: one entry per element of <paramref name="descriptions"/> (the samples'
    /// 1-based sample description indices). The auxiliary information is read from the table's <c>senc</c> box, else from a PIFF <c>uuid</c>
    /// box, else from the auxiliary information that <c>saiz</c> and <c>saio</c> locate in <paramref name="stream"/> (one offset, or one per
    /// chunk); samples it does not cover get none. The table's encryption sample groups are kept for the fragments that follow.
    /// </summary>
    /// <param name="stream">The file, seekable.</param>
    /// <param name="stbl">The content of the track's <c>stbl</c> box (after its header).</param>
    /// <param name="descriptions">The sample description index of each sample of the table.</param>
    /// <param name="fileLength">The length of the file.</param>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="NotSupportedException">The auxiliary information is described with a different algorithm or key than the sample
    /// entry's, or a group uses more distinct keys than this reader takes.</exception>
    /// <exception cref="InvalidDataException">The auxiliary information or the sample groups are damaged.</exception>
    public void ReadSampleTable(Stream stream, ReadOnlySpan<byte> stbl, ReadOnlySpan<int> descriptions, long fileLength)
    {
        ArgumentNullException.ThrowIfNull(stream);
        int[] indices = descriptions.ToArray();
        List<(uint Type, int Start, int End)> boxes = Mp4Protection.Children(stbl);
        movieGroups = ReadGroupDescriptions(stbl, boxes);
        ReadContainer(stream, stbl, boxes, 0, indices, [], ChunkSamples(stbl, boxes, indices.Length), fileLength);
    }

    /// <summary>Appends the encryption data of the <paramref name="sampleCount"/> samples of a track fragment (<c>traf</c> content).</summary>
    internal void ReadTrackFragment(Stream stream, ReadOnlySpan<byte> traf, long baseOffset, int description, int sampleCount, long fileLength)
    {
        List<(uint Type, int Start, int End)> boxes = Mp4Protection.Children(traf);
        int[] indices = new int[sampleCount];
        Array.Fill(indices, description);
        ReadContainer(stream, traf, boxes, baseOffset, indices, ReadGroupDescriptions(traf, boxes), RunSamples(traf, boxes), fileLength);
    }

    /// <summary>
    /// A decryptor for the samples of the track, sample i using sample entry <paramref name="descriptions"/>[i] (or the encryption group it is
    /// mapped to); null when no sample is encrypted. Throws <see cref="AudioKeyException"/> when <paramref name="keys"/> has no key for a key ID
    /// the samples use. Each call makes a new decryptor, so a second thread can have its own.
    /// </summary>
    /// <param name="descriptions">The 1-based sample description index of every sample of the track, in order.</param>
    /// <param name="keys">The keys the caller holds, or null.</param>
    /// <returns>The decryptor (dispose it with the decoder), or null.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="descriptions"/> is null.</exception>
    /// <exception cref="AudioKeyException">A key the samples need is missing.</exception>
    public Mp4SampleDecryptor? CreateDecryptor(int[] descriptions, AudioDecryptionKeys? keys)
    {
        ArgumentNullException.ThrowIfNull(descriptions);
        int count = descriptions.Length;
        // Samples with no entry here (none read) take their sample entry's protection and have no auxiliary information.
        int[] protectionOf = new int[count];
        // A sample read with its entry's own protection follows the entry given here; one in an encryption group keeps the group's.
        for (int i = 0; i < count; i++)
            protectionOf[i] = i < sampleProtections.Count && sampleProtections[i] >= entries.Length ? sampleProtections[i] : descriptions[i] - 1;
        Mp4Protection?[] protections = [.. all];
        bool any = false;
        foreach (int used in protectionOf.Distinct())
        {
            if ((uint)used >= (uint)protections.Length || protections[used] is not { IsProtected: true } protection) continue;
            any = true;
            if (keys is null || !keys.TryGetKey(protection.KeyId.Span, out _)) throw new AudioKeyException(protection.KeyId.Span);
        }
        if (!any) return null;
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
        return new Mp4SampleDecryptor(protections, protectionOf, keys!, found, lengths, vectors, starts, counts, [.. clearBytes], [.. protectedBytes]);
    }

    private int IvSizeOf(int protection) =>
        (uint)protection < (uint)all.Count && all[protection] is { IsProtected: true } p ? p.PerSampleIvSize : 0;

    private void ReadContainer(Stream stream, ReadOnlySpan<byte> container, List<(uint Type, int Start, int End)> boxes, long baseOffset, int[] descriptions,
        List<byte[]?> fragmentGroups, int[] groupSizes, long fileLength)
    {
        int sampleCount = descriptions.Length;
        int[] protectionOf = MapGroups(container, boxes, descriptions, fragmentGroups);
        int target = Count + sampleCount;
        if (boxes.FirstOrDefault(b => b.Type == Senc) is { End: > 0 } senc)
        {
            ReadSenc(container[senc.Start..senc.End], protectionOf);
        }
        else if (FindPiff(container, boxes) is { } piff)
        {
            ReadSenc(container[(piff.Start + 16)..piff.End], protectionOf);
        }
        else if (FindAuxiliary(container, boxes, Saiz) is { } saiz && FindAuxiliary(container, boxes, Saio) is { } saio)
        {
            ReadLocated(stream, container[saiz.Start..saiz.End], container[saio.Start..saio.End], baseOffset, protectionOf, groupSizes, fileLength);
        }
        while (Count > target) RemoveLast();
        while (Count < target) AddMissing(protectionOf[Count - (target - sampleCount)]);
    }

    private static (int Start, int End)? FindPiff(ReadOnlySpan<byte> container, List<(uint Type, int Start, int End)> boxes)
    {
        foreach ((uint type, int start, int end) in boxes)
        {
            if (type == Uuid && end - start >= 16 && container.Slice(start, 16).SequenceEqual(PiffSampleEncryption)) return (start, end);
        }
        return null;
    }

    // The protection of each sample of a sample table or track fragment: its sample entry's, or that of the encryption group an 'seig'
    // sample-to-group box maps it to (group 0: none). Indices above 0x10000 name the fragment's own group descriptions.
    private int[] MapGroups(ReadOnlySpan<byte> container, List<(uint Type, int Start, int End)> boxes, int[] descriptions, List<byte[]?> fragmentGroups)
    {
        int[] protectionOf = new int[descriptions.Length];
        for (int i = 0; i < protectionOf.Length; i++) protectionOf[i] = descriptions[i] - 1;
        foreach ((uint type, int start, int end) in boxes)
        {
            if (type != Sbgp || end - start < 12) continue;
            ReadOnlySpan<byte> data = container[start..end];
            if (BinaryPrimitives.ReadUInt32BigEndian(data[4..]) != Seig) continue;
            int at = data[0] == 1 ? 12 : 8;
            if (data.Length < at + 4) throw new InvalidDataException("The sample-to-group box is truncated.");
            long count = BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
            if (data.Length - at - 4 < count * 8) throw new InvalidDataException("The sample-to-group box is truncated.");
            int sample = 0;
            for (int i = 0; i < count && sample < protectionOf.Length; i++)
            {
                long run = BinaryPrimitives.ReadUInt32BigEndian(data[(at + 4 + i * 8)..]);
                uint group = BinaryPrimitives.ReadUInt32BigEndian(data[(at + 8 + i * 8)..]);
                int last = (int)Math.Min(protectionOf.Length, sample + run);
                if (group != 0)
                {
                    byte[]? entry = group > FragmentGroupBase ? At(fragmentGroups, group - FragmentGroupBase) : At(movieGroups, group);
                    if (entry is null) throw new InvalidDataException("A sample is mapped to an encryption group that is not described.");
                    for (int s = sample; s < last; s++) protectionOf[s] = GroupProtection(descriptions[s] - 1, entry);
                }
                sample = last;
            }
            // One sample-to-group box per grouping type.
            break;
        }
        return protectionOf;
    }

    private static byte[]? At(List<byte[]?> groups, uint index) => index >= 1 && index <= groups.Count ? groups[(int)(index - 1)] : null;

    // The protection of the samples of entry `entry` in an encryption group; samples of a clear entry stay clear.
    private int GroupProtection(int entry, byte[] group)
    {
        if ((uint)entry >= (uint)entries.Length || entries[entry] is not { } protection) return entry;
        (int, string) key = (entry, Convert.ToHexString(group));
        if (groupIndices.TryGetValue(key, out int index)) return index;
        Mp4Protection grouped = protection.WithGroup(group) ?? throw new InvalidDataException("An encryption group description is damaged.");
        if (all.Count >= MaxProtections) throw new NotSupportedException("The MP4 audio uses more encryption groups than this reader takes.");
        all.Add(grouped);
        groupIndices[key] = all.Count - 1;
        return all.Count - 1;
    }

    // The entries of the 'seig' sample group description box: version 0 entries have the seig layout's own length, version 1 a default or a
    // per-entry length.
    private static List<byte[]?> ReadGroupDescriptions(ReadOnlySpan<byte> container, List<(uint Type, int Start, int End)> boxes)
    {
        List<byte[]?> groups = [];
        foreach ((uint type, int start, int end) in boxes)
        {
            if (type != Sgpd || end - start < 12) continue;
            ReadOnlySpan<byte> data = container[start..end];
            if (BinaryPrimitives.ReadUInt32BigEndian(data[4..]) != Seig) continue;
            int version = data[0], p = 8;
            uint defaultLength = 0;
            if (version >= 1)
            {
                if (data.Length < p + 4) break;
                defaultLength = BinaryPrimitives.ReadUInt32BigEndian(data[p..]);
                p += 4;
            }
            if (version >= 2) p += 4;
            if (data.Length < p + 4) throw new InvalidDataException("The sample group description box is truncated.");
            long count = BinaryPrimitives.ReadUInt32BigEndian(data[p..]);
            p += 4;
            for (long i = 0; i < count; i++)
            {
                long length = defaultLength;
                if (version == 1 && defaultLength == 0)
                {
                    if (data.Length - p < 4) throw new InvalidDataException("The sample group description box is truncated.");
                    length = BinaryPrimitives.ReadUInt32BigEndian(data[p..]);
                    p += 4;
                }
                else if (version == 0)
                {
                    // 20 bytes, plus the constant IV when samples are protected without a per-sample IV.
                    length = data.Length - p >= 21 && data[p + 2] != 0 && data[p + 3] == 0 ? 21 + data[p + 20] : 20;
                }
                if (data.Length - p < length) throw new InvalidDataException("The sample group description box is truncated.");
                groups.Add(data.Slice(p, (int)length).ToArray());
                p += (int)length;
            }
            break;
        }
        return groups;
    }

    // The number of samples in each chunk of a sample table (stsc runs over the chunk offset table), for auxiliary information per chunk.
    private static int[] ChunkSamples(ReadOnlySpan<byte> stbl, List<(uint Type, int Start, int End)> boxes, int sampleCount)
    {
        if (boxes.FirstOrDefault(b => b.Type == Stsc) is not { End: > 0 } stsc) return [];
        if (boxes.FirstOrDefault(b => b.Type == Stco || b.Type == Co64) is not { End: > 0 } chunks || chunks.End - chunks.Start < 8) return [];
        long chunkCount = BinaryPrimitives.ReadUInt32BigEndian(stbl[(chunks.Start + 4)..]);
        ReadOnlySpan<byte> table = stbl[stsc.Start..stsc.End];
        if (table.Length < 8 || chunkCount > MaxAuxiliaryBytes) return [];
        List<int> sizes = [];
        long runs = Math.Min(BinaryPrimitives.ReadUInt32BigEndian(table[4..]), (table.Length - 8) / 12);
        long samples = 0;
        for (int run = 0; run < runs && samples < sampleCount; run++)
        {
            uint firstChunk = BinaryPrimitives.ReadUInt32BigEndian(table[(8 + run * 12)..]);
            uint perChunk = BinaryPrimitives.ReadUInt32BigEndian(table[(12 + run * 12)..]);
            long lastChunk = run + 1 < runs ? BinaryPrimitives.ReadUInt32BigEndian(table[(8 + (run + 1) * 12)..]) - 1L : chunkCount;
            for (long chunk = Math.Max(1, firstChunk); chunk <= Math.Min(lastChunk, chunkCount) && samples < sampleCount; chunk++)
            {
                int take = (int)Math.Min(perChunk, sampleCount - samples);
                sizes.Add(take);
                samples += take;
            }
        }
        return [.. sizes];
    }

    // The sample count of each track run of a track fragment, for auxiliary information per run.
    private static int[] RunSamples(ReadOnlySpan<byte> traf, List<(uint Type, int Start, int End)> boxes)
    {
        List<int> sizes = [];
        foreach ((uint type, int start, int end) in boxes)
        {
            if (type == Trun && end - start >= 8) sizes.Add((int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(traf[(start + 4)..]), int.MaxValue));
        }
        return [.. sizes];
    }

    // A saiz or saio box that describes Common Encryption information: without aux_info_type (flags bit 0), or with one of the supported schemes.
    private static (int Start, int End)? FindAuxiliary(ReadOnlySpan<byte> container, List<(uint Type, int Start, int End)> boxes, uint type)
    {
        foreach ((uint boxType, int start, int end) in boxes)
        {
            if (boxType != type || end - start < 4) continue;
            ReadOnlySpan<byte> data = container[start..end];
            if ((data[3] & 1) == 0) return (start, end);
            if (data.Length >= 8 && Mp4Protection.IsSupportedScheme(BinaryPrimitives.ReadUInt32BigEndian(data[4..]))) return (start, end);
        }
        return null;
    }

    // senc (or PIFF's): FullBox; with flags bit 0 (the PIFF form) an AlgorithmID, an IV size and a KID for every sample, which must agree with
    // the protection; sample_count; per sample the IV (of the protection's size) and, with flags bit 1, subsample_count and its runs.
    private void ReadSenc(ReadOnlySpan<byte> data, int[] protectionOf)
    {
        if (data.Length < 8) throw new InvalidDataException("The sample encryption box is damaged.");
        int flags = data[1] << 16 | data[2] << 8 | data[3];
        int p = 4, overrideIv = -1;
        if ((flags & 1) != 0)
        {
            if (data.Length < 28) throw new InvalidDataException("The sample encryption box is damaged.");
            CheckOverride(data[4] << 16 | data[5] << 8 | data[6], data.Slice(8, 16), protectionOf);
            overrideIv = data[7];
            p = 24;
        }
        long count = BinaryPrimitives.ReadUInt32BigEndian(data[p..]);
        p += 4;
        for (int i = 0; i < count && i < protectionOf.Length; i++)
        {
            int ivSize = overrideIv >= 0 ? overrideIv : IvSizeOf(protectionOf[i]);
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
            Add(protectionOf[i], iv, data.Slice(p, subsamples * 6), subsamples);
            p += subsamples * 6;
        }
    }

    // PIFF's AlgorithmID: 0 clear, 1 AES-128 CTR, 2 AES-128 CBC. A box that names another key or algorithm than the samples' protection would
    // need a key this reader was not told about.
    private void CheckOverride(int algorithm, ReadOnlySpan<byte> keyId, int[] protectionOf)
    {
        foreach (int used in protectionOf.Distinct())
        {
            if ((uint)used >= (uint)all.Count || all[used] is not { IsProtected: true } protection) continue;
            bool sameAlgorithm = algorithm == (protection.IsCounterMode ? 1 : 2);
            if (!sameAlgorithm || !keyId.SequenceEqual(protection.KeyId.Span))
                throw new NotSupportedException("The MP4 sample encryption box names another key or algorithm than the track's protection.");
        }
    }

    // saiz gives each sample's auxiliary information size, saio where it starts: one offset for all the samples back to back, or one for each
    // group (chunk or track run) of `groupSizes` samples.
    private void ReadLocated(Stream stream, ReadOnlySpan<byte> saiz, ReadOnlySpan<byte> saio, long baseOffset, int[] protectionOf, int[] groupSizes, long fileLength)
    {
        int z = (saiz[3] & 1) != 0 ? 12 : 4;
        if (saiz.Length < z + 5) throw new InvalidDataException("The sample auxiliary information sizes box is damaged.");
        int defaultSize = saiz[z];
        long count = Math.Min(BinaryPrimitives.ReadUInt32BigEndian(saiz[(z + 1)..]), protectionOf.Length);
        if (defaultSize == 0 && saiz.Length - z - 5 < count) throw new InvalidDataException("The sample auxiliary information sizes box is truncated.");
        int o = (saio[3] & 1) != 0 ? 12 : 4;
        if (saio.Length < o + 4) throw new InvalidDataException("The sample auxiliary information offsets box is damaged.");
        uint entries = BinaryPrimitives.ReadUInt32BigEndian(saio[o..]);
        if (entries == 0 || count == 0) return;
        int width = saio[0] == 1 ? 8 : 4;
        if (saio.Length - o - 4 < (long)entries * width) throw new InvalidDataException("The sample auxiliary information offsets box is truncated.");
        if (entries > 1 && entries != groupSizes.Length)
            throw new InvalidDataException("The sample auxiliary information offsets do not match the chunks or track runs.");
        int done = 0;
        for (int group = 0; group < entries && done < count; group++)
        {
            int samples = entries == 1 ? (int)count : (int)Math.Min(groupSizes[group], count - done);
            long offset = baseOffset + (width == 8 ? (long)BinaryPrimitives.ReadUInt64BigEndian(saio[(o + 4 + group * 8)..]) : BinaryPrimitives.ReadUInt32BigEndian(saio[(o + 4 + group * 4)..]));
            long total = 0;
            for (int i = done; i < done + samples; i++) total += (defaultSize != 0 ? defaultSize : saiz[z + 5 + i]);
            if (total > MaxAuxiliaryBytes || offset < 0 || offset + total > fileLength) throw new InvalidDataException("The sample auxiliary information lies outside the file.");
            byte[] info = new byte[total];
            long position = stream.Position;
            stream.Seek(offset, SeekOrigin.Begin);
            stream.ReadExactly(info);
            stream.Seek(position, SeekOrigin.Begin);
            int p = 0;
            for (int i = done; i < done + samples; i++)
            {
                int size = (defaultSize != 0 ? defaultSize : saiz[z + 5 + i]);
                ReadOnlySpan<byte> entry = info.AsSpan(p, size);
                p += size;
                int ivSize = IvSizeOf(protectionOf[i]);
                if (entry.Length < ivSize) throw new InvalidDataException("The sample auxiliary information is truncated.");
                int subsamples = 0;
                if (entry.Length > ivSize)
                {
                    if (entry.Length < ivSize + 2) throw new InvalidDataException("The sample auxiliary information is truncated.");
                    subsamples = BinaryPrimitives.ReadUInt16BigEndian(entry[ivSize..]);
                    if (entry.Length - ivSize - 2 < subsamples * 6) throw new InvalidDataException("The sample auxiliary information is truncated.");
                }
                Add(protectionOf[i], entry[..ivSize], subsamples == 0 ? default : entry.Slice(ivSize + 2, subsamples * 6), subsamples);
            }
            done += samples;
        }
    }

    private void Add(int protection, ReadOnlySpan<byte> iv, ReadOnlySpan<byte> runs, int subsamples)
    {
        sampleProtections.Add(protection);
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

    private void AddMissing(int protection)
    {
        sampleProtections.Add(protection);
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
        sampleProtections.RemoveAt(last);
        present.RemoveAt(last);
        ivLengths.RemoveAt(last);
        ivs.RemoveRange(last * 16, 16);
        subsampleStarts.RemoveAt(last);
        subsampleCounts.RemoveAt(last);
    }
}
