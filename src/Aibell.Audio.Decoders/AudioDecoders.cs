using Aibell.Audio.Aac;
using Aibell.Audio.Aiff;
using Aibell.Audio.Alac;
using Aibell.Audio.Dsd;
using Aibell.Audio.Flac;
using Aibell.Audio.Matroska;
using Aibell.Audio.Midi;
using Aibell.Audio.Mp3;
using Aibell.Audio.Opus;
using Aibell.Audio.Spc;
using Aibell.Audio.Tta;
using Aibell.Audio.Vorbis;
using Aibell.Audio.Wav;
using Aibell.Audio.Wma;

namespace Aibell.Audio;

/// <summary>
/// Opens any file the library decodes with the right decoder. <see cref="AudioSniffer.Detect"/> names the format from its signature (after any
/// ID3v2 tag); an MP4 file is offered to the AAC, ALAC, Opus and GSM decoders in turn; a file without a signature is ADTS AAC when
/// <see cref="AdtsAacDecoder.Sniff"/> recognises it, LOAS/LATM AAC when <see cref="LoasAacDecoder.Sniff"/> does, raw GSM when it starts with two
/// GSM frames, and MP3 otherwise.
/// </summary>
/// <remarks>
/// The individual decoders stay the way to reach format-specific options: a TTA password, a MIDI sample rate or SoundFont, an SPC play length,
/// the SBR handling of AAC. A protected TTA file opened here throws <see cref="AudioPasswordException"/>.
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
    public static IAudioDecoder Open(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        FileStream file = File.OpenRead(path);
        try
        {
            return Open(file);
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
    /// with no AAC, ALAC, Opus or GSM track, for example).</exception>
    /// <exception cref="InvalidDataException">The file is damaged, or is not in a format the library decodes.</exception>
    /// <exception cref="AudioPasswordException">The file is a protected TTA file.</exception>
    public static IAudioDecoder Open(Stream stream)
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
                AudioContainer.Mp4 => OpenMp4(stream, origin),
                AudioContainer.Asf => WmaDecoder.Open(stream),
                AudioContainer.Caf => AlacDecoder.Open(stream),
                AudioContainer.Tta => TtaDecoder.Open(stream),
                AudioContainer.Dsf => DsfDecoder.Open(stream),
                AudioContainer.Dff => DffDecoder.Open(stream),
                AudioContainer.Matroska => MatroskaDecoder.Open(stream),
                AudioContainer.Midi => DisposeAfter(stream, MidiDecoder.Open(stream)),
                AudioContainer.Spc => DisposeAfter(stream, SpcDecoder.Open(stream)),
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

    // An MP4 file may hold AAC, ALAC, Opus or GSM: each decoder refuses the others with NotSupportedException.
    private static IAudioDecoder OpenMp4(Stream stream, long origin)
    {
        Func<Stream, IAudioDecoder>[] candidates = [Mp4AacDecoder.Open, AlacDecoder.Open, Mp4OpusDecoder.Open, GsmDecoders.OpenMp4];
        foreach (Func<Stream, IAudioDecoder> open in candidates)
        {
            try
            {
                stream.Position = origin;
                return open(stream);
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
        return Mp3Decoder.Open(stream);
    }
}
