using Aibell.Audio.Aac;
using Aibell.Audio.Aiff;
using Aibell.Audio.Alac;
using Aibell.Audio.Au;
using Aibell.Audio.Caf;
using Aibell.Audio.Dsd;
using Aibell.Audio.Flac;
using Aibell.Audio.Matroska;
using Aibell.Audio.Midi;
using Aibell.Audio.Mp3;
using Aibell.Audio.Opus;
using Aibell.Audio.Qcelp;
using Aibell.Audio.Spc;
using Aibell.Audio.Tta;
using Aibell.Audio.Vorbis;
using Aibell.Audio.Wav;
using Aibell.Audio.Wma;

namespace Aibell.Audio;

/// <summary>
/// Opens any file the library decodes with the right decoder. <see cref="AudioSniffer.Detect"/> names the format from its signature (after any
/// ID3v2 tag); an MP4 file is offered to the AAC, ALAC, Opus, GSM, MACE and QCELP decoders in turn; a file without a signature is ADTS AAC when
/// <see cref="AdtsAacDecoder.Sniff"/> recognises it, LOAS/LATM AAC when <see cref="LoasAacDecoder.Sniff"/> does, raw GSM when it starts with two
/// GSM frames, the first sound resource of a MacBinary file (<see cref="MacSoundResources"/>; AppleSingle and AppleDouble files have a
/// signature), and MP3 otherwise.
/// </summary>
/// <remarks>
/// The individual decoders stay the way to reach format-specific options: a TTA password, a MIDI sample rate or SoundFont, an SPC play length,
/// the SBR handling of AAC. A protected TTA file opened here throws <see cref="AudioPasswordException"/>. An encrypted MP4 file (ISO/IEC 23001-7
/// Common Encryption) or WebM/Matroska file (WebM encryption) plays when the overloads that take <see cref="AudioDecryptionKeys"/> are given its key, and throws
/// <see cref="AudioKeyException"/> otherwise.
/// </remarks>
/// <example>
/// <code language="csharp">
/// using IAudioDecoder decoder = AudioDecoders.Open("song.flac");
/// float[] buffer = new float[4096 * decoder.Channels];
/// while (decoder.Read(buffer, 4096) is int frames and &gt; 0)
/// {
///     // Use buffer[..(frames * decoder.Channels)].
/// }
/// </code>
/// </example>
public static class AudioDecoders
{
    // Enough for the ADTS sniffer to see a second frame header after the first (a frame is at most 8191 bytes).
    private const int UnsignedHeadLength = 16 * 1024;

    /// <summary>Opens the file at <paramref name="path"/> with the decoder for its format.</summary>
    /// <param name="path">The file to open.</param>
    /// <returns>A decoder positioned at the first frame; disposing it closes the file.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
    /// <exception cref="InvalidDataException">The file is damaged, or is not in a format the library decodes.</exception>
    /// <exception cref="NotSupportedException">The file uses a variant its decoder does not implement.</exception>
    /// <exception cref="AudioPasswordException">The file is a protected TTA file.</exception>
    /// <exception cref="AudioKeyException">The file is an encrypted MP4 or WebM/Matroska file.</exception>
    public static IAudioDecoder Open(string path) => Open(path, null);

