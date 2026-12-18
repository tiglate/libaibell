// This file is derived from the Opus reference implementation published in RFC 6716 (src/opus_decoder.c).
// Copyright 1994-2011 IETF Trust, Xiph.Org, Skype Limited, Octasic, Jean-Marc Valin, Timothy B. Terriberry,
// CSIRO, Gregory Maxwell, Mark Borgerding, Erik de Castro Lopo. All rights reserved.
// Redistribution and use are permitted under the BSD terms reproduced in COPYING.Opus.
namespace Aibell.Audio.Opus;

/// <summary>
/// Decodes single Opus packets (RFC 6716) to 48 kHz interleaved float, for Opus that does not come in an Ogg or MP4 file: RTP (RFC 7587),
/// WebRTC, or a container of your own. SILK, CELT and hybrid packets, 5 ms redundancy frames, mode transitions, DTX and packet loss concealment
/// and in-band forward error correction (<see cref="Recover"/>: decoding a lost packet from the LBRR data of the next one) are supported.
/// </summary>
/// <remarks>
/// <para>
/// One instance decodes one mono or stereo stream (multistream packets, RFC 7845 §5.1.1, are for <see cref="OggOpusDecoder"/>), in order: the
/// decoder keeps state from packet to packet. Mono or stereo output does not depend on the packets: a stereo packet is mixed down for a mono
/// decoder and a mono packet is duplicated for a stereo one. <see cref="Decode"/> and <see cref="Conceal"/> allocate nothing, except that a
/// padded packet longer than any earlier one grows an internal buffer once.
/// One instance is not thread safe.
/// </para>
/// <para>Pre-skip and the output gain of an Ogg Opus header are the caller's business: this type returns the packets' audio as coded.</para>
/// </remarks>
/// <example>
/// <code>
/// var decoder = new OpusPacketDecoder(channels: 2);
/// float[] pcm = new float[OpusPacketDecoder.MaxFramesPerPacket * 2];
/// foreach (byte[] packet in rtpPayloads)
/// {
///     int frames = packet.Length == 0 ? decoder.Conceal(pcm, 960) : decoder.Decode(packet, pcm);
///     output.Write(pcm.AsSpan(0, frames * 2));
/// }
/// </code>
/// </example>
public sealed class OpusPacketDecoder
{
    /// <summary>The output rate: Opus always decodes at 48 kHz.</summary>
    public const int SampleRate = OpusDecoder.SampleRate;

    /// <summary>The most samples per channel one packet holds: 120 ms at 48 kHz.</summary>
    public const int MaxFramesPerPacket = OpusDecoder.MaxPacketFrames;

    // Room for any packet without padding: 48 frames (120 ms of 2.5 ms frames) of at most 1275 bytes, plus the TOC, count and length bytes.
    // Padding (RFC 6716 §3.2.5) has no limit, so a longer packet grows the buffer once.
    private const int UnpaddedPacketBytes = 48 * 1275 + 2 + 48 * 2;

    // The smallest stretch concealment works in: one 2.5 ms frame.
    private const int MinConcealFrames = SampleRate / 400;

    private readonly OpusDecoder decoder;
    private byte[] packet = new byte[UnpaddedPacketBytes];
    private readonly float[] pcm;

    /// <summary>Creates a decoder for mono or stereo output.</summary>
    /// <param name="channels">1 or 2.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="channels"/> is not 1 or 2.</exception>
    public OpusPacketDecoder(int channels)
    {
        if (channels is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(channels), channels, "Opus decodes to mono or stereo.");
        decoder = new OpusDecoder(channels);
        pcm = new float[MaxFramesPerPacket * channels];
    }

    /// <summary>The number of interleaved output channels: 1 or 2.</summary>
    public int Channels => decoder.Channels;

    /// <summary>
    /// The state of the range decoder after the last packet (RFC 6716 §4.1.6.1). Encoders and the conformance vectors record it so that a
    /// decoder can check that it read a packet exactly as it was written.
    /// </summary>
    public uint FinalRange => decoder.FinalRange;

    /// <summary>The number of samples per channel a packet holds, read from its TOC and frame-count bytes without decoding it.</summary>
    /// <param name="packet">The packet.</param>
    /// <returns>Samples per channel at 48 kHz, or -1 when the packet is empty or its header is invalid.</returns>
    public static int GetFrameCount(ReadOnlySpan<byte> packet) => OpusDecoder.PacketSamples(packet);

    /// <summary>Decodes one packet.</summary>
    /// <param name="packet">The packet, one whole Opus packet as RFC 6716 §3 frames it (not self-delimited).</param>
    /// <param name="destination">Receives the interleaved samples, in −1…+1; it needs room for <see cref="GetFrameCount"/> × <see cref="Channels"/>.</param>
    /// <returns>The number of samples per channel written.</returns>
    /// <exception cref="ArgumentException"><paramref name="packet"/> is empty (call <see cref="Conceal"/> for a lost packet), or <paramref name="destination"/> is too small.</exception>
    /// <exception cref="InvalidDataException">The packet is not valid Opus. The decoder stays usable; the next packet decodes normally.</exception>
    public int Decode(ReadOnlySpan<byte> packet, Span<float> destination)
    {
        if (packet.IsEmpty) throw new ArgumentException("The packet is empty; conceal a lost packet with Conceal.", nameof(packet));
        int frames = GetFrameCount(packet);
        if (frames < 0) throw new InvalidDataException("This is not a valid Opus packet.");
        if (destination.Length < frames * Channels) throw new ArgumentException($"The destination needs room for {frames * Channels} samples.", nameof(destination));
        if (packet.Length > this.packet.Length) this.packet = new byte[packet.Length];
        packet.CopyTo(this.packet);
        int decoded = decoder.Decode(this.packet, 0, packet.Length, pcm, 0, MaxFramesPerPacket);
        if (decoded < 0) throw new InvalidDataException("This is not a valid Opus packet.");
        pcm.AsSpan(0, decoded * Channels).CopyTo(destination);
        return decoded;
    }

