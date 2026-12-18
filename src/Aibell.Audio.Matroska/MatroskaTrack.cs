namespace Aibell.Audio.Matroska;

/// <summary>
/// One audio track of a Matroska or WebM file (the first playable one unless a track number is given) and every frame of it, gathered by one pass over the file (RFC 8794 for EBML, RFC 9559 for
/// Matroska): its codec ID and private data, the bytes header stripping removed from each frame, and for each frame its file offset, size and
/// first two bytes (with the stripped bytes in front), which tell a codec how much audio the frame holds. Blocks in SimpleBlock and BlockGroup
/// elements, Xiph, EBML and fixed-size lacing, and Segment, Cluster and other master elements of unknown size are understood. An encrypted track (WebM
/// encryption: AES-128 in counter mode, ContentEncAlgo 5) is read with its key ID (<see cref="KeyId"/>); its frames are stored encrypted, and
/// <see cref="MatroskaEncryptedStream"/> decrypts them. Other encryption, and encryption together with compression, are refused.
/// </summary>
internal sealed class MatroskaTrack
{
    private const long EbmlHeader = 0x1A45DFA3, DocType = 0x4282;
    private const long Segment = 0x18538067, SeekHead = 0x114D9B74, Info = 0x1549A966, Tracks = 0x1654AE6B, Cluster = 0x1F43B675;
    private const long Cues = 0x1C53BB6B, Attachments = 0x1941A469, Chapters = 0x1043A770, Tags = 0x1254C367;
    private const long TrackEntry = 0xAE, TrackNumber = 0xD7, TrackUidElement = 0x73C5, TrackType = 0x83, CodecIdElement = 0x86, CodecPrivate = 0x63A2, CodecDelay = 0x56AA;
    private const long ContentEncodings = 0x6D80, ContentEncoding = 0x6240, ContentEncodingScope = 0x5032, ContentCompression = 0x5034;
    private const long ContentCompAlgo = 0x4254, ContentCompSettings = 0x4255, ContentEncryption = 0x5035, ContentEncodingType = 0x5033;
    private const long ContentEncAlgo = 0x47E1, ContentEncKeyId = 0x47E2, ContentEncAesSettings = 0x47E7, AesSettingsCipherMode = 0x47E8;
    private const long Audio = 0xE1, SamplingFrequency = 0xB5, OutputSamplingFrequency = 0x78B5, ChannelsElement = 0x9F, BitDepthElement = 0x6264;
    private const long SimpleBlock = 0xA3, BlockGroup = 0xA0, Block = 0xA1, DiscardPadding = 0x75A2;
    private const long TimestampScale = 0x2AD7B1, DurationElement = 0x4489;
    private const long NameElement = 0x536E, LanguageElement = 0x22B59C, LanguageBcp47Element = 0x22B59D, FlagDefault = 0x88, FlagEnabled = 0xB9;
    private const int MaxHeaderBytes = 16 << 20;
    private const int MaxLacedFrames = 256;

    private MatroskaTrack(string codecId, byte[] codecPrivate, long codecDelay, byte[] prefix, byte[]? keyId)
    {
        KeyId = keyId;
        CodecId = codecId;
        Private = codecPrivate;
        CodecDelayNanoseconds = codecDelay;
        Prefix = prefix;
    }

    public string CodecId { get; }

    /// <summary>The sampling frequency the track's Audio element gives (8000 when it gives none).</summary>
    public double SampleRate { get; private init; } = 8000;

    /// <summary>The OutputSamplingFrequency (the SBR rate of legacy HE-AAC IDs); equal to <see cref="SampleRate"/> when absent.</summary>
    public double OutputSampleRate { get; private init; }

    /// <summary>The channel count the Audio element gives (1 when it gives none).</summary>
    public int Channels { get; private init; } = 1;

    /// <summary>The bits per sample the Audio element gives (0 when it gives none).</summary>
    public int BitDepth { get; private init; }

    /// <summary>The track's TrackUID, which tags target; 0 when the entry has none.</summary>
    public ulong Uid { get; private init; }

    /// <summary>
    /// True for a codec ID this reader takes: Opus, Vorbis, AAC (A_AAC and the legacy A_AAC/... IDs), FLAC, ALAC, TTA, MPEG audio layers I to
    /// III, PCM and A_MS/ACM (a Windows WAVE format: the WAV decoder's PCM, float and ADPCM).
    /// </summary>
    public static bool IsSupportedCodec(string codec) =>
        codec is "A_OPUS" or "A_VORBIS" or "A_FLAC" or "A_ALAC" or "A_TTA1" or "A_MS/ACM" or "A_MPEG/L1" or "A_MPEG/L2" or "A_MPEG/L3" or "A_PCM/INT/LIT"
            or "A_PCM/INT/BIG" or "A_PCM/FLOAT/IEEE"
        || codec == "A_AAC" || codec.StartsWith("A_AAC/", StringComparison.Ordinal);