    /// <summary>Opens the file at <paramref name="path"/> with the decoder for its format, decrypting an encrypted MP4 or WebM file with <paramref name="keys"/>.</summary>
    /// <param name="path">The file to open.</param>
    /// <param name="keys">The keys the caller holds for encrypted files, or null.</param>
    /// <returns>A decoder positioned at the first frame; disposing it closes the file.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
    /// <exception cref="InvalidDataException">The file is damaged, or is not in a format the library decodes.</exception>
    /// <exception cref="NotSupportedException">The file uses a variant its decoder does not implement.</exception>
    /// <exception cref="AudioPasswordException">The file is a protected TTA file.</exception>
    /// <exception cref="AudioKeyException">The file is an encrypted MP4 or WebM/Matroska file and <paramref name="keys"/> lacks its key.</exception>
    public static IAudioDecoder Open(string path, AudioDecryptionKeys? keys)
    {
        ArgumentNullException.ThrowIfNull(path);
        FileStream file = File.OpenRead(path);
        try
        {
            return Open(file, keys);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Identifies the format of <paramref name="stream"/> from its first bytes and opens it with the matching decoder.
    /// </summary>
    /// <param name="stream">The file, seekable and positioned at its start. On success the decoder owns it and disposes it with itself (MIDI and
    /// SPC read the whole file, so the stream is disposed at once); when opening fails the caller still owns it.</param>
    /// <returns>A decoder positioned at the first frame.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="NotSupportedException">The stream cannot seek, or the file uses a variant its decoder does not implement (an MP4 file
    /// with no AAC, ALAC, Opus, GSM, MACE or QCELP track, for example).</exception>
    /// <exception cref="InvalidDataException">The file is damaged, or is not in a format the library decodes.</exception>
    /// <exception cref="AudioPasswordException">The file is a protected TTA file.</exception>
    /// <exception cref="AudioKeyException">The file is an encrypted MP4 or WebM/Matroska file.</exception>
    public static IAudioDecoder Open(Stream stream) => Open(stream, (AudioDecryptionKeys?)null);

    /// <summary>
    /// Identifies the format of <paramref name="stream"/> from its first bytes and opens it with the matching decoder, decrypting an encrypted MP4
    /// or WebM file with <paramref name="keys"/>.
    /// </summary>
    /// <param name="stream">The file, seekable and positioned at its start. On success the decoder owns it and disposes it with itself (MIDI and
    /// SPC read the whole file, so the stream is disposed at once); when opening fails the caller still owns it.</param>
    /// <param name="keys">The keys the caller holds for encrypted files, or null.</param>
    /// <returns>A decoder positioned at the first frame.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="NotSupportedException">The stream cannot seek, or the file uses a variant its decoder does not implement.</exception>
    /// <exception cref="InvalidDataException">The file is damaged, or is not in a format the library decodes.</exception>
    /// <exception cref="AudioPasswordException">The file is a protected TTA file.</exception>
    /// <exception cref="AudioKeyException">The file is an encrypted MP4 or WebM/Matroska file and <paramref name="keys"/> lacks its key.</exception>
    /// <example>
    /// <code language="csharp">
    /// AudioDecryptionKeys keys = new AudioDecryptionKeys().Add("0123456789abcdef0123456789abcdef", "00112233445566778899aabbccddeeff");
    /// using IAudioDecoder decoder = AudioDecoders.Open(File.OpenRead("protected.m4a"), keys);
    /// </code>
    /// </example>
    public static IAudioDecoder Open(Stream stream, AudioDecryptionKeys? keys)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek) throw new NotSupportedException("Identifying the format needs a seekable stream.");
        long origin = stream.Position;
        try
        {
            AudioContainer container = Detect(stream, origin);
            stream.Position = origin;
            return container switch
            {
                AudioContainer.Wav => WavDecoder.Open(stream),
                AudioContainer.Aiff => AiffDecoder.Open(stream),
                AudioContainer.Flac => FlacDecoder.Open(stream),
                AudioContainer.OggFlac => OggFlacDecoder.Open(stream),
                AudioContainer.OggVorbis => VorbisDecoder.Open(stream),
                AudioContainer.OggOpus => OggOpusDecoder.Open(stream),
                AudioContainer.OggOther => throw new NotSupportedException("The Ogg stream holds a codec this library does not decode."),
                AudioContainer.Mp4 => OpenMp4(stream, origin, keys),
                AudioContainer.Asf => WmaDecoder.Open(stream),
                AudioContainer.Caf => CafDecoder.Open(stream),
                AudioContainer.Qcp => QcelpDecoder.Open(stream),
                AudioContainer.Tta => TtaDecoder.Open(stream),
                AudioContainer.Au => AuDecoder.Open(stream),
                AudioContainer.Dsf => DsfDecoder.Open(stream),
                AudioContainer.Dff => DffDecoder.Open(stream),
                AudioContainer.Matroska => MatroskaDecoder.Open(stream, keys),
                AudioContainer.Midi => DisposeAfter(stream, MidiDecoder.Open(stream)),
                AudioContainer.Spc => DisposeAfter(stream, SpcDecoder.Open(stream)),
                AudioContainer.MacResource => DisposeAfter(stream, MacSoundResources.Open(stream)),
                _ => OpenUnsigned(stream, origin),
            };
        }
        catch
        {
            // The caller keeps the stream; leave it where it was given.
            if (stream.CanSeek) stream.Position = origin;
            throw;
        }
    }