    /// <summary>
    /// Fills in for a lost packet with packet loss concealment (RFC 6716 §4.4), which extends the audio decoded so far. Before the first packet,
    /// and after <see cref="Reset"/>, it gives silence.
    /// </summary>
    /// <param name="destination">Receives the interleaved samples.</param>
    /// <param name="frames">
    /// The samples per channel missing: a multiple of 120 (2.5 ms, the shortest Opus frame), at most <see cref="MaxFramesPerPacket"/>. Use the
    /// length of the lost packet when it is known, as RTP timestamps tell.
    /// </param>
    /// <returns><paramref name="frames"/>: the samples per channel written.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="frames"/> is out of range or not a multiple of 120.</exception>
    /// <exception cref="ArgumentException"><paramref name="destination"/> has no room for <paramref name="frames"/> × <see cref="Channels"/> samples.</exception>
    public int Conceal(Span<float> destination, int frames)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(frames, MinConcealFrames);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(frames, MaxFramesPerPacket);
        if (frames % MinConcealFrames != 0) throw new ArgumentOutOfRangeException(nameof(frames), frames, "Concealment works in 2.5 ms (120-sample) steps.");
        if (destination.Length < frames * Channels) throw new ArgumentException($"The destination needs room for {frames * Channels} samples.", nameof(destination));
        // One step conceals at most the length of the last frame (RFC 6716's reference decoder loops the same way in opus_decode_native).
        int done = 0;
        while (done < frames)
        {
            int decoded = decoder.Decode(null, 0, 0, pcm, 0, frames - done);
            if (decoded <= 0)
            {
                // Nothing left to extend: the rest of the gap plays as silence, like damaged data elsewhere.
                destination[(done * Channels)..(frames * Channels)].Clear();
                break;
            }
            pcm.AsSpan(0, decoded * Channels).CopyTo(destination[(done * Channels)..]);
            done += decoded;
        }
        return frames;
    }

    /// <summary>
    /// Fills in for a lost packet from the in-band forward error correction of the packet after it (RFC 6716 sections 2.1.7 and 4.2.4): a
    /// SILK or hybrid encoder with FEC enabled re-codes each frame at a lower rate in the next packet. The samples before the last frame's worth
    /// of the gap are concealed, and that last stretch is decoded from <paramref name="nextPacket"/>'s LBRR data; when it carries none (a CELT
    /// packet, or FEC was off) the whole gap is concealed as by <see cref="Conceal"/>. Call <see cref="Decode"/> with
    /// <paramref name="nextPacket"/> afterwards, as usual.
    /// </summary>
    /// <param name="nextPacket">The packet received after the lost one, which is not consumed.</param>
    /// <param name="destination">Receives the interleaved samples.</param>
    /// <param name="frames">The samples per channel missing: a multiple of 120, at most <see cref="MaxFramesPerPacket"/>.</param>
    /// <returns><paramref name="frames"/>: the samples per channel written.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="frames"/> is out of range or not a multiple of 120.</exception>
    /// <exception cref="ArgumentException"><paramref name="nextPacket"/> is empty, or <paramref name="destination"/> is too small.</exception>
    /// <exception cref="InvalidDataException"><paramref name="nextPacket"/> is not valid Opus.</exception>
    public int Recover(ReadOnlySpan<byte> nextPacket, Span<float> destination, int frames)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(frames, MinConcealFrames);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(frames, MaxFramesPerPacket);
        if (frames % MinConcealFrames != 0) throw new ArgumentOutOfRangeException(nameof(frames), frames, "Concealment works in 2.5 ms (120-sample) steps.");
        if (nextPacket.IsEmpty) throw new ArgumentException("The next packet is empty; conceal the gap with Conceal.", nameof(nextPacket));
        if (destination.Length < frames * Channels) throw new ArgumentException($"The destination needs room for {frames * Channels} samples.", nameof(destination));
        if (GetFrameCount(nextPacket) < 0) throw new InvalidDataException("This is not a valid Opus packet.");
        if (nextPacket.Length > packet.Length) packet = new byte[nextPacket.Length];
        nextPacket.CopyTo(packet);
        int decoded = decoder.DecodeFec(packet, 0, nextPacket.Length, false, out _, pcm, 0, frames);
        if (decoded < 0) return Conceal(destination, frames);
        pcm.AsSpan(0, frames * Channels).CopyTo(destination);
        return frames;
    }

    /// <summary>Forgets the stream so far, as at a seek or the start of a new stream: the next packet decodes without history.</summary>
    public void Reset() => decoder.Reset();
}
