namespace Aibell.Audio.Aac;

/// <summary>
/// Cuts a live LOAS/LATM byte stream (ISO/IEC 14496-3 subclause 1.7, as DVB and MPEG-TS carry AAC) into access units, as
/// <see cref="AdtsFrameReader"/> does for ADTS: the caller writes bytes in, and <see cref="TryRead"/> gives each access unit realigned to start on a
/// byte, with the AudioSpecificConfig in force for it (<see cref="AudioSpecificConfig"/>, which <see cref="AacDecoder.Configure(ReadOnlySpan{byte})"/>
/// takes). Streams may start mid-frame, carry ID3 tags or contain damage, so a LOAS frame (AudioSyncStream(): the syncword 0x2B7 and a 13-bit
/// length) is accepted only when the next one follows exactly where it should, or directly after an accepted frame; bytes that belong to no
/// frame, and frames sent before the first StreamMuxConfig, are skipped and counted. Memory is bounded: one buffer of a few frames, reused.
/// Reading allocates only for the elements that carry a StreamMuxConfig.
/// </summary>
/// <remarks>
/// One program of one layer is read, as by <see cref="LoasAacDecoder"/>: <see cref="TryRead"/> throws <see cref="NotSupportedException"/> for a
/// multiplex of several programs or layers, or CELP or HVXC payloads. The StreamMuxConfig CRC is not checked.
/// </remarks>
/// <example>
/// <code language="csharp">
/// LoasFrameReader frames = new();
/// AacDecoder? aac = null;
/// int version = 0;
/// float[] stereo = new float[2 * 2048];
/// int read;
/// while ((read = network.Read(frames.GetWriteBuffer())) &gt; 0)
/// {
///     frames.Advance(read);
///     while (frames.TryRead(out ReadOnlySpan&lt;byte&gt; accessUnit))
///     {
///         if (frames.ConfigVersion != version)
///         {
///             // A new configuration: a new decoder.
///             version = frames.ConfigVersion;
///             aac = new AacDecoder();
///             aac.Configure(frames.AudioSpecificConfig);
///         }
///         try { aac!.Decode(accessUnit); }
///         catch (AacException) { aac!.Conceal(aac.Channels); }
///         int count = aac.MixToStereo(stereo); // count frames at aac.OutputSampleRate
///     }
/// }
/// </code>
/// </example>
public sealed class LoasFrameReader
{
    private const int HeaderBytes = 3;
    private const int MaxElementBytes = (1 << 13) - 1;
    private const int BufferSize = 4 * (HeaderBytes + MaxElementBytes);

    private readonly byte[] buffer = new byte[BufferSize];
    // The access units of the element being given out, realigned one after another (they fit in the element).
    private readonly byte[] units = new byte[MaxElementBytes];
    private readonly List<(int Bit, int Bytes)> found = new(64);
    private readonly int[] unitStarts = new int[MaxElementBytes + 1];
    private LatmParser parser = new();
    private int unitCount;
    private int unitNext;
    private int start;
    private int end;
    private bool ended;
    private bool pendingGap;
    private bool locked;
    private long baseOffset;

    /// <summary>Bytes discarded since the start because they were not part of a frame, or were part of one that could not be read.</summary>
    public long SkippedBytes { get; private set; }

    /// <summary>Access units returned by <see cref="TryRead"/> since the start.</summary>
    public long Frames { get; private set; }

    /// <summary>Offset, counted from the first byte ever written, of the LOAS frame that holds the access unit most recently returned.</summary>
    public long LastFrameOffset { get; private set; }

    /// <summary>
    /// The AudioSpecificConfig in force for the access unit most recently returned, realigned to start on a byte (its unused last bits zero);
    /// empty before the first.
    /// </summary>
    public ReadOnlySpan<byte> AudioSpecificConfig => parser.ConfigBytes;

    /// <summary>
    /// How many AudioSpecificConfigs the stream has given up to the access unit most recently returned: 1 from the first, and one more each time
    /// it changes (a repeated configuration changes nothing). A new value calls for a new <see cref="AacDecoder"/>.
    /// </summary>
    public int ConfigVersion => parser.ConfigVersion;

    /// <summary>Forgets everything, the configuration included, as if new: used when the input is repositioned.</summary>
    public void Reset()
    {
        start = end = 0;
        unitCount = unitNext = 0;
        baseOffset = 0;
        ended = pendingGap = locked = false;
        parser = new LatmParser();
    }

    /// <summary>True once after bytes were skipped or <see cref="MarkDiscontinuity"/> was called; reading it clears it.</summary>
    /// <returns>Whether there was a gap since the last call.</returns>
    public bool TakeGap()
    {
        bool gap = pendingGap;
        pendingGap = false;
        return gap;
    }

    /// <summary>Free space for the caller to write input into; call <see cref="Advance"/> afterwards.</summary>
    /// <returns>The free space.</returns>
    public Span<byte> GetWriteBuffer()
    {
        Compact();
        return buffer.AsSpan(end);
    }

