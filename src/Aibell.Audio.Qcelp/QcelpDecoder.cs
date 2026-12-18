using System.Buffers.Binary;

namespace Aibell.Audio.Qcelp;

/// <summary>
/// Opens QCELP 13K (Qualcomm PureVoice, 3GPP2 C.S0020-0 / TIA/EIA/IS-733) audio: .qcp files (RFC 3625) and the QCELP tracks of MP4 / 3G2 files
/// (3GPP2 C.S0050-B section 8.4.6, as an 'sqcp' sample entry or as 'mp4a' with object type 0xE1). The audio is 8 kHz mono. EVRC and SMV
/// .qcp files, which share the container, are refused.
/// </summary>
public static class QcelpDecoder
{
    // .qcp files are played in packets of this many frames (half a second), so a long file needs few packet entries.
    private const int QcpPacketFrames = 25;
    private const int MaxDataBytes = 1 << 30;

    private static readonly uint SqcpEntry = Mp4AudioTrack.Tag("sqcp");
    private static readonly uint Mp4aEntry = Mp4AudioTrack.Tag("mp4a");

    // The codec GUIDs of QCELP 13K in RFC 3625 section 4, {5E7F6D41-B115-11D0-BA91-00805FB4B97E} and {5E7F6D42-...}, as stored (the first
    // three fields little-endian); only the first byte differs.
    private static ReadOnlySpan<byte> QcelpGuid => [0x41, 0x6D, 0x7F, 0x5E, 0x15, 0xB1, 0xD0, 0x11, 0xBA, 0x91, 0x00, 0x80, 0x5F, 0xB4, 0xB9, 0x7E];

