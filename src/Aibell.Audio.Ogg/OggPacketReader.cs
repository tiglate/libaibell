namespace Aibell.Audio.Ogg;

/// <summary>One packet of the logical stream being followed.</summary>
public readonly ref struct OggPacket
{
    /// <summary>Creates a packet; the reader makes these, and tests may too.</summary>
    /// <param name="data">The packet's bytes.</param>
    /// <param name="pageGranule">The granule position of the page it ends on, or -1 (see <see cref="PageGranule"/>).</param>
    /// <param name="beginOfStream">True for the first packet of a logical stream.</param>
    /// <param name="endOfStream">True for the last packet of a logical stream.</param>
    /// <param name="lostBefore">True when data was lost just before this packet.</param>
    /// <param name="pageOffset">The stream offset of the page it ends on.</param>
    public OggPacket(ReadOnlySpan<byte> data, long pageGranule, bool beginOfStream, bool endOfStream, bool lostBefore, long pageOffset)
    {
        Data = data;
        PageGranule = pageGranule;
        BeginOfStream = beginOfStream;
        EndOfStream = endOfStream;
        LostBefore = lostBefore;
        PageOffset = pageOffset;
    }

    /// <summary>The packet's bytes, valid until the reader's next call.</summary>
    public ReadOnlySpan<byte> Data { get; }

    /// <summary>The granule position of the page this packet ends on, when it is the last packet completed on that page; otherwise -1.</summary>
    public long PageGranule { get; }

    /// <summary>True for the first packet of a logical stream (a link, when streams are chained).</summary>
    public bool BeginOfStream { get; }

    /// <summary>True for the last packet of a logical stream.</summary>
    public bool EndOfStream { get; }

    /// <summary>True when pages were lost or skipped (or the reader was repositioned) just before this packet.</summary>
    public bool LostBefore { get; }

    /// <summary>The stream offset of the page this packet ends on.</summary>
    public long PageOffset { get; }
}

/// <summary>
/// Reassembles the packets of one logical Ogg stream (RFC 3533): pages of other streams are skipped; packets continued across pages are joined; a missing
/// page drops the packet it interrupted. The stream followed is the first one whose opening packet <c>accepts</c> approves; when it ends, the next such
/// stream (a chained link) is followed.
/// </summary>
/// <example>
/// <code language="csharp">
/// OggPacketReader reader = new(stream, packet =&gt; packet.StartsWith("OpusHead"u8));
/// while (reader.ReadPacket(out OggPacket packet))
/// {
///     if (packet.LostBefore) { /* conceal the gap */ }
///     Handle(packet.Data);
/// }
/// </code>
/// </example>
public sealed class OggPacketReader
{
    private readonly OggPageReader pages;
    private readonly Func<ReadOnlySpan<byte>, bool> accepts;
    private byte[] packet = new byte[8192];
    private int packetLength;
    private bool assembling;
    private bool following;
    private bool hasSerial;
    private uint serial;
    private uint expectedSequence;
    private bool haveSequence;
    private bool lost;
    private bool pageLoaded;
    private int segmentIndex;
    private int bodyOffset;
    private bool packetStartsOnPage;

    /// <summary>Creates a reader that follows the streams whose first packet <paramref name="accepts"/> approves.</summary>
    /// <param name="stream">The Ogg data; it is not disposed by the reader. Seeking needs a seekable stream with a known length.</param>
    /// <param name="accepts">Tells whether the opening packet of a logical stream is one to follow (a codec's identification header).</param>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    public OggPacketReader(Stream stream, Func<ReadOnlySpan<byte>, bool> accepts)
    {
        pages = new OggPageReader(stream);
        this.accepts = accepts;
    }

    /// <summary>The page reader underneath, for seeking by page (see <see cref="OggSeeker"/>).</summary>
    public OggPageReader Pages => pages;

    /// <summary>True when the stream can seek and its length is known.</summary>
    public bool CanSeek => pages.CanSeek;

    /// <summary>The serial number of the logical stream being followed (0 before the first one is found).</summary>
    public uint SerialNumber => serial;

    /// <summary>Forgets the packet in progress and continues at the first intact page at or after <paramref name="offset"/> that belongs to the followed stream.</summary>
    public bool SeekToPage(long offset) => SeekToPage(offset, hasSerial ? serial : null);

    /// <summary>
    /// Moves to the page at <paramref name="offset"/> and follows logical stream <paramref name="streamSerial"/> from there: a chained stream
    /// that has played into a later link goes back to an earlier one.
    /// </summary>
    /// <param name="offset">The byte offset of a page.</param>
    /// <param name="streamSerial">The serial number of the stream to follow, or null to look for the next one the reader accepts.</param>
    /// <returns>False when the stream cannot seek there.</returns>
    public bool SeekToPage(long offset, uint? streamSerial)
    {
        if (!pages.Seek(offset)) return false;
        assembling = false;
        pageLoaded = false;
        packetLength = 0;
        haveSequence = false;
        lost = true;
        // The stream is still the one followed, even if its last packet was already returned.
        hasSerial = streamSerial is not null;
        serial = streamSerial ?? 0;
        following = hasSerial;
        return true;
    }

