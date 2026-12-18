using System.Buffers.Binary;

namespace Aibell.Audio;

/// <summary>Opens MACE 3:1 and 6:1 ('MAC3', 'MAC6') sound tracks of QuickTime and MP4 files.</summary>
public static class MaceDecoders
{
    private static readonly uint Mac3 = Mp4AudioTrack.Tag("MAC3");
    private static readonly uint Mac3Lower = Mp4AudioTrack.Tag("mac3");
    private static readonly uint Mac6 = Mp4AudioTrack.Tag("MAC6");
    private static readonly uint Mac6Lower = Mp4AudioTrack.Tag("mac6");

    /// <summary>
    /// The first 'MAC3' or 'MAC6' track of a QuickTime or MP4 file (seekable), mono or stereo. Its sample table may give each sample's bytes
    /// (one sample of whole packets each) or, as QuickTime does, count frames; a single media edit trims the presentation. Seeks are exact.
    /// Throws <see cref="NotSupportedException"/> when the file has no such track or it has more than two channels.
    /// </summary>
    /// <param name="stream">The file, seekable and positioned at its start. On success the decoder owns it and disposes it with itself; when opening fails the caller still owns it.</param>
    /// <returns>A decoder positioned at the first frame.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="InvalidDataException">The file is damaged.</exception>
    /// <example>
    /// <code language="csharp">
    /// using IAudioDecoder decoder = MaceDecoders.OpenMp4(File.OpenRead("startup.mov"));
    /// Console.WriteLine($"{decoder.SampleRate} Hz, {decoder.Channels} ch, {decoder.TotalFrames} frames");
    /// </code>
    /// </example>
    public static IAudioDecoder OpenMp4(Stream stream) => OpenMp4(stream, null);

    /// <summary>
    /// <see cref="OpenMp4(Stream)"/> for a track that may be encrypted (ISO/IEC 23001-7), decrypted with <paramref name="keys"/>. A track
    /// counted in frames cannot be encrypted.
    /// </summary>
    /// <param name="stream">The file, seekable and positioned at its start. On success the decoder owns it and disposes it with itself; when opening fails the caller still owns it.</param>
    /// <param name="keys">The keys for an encrypted track, or null.</param>
    /// <returns>A decoder positioned at the first frame.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="InvalidDataException">The file is damaged.</exception>
    /// <exception cref="AudioKeyException">The track is encrypted and <paramref name="keys"/> lacks its key.</exception>
    public static IAudioDecoder OpenMp4(Stream stream, AudioDecryptionKeys? keys)
    {
        Mp4AudioTrack track = Mp4AudioTrack.Read(stream, IsMace, static (type, entry) => entry.Length >= 28 && Channels(entry) is 1 or 2
            ? (MaceCodec.FramesPerPacket, PacketBytes(type, Channels(entry)))
            : null);
        byte[] entry = track.Entry;
        if (entry.Length < 28) throw new InvalidDataException("The MACE sample entry is too short.");
        int channels = Channels(entry);
        if (channels is < 1 or > 2) throw new NotSupportedException("MACE of more than two channels is not supported.");
        uint rate = BinaryPrimitives.ReadUInt32BigEndian(entry.AsSpan(24)) >> 16;
        if (rate == 0) rate = track.MediaTimescale;
        if (rate is < 1 or > 768000) throw new InvalidDataException("The MACE sample rate is invalid.");
        bool sixToOne = track.EntryType == Mac6 || track.EntryType == Mac6Lower;
        int block = PacketBytes(track.EntryType, channels);
        long[] starts = new long[track.Sizes.Length + 1];
        for (int i = 0; i < track.Sizes.Length; i++) starts[i + 1] = starts[i] + track.Sizes[i] / block * MaceCodec.FramesPerPacket;
        (long start, long length) = track.Presentation(starts[^1], (int)rate);
        MacePacketCodec codec = new((int)rate, channels, sixToOne, Math.Max(block, track.Sizes.Max()), track.Sizes.Length, track.Sizes[0]);
        return new PacketTrackDecoder(stream, codec, track.Offsets, track.Sizes, starts, start, length) { Decryptor = track.CreateDecryptor(keys), Tags = track.Tags };
    }

    private static bool IsMace(uint type) => type == Mac3 || type == Mac3Lower || type == Mac6 || type == Mac6Lower;

    private static int Channels(byte[] entry) => BinaryPrimitives.ReadUInt16BigEndian(entry.AsSpan(16));

    private static int PacketBytes(uint type, int channels) => (type == Mac6 || type == Mac6Lower ? 1 : 2) * channels;
}