    public byte[] Private { get; }

    public long CodecDelayNanoseconds { get; }

    /// <summary>The key ID of an encrypted track (empty when the file names none); null for a clear track.</summary>
    public byte[]? KeyId { get; }

    /// <summary>The bytes header stripping removed from the start of every frame (empty without it).</summary>
    public byte[] Prefix { get; }

    public List<long> Offsets { get; } = [];

    public List<int> Sizes { get; } = [];

    /// <summary>The first two bytes of each frame, the stripped bytes in front (big-endian in a ushort; short frames are padded with zeros).</summary>
    public List<ushort> Starts { get; } = [];

    /// <summary>The DiscardPadding of the track's last block, in nanoseconds (0 when it has none).</summary>
    public long EndPaddingNanoseconds { get; private set; }

    /// <summary>The segment's Duration (Info element), in nanoseconds, or -1 when it gives none.</summary>
    public long DurationNanoseconds { get; private set; } = -1;

    /// <summary>True when the bytes start an EBML document (Matroska and WebM files do).</summary>
    /// <param name="head">The first bytes of the file; a few dozen are enough.</param>
    /// <returns>True when the bytes match; false says nothing about other formats.</returns>
    public static bool Sniff(ReadOnlySpan<byte> head) => head.Length >= 4 && head[0] == 0x1A && head[1] == 0x45 && head[2] == 0xDF && head[3] == 0xA3;

