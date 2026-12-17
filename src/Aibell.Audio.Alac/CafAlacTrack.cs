// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Tiglate Pileser III.
// Part of Aibell.Audio.Alac, which is licensed under the Apache License, Version 2.0 (see LICENSE.Alac and NOTICE).

namespace Aibell.Audio.Alac;

/// <summary>
/// Reads the ALAC audio of a Core Audio Format file (Apple, Core Audio Format Specification 1.0) through Core's chunk reader: the magic cookie
/// ('kuki', given to the decoder as it is, bare or in its 'frma'/'alac' atoms: ALACMagicCookieDescription.txt), the packets of the packet table,
/// whose priming and remainder frames are trimmed, and the information strings (as tags). The channel layout ('chan') is not needed: ALAC's
/// own channel order applies.
/// </summary>
internal static class CafAlacTrack
{
    /// <summary>True when the bytes start a CAF file.</summary>
    public static bool Sniff(ReadOnlySpan<byte> head) => CafFile.Sniff(head);

    /// <summary>Reads the chunks of the CAF file at the stream's position. Throws <see cref="InvalidDataException"/> or <see cref="NotSupportedException"/>.</summary>
    public static Mp4AlacTrack Read(Stream stream) => Read(stream, CafFile.Read(stream));

    /// <summary>The ALAC track of a CAF file whose chunks have been read.</summary>
    public static Mp4AlacTrack Read(Stream stream, CafFile file)
    {
        if (file.FormatId != CafFile.Code("alac")) throw new NotSupportedException($"The CAF file holds '{CafFile.Name(file.FormatId)}' audio, not Apple Lossless.");
        byte[] cookie = file.Cookie ?? throw new InvalidDataException("The CAF file has no ALAC magic cookie.");
        AlacConfig config = AlacConfig.Parse(cookie);
        (long[] offsets, int[] sizes, long[] starts) = file.Packets(config.FrameLength);
        if (sizes.Length == 0) throw new InvalidDataException("The CAF file holds no ALAC packets.");
        // The last packet is usually a partial frame that says how long it is; some writers count it as whole in the packet table.
        byte[] last = new byte[Math.Min(sizes[^1], 16)];
        stream.Position = offsets[^1];
        stream.ReadExactly(last);
        long lastFrames = AlacFrameDecoder.PacketFrames(last, (int)Math.Min(starts[^1] - starts[^2], int.MaxValue));
        starts[^1] = starts[^2] + lastFrames;

        AlacSegment[]? presentation = file.Presentation(starts[^1]) is (long start, long length) ? [new AlacSegment(start, length, false)] : null;
        return Mp4AlacTrack.Create(cookie, offsets, sizes, starts, presentation, file.Tags);
    }
}
