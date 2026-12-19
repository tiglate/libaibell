namespace Aibell.Audio.Aac;

/// <summary>The container <see cref="AacStreamInspector.Inspect"/> recognized.</summary>
public enum AacContainer
{
    /// <summary>Not an AAC container the inspector knows.</summary>
    Unknown,

    /// <summary>Raw ADTS frames (Icecast/Shoutcast AAC, HLS packed audio).</summary>
    Adts,

    /// <summary>An MPEG transport stream (HLS segments), whose audio is demultiplexed with <see cref="TransportStreamDemuxer"/>.</summary>
    MpegTs,

    /// <summary>An MP4 file, played with <see cref="Mp4AacDecoder"/>.</summary>
    Mp4
}

/// <summary>What <see cref="AacStreamInspector.Inspect"/> found out about a stretch of stream.</summary>
/// <param name="Container">The container recognized.</param>
/// <param name="Codec">The codec the stream carries: <c>"AAC"</c>, or the name of another (such as <c>"MP3"</c> or <c>"AC-3"</c> in a transport stream).</param>
/// <param name="ObjectType">The AAC audio object type: 1 Main, 2 LC, 3 SSR, 4 LTP; 0 when unknown.</param>
/// <param name="SampleRate">The core sample rate in hertz, or 0 when unknown.</param>
/// <param name="Channels">The core channel count, or 0 when unknown.</param>
/// <param name="Sbr">True when SBR (HE-AAC) was seen, false when the frames carry none, null when no frame decoded.</param>
/// <param name="Problem">Why the stream cannot be played, or null.</param>
/// <param name="Ps">Parametric stereo (HE-AAC v2) was seen in the inspected frames: ps_data in the SBR payload of a mono core.</param>
/// <param name="Latm">The transport stream carries the AAC in LOAS/LATM (stream_type 0x11) rather than ADTS: its elementary stream is cut with
/// <see cref="LoasFrameReader"/>, and <see cref="AacDecoder.Configure(ReadOnlySpan{byte})"/> takes the configuration in band.</param>
public sealed record AacStreamInfo(
    AacContainer Container, string Codec, int ObjectType, int SampleRate, int Channels, bool? Sbr, string? Problem, bool Ps = false, bool Latm = false)
{
    /// <summary>Creates the information without <see cref="Latm"/> (false): the constructor of version 1.0, kept for binary compatibility.</summary>
    /// <param name="Container">The container recognized.</param>
    /// <param name="Codec">The codec the stream carries.</param>
    /// <param name="ObjectType">The AAC audio object type, or 0 when unknown.</param>
    /// <param name="SampleRate">The core sample rate in hertz, or 0 when unknown.</param>
    /// <param name="Channels">The core channel count, or 0 when unknown.</param>
    /// <param name="Sbr">True when SBR was seen, false when the frames carry none, null when no frame decoded.</param>
    /// <param name="Problem">Why the stream cannot be played, or null.</param>
    /// <param name="Ps">Parametric stereo was seen in the inspected frames.</param>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
#pragma warning disable CA1068, IDE1006 // the positional names and order of version 1.0
    public AacStreamInfo(AacContainer Container, string Codec, int ObjectType, int SampleRate, int Channels, bool? Sbr, string? Problem, bool Ps)
        : this(Container, Codec, ObjectType, SampleRate, Channels, Sbr, Problem, Ps, false)
    {
    }
#pragma warning restore CA1068, IDE1006

    /// <summary>Deconstructs the information without <see cref="Latm"/>: the deconstructor of version 1.0, kept for binary compatibility.</summary>
    /// <param name="Container">The container recognized.</param>
    /// <param name="Codec">The codec the stream carries.</param>
    /// <param name="ObjectType">The AAC audio object type, or 0 when unknown.</param>
    /// <param name="SampleRate">The core sample rate in hertz, or 0 when unknown.</param>
    /// <param name="Channels">The core channel count, or 0 when unknown.</param>
    /// <param name="Sbr">True when SBR was seen, false when the frames carry none, null when no frame decoded.</param>
    /// <param name="Problem">Why the stream cannot be played, or null.</param>
    /// <param name="Ps">Parametric stereo was seen in the inspected frames.</param>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
#pragma warning disable IDE1006
    public void Deconstruct(out AacContainer Container, out string Codec, out int ObjectType, out int SampleRate, out int Channels, out bool? Sbr,
        out string? Problem, out bool Ps) =>
        (Container, Codec, ObjectType, SampleRate, Channels, Sbr, Problem, Ps) =
        (this.Container, this.Codec, this.ObjectType, this.SampleRate, this.Channels, this.Sbr, this.Problem, this.Ps);
#pragma warning restore IDE1006

    /// <summary>
    /// True when the stream is AAC-LC (or Main), with or without SBR (HE-AAC), that <see cref="AacDecoder"/> can decode: from ADTS frames, or
    /// from the access units of <see cref="LoasFrameReader"/> when <see cref="Latm"/> is set.
    /// </summary>
    public bool IsDecodable => Container is AacContainer.Adts or AacContainer.MpegTs && Sbr is not null && Problem is null && Codec == "AAC";

    /// <summary>The PCM rate the decoder plays: twice the core rate with implicit SBR (ADTS and MPEG-TS are always implicit), else the core rate.</summary>
    public int OutputSampleRate => Sbr == true ? 2 * SampleRate : SampleRate;

    /// <summary>The PCM channels the decoder plays: a mono SBR core is output as two channels (rendered as parametric stereo when the stream
    /// carries it, else the same signal twice; Errata D15).</summary>
    public int OutputChannels => Sbr == true && Channels == 1 ? 2 : Channels;

    /// <summary>A one-line description, such as <c>Adts AAC-LC + SBR (HE-AAC) core 22.05 kHz 2 ch → 44.1 kHz 2 ch</c>.</summary>
    /// <returns>The description.</returns>
    public override string ToString()
    {
        if (Container == AacContainer.Unknown) return "unknown";
        string profile = Codec == "AAC" ? ObjectType switch { 1 => "Main", 2 => "LC", 3 => "SSR", 4 => "LTP", _ => "?" } : "";
        string kind = Codec == "AAC" ? "AAC-" + profile + (Sbr == true ? Ps ? " + SBR + PS (HE-AAC v2)" : " + SBR (HE-AAC)" : "") : Codec;
        string layout = SampleRate <= 0 ? "" : Sbr == true
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $" core {SampleRate / 1000.0:0.###} kHz {Channels} ch → {OutputSampleRate / 1000.0:0.###} kHz {OutputChannels} ch")
            : string.Create(System.Globalization.CultureInfo.InvariantCulture, $" {SampleRate / 1000.0:0.###} kHz {Channels} ch");
        return $"{Container}{(Latm ? " LATM" : "")} {kind}{layout}" + (Problem is null ? "" : $" ({Problem})");
    }
}

