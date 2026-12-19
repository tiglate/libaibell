namespace Aibell.Audio.Cdda;

/// <summary>
/// The sizes of what a drive returns beside a sector's audio, and helpers to read it: the C2 error pointers that
/// <see cref="ICdAudioReader.ReadSectorsWithErrorPointers"/> gives and the raw P–W sub-channel that
/// <see cref="ICdAudioReader.ReadSectorsWithSubChannel"/> gives (SCSI MMC, READ CD).
/// </summary>
public static class CdSector
{
    /// <summary>The C2 error pointers of one sector: one bit for each of its <see cref="CddaDecoder.SectorBytes"/> bytes, 294 bytes.</summary>
    public const int ErrorPointerBytes = CddaDecoder.SectorBytes / 8;

    /// <summary>The raw P–W sub-channel of one sector: 96 bytes, each holding one bit of each of the eight channels.</summary>
    public const int SubChannelBytes = 96;

    /// <summary>The bytes of one of the eight sub-channels in a sector: 96 bits.</summary>
    public const int ChannelBytes = SubChannelBytes / 8;

    /// <summary>
    /// Whether the drive flagged any byte of a sector: a set C2 error pointer bit marks a byte the drive's error correction could not correct,
    /// which it then returns concealed (interpolated) or as it stood.
    /// </summary>
    /// <param name="errorPointers">The <see cref="ErrorPointerBytes"/> bytes of a sector's error pointers.</param>
    /// <returns>True when any bit is set.</returns>
    public static bool HasErrors(ReadOnlySpan<byte> errorPointers) => errorPointers.ContainsAnyExcept((byte)0);

    /// <summary>
    /// Gathers one channel from a sector's raw sub-channel: bit 7 of each of the 96 bytes is P, bit 6 is Q and so on down to W in bit 0; the
    /// channel's 96 bits are packed into 12 bytes, the first byte's bit first, most significant bit first. Channel Q (1) gives the 12 bytes of
    /// the sector's Q sub-channel: control and ADR, then (with ADR 1) the track, index and times, and its CRC. The R–W channels are as on the
    /// disc, interleaved and without their error correction undone, as CD+G graphics are stored.
    /// </summary>
    /// <param name="subChannel">The <see cref="SubChannelBytes"/> bytes of a sector's raw sub-channel.</param>
    /// <param name="channel">The channel: 0 for P, 1 for Q, up to 7 for W.</param>
    /// <param name="destination">Receives the <see cref="ChannelBytes"/> bytes of the channel.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="channel"/> is outside 0 to 7.</exception>
    /// <exception cref="ArgumentException">A span is too short.</exception>
    public static void ExtractChannel(ReadOnlySpan<byte> subChannel, int channel, Span<byte> destination)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(channel);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(channel, 7);
        if (subChannel.Length < SubChannelBytes) throw new ArgumentException("A sector's sub-channel is 96 bytes.", nameof(subChannel));
        if (destination.Length < ChannelBytes) throw new ArgumentException("A channel is 12 bytes.", nameof(destination));
        int shift = 7 - channel;
        for (int i = 0; i < ChannelBytes; i++)
        {
            int value = 0;
            for (int bit = 0; bit < 8; bit++) value = value << 1 | (subChannel[i * 8 + bit] >> shift & 1);
            destination[i] = (byte)value;
        }
    }

    /// <summary>Splits sectors read as the audio followed by <paramref name="extraBytes"/> more bytes each into the audio and those bytes.</summary>
    internal static void Split(ReadOnlySpan<byte> sectors, int extraBytes, Span<byte> audio, Span<byte> extra)
    {
        int stride = CddaDecoder.SectorBytes + extraBytes;
        for (int i = 0; i < sectors.Length / stride; i++)
        {
            sectors.Slice(i * stride, CddaDecoder.SectorBytes).CopyTo(audio[(i * CddaDecoder.SectorBytes)..]);
            sectors.Slice(i * stride + CddaDecoder.SectorBytes, extraBytes).CopyTo(extra[(i * extraBytes)..]);
        }
    }
}
