using System.Buffers.Binary;

namespace Aibell.Audio;

/// <summary>The file formats <see cref="AudioSniffer.Detect"/> tells apart, each read by one of the decoder libraries.</summary>
public enum AudioContainer
{
    /// <summary>None of the formats below (raw MP3, ADTS and LOAS AAC and raw GSM have no fixed signature: try their decoders).</summary>
    Unknown,

    /// <summary>RIFF/WAVE or RF64 (<c>Aibell.Audio.Wav</c>).</summary>
    Wav,

    /// <summary>AIFF or AIFF-C (<c>Aibell.Audio.Aiff</c>).</summary>
    Aiff,

    /// <summary>Native FLAC, starting with <c>fLaC</c> (<c>Aibell.Audio.Flac</c>).</summary>
    Flac,

    /// <summary>Ogg whose first stream is Vorbis (<c>Aibell.Audio.Vorbis</c>).</summary>
    OggVorbis,

    /// <summary>Ogg whose first stream is Opus (<c>Aibell.Audio.Opus</c>).</summary>
    OggOpus,

    /// <summary>Ogg whose first stream is FLAC (<c>Aibell.Audio.Flac</c>).</summary>
    OggFlac,

    /// <summary>Ogg holding another codec, or a first page too short to tell.</summary>
    OggOther,

    /// <summary>
    /// ISO base media (MP4, M4A, M4B, MOV, 3GP, 3G2; also QuickTime files older than the <c>ftyp</c> box): AAC, ALAC, Opus, GSM, MACE or QCELP
    /// inside (<c>Aibell.Audio.Aac</c>, <c>Aibell.Audio.Alac</c>, <c>Aibell.Audio.Opus</c>, Core, <c>Aibell.Audio.Qcelp</c>).
    /// </summary>
    Mp4,

    /// <summary>Standard MIDI file, plain or in a RIFF RMID wrapper (<c>Aibell.Audio.Midi</c>).</summary>
    Midi,

    /// <summary>SNES SPC700 sound file (<c>Aibell.Audio.Spc</c>).</summary>
    Spc,

    /// <summary>Advanced Systems Format: WMA (<c>Aibell.Audio.Wma</c>).</summary>
    Asf,

    /// <summary>Sony DSD Stream File (<c>Aibell.Audio.Dsd</c>).</summary>
    Dsf,

    /// <summary>Philips DSDIFF, plain or DST-compressed (<c>Aibell.Audio.Dsd</c>).</summary>
    Dff,

    /// <summary>Matroska or WebM (<c>Aibell.Audio.Matroska</c>).</summary>
    Matroska,

    /// <summary>TTA (True Audio) version 1 (<c>Aibell.Audio.Tta</c>).</summary>
    Tta,

    /// <summary>Apple's Core Audio Format (<c>Aibell.Audio.Caf</c>: PCM, G.711, IMA4, AAC, MPEG audio, Apple Lossless, FLAC and Opus).</summary>
    Caf,

    /// <summary>QCP, RFC 3625: QCELP 13K (<c>Aibell.Audio.Qcelp</c>), or EVRC and SMV, which are not decoded.</summary>
    Qcp,

    /// <summary>An AppleSingle or AppleDouble file (RFC 1740) whose resource fork may hold <c>'snd '</c> resources (<see cref="MacSoundResources"/>).</summary>
    MacResource,

    /// <summary>A Sun audio file, starting with the magic number <c>.snd</c> (<c>Aibell.Audio.Au</c>).</summary>
    Au,
}

/// <summary>Recognizes the managed decoders' formats from their first bytes.</summary>
/// <remarks>
/// Read <see cref="HeadLength"/> bytes, skip an ID3v2 tag if <see cref="Id3v2Length"/> finds one, and pass the bytes after it to
/// <see cref="Detect"/>. Formats without a signature (MP3, ADTS and LOAS AAC, raw GSM, MacBinary) come back as <see cref="AudioContainer.Unknown"/>.
/// </remarks>
/// <example>
/// <code language="csharp">
/// using FileStream file = File.OpenRead(path);
/// byte[] head = new byte[AudioSniffer.HeadLength];
/// int read = file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
/// AudioContainer container = AudioSniffer.Detect(head.AsSpan(0, read));
/// </code>
/// </example>
public static class AudioSniffer
{
    /// <summary>Bytes needed to tell the formats apart.</summary>
    public const int HeadLength = 64;

    /// <summary>The size of an ID3v2 tag at the start of <paramref name="head"/> (header and footer included), or 0 when there is none.</summary>
    /// <param name="head">The first bytes of the file, at least 10 for a tag to be found.</param>
    /// <returns>The number of bytes to skip to reach the audio after the tag.</returns>
    public static int Id3v2Length(ReadOnlySpan<byte> head)
    {
        if (head.Length < 10 || !head[..3].SequenceEqual("ID3"u8) || head[3] == 0xFF || head[4] == 0xFF) return 0;
        for (int i = 6; i < 10; i++)
        {
            if ((head[i] & 0x80) != 0) return 0;
        }
        int size = head[6] << 21 | head[7] << 14 | head[8] << 7 | head[9];
        return 10 + size + ((head[5] & 0x10) != 0 ? 10 : 0);
    }