/// <summary>Recognizes AAC containers from the first bytes of a stream and reports the codec details, without playing anything.</summary>
public static class AacStreamInspector
{
    private const int FramesToDecode = 4;

    // SBR is seen in any frame, but its data (and the PS data inside it) parses only after an SBR header, which many encoders repeat only every
    // few frames: an HE stream is read on until one SBR payload parsed, up to this many frames.
    private const int FramesToFindSbrData = 64;

    /// <summary>
    /// Looks at the first bytes of a stream. ADTS needs three consecutive consistent frame headers (a stream may begin mid-frame), so MP3,
    /// whose frames resemble ADTS only in the sync word, is not mistaken for it.
    /// </summary>
    public static AacContainer Sniff(ReadOnlySpan<byte> head)
    {
        int skip = Id3.TagLength(head);
        if (skip > 0)
        {
            if (skip >= head.Length) return AacContainer.Unknown;
            head = head[skip..];
        }
        if (head.Length >= 4 && head[0] == 0x47 && (head.Length <= 188 || head[188] == 0x47) && (head.Length <= 376 || head[376] == 0x47)) return AacContainer.MpegTs;
        if (head.Length >= 12 && (head[4..8].SequenceEqual("ftyp"u8) || head[4..8].SequenceEqual("styp"u8) || head[4..8].SequenceEqual("moof"u8))) return AacContainer.Mp4;
        return FindAdtsChain(head) ? AacContainer.Adts : AacContainer.Unknown;
    }