    /// <summary>Measures a packet (for example its duration in samples); a negative result counts as 0.</summary>
    public delegate int PacketMeasure(ReadOnlySpan<byte> packet);

    /// <summary>
    /// Adds up <paramref name="measure"/> over the packets that end on the current page after the one last returned. A packet that continues onto the next page is not
    /// included. Zero when no page is loaded.
    /// </summary>
    public long MeasureRestOfPage(PacketMeasure measure)
    {
        if (!pageLoaded) return 0;
        ReadOnlySpan<byte> segments = pages.Segments;
        ReadOnlySpan<byte> body = pages.Body;
        long total = 0;
        int index = segmentIndex;
        int offset = bodyOffset;
        int start = offset;
        while (index < segments.Length)
        {
            int lace = segments[index++];
            offset += lace;
            if (lace == 255) continue;
            total += Math.Max(0, measure(body.Slice(start, offset - start)));
            start = offset;
        }
        return total;
    }

    /// <summary>Reads the next packet. False at the end of the data.</summary>
    public bool ReadPacket(out OggPacket result)
    {
        while (true)
        {
            if (!pageLoaded && !LoadPage())
            {
                result = default;
                return false;
            }
            OggPageHeader header = pages.Header;
            ReadOnlySpan<byte> segments = pages.Segments;
            ReadOnlySpan<byte> body = pages.Body;
            while (segmentIndex < segments.Length)
            {
                int lace = segments[segmentIndex++];
                int needed = packetLength + lace;
                if (needed > packet.Length) Array.Resize(ref packet, Math.Max(packet.Length * 2, needed));
                body.Slice(bodyOffset, lace).CopyTo(packet.AsSpan(packetLength));
                packetLength += lace;
                bodyOffset += lace;
                if (lace == 255)
                {
                    assembling = true;
                    continue;
                }
                bool lastOfPage = segmentIndex == segments.Length;
                bool begin = header.IsFirst && packetStartsOnPage;
                bool end = header.IsLast && lastOfPage;
                bool wasLost = lost;
                lost = false;
                assembling = false;
                packetStartsOnPage = false;
                int length = packetLength;
                packetLength = 0;
                result = new OggPacket(packet.AsSpan(0, length), lastOfPage ? header.Granule : -1, begin, end, wasLost, header.Offset);
                if (end) following = false;
                return true;
            }
            // The page is used up; a trailing 255 lace leaves `assembling` set for the next page.
            pageLoaded = false;
        }
    }

    private bool LoadPage()
    {
        while (pages.ReadPage())
        {
            OggPageHeader header = pages.Header;
            ReadOnlySpan<byte> segments = pages.Segments;
            if (!following)
            {
                if (!header.IsFirst || segments.Length == 0) continue;
                ReadOnlySpan<byte> body = pages.Body;
                if (!accepts(body[..Math.Min(segments[0], body.Length)])) continue;
                serial = header.Serial;
                hasSerial = true;
                following = true;
                assembling = false;
                packetLength = 0;
                haveSequence = false;
                lost = false;
            }
            else if (header.Serial != serial) continue;

            if (haveSequence && header.Sequence != expectedSequence)
            {
                // A page is missing: the packet in progress is gone.
                assembling = false;
                packetLength = 0;
                lost = true;
            }
            haveSequence = true;
            expectedSequence = header.Sequence + 1;

            segmentIndex = 0;
            bodyOffset = 0;
            packetStartsOnPage = true;
            if (header.IsContinued)
            {
                if (!assembling)
                {
                    // The start of this continued packet is not available: skip its remaining pieces.
                    while (segmentIndex < segments.Length)
                    {
                        int lace = segments[segmentIndex++];
                        bodyOffset += lace;
                        if (lace < 255) break;
                    }
                    lost = true;
                }
                else packetStartsOnPage = false;
            }
            else if (assembling)
            {
                assembling = false;
                packetLength = 0;
                lost = true;
            }
            pageLoaded = true;
            return true;
        }
        return false;
    }
}

/// <summary>
/// One link of a chained Ogg stream (RFC 3533 section 4: logical bitstreams one after another): the serial number of its stream, where its
/// pages start and end, and its last granule position.
/// </summary>
/// <param name="Serial">The serial number of the link's stream.</param>
/// <param name="Start">The byte offset of its first (beginning-of-stream) page.</param>
/// <param name="End">The byte offset just past its last page.</param>
/// <param name="LastGranule">The granule position of its last page that has one.</param>
public readonly record struct OggLink(uint Serial, long Start, long End, long LastGranule);

