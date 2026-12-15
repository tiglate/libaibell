// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Tiglate Pileser III.
// Part of Aibell.Audio.Alac, which is licensed under the Apache License, Version 2.0 (see LICENSE.Alac and NOTICE).

using System.Buffers.Binary;
using System.Text;

namespace Aibell.Audio.Alac;

/// <summary>
/// Reads the ALAC audio of a Core Audio Format file (Apple, Core Audio Format Specification 1.0): the audio description ('desc', first), the
/// magic cookie ('kuki', given to the decoder as it is, bare or in its 'frma'/'alac' atoms: ALACMagicCookieDescription.txt), the packet table
/// ('pakt': packet sizes as variable-length integers, and the priming and remainder frames, which are trimmed), the audio data ('data', whose
/// size may be -1 when it is the last chunk) and the information strings ('info', as tags). Other chunks, the channel layout ('chan')
/// included, are skipped: ALAC's own channel order applies.
/// </summary>
internal static class CafAlacTrack
{
    private const int MaxCookieBytes = 1 << 20;
    private const int MaxInfoBytes = 1 << 20;
    private const int MaxTableBytes = 256 << 20;
    private const int MaxPacketBytes = 16 << 20;
    private const int MaxPacketFrames = 1 << 20;

    /// <summary>True when the bytes start a CAF file.</summary>
    public static bool Sniff(ReadOnlySpan<byte> head) => head.Length >= 8 && head[..4].SequenceEqual("caff"u8);