    /// <summary>Names the format of <paramref name="stream"/> as <see cref="Open(Stream)"/> would, without opening it.</summary>
    /// <param name="stream">The file, seekable; it is read from its current position, which is restored afterwards.</param>
    /// <returns>The format; <see cref="AudioContainer.Unknown"/> for formats without a signature (MP3, ADTS AAC, raw GSM).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="NotSupportedException">The stream cannot seek.</exception>
    public static AudioContainer Identify(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek) throw new NotSupportedException("Identifying the format needs a seekable stream.");
        long origin = stream.Position;
        try
        {
            return Detect(stream, origin);
        }
        finally
        {
            stream.Position = origin;
        }
    }

    // Reads the first bytes, skipping an ID3v2 tag (TTA and MP3 files may start with one).
    private static AudioContainer Detect(Stream stream, long origin)
    {
        byte[] head = new byte[AudioSniffer.HeadLength];
        int read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        int tag = AudioSniffer.Id3v2Length(head.AsSpan(0, read));
        if (tag > 0)
        {
            stream.Position = origin + tag;
            read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        }
        return AudioSniffer.Detect(head.AsSpan(0, read));
    }

    private static IAudioDecoder DisposeAfter(Stream stream, IAudioDecoder decoder)
    {
        stream.Dispose();
        return decoder;
    }

    // An MP4 file may hold AAC, ALAC, Opus, GSM, MACE or QCELP: each decoder refuses the others with NotSupportedException. A missing key
    // (AudioKeyException) is not refused: it goes through to the caller.
    private static IAudioDecoder OpenMp4(Stream stream, long origin, AudioDecryptionKeys? keys)
    {
        Func<Stream, AudioDecryptionKeys?, IAudioDecoder>[] candidates = [Mp4AacDecoder.Open, AlacDecoder.Open, Mp4OpusDecoder.Open, GsmDecoders.OpenMp4, MaceDecoders.OpenMp4, QcelpDecoder.OpenMp4];
        foreach (Func<Stream, AudioDecryptionKeys?, IAudioDecoder> open in candidates)
        {
            try
            {
                stream.Position = origin;
                return open(stream, keys);
            }
            catch (NotSupportedException)
            {
            }
        }
        throw new NotSupportedException("The MP4 file has no audio track this library decodes.");
    }

    // No signature: ADTS or LOAS AAC, raw GSM or MP3 (each possibly after an ID3v2 tag, which the AAC and MP3 decoders skip themselves).
    private static IAudioDecoder OpenUnsigned(Stream stream, long origin)
    {
        byte[] head = new byte[UnsignedHeadLength];
        int read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        int tag = AudioSniffer.Id3v2Length(head.AsSpan(0, read));
        if (tag > 0)
        {
            stream.Position = origin + tag;
            read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        }
        stream.Position = origin;
        ReadOnlySpan<byte> audio = head.AsSpan(0, read);
        if (AdtsAacDecoder.Sniff(audio)) return AdtsAacDecoder.Open(stream);
        if (LoasAacDecoder.Sniff(audio)) return LoasAacDecoder.Open(stream);
        if (tag == 0 && GsmDecoders.StartsWithRawFrames(audio)) return GsmDecoders.OpenRaw(stream);
        if (tag == 0 && MacSoundResources.Sniff(audio)) return DisposeAfter(stream, MacSoundResources.Open(stream));
        return Mp3Decoder.Open(stream);
    }
}