/// <summary>Locating pages by granule position in a seekable Ogg stream.</summary>
public static class OggSeeker
{
    /// <summary>
    /// Finds the links of a chained stream from the beginning-of-stream page at <paramref name="start"/>, bisecting each link for its last
    /// page so that only a few pages per link are read. Serial numbers are taken to be unique within the file, as RFC 3533 requires; streams
    /// multiplexed into a link are skipped. The reader is left at an undefined position.
    /// </summary>
    /// <param name="pages">The pages of a seekable stream.</param>
    /// <param name="start">The offset of the first link's first page.</param>
    /// <param name="end">The end of the data.</param>
    /// <param name="maxLinks">The most links to find; the search stops there.</param>
    /// <returns>The links in file order, each with a granule position; empty when there is no beginning-of-stream page at <paramref name="start"/>.</returns>
    public static List<OggLink> FindLinks(OggPageReader pages, long start, long end, int maxLinks)
    {
        ArgumentNullException.ThrowIfNull(pages);
        List<OggLink> links = [];
        long offset = start;
        while (offset < end && links.Count < maxLinks)
        {
            if (!pages.Seek(offset) || !pages.ReadPage() || !pages.Header.IsFirst) break;
            uint serial = pages.Header.Serial;
            long linkStart = pages.Header.Offset;
            if (!FindLastPageAtOrBefore(pages, serial, linkStart, end, long.MaxValue, out long lastOffset, out long lastGranule)) break;
            if (!pages.Seek(lastOffset) || !pages.ReadPage()) break;
            long linkEnd = pages.Header.Offset + pages.Header.PageLength;
            long next = -1;
            // The next link starts at the first beginning-of-stream page of another stream after this one's last page.
            while (pages.ReadPage())
            {
                OggPageHeader header = pages.Header;
                if (header.IsFirst && header.Serial != serial)
                {
                    next = header.Offset;
                    break;
                }
                if (header.Serial == serial) linkEnd = header.Offset + header.PageLength;
                if (header.Offset > linkEnd + 4L * OggPageReader.MaximumPageLength) break;
            }
            links.Add(new OggLink(serial, linkStart, linkEnd, lastGranule));
            if (next < 0) break;
            offset = next;
        }
        return links;
    }

    /// <summary>
    /// Finds the last page of logical stream <paramref name="serial"/> within [<paramref name="start"/>, <paramref name="end"/>) whose granule position is
    /// at most <paramref name="target"/> (pages without a granule position are ignored). The reader is left at an undefined position.
    /// </summary>
    public static bool FindLastPageAtOrBefore(OggPageReader pages, uint serial, long start, long end, long target, out long offset, out long granule)
    {
        offset = -1;
        granule = -1;
        long low = start, high = end;
        for (int round = 0; round < 64 && high - low > 27; round++)
        {
            long middle = low + (high - low) / 2;
            if (!ProbeAtOrAfter(pages, serial, middle, high, out long foundOffset, out long foundGranule))
            {
                high = middle;
                continue;
            }
            if (foundGranule <= target)
            {
                offset = foundOffset;
                granule = foundGranule;
                low = foundOffset + 1;
            }
            else high = middle;
        }
        return offset >= 0;
    }

    /// <summary>Finds the last page of the stream that has a granule position, scanning the final part of the data. <paramref name="foreignAfter"/> tells whether pages of other streams follow it (a chained link).</summary>
    public static bool FindLastPage(OggPageReader pages, uint serial, long start, long end, out OggPageHeader last, out bool foreignAfter)
    {
        last = default;
        foreignAfter = false;
        long from = Math.Max(start, end - 2 * OggPageReader.MaximumPageLength);
        if (!pages.Seek(from)) return false;
        bool found = false;
        while (pages.ReadPage())
        {
            OggPageHeader header = pages.Header;
            if (header.Serial == serial)
            {
                foreignAfter = false;
                if (header.Granule >= 0)
                {
                    last = header;
                    found = true;
                }
            }
            else if (header.IsFirst) foreignAfter = true;
        }
        return found;
    }

    private static bool ProbeAtOrAfter(OggPageReader pages, uint serial, long from, long limit, out long offset, out long granule)
    {
        offset = granule = -1;
        if (!pages.Seek(from)) return false;
        while (pages.ReadPage())
        {
            OggPageHeader header = pages.Header;
            if (header.Offset >= limit && header.Offset > from + 4 * OggPageReader.MaximumPageLength) return false;
            if (header.Serial != serial || header.Granule < 0) continue;
            offset = header.Offset;
            granule = header.Granule;
            return true;
        }
        return false;
    }
}