    /// <summary>Reads the chunks of the CAF file at the stream's position. Throws <see cref="InvalidDataException"/> or <see cref="NotSupportedException"/>.</summary>
    public static Mp4AlacTrack Read(Stream stream)
    {
        long origin = stream.Position;
        long length = stream.Length;
        Span<byte> header = stackalloc byte[12];
        Span<byte> desc = stackalloc byte[32];
        stream.ReadExactly(header[..8]);
        if (!Sniff(header)) throw new InvalidDataException("This is not a CAF file.");
        if (BinaryPrimitives.ReadUInt16BigEndian(header[4..]) != 1) throw new NotSupportedException("Only CAF version 1 is supported.");

        bool first = true;
        int framesPerPacket = 0, bytesPerPacket = 0;
        byte[]? cookie = null, table = null;
        long packetCount = -1, validFrames = -1;
        int priming = 0, remainder = 0;
        long audioStart = -1, audioEnd = -1;
        AudioTags tags = AudioTags.Empty;
        long position = origin + 8;
        while (position + 12 <= length)
        {
            stream.Position = position;
            stream.ReadExactly(header);
            uint type = BinaryPrimitives.ReadUInt32BigEndian(header);
            long size = BinaryPrimitives.ReadInt64BigEndian(header[4..]);
            long start = position + 12;
            bool isData = type == Code("data");
            // Only the audio data may have an unknown size (-1), and then it runs to the end of the file.
            if (size == -1 && isData) size = length - start;
            if (size < 0) throw new InvalidDataException("A CAF chunk has a negative size.");
            // Compared against what is left, so that a size near Int64.MaxValue cannot overflow.
            bool cut = size > length - start;
            long end = cut ? length : start + size;

            if (first && type != Code("desc")) throw new InvalidDataException("The CAF file does not start with its audio description.");
            if (type == Code("desc"))
            {
                if (size < 32 || end - start < 32) throw new InvalidDataException("The CAF audio description is too short.");
                stream.ReadExactly(desc);
                uint format = BinaryPrimitives.ReadUInt32BigEndian(desc[8..]);
                if (format != Code("alac")) throw new NotSupportedException($"The CAF file holds '{Name(format)}' audio; only Apple Lossless is decoded.");
                bytesPerPacket = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(desc[16..]), int.MaxValue);
                framesPerPacket = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(desc[20..]), int.MaxValue);
            }
            else if (type == Code("kuki"))
            {
                if (size > MaxCookieBytes) throw new InvalidDataException("The CAF magic cookie is too large.");
                cookie = Read(stream, (int)(end - start));
            }
            else if (type == Code("pakt"))
            {
                if (size < 24) throw new InvalidDataException("The CAF packet table is too short.");
                if (size > MaxTableBytes) throw new NotSupportedException("The CAF packet table is too large.");
                byte[] pakt = Read(stream, (int)(end - start));
                if (pakt.Length < 24) throw new InvalidDataException("The CAF packet table is cut off.");
                packetCount = BinaryPrimitives.ReadInt64BigEndian(pakt);
                validFrames = BinaryPrimitives.ReadInt64BigEndian(pakt.AsSpan(8));
                priming = BinaryPrimitives.ReadInt32BigEndian(pakt.AsSpan(16));
                remainder = BinaryPrimitives.ReadInt32BigEndian(pakt.AsSpan(20));
                table = pakt[24..];
            }
            else if (type == Code("info") && size <= MaxInfoBytes)
            {
                tags = ReadInfo(Read(stream, (int)(end - start)));
            }
            else if (isData)
            {
                if (size < 4) throw new InvalidDataException("The CAF audio data chunk is too short.");
                audioStart = start + 4; // after mEditCount
                audioEnd = end;
            }
            first = false;
            if (cut || isData && end >= length) break;
            position = end;
        }

        if (first) throw new InvalidDataException("The CAF file has no audio description.");
        if (cookie is null) throw new InvalidDataException("The CAF file has no ALAC magic cookie.");
        if (audioStart < 0) throw new InvalidDataException("The CAF file has no audio data.");
        AlacConfig config = AlacConfig.Parse(cookie);
        (long[] offsets, int[] sizes, long[] starts) = Packets(table, packetCount, bytesPerPacket, framesPerPacket > 0 ? framesPerPacket : 0,
            config.FrameLength, audioStart, audioEnd);
        if (sizes.Length == 0) throw new InvalidDataException("The CAF file holds no ALAC packets.");
        // The last packet is usually a partial frame that says how long it is; some writers count it as whole in the packet table.
        byte[] last = new byte[Math.Min(sizes[^1], 16)];
        stream.Position = offsets[^1];
        stream.ReadExactly(last);
        long lastFrames = AlacFrameDecoder.PacketFrames(last, (int)Math.Min(starts[^1] - starts[^2], int.MaxValue));
        starts[^1] = starts[^2] + lastFrames;

        // Priming frames come first and remainder frames are left out of the last packet; mNumberValidFrames is what remains.
        AlacSegment[]? presentation = null;
        long total = starts[^1];
        if (table is not null && priming >= 0 && remainder >= 0 && validFrames >= 0 && priming + validFrames <= total && (priming > 0 || validFrames < total))
        {
            presentation = [new AlacSegment(priming, validFrames, false)];
        }
        return Mp4AlacTrack.Create(cookie, offsets, sizes, starts, presentation, tags);
    }

    // The packets from the table (or, without one, from a constant packet size), cut at the end of the audio data.
    private static (long[], int[], long[]) Packets(byte[]? table, long count, int bytesPerPacket, int framesPerPacket, int frameLength, long audioStart, long audioEnd)
    {
        List<long> offsets = [];
        List<int> sizes = [];
        List<long> starts = [0];
        long offset = audioStart, frame = 0;
        if (table is null || count <= 0 && bytesPerPacket > 0)
        {
            if (bytesPerPacket <= 0) throw new InvalidDataException("The CAF file has variable-size packets but no packet table.");
            int frames = framesPerPacket > 0 ? framesPerPacket : frameLength;
            for (; offset + bytesPerPacket <= audioEnd; offset += bytesPerPacket)
            {
                offsets.Add(offset);
                sizes.Add(bytesPerPacket);
                starts.Add(frame += frames);
            }
            return ([.. offsets], [.. sizes], [.. starts]);
        }

        // Each packet: its size unless the format gives one, then its frames unless the format gives them.
        int at = 0;
        for (long p = 0; p < count; p++)
        {
            long size = bytesPerPacket > 0 ? bytesPerPacket : Varint(table, ref at);
            long frames = framesPerPacket > 0 ? framesPerPacket : Varint(table, ref at);
            if (size < 0 || frames < 0) break; // the table is cut off
            if (size == 0 || size > MaxPacketBytes || frames == 0 || frames > MaxPacketFrames) throw new InvalidDataException("A CAF packet description is invalid.");
            if (offset + size > audioEnd) break; // the audio is cut off
            offsets.Add(offset);
            sizes.Add((int)size);
            starts.Add(frame += frames);
            offset += size;
        }
        return ([.. offsets], [.. sizes], [.. starts]);
    }

    // A variable-length integer of the packet table: 7 bits a byte, most significant group first, the high bit set on every byte but the last.
    // -1 when the table ends first; a value of more than 56 bits is refused.
    internal static long Varint(ReadOnlySpan<byte> table, ref int at)
    {
        long value = 0;
        for (int i = 0; i < 8; i++)
        {
            if (at >= table.Length) return -1;
            byte b = table[at++];
            value = value << 7 | (long)(b & 0x7F);
            if ((b & 0x80) == 0) return value;
        }
        throw new InvalidDataException("A CAF packet table entry is too long.");
    }

    // The Information chunk: a count, then that many pairs of null-terminated UTF-8 strings. A damaged chunk gives the pairs before the damage.
    internal static AudioTags ReadInfo(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4) return AudioTags.Empty;
        uint count = BinaryPrimitives.ReadUInt32BigEndian(data);
        data = data[4..];
        Dictionary<string, string> fields = new(StringComparer.Ordinal);
        for (uint i = 0; i < count && data.Length > 0; i++)
        {
            int keyEnd = data.IndexOf((byte)0);
            if (keyEnd < 0) break;
            int valueEnd = data[(keyEnd + 1)..].IndexOf((byte)0);
            if (valueEnd < 0) break;
            string key = Encoding.UTF8.GetString(data[..keyEnd]);
            string value = Encoding.UTF8.GetString(data.Slice(keyEnd + 1, valueEnd)).Trim();
            if (value.Length > 0) fields.TryAdd(key, value);
            data = data[(keyEnd + 1 + valueEnd + 1)..];
        }
        if (fields.Count == 0) return AudioTags.Empty;
        string? Field(string key) => fields.TryGetValue(key, out string? value) ? value : null;
        static IReadOnlyList<string> List(string? value) => value is null ? [] : [value];
        (int track, int trackTotal) = AudioTags.ParseNumberPair(Field("track number"));
        string? year = Field("year");
        return new AudioTags
        {
            Title = Field("title"),
            Artists = List(Field("artist")),
            Album = Field("album"),
            Composer = Field("composer"),
            Genres = List(Field("genre")),
            Comment = Field("comments"),
            Copyright = Field("copyright"),
            TrackNumber = track,
            TrackTotal = trackTotal,
            Date = year,
            Year = AudioTags.ParseYear(year),
        };
    }

    private static byte[] Read(Stream stream, int count)
    {
        byte[] bytes = new byte[count];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static uint Code(string name) => BinaryPrimitives.ReadUInt32BigEndian(Encoding.ASCII.GetBytes(name));

    private static string Name(uint code) => new([.. Encoding.ASCII.GetString(BitConverter.GetBytes(BinaryPrimitives.ReverseEndianness(code))).Select(c => char.IsControl(c) ? '?' : c)]);
}