    /// <summary>True when <paramref name="head"/> starts a .qcp file: a RIFF form of type 'QLCM' (RFC 3625 section 4).</summary>
    /// <param name="head">The first bytes of the file, at least 12.</param>
    /// <returns>True for a QCP file, whatever its codec.</returns>
    public static bool Sniff(ReadOnlySpan<byte> head) => head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8) && head.Slice(8, 4).SequenceEqual("QLCM"u8);

    /// <summary>
    /// Opens a .qcp file (RFC 3625) of QCELP 13K: its 'fmt ' chunk must name the QCELP codec, and its 'data' chunk holds the packets, each a rate
    /// octet and a frame (variable rate), or packets of one fixed size (fixed rate). The rate map must agree with the frame sizes of RFC 2658. A
    /// rate octet the standard does not define ends the audio, as the frames after it cannot be found.
    /// </summary>
    /// <param name="stream">The file, seekable and positioned at its start. On success the decoder owns it and disposes it with itself; when opening fails the caller still owns it.</param>
    /// <returns>An 8 kHz mono decoder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="NotSupportedException">The stream cannot seek, or the file holds EVRC, SMV or another codec.</exception>
    /// <exception cref="InvalidDataException">The file is not a QCP file or is damaged.</exception>
    /// <example>
    /// <code language="csharp">
    /// using IAudioDecoder decoder = QcelpDecoder.Open(File.OpenRead("memo.qcp"));
    /// float[] buffer = new float[4096];
    /// while (decoder.Read(buffer, 4096) is int frames and &gt; 0)
    /// {
    ///     // Use buffer[..frames].
    /// }
    /// </code>
    /// </example>
    public static IAudioDecoder Open(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek) throw new NotSupportedException("QCP decoding needs a seekable stream.");
        long start = stream.Position;
        Span<byte> header = stackalloc byte[12];
        if (stream.ReadAtLeast(header, 12, throwOnEndOfStream: false) < 12 || !Sniff(header)) throw new InvalidDataException("The file is not a QCP file.");
        long end = Math.Min(stream.Length, start + 8 + (long)BinaryPrimitives.ReadUInt32LittleEndian(header[4..]));
        byte[]? format = null;
        long rateFlag = -1, dataStart = -1, dataLength = 0;
        long position = start + 12;
        Span<byte> chunk = stackalloc byte[8];
        Span<byte> vrat = stackalloc byte[8];
        while (position + 8 <= end)
        {
            stream.Position = position;
            stream.ReadExactly(chunk);
            long size = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            long body = position + 8;
            bool whole = body + size <= stream.Length;
            if (chunk[..4].SequenceEqual("fmt "u8) && format is null)
            {
                if (size < 150 || size > 4096 || !whole) throw new InvalidDataException("The QCP format chunk is damaged.");
                format = new byte[150];
                stream.ReadExactly(format);
            }
            else if (chunk[..4].SequenceEqual("vrat"u8) && size >= 8 && whole)
            {
                stream.ReadExactly(vrat);
                rateFlag = BinaryPrimitives.ReadUInt32LittleEndian(vrat);
            }
            else if (chunk[..4].SequenceEqual("data"u8))
            {
                dataStart = body;
                dataLength = Math.Min(size, end - body);
                break;
            }
            position = body + size + (size & 1);
        }
        if (format is null || dataStart < 0) throw new InvalidDataException("The QCP file has no format or data chunk.");
        CheckFormat(format);
        int packetSize = BinaryPrimitives.ReadUInt16LittleEndian(format.AsSpan(102));
        // RFC 3625 section 5: without a 'vrat' chunk, or with a zero flag, every packet is packet-size bytes.
        bool variable = rateFlag is > 0 and < 0xFFFF0000;
        if (!variable && (packetSize < 1 || packetSize > 1024)) throw new InvalidDataException("The QCP packet size is damaged.");
        long[] frameOffsets = Index(stream, dataStart, Math.Min(dataLength, MaxDataBytes), variable ? 0 : packetSize, out long dataEnd);
        int frames = frameOffsets.Length;
        int packets = (frames + QcpPacketFrames - 1) / QcpPacketFrames;
        long[] offsets = new long[packets];
        int[] sizes = new int[packets];
        long[] starts = new long[packets + 1];
        for (int i = 0; i < packets; i++)
        {
            int first = i * QcpPacketFrames, count = Math.Min(QcpPacketFrames, frames - first);
            offsets[i] = frameOffsets[first];
            sizes[i] = (int)((first + count < frames ? frameOffsets[first + count] : dataEnd) - offsets[i]);
            starts[i + 1] = starts[i] + count * QcelpFrameDecoder.FrameSamples;
        }
        QcelpPacketCodec codec = new(QcpPacketFrames, variable ? 0 : packetSize);
        stream.Position = start;
        return new PacketTrackDecoder(stream, codec, offsets, sizes, starts, 0, starts[^1]);
    }

    // RFC 3625 section 4: the codec must be QCELP 13K, and the rate map, when given, must size each rate as RFC 2658 does.
    private static void CheckFormat(ReadOnlySpan<byte> format)
    {
        ReadOnlySpan<byte> guid = format.Slice(2, 16);
        if (guid[0] is not (0x41 or 0x42) || !guid[1..].SequenceEqual(QcelpGuid[1..]))
            throw new NotSupportedException("The QCP file holds a codec other than QCELP 13K (EVRC or SMV).");
        uint rates = BinaryPrimitives.ReadUInt32LittleEndian(format[110..]);
        for (int i = 0; i < Math.Min(8u, rates); i++)
        {
            int size = format[114 + 2 * i];
            byte rate = format[115 + 2 * i];
            if (size == 0 && rate == 0) continue;
            if (QcelpFrameDecoder.FrameBytes(rate) != size) throw new InvalidDataException("The QCP rate map does not match QCELP 13K.");
        }
    }

    // The file offset of every frame in the data chunk, up to its end, a frame cut short, or a rate octet with no frame size.
    private static long[] Index(Stream stream, long dataStart, long dataLength, int packetSize, out long dataEnd)
    {
        stream.Position = dataStart;
        List<long> frames = [];
        byte[] buffer = new byte[1 << 16];
        long offset = 0, bufferStart = 0;
        int filled = 0;
        while (offset < dataLength)
        {
            if (offset >= bufferStart + filled)
            {
                bufferStart = offset;
                stream.Position = dataStart + offset;
                filled = stream.ReadAtLeast(buffer, (int)Math.Min(buffer.Length, dataLength - offset), throwOnEndOfStream: false);
                if (filled == 0) break;
            }
            int size = QcelpPacketCodec.FrameSize(buffer[offset - bufferStart]);
            int stride = packetSize > 0 ? packetSize : size;
            if (size < 0 || stride < size || offset + stride > dataLength) break;
            frames.Add(dataStart + offset);
            offset += stride;
        }
        dataEnd = dataStart + offset;
        return [.. frames];
    }

    /// <summary>
    /// The first QCELP track of an MP4 or 3G2 file (seekable), stored as 3GPP2 C.S0050-B section 8.4.6 defines: an 'sqcp' sample entry with
    /// a 'dqcp' box, or an 'mp4a' entry whose decoder configuration has object type 0xE1. Each sample holds whole frames, each a rate octet and its
    /// frame. A single media edit trims the presentation. Throws <see cref="NotSupportedException"/> when the file has no such track.
    /// </summary>
    /// <param name="stream">The file, seekable and positioned at its start. On success the decoder owns it and disposes it with itself; when opening fails the caller still owns it.</param>
    /// <returns>An 8 kHz mono decoder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="NotSupportedException">The stream cannot seek, or the file has no QCELP track.</exception>
    /// <exception cref="InvalidDataException">The file is damaged.</exception>
    public static IAudioDecoder OpenMp4(Stream stream) => OpenMp4(stream, null);

    /// <summary>
    /// <see cref="OpenMp4(Stream)"/> for a track that may be encrypted (ISO/IEC 23001-7: <c>cenc</c>, <c>cens</c>, <c>cbc1</c> or <c>cbcs</c>),
    /// decrypted with <paramref name="keys"/>.
    /// </summary>
    /// <param name="stream">The file, seekable and positioned at its start. On success the decoder owns it and disposes it with itself; when opening fails the caller still owns it.</param>
    /// <param name="keys">The keys for an encrypted track, or null.</param>
    /// <returns>An 8 kHz mono decoder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="NotSupportedException">The stream cannot seek, or the file has no QCELP track.</exception>
    /// <exception cref="InvalidDataException">The file is damaged.</exception>
    /// <exception cref="AudioKeyException">The track is encrypted and <paramref name="keys"/> lacks its key.</exception>
    public static IAudioDecoder OpenMp4(Stream stream, AudioDecryptionKeys? keys)
    {
        Mp4AudioTrack track = Mp4AudioTrack.Read(stream, type => type == SqcpEntry || type == Mp4aEntry);
        int framesPerSample = SampleEntryFrames(track);
        long[] starts = new long[track.Sizes.Length + 1];
        int maxFrames = framesPerSample;
        for (int i = 0; i < track.Sizes.Length; i++)
        {
            long frames = track.MediaTimescale == 0 ? framesPerSample
                : Math.Max(1, (track.Durations[i] * 8000 / track.MediaTimescale + QcelpFrameDecoder.FrameSamples / 2) / QcelpFrameDecoder.FrameSamples);
            frames = Math.Min(frames, Math.Max(1, track.Sizes[i]));
            maxFrames = (int)Math.Max(maxFrames, frames);
            starts[i + 1] = starts[i] + frames * QcelpFrameDecoder.FrameSamples;
        }
        long start = 0, length = starts[^1];
        Mp4EditListEntry[] media = [.. track.Edits.Where(e => e.MediaTime >= 0)];
        if (track.Edits.Length == 1 && media.Length == 1 && media[0].RateInteger == 1 && track.MovieTimescale != 0 && track.MediaTimescale != 0)
        {
            start = Math.Min(length, media[0].MediaTime * 8000 / track.MediaTimescale);
            if (media[0].SegmentDuration > 0) length = Math.Min(length - start, media[0].SegmentDuration * 8000 / track.MovieTimescale);
            else length -= start;
        }
        Mp4SampleDecryptor? decryptor = track.CreateDecryptor(keys);
        QcelpPacketCodec codec = new(maxFrames);
        return new PacketTrackDecoder(stream, codec, track.Offsets, track.Sizes, starts, start, length) { Decryptor = decryptor, Tags = track.Tags };
    }

    // The frames per sample the entry declares (C.S0050-B Table 8-14), 1 when it does not say; NotSupportedException for an 'mp4a' entry that is
    // not QCELP.
    private static int SampleEntryFrames(Mp4AudioTrack track)
    {
        ReadOnlySpan<byte> entry = track.Entry;
        if (entry.Length < 28) throw new InvalidDataException("The QCELP sample entry is too short.");
        int version = BinaryPrimitives.ReadUInt16BigEndian(entry[8..]);
        int children = 28 + version switch { 1 => 16, 2 => 36, _ => 0 };
        if (track.EntryType == SqcpEntry)
        {
            ReadOnlySpan<byte> dqcp = FindBox(entry, children, "dqcp"u8, descend: false);
            return dqcp.Length >= 6 && dqcp[5] > 0 ? dqcp[5] : 1;
        }
        ReadOnlySpan<byte> esds = FindBox(entry, children, "esds"u8, descend: true);
        if (esds.IsEmpty || !IsQcelpEsds(esds)) throw new NotSupportedException("The MP4 audio is not QCELP.");
        return 1;
    }

    // The content of the first box of the type among the boxes from `position` (looking inside a QuickTime 'wave' box when descend is set).
    private static ReadOnlySpan<byte> FindBox(ReadOnlySpan<byte> data, int position, ReadOnlySpan<byte> type, bool descend)
    {
        while (position + 8 <= data.Length)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(data[position..]);
            if (size < 8 || size > data.Length - position) break;
            ReadOnlySpan<byte> content = data.Slice(position + 8, (int)size - 8);
            if (data.Slice(position + 4, 4).SequenceEqual(type)) return content;
            if (descend && data.Slice(position + 4, 4).SequenceEqual("wave"u8) && FindBox(content, 0, type, false) is { IsEmpty: false } inner) return inner;
            position += (int)size;
        }
        return [];
    }

    // An 'esds' box (ISO/IEC 14496-1) whose DecoderConfigDescriptor has objectTypeIndication 0xE1, 13K speech in C.S0050-B section 8.4.6.3. Its
    // decoder specific information, when present, is the .qcp header's QLCM and 'fmt ' chunk, which must name QCELP 13K.
    private static bool IsQcelpEsds(ReadOnlySpan<byte> box)
    {
        if (box.Length < 4) return false;
        ReadOnlySpan<byte> data = box[4..];
        int position = 0;
        if (!ReadDescriptor(data, ref position, out byte tag, out _) || tag != 0x03 || data.Length - position < 3) return false;
        int flags = data[position + 2];
        position += 3;
        if ((flags & 0x80) != 0) position += 2;
        if ((flags & 0x40) != 0 && position < data.Length) position += 1 + data[position];
        if ((flags & 0x20) != 0) position += 2;
        if (position > data.Length || !ReadDescriptor(data, ref position, out tag, out _) || tag != 0x04 || data.Length - position < 13) return false;
        if (data[position] != 0xE1) return false;
        position += 13;
        if (ReadDescriptor(data, ref position, out tag, out int length) && tag == 0x05)
        {
            ReadOnlySpan<byte> info = data.Slice(position, length);
            // "QLCM", then the 'fmt ' chunk header and its body (RFC 3625 section 4).
            if (info.Length >= 12 + 150 && info[..4].SequenceEqual("QLCM"u8) && info.Slice(4, 4).SequenceEqual("fmt "u8)) CheckFormat(info.Slice(12, 150));
        }
        return true;
    }

    // Descriptor length: 1 to 4 bytes of 7 bits, the top bit says another follows (ISO/IEC 14496-1, subclause 8.3.3).
    private static bool ReadDescriptor(ReadOnlySpan<byte> data, ref int position, out byte tag, out int length)
    {
        tag = 0;
        length = 0;
        if (position >= data.Length) return false;
        tag = data[position++];
        for (int i = 0; i < 4; i++)
        {
            if (position >= data.Length) return false;
            byte next = data[position++];
            length = length << 7 | next & 0x7F;
            if ((next & 0x80) == 0) break;
        }
        return length <= data.Length - position;
    }
}