    // The ASF Header Object GUID 75B22630-668E-11CF-A6D9-00AA0062CE6C as it is serialized.
    private static ReadOnlySpan<byte> AsfHeaderGuid => [0x30, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11, 0xA6, 0xD9, 0x00, 0xAA, 0x00, 0x62, 0xCE, 0x6C];

    /// <summary>Tells which format a file is from its first bytes.</summary>
    /// <param name="head">The first bytes of the file (after any ID3v2 tag); <see cref="HeadLength"/> bytes are enough for every format.</param>
    /// <returns>The format, or <see cref="AudioContainer.Unknown"/> when no signature matches.</returns>
    public static AudioContainer Detect(ReadOnlySpan<byte> head)
    {
        if (head.Length >= 4 && head[..4].SequenceEqual("MThd"u8)) return AudioContainer.Midi;
        if (head.Length >= 27 && head[..27].SequenceEqual("SNES-SPC700 Sound File Data"u8)) return AudioContainer.Spc;
        if (head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8) && head.Slice(8, 4).SequenceEqual("RMID"u8)) return AudioContainer.Midi;
        if (head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8) && head.Slice(8, 4).SequenceEqual("QLCM"u8)) return AudioContainer.Qcp;
        if (head.Length >= 12 && (head[..4].SequenceEqual("RIFF"u8) || head[..4].SequenceEqual("RF64"u8)) && head.Slice(8, 4).SequenceEqual("WAVE"u8)) return AudioContainer.Wav;
        if (head.Length >= 12 && head[..4].SequenceEqual("FORM"u8) && (head.Slice(8, 4).SequenceEqual("AIFF"u8) || head.Slice(8, 4).SequenceEqual("AIFC"u8))) return AudioContainer.Aiff;
        if (head.Length >= 4 && head[..4].SequenceEqual("fLaC"u8)) return AudioContainer.Flac;
        if (head.Length >= 4 && head[..4].SequenceEqual("TTA1"u8)) return AudioContainer.Tta;
        // Sun's magic number, then a data offset of at least the 24-byte header.
        if (head.Length >= 8 && head[..4].SequenceEqual(".snd"u8) && BinaryPrimitives.ReadUInt32BigEndian(head[4..]) >= 24) return AudioContainer.Au;
        if (head.Length >= 4 && head[..4].SequenceEqual("OggS"u8)) return DetectOgg(head);
        if (head.Length >= 12 && head.Slice(4, 4).SequenceEqual("ftyp"u8)) return AudioContainer.Mp4;
        if (head.Length >= 8 && IsClassicQuickTime(head)) return AudioContainer.Mp4;
        if (head.Length >= 8 && head[..4].SequenceEqual("caff"u8) && head[4] == 0 && head[5] == 1) return AudioContainer.Caf;
        if (head.Length >= 16 && head[..16].SequenceEqual(AsfHeaderGuid)) return AudioContainer.Asf;
        if (head.Length >= 32 && head[..4].SequenceEqual("DSD "u8) && head.Slice(28, 4).SequenceEqual("fmt "u8)) return AudioContainer.Dsf;
        if (head.Length >= 16 && head[..4].SequenceEqual("FRM8"u8) && head.Slice(12, 4).SequenceEqual("DSD "u8)) return AudioContainer.Dff;
        // The EBML header element ID, which starts every Matroska and WebM file.
        if (head.Length >= 4 && head[0] == 0x1A && head[1] == 0x45 && head[2] == 0xDF && head[3] == 0xA3) return AudioContainer.Matroska;
        if (head.Length >= 26 && MacSoundResources.Sniff(head)) return AudioContainer.MacResource;
        return AudioContainer.Unknown;
    }

    // The first page of an Ogg stream holds the codec's identification packet alone: 27 header bytes, the lacing table, then the packet.
    private static AudioContainer DetectOgg(ReadOnlySpan<byte> head)
    {
        if (head.Length < 28) return AudioContainer.OggOther;
        int start = 27 + head[26];
        if (start >= head.Length) return AudioContainer.OggOther;
        ReadOnlySpan<byte> packet = head[start..];
        if (packet.Length >= 7 && packet[0] == 1 && packet.Slice(1, 6).SequenceEqual("vorbis"u8)) return AudioContainer.OggVorbis;
        if (packet.Length >= 8 && packet[..8].SequenceEqual("OpusHead"u8)) return AudioContainer.OggOpus;
        if (packet.Length >= 13 && packet[0] == 0x7F && packet.Slice(1, 4).SequenceEqual("FLAC"u8) && packet.Slice(9, 4).SequenceEqual("fLaC"u8)) return AudioContainer.OggFlac;
        return AudioContainer.OggOther;
    }

    // A QuickTime movie without ftyp starts with a moov, mdat, wide or pnot atom whose size fits its header (wide is 8 bytes, pnot 20).
    private static bool IsClassicQuickTime(ReadOnlySpan<byte> head)
    {
        uint size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(head);
        ReadOnlySpan<byte> type = head.Slice(4, 4);
        if (type.SequenceEqual("wide"u8)) return size == 8;
        if (type.SequenceEqual("pnot"u8)) return size == 20;
        return (type.SequenceEqual("moov"u8) || type.SequenceEqual("mdat"u8)) && size is 1 or >= 8;
    }
}
