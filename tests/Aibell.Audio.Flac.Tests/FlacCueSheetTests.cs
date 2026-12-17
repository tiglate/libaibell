using System.Buffers.Binary;
using System.Text;

namespace Aibell.Audio.Flac.Tests;

public class FlacCueSheetTests
{
    private sealed record Track(long Offset, int Number, string? Isrc = null, bool Data = false, bool PreEmphasis = false, (long Offset, int Number)[]? Indexes = null);

    /// <summary>Builds a CUESHEET block body as RFC 9639 section 8.7 lays it out, preceded by its type (5) as the test encoder expects.</summary>
    private static byte[] CueSheetBlock(string? catalog, long leadIn, bool compactDisc, params Track[] tracks)
    {
        List<byte> block = [5];
        byte[] header = new byte[396];
        if (catalog is not null) Encoding.ASCII.GetBytes(catalog).CopyTo(header, 0);
        BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(128), (ulong)leadIn);
        if (compactDisc) header[136] = 0x80;
        header[395] = (byte)tracks.Length;
        block.AddRange(header);
        foreach (Track track in tracks)
        {
            byte[] entry = new byte[36];
            BinaryPrimitives.WriteUInt64BigEndian(entry, (ulong)track.Offset);
            entry[8] = (byte)track.Number;
            if (track.Isrc is not null) Encoding.ASCII.GetBytes(track.Isrc).CopyTo(entry, 9);
            entry[21] = (byte)((track.Data ? 0x80 : 0) | (track.PreEmphasis ? 0x40 : 0));
            (long Offset, int Number)[] indexes = track.Indexes ?? [];
            entry[35] = (byte)indexes.Length;
            block.AddRange(entry);
            foreach ((long offset, int number) in indexes)
            {
                byte[] index = new byte[12];
                BinaryPrimitives.WriteUInt64BigEndian(index, (ulong)offset);
                index[8] = (byte)number;
                block.AddRange(index);
            }
        }
        return [.. block];
    }

    // A three-track CD: track 1 from the start, track 2 with a 588-sample pre-gap, a data track 3, then the lead-out.
    private static byte[] CompactDiscBlock() => CueSheetBlock("0123456789012", 88_200, true,
        new Track(0, 1, "XXTST2600001", Indexes: [(0, 1)]),
        new Track(2352, 2, "XXTST2600002", PreEmphasis: true, Indexes: [(0, 0), (588, 1)]),
        new Track(4116, 3, Data: true, Indexes: [(0, 1)]),
        new Track(5880, 170));

    private static byte[] Encode(params byte[][] metadata) =>
        FlacTestEncoder.Encode(OggFlacTests.Signal(5880), new FlacEncodeOptions { ExtraMetadata = metadata });

    private static void AssertCompactDisc(FlacCueSheet? sheet)
    {
        Assert.That(sheet, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(sheet!.MediaCatalogNumber, Is.EqualTo("0123456789012"));
            Assert.That(sheet.LeadInSamples, Is.EqualTo(88_200));
            Assert.That(sheet.IsCompactDisc, Is.True);
            Assert.That(sheet.Tracks, Has.Count.EqualTo(4));
            Assert.That(sheet.Tracks.Select(t => t.Number), Is.EqualTo(new[] { 1, 2, 3, 170 }));
            Assert.That(sheet.Tracks.Select(t => t.Offset), Is.EqualTo(new long[] { 0, 2352, 4116, 5880 }));
            Assert.That(sheet.Tracks.Select(t => t.Isrc), Is.EqualTo(new[] { "XXTST2600001", "XXTST2600002", null, null }));
            Assert.That(sheet.Tracks.Select(t => t.IsAudio), Is.EqualTo(new[] { true, true, false, true }));
            Assert.That(sheet.Tracks.Select(t => t.PreEmphasis), Is.EqualTo(new[] { false, true, false, false }));
            Assert.That(sheet.Tracks[1].Indexes, Is.EqualTo(new[] { new FlacCueSheetIndex(0, 0), new FlacCueSheetIndex(588, 1) }));
            Assert.That(sheet.LeadOut!.Number, Is.EqualTo(170));
            Assert.That(sheet.LeadOut!.Indexes, Is.Empty);
        });
    }

    [Test]
    public void CueSheet_IsReadFromNativeFlac()
    {
        using FlacDecoder decoder = FlacDecoder.Open(new MemoryStream(Encode(CompactDiscBlock())));
        AssertCompactDisc(decoder.CueSheet);
    }

    [Test]
    public void CueSheet_IsReadFromOggFlac()
    {
        using OggFlacDecoder decoder = OggFlacDecoder.Open(new MemoryStream(OggFlacTests.Wrap(Encode(CompactDiscBlock()))));
        AssertCompactDisc(decoder.CueSheet);
        Assert.That(OggFlacTests.DecodeAll(decoder), Is.EqualTo(OggFlacTests.Expected(OggFlacTests.Signal(5880))));
    }

    [Test]
    public void ANonCompactDiscSheet_HasNoCatalogNumber_AndLeadOut255()
    {
        byte[] block = CueSheetBlock(null, 0, false, new Track(0, 1, Indexes: [(0, 1)]), new Track(1000, 2, Indexes: [(0, 1), (300, 2)]), new Track(5880, 255));
        using FlacDecoder decoder = FlacDecoder.Open(new MemoryStream(Encode(block)));
        FlacCueSheet? sheet = decoder.CueSheet;
        Assert.That(sheet, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(sheet!.MediaCatalogNumber, Is.Null);
            Assert.That(sheet.IsCompactDisc, Is.False);
            Assert.That(sheet.LeadInSamples, Is.Zero);
            Assert.That(sheet.LeadOut, Is.EqualTo(sheet.Tracks[^1]));
            Assert.That(sheet.LeadOut!.Number, Is.EqualTo(255));
            Assert.That(sheet.Tracks[1].Indexes.Select(i => (i.Offset, i.Number)), Is.EqualTo(new[] { (0L, 1), (300L, 2) }));
        });
    }

    [Test]
    public void AFileWithoutACueSheet_HasNone()
    {
        using FlacDecoder decoder = FlacDecoder.Open(new MemoryStream(Encode()));
        Assert.That(decoder.CueSheet, Is.Null);
        using OggFlacDecoder ogg = OggFlacDecoder.Open(new MemoryStream(OggFlacTests.Wrap(Encode())));
        Assert.That(ogg.CueSheet, Is.Null);
    }

    [Test]
    public void OnlyTheFirstCueSheet_IsKept()
    {
        byte[] second = CueSheetBlock("9999999999999", 0, true, new Track(5880, 170));
        using FlacDecoder decoder = FlacDecoder.Open(new MemoryStream(Encode(CompactDiscBlock(), second)));
        AssertCompactDisc(decoder.CueSheet);
    }

    [TestCase(10)]
    [TestCase(396)]
    [TestCase(396 + 36 + 6)]
    public void ATruncatedCueSheet_IsLeftOut_AndTheAudioStillPlays(int length)
    {
        byte[] block = CompactDiscBlock()[..(1 + length)];
        int[][] data = OggFlacTests.Signal(5880);
        byte[] file = FlacTestEncoder.Encode(data, new FlacEncodeOptions { ExtraMetadata = [block] });
        using FlacDecoder decoder = FlacDecoder.Open(new MemoryStream(file));
        Assert.That(decoder.CueSheet, Is.Null);
        Assert.That(FlacFixtureTests.DecodeAll(decoder), Is.EqualTo(OggFlacTests.Expected(data)));
        using OggFlacDecoder ogg = OggFlacDecoder.Open(new MemoryStream(OggFlacTests.Wrap(file)));
        Assert.That(ogg.CueSheet, Is.Null);
    }

    [Test]
    public void ASheetWithoutTracks_IsLeftOut()
    {
        using FlacDecoder decoder = FlacDecoder.Open(new MemoryStream(Encode(CueSheetBlock("0123456789012", 0, true))));
        Assert.That(decoder.CueSheet, Is.Null);
    }

    [Test]
    public void TrackAndIndexCounts_AreCheckedAgainstTheBlockLength()
    {
        // The header claims 255 tracks but only one follows.
        byte[] block = CueSheetBlock(null, 0, false, new Track(0, 255));
        block[1 + 395] = 255;
        using (FlacDecoder decoder = FlacDecoder.Open(new MemoryStream(Encode(block))))
        {
            Assert.That(decoder.CueSheet, Is.Null);
        }
        // A track claims 200 index points but has one.
        byte[] indexes = CueSheetBlock(null, 0, false, new Track(0, 1, Indexes: [(0, 1)]), new Track(5880, 255));
        indexes[1 + 396 + 35] = 200;
        using FlacDecoder second = FlacDecoder.Open(new MemoryStream(Encode(indexes)));
        Assert.That(second.CueSheet, Is.Null);
    }
}
