namespace Aibell.Audio;

/// <summary>
/// A decoder producing interleaved float samples in +/-1 at the stream's own sample rate and channel count. Channels are always in
/// the WAVE order (front left, front right, front centre, LFE, back left, back right, ...), whatever the container uses.
/// Implementations allocate nothing while decoding once they are open.
/// </summary>
/// <remarks>
/// Every decoder in the library implements this interface, so a player needs one read loop for all formats. A decoder owns the stream it was
/// opened on and disposes it with itself. Instances are not thread safe.
/// </remarks>
/// <example>
/// <code language="csharp">
/// using IAudioDecoder decoder = FlacDecoder.Open(File.OpenRead("song.flac"));
/// float[] buffer = new float[4096 * decoder.Channels];
/// int frames;
/// while ((frames = decoder.Read(buffer, 4096)) &gt; 0)
/// {
///     // buffer[..(frames * decoder.Channels)] holds interleaved samples in -1..+1.
/// }
/// </code>
/// </example>
public interface IAudioDecoder : IDisposable
{
    /// <summary>The sample rate of the output in hertz (frames per second).</summary>
    int SampleRate { get; }

    /// <summary>The number of interleaved channels in each output frame.</summary>
    int Channels { get; }

    /// <summary>
    /// The speakers of the channels as a WAVE speaker mask (dwChannelMask: bit 0 front left, 1 front right, 2 front centre, 3 LFE, 4 back left, 5 back
    /// right, 6 front left of centre, 7 front right of centre, 8 back centre, 9 side left, 10 side right, and the top speakers after them), the channels
    /// in the order of their bits; or 0 for the canonical layout of the channel count (see <see cref="ChannelMixer"/>). It may change while decoding
    /// (an AAC program config element), never with the channel count.
    /// </summary>
    int ChannelMask => 0;

    /// <summary>Length in frames, or -1 when the stream does not say.</summary>
    long TotalFrames { get; }

    /// <summary>Decodes up to <paramref name="frames"/> frames into <paramref name="destination"/> (at least frames * Channels floats). Returns 0 at the end of the stream; throws <see cref="InvalidDataException"/> on damaged data.</summary>
    /// <param name="destination">Room for at least <paramref name="frames"/> × <see cref="Channels"/> floats.</param>
    /// <param name="frames">The most frames to decode.</param>
    /// <returns>The frames decoded, which may be fewer than asked for; 0 only at the end of the stream.</returns>
    /// <exception cref="InvalidDataException">The data is damaged beyond what the decoder conceals.</exception>
    /// <exception cref="ObjectDisposedException">The decoder was disposed.</exception>
    int Read(Span<float> destination, int frames);

    /// <summary>
    /// Asks the decoder to play a stream whose format changes part way (a chained Ogg Vorbis stream whose links differ in sample rate or channel
    /// count, or a LOAS/LATM broadcast that changes its AAC configuration) in each part's own format, instead of converting it to the format it starts with. Call it before the first <see cref="Read"/> or
    /// <see cref="Seek"/>. Once it has returned true, <see cref="Read"/> never mixes two formats in one call: at a change it returns 0 once, with
    /// <see cref="SampleRate"/>, <see cref="Channels"/>, <see cref="ChannelMask"/> and <see cref="FormatVersion"/> already describing what follows,
    /// so a 0 with <see cref="FormatVersion"/> unchanged is the end of the stream. <see cref="TotalFrames"/> and <see cref="Seek"/> count each part in
    /// its own frames, and a seek may change the format too. Wrappers that expect a fixed format, such as <see cref="AudioResampler"/>, must not
    /// be given a decoder that follows changes.
    /// </summary>
    /// <returns>True when the decoder now follows format changes; false (the default) when its output format never changes.</returns>
    /// <exception cref="InvalidOperationException">The decoder can follow changes, but it has already been read from or seeked.</exception>
    bool FollowFormatChanges() => false;

    /// <summary>
    /// Counts the format changes so far, when <see cref="FollowFormatChanges"/> has returned true: it starts at 0 and grows by one each time
    /// <see cref="SampleRate"/>, <see cref="Channels"/> or <see cref="ChannelMask"/> changes. Always 0 for a decoder that does not follow changes.
    /// </summary>
    int FormatVersion => 0;

    /// <summary>Moves to <paramref name="frame"/>; false when the source cannot seek there.</summary>
    /// <param name="frame">The frame to play next, from 0 to <see cref="TotalFrames"/>.</param>
    /// <returns>True when the next <see cref="Read"/> starts at <paramref name="frame"/>; false when it is out of range or the stream cannot seek.</returns>
    bool Seek(long frame);
}