    /// <summary>Commits <paramref name="count"/> bytes written into the span from <see cref="GetWriteBuffer"/>.</summary>
    /// <param name="count">The bytes written, at most the length of that span.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative or larger than the free space.</exception>
    public void Advance(int count)
    {
        if (count < 0 || end + count > buffer.Length) throw new ArgumentOutOfRangeException(nameof(count));
        end += count;
    }

    /// <summary>Signals that no more input will come, so a final frame need not be confirmed by a following header.</summary>
    public void Complete() => ended = true;

    /// <summary>
    /// The input had a hole (lost packets, a segment join): the partial frame in the buffer cannot be trusted. The configuration is kept, so
    /// elements that reuse it (useSameStreamMux) still play.
    /// </summary>
    public void MarkDiscontinuity()
    {
        SkippedBytes += end - start;
        baseOffset += end;
        start = end = 0;
        pendingGap = true;
        locked = false;
    }

    /// <summary>
    /// Finds the next access unit. Returns false when more input is needed (or, after <see cref="Complete"/>, when the data is exhausted). The
    /// access unit is valid until the next call to <see cref="TryRead"/>; <see cref="AudioSpecificConfig"/> and <see cref="ConfigVersion"/>
    /// describe it.
    /// </summary>
    /// <param name="accessUnit">The access unit (a raw_data_block() for AAC), on a byte boundary.</param>
    /// <returns>True when an access unit was found.</returns>
    /// <exception cref="NotSupportedException">The multiplex is one this reader does not read: several programs or layers, CELP or HVXC
    /// payloads, or the reserved audioMuxVersionA 1.</exception>
    public bool TryRead(out ReadOnlySpan<byte> accessUnit)
    {
        accessUnit = default;
        while (true)
        {
            if (unitNext < unitCount)
            {
                accessUnit = units.AsSpan(unitStarts[unitNext], unitStarts[unitNext + 1] - unitStarts[unitNext]);
                unitNext++;
                Frames++;
                return true;
            }
            ReadOnlySpan<byte> window = buffer.AsSpan(start, end - start);
            if (window.Length == 0) return false;
            int tag = Id3.TagLength(window);
            if (tag > 0)
            {
                // A tag is skipped whole, even when it is larger than the buffer; if it is not all here, wait.
                if (tag <= window.Length) { start += tag; continue; }
                if (!ended && window.Length < buffer.Length) return false;
                Discard(window.Length);
                continue;
            }
            if (window.Length < 10 && !ended && window[0] == 'I' && "ID3"u8.StartsWith(window[..Math.Min(3, window.Length)])) return false;
            if (window[0] != 0x56)
            {
                int next = window.IndexOf((byte)0x56);
                Discard(next < 0 ? window.Length : next);
                continue;
            }
            if (window.Length < HeaderBytes)
            {
                if (ended) { Discard(window.Length); continue; }
                return false;
            }
            if ((window[1] & 0xE0) != 0xE0) { Discard(1); continue; }
            int elementBytes = (window[1] & 0x1F) << 8 | window[2];
            int frameBytes = HeaderBytes + elementBytes;
            if (elementBytes == 0) { Discard(1); continue; }
            if (window.Length < frameBytes)
            {
                if (ended) { Discard(window.Length); continue; }
                return false;
            }
            // Confirm with the following header so that a stray syncword in a payload is not taken for a frame; directly after an accepted
            // frame the stream is in sync.
            ReadOnlySpan<byte> after = window[frameBytes..];
            if (!locked)
            {
                if (after.Length >= 2)
                {
                    if (!(after[0] == 0x56 && (after[1] & 0xE0) == 0xE0) && Id3.TagLength(after) <= 0) { Discard(1); continue; }
                }
                else if (!ended) return false;
            }
            long offset = baseOffset + start;
            ReadOnlySpan<byte> element = window.Slice(HeaderBytes, elementBytes);
            found.Clear();
            bool taken;
            try
            {
                taken = parser.Read(element, found);
            }
            catch (InvalidDataException)
            {
                taken = false;
            }
            if (!taken)
            {
                // A damaged element, or one that reuses a configuration not yet seen: skipped whole.
                Discard(frameBytes);
                continue;
            }
            start += frameBytes;
            locked = true;
            LastFrameOffset = offset;
            unitCount = unitNext = 0;
            int at = 0;
            foreach ((int bit, int bytes) in found)
            {
                if (bytes == 0) continue;
                unitStarts[unitCount] = at;
                LatmParser.CopyBits(element, bit, units.AsSpan(at, bytes));
                at += bytes;
                unitCount++;
            }
            unitStarts[unitCount] = at;
        }
    }

    private void Discard(int count)
    {
        locked = false;
        start += count;
        SkippedBytes += count;
        pendingGap = true;
    }

    private void Compact()
    {
        if (start == 0) return;
        Buffer.BlockCopy(buffer, start, buffer, 0, end - start);
        baseOffset += start;
        end -= start;
        start = 0;
    }
}