    private static void DecodeBlocks(AacDecoder decoder, ReadOnlySpan<byte> frame, in AdtsHeader header)
    {
        int offset = header.HeaderLength;
        for (int block = 0; block < header.RawBlocks; block++) decoder.DecodeBlock(frame, header, block, ref offset, out _);
    }

    private static bool FindAdtsChain(ReadOnlySpan<byte> data)
    {
        int limit = Math.Min(data.Length, 4 * AdtsHeader.MaximumFrameLength);
        for (int start = 0; start + AdtsHeader.MinimumHeaderLength <= limit; start++)
        {
            if (data[start] != 0xff) continue;
            int at = start;
            int chain = 0;
            int samplingIndex = -1;
            while (at + AdtsHeader.MinimumHeaderLength <= data.Length && AdtsHeader.TryParse(data[at..], out AdtsHeader header)
                && (samplingIndex < 0 || header.SamplingIndex == samplingIndex))
            {
                samplingIndex = header.SamplingIndex;
                chain++;
                at += header.FrameLength;
                if (chain == 3) return true;
            }
            // A chain that ran into the end of the data (a short head) is accepted when it has at least two links.
            if (chain >= 2 && at + AdtsHeader.MinimumHeaderLength > data.Length) return true;
        }
        return false;
    }