    /// <summary>
    /// Reads the file. <paramref name="trackNumber"/> −1 takes the first audio track with a supported codec. Throws
    /// <see cref="NotSupportedException"/> for a file without such a track, and <see cref="ArgumentException"/> when the file has no audio
    /// track of the number asked for.
    /// </summary>
    public static MatroskaTrack Read(Stream stream, long trackNumber = -1)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek) throw new NotSupportedException("Matroska decoding needs a seekable stream.");
        EbmlReader reader = OpenDocument(stream);
        long end = FindSegment(reader);
        return ReadSegment(reader, end, trackNumber);
    }

    // Checks the EBML header (DocType matroska or webm) and leaves the reader after it.
    private static EbmlReader OpenDocument(Stream stream)
    {
        EbmlReader reader = new(stream, stream.Position);
        if (reader.ReadId() != EbmlHeader) throw new NotSupportedException("This is not a Matroska file.");
        long headerSize = reader.ReadSize();
        byte[] header = reader.ReadBody(headerSize, 1 << 16);
        string docType = "matroska";
        foreach (var (id, start, end) in EbmlReader.Children(header))
        {
            if (id == DocType) docType = System.Text.Encoding.ASCII.GetString(header, start, end - start).TrimEnd('\0');
        }
        if (docType is not ("matroska" or "webm")) throw new NotSupportedException("This EBML document is not a Matroska file.");
        return reader;
    }

    // Moves to the Segment's body and returns where it ends.
    private static long FindSegment(EbmlReader reader)
    {
        while (true)
        {
            long id = reader.ReadId();
            if (id < 0) throw new NotSupportedException("The Matroska file has no segment.");
            long size = reader.ReadSize();
            if (id == Segment) return size < 0 ? reader.Length : Math.Min(reader.Length, reader.Position + size);
            if (size < 0) throw new InvalidDataException("A Matroska element has no size.");
            reader.Skip(size);
        }
    }

    private static MatroskaTrack ReadSegment(EbmlReader reader, long end, long trackNumber)
    {
        MatroskaTrack? track = null;
        long number = -1;
        long pendingId = -1;
        long duration = -1;
        while (reader.Position < end)
        {
            long id = pendingId >= 0 ? pendingId : reader.ReadId();
            pendingId = -1;
            if (id < 0) break;
            long size;
            try
            {
                size = reader.ReadSize();
            }
            catch (EndOfStreamException)
            {
                break;
            }
            if (size < 0 && id != Cluster)
            {
                // A master element written live ends where an element that cannot be in it starts (RFC 8794 section 6.2).
                long bodyStart = reader.Position;
                long measured = id is 0xEC or 0xBF ? -1 : reader.UnknownSizeEnd(bodyStart, end);
                if (measured < 0)
                {
                    if (id == Tracks) throw new InvalidDataException("The Matroska track list has no size.");
                    break;
                }
                size = measured - bodyStart;
                reader.Seek(bodyStart);
            }
            long bodyEnd = size < 0 ? end : Math.Min(end, reader.Position + size);
            if (id == Tracks)
            {
                (track, number) = ReadTracks(reader.ReadBody(size, MaxHeaderBytes), trackNumber);
                continue;
            }
            if (id == Info && size >= 0)
            {
                duration = ReadDuration(reader.ReadBody(size, MaxHeaderBytes));
                continue;
            }
            if (id == Cluster)
            {
                if (track is null) throw new NotSupportedException("The Matroska file has no track list before its audio.");
                pendingId = ReadCluster(reader, bodyEnd, size < 0, track, number);
                continue;
            }
            // A cut-off file keeps the frames read so far.
            if (size < 0) break;
            reader.Seek(bodyEnd);
        }
        if (track is null) throw new NotSupportedException("The Matroska file has no audio track this player can decode.");
        if (track.Offsets.Count == 0) throw new NotSupportedException("The Matroska audio track holds no frames.");
        track.DurationNanoseconds = duration;
        return track;
    }

    // The Info element's Duration (a float in TimestampScale units, 1 ms by default) in nanoseconds; -1 without one.
    private static long ReadDuration(byte[] info)
    {
        double scale = 1_000_000, duration = -1;
        foreach (var (id, start, end) in EbmlReader.Children(info))
        {
            ReadOnlySpan<byte> data = info.AsSpan(start, end - start);
            if (id == TimestampScale) scale = EbmlReader.UInt(data);
            else if (id == DurationElement) duration = ReadFloat(data);
        }
        return duration > 0 && scale > 0 && duration * scale < long.MaxValue ? (long)Math.Round(duration * scale) : -1;
    }

    // One TrackEntry element (RFC 9559), with the defaults the RFC gives elements that are absent.
    private sealed record Entry(long Number, long Type, string Codec, byte[] CodecPrivate, long Delay, byte[] Prefix, byte[]? KeyId, bool UnsupportedEncoding,
        double Rate, double OutputRate, int Channels, int Depth, string? Name, string Language, bool IsDefault, bool IsEnabled)
    {
        public ulong Uid { get; init; }

        public bool IsAudio => Type == 2 && Number > 0;

        public bool IsSupported => IsAudio && IsSupportedCodec(Codec) && !UnsupportedEncoding;

        public MatroskaAudioTrack ToInfo() => new(Number, Codec, IsSupported, Name, Language, IsDefault, IsEnabled, Channels, Rate, Depth)
        {
            IsEncrypted = KeyId is not null,
            KeyId = KeyId is null ? "" : Convert.ToHexStringLower(KeyId)
        };
    }

    private static List<Entry> ReadEntries(byte[] tracks)
    {
        List<Entry> entries = [];
        foreach (var (entryId, entryStart, entryEnd) in EbmlReader.Children(tracks))
        {
            if (entryId != TrackEntry) continue;
            ReadOnlySpan<byte> entry = tracks.AsSpan(entryStart, entryEnd - entryStart);
            long number = 0, type = 0, delay = 0;
            ulong uid = 0;
            string codec = "";
            byte[] codecPrivate = [];
            byte[] prefix = [];
            byte[]? keyId = null;
            bool unsupportedEncoding = false, isDefault = true, isEnabled = true;
            double rate = 8000, outputRate = 0;
            int channels = 1, depth = 0;
            string? name = null, language = null, bcp47 = null;
            foreach (var (id, start, end) in EbmlReader.Children(entry))
            {
                ReadOnlySpan<byte> data = entry[start..end];
                if (id == TrackNumber) number = (long)Math.Min(EbmlReader.UInt(data), long.MaxValue);
                else if (id == TrackType) type = (long)Math.Min(EbmlReader.UInt(data), long.MaxValue);
                else if (id == TrackUidElement) uid = EbmlReader.UInt(data);
                else if (id == CodecIdElement) codec = System.Text.Encoding.ASCII.GetString(data).TrimEnd('\0');
                else if (id == CodecPrivate) codecPrivate = data.ToArray();
                else if (id == CodecDelay) delay = (long)Math.Min(EbmlReader.UInt(data), long.MaxValue);
                else if (id == ContentEncodings) unsupportedEncoding = !ReadEncodings(data, out prefix, out keyId);
                else if (id == NameElement) name = Utf8(data);
                else if (id == LanguageElement) language = Utf8(data);
                else if (id == LanguageBcp47Element) bcp47 = Utf8(data);
                else if (id == FlagDefault) isDefault = EbmlReader.UInt(data) != 0;
                else if (id == FlagEnabled) isEnabled = EbmlReader.UInt(data) != 0;
                else if (id == Audio)
                {
                    foreach (var (aid, astart, aend) in EbmlReader.Children(data))
                    {
                        ReadOnlySpan<byte> value = data[astart..aend];
                        if (aid == SamplingFrequency) rate = ReadFloat(value);
                        else if (aid == OutputSamplingFrequency) outputRate = ReadFloat(value);
                        else if (aid == ChannelsElement) channels = (int)Math.Min(EbmlReader.UInt(value), int.MaxValue);
                        else if (aid == BitDepthElement) depth = (int)Math.Min(EbmlReader.UInt(value), int.MaxValue);
                    }
                }
            }
            // RFC 9559: LanguageBCP47, when present, replaces Language; Language defaults to "eng".
            entries.Add(new Entry(number, type, codec, codecPrivate, delay, prefix, keyId, unsupportedEncoding, rate, outputRate > 0 ? outputRate : rate, channels,
                depth, name, bcp47 ?? language ?? "eng", isDefault, isEnabled)
            { Uid = uid });
        }
        return entries;
    }

    private static string? Utf8(ReadOnlySpan<byte> data)
    {
        string s = System.Text.Encoding.UTF8.GetString(data).TrimEnd('\0').Trim();
        return s.Length == 0 ? null : s;
    }

    // The track to decode, and its number: the one asked for, or (trackNumber −1) the first audio track with a codec this reader is for.
    private static (MatroskaTrack, long) ReadTracks(byte[] tracks, long trackNumber)
    {
        List<Entry> entries = ReadEntries(tracks);
        Entry? chosen;
        if (trackNumber < 0)
        {
            chosen = entries.FirstOrDefault(e => e.IsAudio && IsSupportedCodec(e.Codec));
            if (chosen is null) throw new NotSupportedException("The Matroska file has no audio track this player can decode.");
        }
        else
        {
            chosen = entries.FirstOrDefault(e => e.Number == trackNumber);
            if (chosen is null || !chosen.IsAudio) throw new ArgumentException($"The Matroska file has no audio track number {trackNumber}.", nameof(trackNumber));
            if (!IsSupportedCodec(chosen.Codec)) throw new NotSupportedException($"Matroska track {trackNumber} uses the unsupported codec {chosen.Codec}.");
        }
        if (chosen.UnsupportedEncoding) throw new NotSupportedException("The Matroska audio track's encryption or compression is not supported.");
        return (new MatroskaTrack(chosen.Codec, chosen.CodecPrivate, chosen.Delay, chosen.Prefix, chosen.KeyId)
        {
            SampleRate = chosen.Rate,
            OutputSampleRate = chosen.OutputRate,
            Channels = chosen.Channels,
            BitDepth = chosen.Depth,
            Uid = chosen.Uid
        }, chosen.Number);
    }

    /// <summary>The audio tracks of the file, read from its track list without reading any frames; the stream position is restored.</summary>
    public static IReadOnlyList<MatroskaAudioTrack> ReadAudioTracks(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek) throw new NotSupportedException("Reading the Matroska track list needs a seekable stream.");
        long origin = stream.Position;
        try
        {
            EbmlReader reader = OpenDocument(stream);
            long segmentEnd = FindSegment(reader);
            while (reader.Position < segmentEnd)
            {
                long id = reader.ReadId();
                if (id < 0 || id == Cluster) break;
                long size = reader.ReadSize();
                if (size < 0) break;
                if (id == Tracks) return [.. ReadEntries(reader.ReadBody(size, MaxHeaderBytes)).Where(e => e.IsAudio).Select(e => e.ToInfo())];
                reader.Skip(size);
            }
            return [];
        }
        finally
        {
            stream.Position = origin;
        }
    }

    // An EBML float: 4 or 8 bytes, big-endian (0 bytes is 0).
    private static double ReadFloat(ReadOnlySpan<byte> data) => data.Length switch
    {
        4 => System.Buffers.Binary.BinaryPrimitives.ReadSingleBigEndian(data),
        8 => System.Buffers.Binary.BinaryPrimitives.ReadDoubleBigEndian(data),
        _ => 0
    };

    // Header stripping (ContentCompAlgo 3) of the frames is understood: its bytes go in front of every frame. So is WebM encryption of the
    // frames (ContentEncodingType 1, ContentEncAlgo 5 AES with AESSettingsCipherMode 1 CTR; the WebM encryption specification): the key ID is
    // kept, and an empty one when the file names none. Anything else (other ciphers, zlib and other compression, encodings of the private data,
    // encryption combined with any compression) is not.
    private static bool ReadEncodings(ReadOnlySpan<byte> encodings, out byte[] prefix, out byte[]? keyId)
    {
        prefix = [];
        keyId = null;
        foreach (var (encodingId, start, end) in EbmlReader.Children(encodings))
        {
            if (encodingId != ContentEncoding) continue;
            ReadOnlySpan<byte> encoding = encodings[start..end];
            ulong scope = 1, type = 0;
            bool stripping = false, encrypted = false;
            foreach (var (id, s, e) in EbmlReader.Children(encoding))
            {
                if (id == ContentEncodingScope) scope = EbmlReader.UInt(encoding[s..e]);
                else if (id == ContentEncodingType) type = EbmlReader.UInt(encoding[s..e]);
                else if (id == ContentEncryption)
                {
                    if (keyId is not null || !ReadEncryption(encoding[s..e], out byte[] id16)) return false;
                    keyId = id16;
                    encrypted = true;
                }
                else if (id == ContentCompression)
                {
                    ReadOnlySpan<byte> compression = encoding[s..e];
                    ulong algorithm = 0;
                    byte[] settings = [];
                    foreach (var (cid, cs, ce) in EbmlReader.Children(compression))
                    {
                        if (cid == ContentCompAlgo) algorithm = EbmlReader.UInt(compression[cs..ce]);
                        else if (cid == ContentCompSettings) settings = compression[cs..ce].ToArray();
                    }
                    if (algorithm != 3) return false;
                    stripping = true;
                    prefix = [.. prefix, .. settings];
                }
            }
            if (scope != 1 || stripping == encrypted || encrypted != (type == 1)) return false;
        }
        // The frames are decrypted as they are stored: header stripping on top of encryption would need the order of the two.
        return keyId is null || prefix.Length == 0;
    }

    // ContentEncryption: AES (ContentEncAlgo 5) in counter mode (AESSettingsCipherMode 1, the WebM encryption cipher, also when the settings
    // are absent), with its ContentEncKeyID.
    private static bool ReadEncryption(ReadOnlySpan<byte> encryption, out byte[] keyId)
    {
        keyId = [];
        ulong algorithm = 0, mode = 1;
        foreach (var (id, s, e) in EbmlReader.Children(encryption))
        {
            if (id == ContentEncAlgo) algorithm = EbmlReader.UInt(encryption[s..e]);
            else if (id == ContentEncKeyId) keyId = encryption[s..e].ToArray();
            else if (id == ContentEncAesSettings)
            {
                foreach (var (aid, a, b) in EbmlReader.Children(encryption[s..e]))
                {
                    if (aid == AesSettingsCipherMode) mode = EbmlReader.UInt(encryption[s..e][a..b]);
                }
            }
        }
        return algorithm == 5 && mode == 1;
    }

    // Reads a cluster's blocks. For a cluster of unknown size the first element that cannot be its child ends it; its ID is returned (−1 otherwise).
    private static long ReadCluster(EbmlReader reader, long end, bool unknownSize, MatroskaTrack track, long number)
    {
        while (reader.Position < end)
        {
            long id = reader.ReadId();
            if (id < 0) return -1;
            if (unknownSize && id is Cluster or Cues or Tags or Chapters or Attachments or SeekHead or Info or Tracks) return id;
            long size;
            try
            {
                size = reader.ReadSize();
            }
            catch (EndOfStreamException)
            {
                return -1;
            }
            if (size < 0) throw new InvalidDataException("A Matroska cluster element has no size.");
            long next = reader.Position + size;
            if (next > reader.Length)
            {
                // A cut-off file: the frames before the cut are kept, and nothing after it is read.
                reader.Seek(reader.Length);
                return -1;
            }
            if (id == SimpleBlock) ReadBlock(reader, next, track, number, 0);
            else if (id == BlockGroup) ReadBlockGroup(reader, next, track, number);
            reader.Seek(next);
        }
        return -1;
    }

    private static void ReadBlockGroup(EbmlReader reader, long end, MatroskaTrack track, long number)
    {
        // The Block comes first in the files seen, but DiscardPadding may come before it: find both, then read the block.
        long blockStart = -1, blockEnd = -1, padding = 0;
        Span<byte> data = stackalloc byte[8];
        while (reader.Position < end)
        {
            long id = reader.ReadId();
            long size = reader.ReadSize();
            if (id < 0 || size < 0 || reader.Position + size > end) break;
            if (id == Block)
            {
                blockStart = reader.Position;
                blockEnd = reader.Position + size;
            }
            else if (id == DiscardPadding && size <= 8)
            {
                reader.ReadExactly(data[..(int)size]);
                padding = EbmlReader.Int(data[..(int)size]);
                continue;
            }
            reader.Skip(size);
        }
        if (blockStart < 0) return;
        reader.Seek(blockStart);
        ReadBlock(reader, blockEnd, track, number, padding);
    }

    // A block: track number (a variable-size integer), a 16-bit relative timestamp, flags, then one frame or a lace of frames.
    private static void ReadBlock(EbmlReader reader, long end, MatroskaTrack track, long number, long padding)
    {
        int first = reader.ReadByte();
        if (first < 0) return;
        int length = EbmlReader.LeadingLength(first);
        if (length > 8) throw new InvalidDataException("A Matroska block names no track.");
        long blockTrack = first & (0xFF >> length);
        for (int i = 1; i < length; i++) blockTrack = blockTrack << 8 | (uint)reader.ReadByte();
        if (blockTrack != number) return;
        reader.Skip(2);
        int flags = reader.ReadByte();
        if (flags < 0) return;
        int lacing = flags >> 1 & 3;
        Span<long> sizes = stackalloc long[MaxLacedFrames];
        int count = 1;
        if (lacing != 0)
        {
            count = reader.ReadByte() + 1;
            if (count <= 0) return;
            long total = 0;
            switch (lacing)
            {
                case 1:
                    // Xiph lacing: each size but the last is a run of 255s and a final smaller byte.
                    for (int i = 0; i < count - 1; i++)
                    {
                        long size = 0;
                        int b;
                        do
                        {
                            b = reader.ReadByte();
                            if (b < 0) return;
                            size += b;
                        } while (b == 255);
                        sizes[i] = size;
                        total += size;
                    }
                    break;
                case 3:
                    // EBML lacing: the first size as an unsigned variable-size integer, then each following one as a signed difference from the last.
                    long previous = ReadVint(reader, out _);
                    sizes[0] = previous;
                    total = previous;
                    for (int i = 1; i < count - 1; i++)
                    {
                        long raw = ReadVint(reader, out int bytes);
                        previous += raw - ((1L << (7 * bytes - 1)) - 1);
                        sizes[i] = previous;
                        total += previous;
                    }
                    break;
            }
            long remaining = end - reader.Position;
            if (lacing == 2)
            {
                if (remaining % count != 0) throw new InvalidDataException("A Matroska fixed-size lace does not divide evenly.");
                for (int i = 0; i < count - 1; i++) sizes[i] = remaining / count;
                total = remaining / count * (count - 1);
            }
            sizes[count - 1] = remaining - total;
        }
        else sizes[0] = end - reader.Position;

        Span<byte> head = stackalloc byte[2];
        byte[] prefix = track.Prefix;
        for (int i = 0; i < count; i++)
        {
            long size = sizes[i];
            if (size < 0 || reader.Position + size > end) throw new InvalidDataException("A Matroska lace is damaged.");
            long offset = reader.Position;
            head.Clear();
            int fromPrefix = Math.Min(2, prefix.Length);
            prefix.AsSpan(0, fromPrefix).CopyTo(head);
            int fromFrame = (int)Math.Min(2 - fromPrefix, size);
            reader.ReadExactly(head.Slice(fromPrefix, fromFrame));
            reader.Seek(offset + size);
            track.Offsets.Add(offset);
            track.Sizes.Add((int)size);
            track.Starts.Add((ushort)(head[0] << 8 | head[1]));
        }
        track.EndPaddingNanoseconds = padding;
    }

    private static long ReadVint(EbmlReader reader, out int length)
    {
        int first = reader.ReadByte();
        if (first < 0) throw new EndOfStreamException("A Matroska lace is cut off.");
        length = EbmlReader.LeadingLength(first);
        if (length > 8) throw new InvalidDataException("A Matroska lace size is invalid.");
        long value = first & (0xFF >> length);
        for (int i = 1; i < length; i++) value = value << 8 | (uint)reader.ReadByte();
        return value;
    }
}
