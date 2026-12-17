using System.Buffers.Binary;

namespace Aibell.Audio.Mp3;

/// <summary>
/// The Xing/Info header (and the LAME extension) or the Fraunhofer VBRI header found in the first frame of many files: frame count, the encoder
/// delay and padding for gapless playback, and the ReplayGain fields of the LAME extension. The LAME extension follows "Mp3 Info Tag revision 1
/// Specifications" (Gabriel Bouvigne, draft 0): after the 9-byte encoder version, the tag revision and VBR method, the lowpass, the peak signal
/// amplitude (4 bytes), the radio and audiophile Replay Gain fields (2 bytes each), the encoding flags, the bitrate, then the delays.
/// </summary>
internal readonly record struct Mp3InfoTag(int Frames, int EncoderDelay, int EncoderPadding, bool HasGaplessInfo)
{
    /// <summary>The track (radio) and album (audiophile) gains and the peak of the LAME extension; <see cref="ReplayGain.None"/> when unset.</summary>
    public ReplayGain Gain { get => gain ?? ReplayGain.None; init => gain = value; }

    // Null in a default instance.
    private readonly ReplayGain? gain;

    /// <summary>The samples every decoder adds before the first sample of the signal.</summary>
    public const int DecoderDelay = 529;

    /// <summary>Looks for the tag in a frame. Returns false when the frame is an ordinary audio frame.</summary>
    public static bool TryParse(ReadOnlySpan<byte> frame, in Mp3Header header, out Mp3InfoTag tag)
    {
        tag = default;
        int offset = header.HeaderAndSideLength;
        if (frame.Length >= 36 + 4 && frame.Slice(36, 4).SequenceEqual("VBRI"u8))
        {
            // The Fraunhofer variant, 32 bytes after the header: a frame without audio. Its fields (big-endian) are a version, a delay, a
            // quality, the stream's bytes and frames, then a seek table of byte counts of groups of frames. Only the frame count of version 1,
            // the one version in use, is read. The frame index of Mp3Decoder seeks exactly, so the table adds nothing. No published
            // description says what unit the delay is in or how a decoder applies it (FFmpeg, mpg123, Rockbox and MediaInfo all skip it), so
            // VBRI files are not trimmed.
            bool version1 = frame.Length >= 36 + 18 && BinaryPrimitives.ReadUInt16BigEndian(frame[(36 + 4)..]) == 1;
            tag = new Mp3InfoTag(version1 ? Math.Max(0, BinaryPrimitives.ReadInt32BigEndian(frame[(36 + 14)..])) : 0, 0, 0, false);
            return true;
        }
        if (frame.Length < offset + 8) return false;
        ReadOnlySpan<byte> id = frame.Slice(offset, 4);
        if (!id.SequenceEqual("Xing"u8) && !id.SequenceEqual("Info"u8)) return false;
        uint flags = BinaryPrimitives.ReadUInt32BigEndian(frame[(offset + 4)..]);
        int position = offset + 8;
        int frames = 0;
        if ((flags & 1) != 0 && frame.Length >= position + 4)
        {
            frames = BinaryPrimitives.ReadInt32BigEndian(frame[position..]);
            position += 4;
        }
        if ((flags & 2) != 0) position += 4;
        if ((flags & 4) != 0) position += 100;
        if ((flags & 8) != 0) position += 4;
        // The LAME extension: a 9-byte encoder name, 12 bytes of settings, then delay and padding as two 12-bit values.
        int delay = 0, padding = 0;
        bool gapless = false;
        ReplayGain gain = ReplayGain.None;
        if (frame.Length >= position + 24)
        {
            ReadOnlySpan<byte> name = frame.Slice(position, 4);
            if (name.SequenceEqual("LAME"u8) || name.SequenceEqual("Lavf"u8) || name.SequenceEqual("Lavc"u8))
            {
                ReadOnlySpan<byte> packed = frame.Slice(position + 21, 3);
                delay = packed[0] << 4 | packed[1] >> 4;
                padding = (packed[1] & 15) << 8 | packed[2];
                gapless = delay < 4608 && padding < 4608;
                gain = ReadGain(frame.Slice(position + 9, 10));
            }
        }
        // An instance without gain fields keeps the default (null) field, so equal tags compare equal.
        tag = gain.IsEmpty ? new Mp3InfoTag(frames, delay, padding, gapless) : new Mp3InfoTag(frames, delay, padding, gapless) { Gain = gain };
        return true;
    }

    // The revision/method and lowpass bytes, the peak, then the radio and audiophile gain fields. The specification makes the peak a 32-bit float
    // (1.0 = full scale, 0 = unknown); LAME and FFmpeg write it as a fixed-point number with 1.0 = 2^23, which read as a float is subnormal,
    // so a subnormal value is taken as that. A gain field (Replay Gain's "rg_data_format", bit 0 the most significant) is a 3-bit name (1 radio,
    // 2 audiophile, 0 not set), a 3-bit originator, a sign bit and a 9-bit magnitude in tenths of a dB. The gains are relative to Replay Gain's
    // 89 dB reference, which AudioTags treats as ReplayGain 2.0's.
    private static ReplayGain ReadGain(ReadOnlySpan<byte> fields)
    {
        uint raw = BinaryPrimitives.ReadUInt32BigEndian(fields[2..]);
        double? peak = null;
        if (raw != 0)
        {
            float value = BitConverter.UInt32BitsToSingle(raw);
            double read = float.IsSubnormal(value) ? raw / 8388608.0 : value;
            if (double.IsFinite(read) && read > 0 && read <= 100) peak = read;
        }
        double? track = null, album = null;
        foreach (int at in (ReadOnlySpan<int>)[6, 8])
        {
            int field = BinaryPrimitives.ReadUInt16BigEndian(fields[at..]);
            int name = field >> 13;
            double decibels = (field & 0x1FF) / 10.0 * ((field & 0x200) != 0 ? -1 : 1);
            if (name == 1) track ??= decibels;
            else if (name == 2) album ??= decibels;
        }
        return ReplayGain.FromValues(track, peak, album, null);
    }
}