    /// <summary>
    /// Sniffs <paramref name="data"/> (the start of a stream or one HLS segment) and decodes its first frames to find the profile and
    /// whether SBR (HE-AAC) and parametric stereo (HE-AAC v2) are in use. Both hide inside ordinary-looking LC frames, so the frames are decoded
    /// with SBR and their fill elements looked at.
    /// </summary>
    public static AacStreamInfo Inspect(ReadOnlySpan<byte> data)
    {
        AacContainer container = Sniff(data);
        switch (container)
        {
            case AacContainer.Mp4:
                return new AacStreamInfo(container, "AAC", 0, 0, 0, null, "fragmented MP4 is not supported");
            case AacContainer.Unknown:
                return new AacStreamInfo(container, "", 0, 0, 0, null, null);
        }

        AdtsFrameReader reader = new();
        AacDecoder decoder = new() { SbrHandling = SbrHandling.Decode };
        int decoded = 0;
        AdtsHeader first = default;
        string? problem = null;
        bool Wanted() => decoded < FramesToDecode ||
                         decoded < FramesToFindSbrData && decoder.SbrSignaled && decoder.Statistics.SbrDataFrames == 0 && problem is null;
        string codec = "AAC";
        void Feed(ReadOnlySpan<byte> elementary)
        {
            while (!elementary.IsEmpty && Wanted())
            {
                Span<byte> room = reader.GetWriteBuffer();
                int copy = Math.Min(room.Length, elementary.Length);
                elementary[..copy].CopyTo(room);
                reader.Advance(copy);
                elementary = elementary[copy..];
                while (Wanted() && reader.TryRead(out AdtsHeader header, out ReadOnlySpan<byte> payload))
                {
                    if (decoded == 0) first = header;
                    decoded++;
                    try
                    {
                        DecodeBlocks(decoder, reader.LastFrame, header);
                    }
                    catch (AacException exception)
                    {
                        problem ??= exception.Message;
                    }
                }
            }
        }

        if (container == AacContainer.MpegTs)
        {
            LoasFrameReader loas = new();
            AudioSpecificConfig? latmConfig = null;
            // LATM access units carry their configuration in band: the first one configures the decoder, and the inspection stops at a change.
            void FeedLatm(ReadOnlySpan<byte> elementary)
            {
                // An empty call (after Complete) still reads what is buffered.
                do
                {
                    if (!Wanted()) return;
                    Span<byte> room = loas.GetWriteBuffer();
                    int copy = Math.Min(room.Length, elementary.Length);
                    elementary[..copy].CopyTo(room);
                    loas.Advance(copy);
                    elementary = elementary[copy..];
                    try
                    {
                        while (Wanted() && loas.TryRead(out ReadOnlySpan<byte> unit))
                        {
                            if (loas.ConfigVersion != 1) return;
                            if (latmConfig is null)
                            {
                                latmConfig = AudioSpecificConfig.Parse(loas.AudioSpecificConfig);
                                decoder.Configure(loas.AudioSpecificConfig);
                            }
                            decoded++;
                            try
                            {
                                decoder.Decode(unit);
                            }
                            catch (AacException exception)
                            {
                                problem ??= exception.Message;
                            }
                        }
                    }
                    catch (Exception exception) when (exception is NotSupportedException or InvalidDataException)
                    {
                        problem ??= exception.Message;
                        return;
                    }
                }
                while (!elementary.IsEmpty);
            }
            TransportStreamDemuxer? demuxer = null;
            demuxer = new TransportStreamDemuxer(bytes =>
            {
                if (demuxer!.Kind == TransportAudioKind.AacLatm) FeedLatm(bytes);
                else Feed(bytes);
            }, () =>
            {
                reader.MarkDiscontinuity();
                loas.MarkDiscontinuity();
            });
            demuxer.Push(data);
            demuxer.Complete();
            switch (demuxer.Kind)
            {
                case TransportAudioKind.AacAdts:
                    break;
                case TransportAudioKind.MpegAudio:
                    return new AacStreamInfo(container, "MP3", 0, 0, 0, null, null);
                case TransportAudioKind.Ac3:
                    return new AacStreamInfo(container, "AC-3", 0, 0, 0, null, null);
                case TransportAudioKind.AacLatm:
                    loas.Complete();
                    FeedLatm([]);
                    if (latmConfig is null) return new AacStreamInfo(container, "AAC", 0, 0, 0, null, problem ?? "no LATM access units found", Latm: true);
                    bool latmSbr = decoder.SbrSignaled || latmConfig.Sbr == true;
                    AacStatistics latmStatistics = decoder.Statistics;
                    bool latmPs = latmSbr && (latmStatistics.PsDataFrames > 0 || latmStatistics.PsHeaderlessBeforeActivation > 0 || latmConfig.Ps == true);
                    int latmChannels = decoder.Channels > 0 ? decoder.Channels : latmConfig.Channels;
                    return new AacStreamInfo(container, "AAC", latmConfig.CoreObjectType, latmConfig.SampleRate, latmChannels, latmSbr, problem, latmPs, true);
                default:
                    return new AacStreamInfo(container, "", 0, 0, 0, null, "no readable audio stream");
            }
        }
        else
        {
            Feed(data);
        }
        reader.Complete();
        Feed([]);
        while (Wanted() && reader.TryRead(out AdtsHeader header, out ReadOnlySpan<byte> payload))
        {
            if (decoded == 0) first = header;
            decoded++;
            try
            {
                DecodeBlocks(decoder, reader.LastFrame, header);
            }
            catch (AacException exception)
            {
                problem ??= exception.Message;
            }
        }
        if (decoded == 0) return new AacStreamInfo(container, codec, 0, 0, 0, null, "no AAC frames found");
        bool sbr = decoder.SbrSignaled;
        // An id-2 payload counts whether or not it activated PS yet: a header may come only every few frames.
        AacStatistics statistics = decoder.Statistics;
        bool ps = sbr && (statistics.PsDataFrames > 0 || statistics.PsHeaderlessBeforeActivation > 0);
        // A core that fails to decode makes an HE stream undecodable as much as an LC one.
        // The core channels the decoder found: configuration 7 has eight, and with configuration 0 the PCE gives the count.
        int channels = decoder.Channels > 0 ? decoder.Channels : first.ChannelConfiguration == 7 ? 8 : first.ChannelConfiguration;
        return new AacStreamInfo(container, codec, first.ObjectType, first.SampleRate, channels, sbr, problem, ps);
    }
}
