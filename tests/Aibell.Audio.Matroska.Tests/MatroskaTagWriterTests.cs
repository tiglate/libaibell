namespace Aibell.Audio.Matroska.Tests;

/// <summary>
/// Tag writing on FFmpeg's layout (tests/fixtures/xiph-containers/tagged_vorbis.mka: SeekHead, Tags before the clusters, CRC-32 elements) and on layouts made by
/// <see cref="MatroskaBuilder"/>: Tags before the clusters with or without room, and a SeekHead that must follow them when they move.
/// </summary>
public class MatroskaTagWriterTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", name);

    private static float[] Decode(byte[] file)
    {
        using IAudioDecoder decoder = MatroskaDecoder.Open(new MemoryStream(file));
        List<float> samples = [];
        float[] buffer = new float[4096 * decoder.Channels];
        int frames;
        while ((frames = decoder.Read(buffer, 4096)) > 0) samples.AddRange(buffer.AsSpan(0, frames * decoder.Channels).ToArray());
        return [.. samples];
    }

    private static byte[] Written(byte[] file, MatroskaTagEdit edit)
    {
        MemoryStream stream = new();
        stream.Write(file);
        MatroskaTagWriter.Write(stream, edit);
        return stream.ToArray();
    }

    private static MatroskaTags Tags(byte[] file) => MatroskaTags.Read(new MemoryStream(file));

    private static (List<byte[]> Frames, byte[] Private) VorbisFrames()
    {
        using FileStream stream = File.OpenRead(Fixture("xiph-containers/vorbis_stereo.mka"));
        MatroskaTrack track = MatroskaTrack.Read(stream);
        List<byte[]> frames = [];
        for (int i = 0; i < track.Offsets.Count; i++)
        {
            byte[] frame = new byte[track.Sizes[i]];
            stream.Seek(track.Offsets[i], SeekOrigin.Begin);
            stream.ReadExactly(frame);
            frames.Add(frame);
        }
        return (frames, track.Private);
    }

    private static MatroskaBuilder Built(bool tagsFirst = false, int voidAfterTags = 0, bool seekHead = false, bool seekHeadOmitsTags = false, int voidAfterSeekHead = 0)
    {
        (List<byte[]> frames, byte[] codecPrivate) = VorbisFrames();
        return new MatroskaBuilder
        {
            CodecId = "A_VORBIS",
            CodecPrivate = codecPrivate,
            Frames = frames,
            DocType = "matroska",
            Tags = [(0, 0, [("TITLE", "Old Title"), ("ARTIST", "Old Artist"), ("ENCODER", "Lavf")]), (50, 0, [("TITLE", "Old Album")])],
            TagsFirst = tagsFirst,
            VoidAfterTags = voidAfterTags,
            WithSeekHead = seekHead,
            SeekHeadOmitsTags = seekHeadOmitsTags,
            VoidAfterSeekHead = voidAfterSeekHead
        };
    }

    [Test]
    public void FfmpegFile_ChangedFieldsReadBackAndTheRestIsKept()
    {
        byte[] original = File.ReadAllBytes(Fixture("xiph-containers/tagged_vorbis.mka"));
        byte[] written = Written(original, new MatroskaTagEdit(Title: "Nova Faixa ção", Artist: "Someone Else", TrackNumber: 4, DiscNumber: 1, Year: 1999));
        MatroskaTags before = Tags(original), after = Tags(written);
        Assert.That(after.Title, Is.EqualTo("Nova Faixa ção"));
        Assert.That(after.Artist, Is.EqualTo("Someone Else"));
        Assert.That(after.TrackNumber, Is.EqualTo(4));
        Assert.That(after.DiscNumber, Is.EqualTo(1));
        Assert.That(after.Year, Is.EqualTo(1999));
        Assert.That(after with { Title = null, Artist = null, TrackNumber = 0, DiscNumber = 0, Year = 0 },
            Is.EqualTo(before with { Title = null, Artist = null, TrackNumber = 0, DiscNumber = 0, Year = 0 }));
        Assert.That(Decode(written), Is.EqualTo(Decode(original)));
        // FFmpeg puts the Tags before the clusters with no room to grow: they move to the end, and the clusters and cues stay where they were.
        int clusters = original.AsSpan().IndexOf(new byte[] { 0x1F, 0x43, 0xB6, 0x75 });
        Assert.That(written.AsSpan(clusters, original.Length - clusters).SequenceEqual(original.AsSpan(clusters)), Is.True);
        Assert.That(written.AsSpan(original.Length, 4).ToArray(), Is.EqualTo(new byte[] { 0x12, 0x54, 0xC3, 0x67 }));
        // The SeekHead lost its CRC-32 (it changed) and the old Tags are a Void now.
        Assert.That(EbmlReader.Children(written.AsSpan(57, written[56] & 0x7F)).Select(c => c.Id), Does.Not.Contain(0xBFL).And.Contain(0x4DBBL));
        // The totals "3/9" and "2/2" are kept.
        string text = System.Text.Encoding.UTF8.GetString(written);
        Assert.That(text, Does.Contain("4/9").And.Contain("1/2"));
    }

    [Test]
    public void EmptyValues_RemoveTheFields()
    {
        byte[] original = File.ReadAllBytes(Fixture("xiph-containers/tagged_vorbis.mka"));
        MatroskaTags after = Tags(Written(original, new MatroskaTagEdit(Artist: "", Genre: "", Composer: "", TrackNumber: 0, Year: 0)));
        Assert.That(after.Artist, Is.Null);
        Assert.That(after.Genre, Is.Null);
        Assert.That(after.Composer, Is.Null);
        Assert.That(after.TrackNumber, Is.Zero);
        Assert.That(after.Year, Is.Zero);
        Assert.That(after.Album, Is.EqualTo("Tagged Album"));
    }

    [Test]
    public void AFileWithoutTags_GetsThem()
    {
        byte[] original = new MatroskaBuilder { CodecId = "A_VORBIS", CodecPrivate = VorbisFrames().Private, Frames = VorbisFrames().Frames, DocType = "matroska" }.Build();
        byte[] written = Written(original, new MatroskaTagEdit(Title: "Fresh", Album: "Album", AlbumArtist: "Band", Comment: "Hi"));
        MatroskaTags after = Tags(written);
        Assert.That((after.Title, after.Album, after.AlbumArtist, after.Comment), Is.EqualTo(("Fresh", "Album", "Band", "Hi")));
        Assert.That(Decode(written), Is.EqualTo(Decode(original)));
    }

    [Test]
    public void TagsBeforeTheClusters_AreRewrittenInTheirRoom()
    {
        byte[] original = Built(tagsFirst: true, voidAfterTags: 200).Build();
        byte[] written = Written(original, new MatroskaTagEdit(Title: "A somewhat longer title than before", Genre: "Jazz"));
        Assert.That(written, Has.Length.EqualTo(original.Length));
        MatroskaTags after = Tags(written);
        Assert.That((after.Title, after.Artist, after.Genre, after.Album), Is.EqualTo(("A somewhat longer title than before", "Old Artist", "Jazz", "Old Album")));
        Assert.That(Decode(written), Is.EqualTo(Decode(original)));
    }

    [Test]
    public void TagsWithoutRoom_MoveToTheEndAndTheSeekHeadFollows()
    {
        byte[] original = Built(tagsFirst: true, seekHead: true).Build();
        byte[] written = Written(original, new MatroskaTagEdit(Title: new string('x', 300)));
        Assert.That(written.Length, Is.GreaterThan(original.Length));
        Assert.That(Tags(written).Title, Is.EqualTo(new string('x', 300)));
        Assert.That(Tags(written).Artist, Is.EqualTo("Old Artist"));
        Assert.That(Decode(written), Is.EqualTo(Decode(original)));
        // The SeekHead (at the segment's start) now points at the appended Tags.
        int segmentData = written.AsSpan().IndexOf(new byte[] { 0x18, 0x53, 0x80, 0x67 }) + 4 + 8;
        int seekPosition = written.AsSpan().IndexOf(new byte[] { 0x53, 0xAC });
        int length = written[seekPosition + 2] & 0x7F;
        long position = 0;
        for (int i = 0; i < length; i++) position = position << 8 | written[seekPosition + 3 + i];
        Assert.That(written.AsSpan((int)(segmentData + position), 4).ToArray(), Is.EqualTo(new byte[] { 0x12, 0x54, 0xC3, 0x67 }));
        Assert.That(segmentData + position, Is.GreaterThan(original.Length - 20));
    }

    [Test]
    public void ASeekHeadWithoutATagsEntry_GetsOneInItsVoid()
    {
        byte[] original = Built(tagsFirst: true, seekHead: true, seekHeadOmitsTags: true, voidAfterSeekHead: 40).Build();
        byte[] written = Written(original, new MatroskaTagEdit(Title: new string('y', 300)));
        Assert.That(Tags(written).Title, Is.EqualTo(new string('y', 300)));
        Assert.That(written.AsSpan(0, 200).IndexOf(new byte[] { 0x53, 0xAB, 0x84, 0x12, 0x54, 0xC3, 0x67 }), Is.GreaterThan(0));
    }

    [Test]
    public void ASeekHeadWithoutRoom_IsRefusedUntouched()
    {
        byte[] original = Built(tagsFirst: true, seekHead: true, seekHeadOmitsTags: true).Build();
        MemoryStream stream = new();
        stream.Write(original);
        Assert.Throws<NotSupportedException>(() => MatroskaTagWriter.Write(stream, new MatroskaTagEdit(Title: new string('z', 300))));
        Assert.That(stream.ToArray(), Is.EqualTo(original));
    }

    private static byte[] LiveBuilt(bool tagsFirst) => Built() is var builder ? new MatroskaBuilder
    {
        CodecId = builder.CodecId,
        CodecPrivate = builder.CodecPrivate,
        Frames = builder.Frames,
        UnknownSizes = true,
        Tags = builder.Tags,
        TagsFirst = tagsFirst,
        DocType = "matroska"
    }.Build() : [];

    [TestCase(false)]
    [TestCase(true)]
    public void LiveFiles_SegmentAndClustersOfUnknownSize_AreTagged(bool tagsFirst)
    {
        // Every Cluster and the Segment have an unknown size; the Tags come after the last Cluster (ending it) or before the first.
        byte[] live = LiveBuilt(tagsFirst);
        Assert.That(MatroskaTagWriter.Restriction(new MemoryStream(live)), Is.Null);
        Assert.That(Tags(live).Title, Is.EqualTo("Old Title"));
        byte[] written = Written(live, new MatroskaTagEdit(Title: "Live " + new string('t', 200), Composer: "Someone"));
        Assert.That(Tags(written).Title, Is.EqualTo("Live " + new string('t', 200)));
        Assert.That(Tags(written).Composer, Is.EqualTo("Someone"));
        Assert.That(Tags(written).Artist, Is.EqualTo("Old Artist"));
        Assert.That(Decode(written), Is.EqualTo(Decode(live)));
        // A second write finds the appended Tags again.
        byte[] again = Written(written, new MatroskaTagEdit(Title: "Short"));
        Assert.That(Tags(again).Title, Is.EqualTo("Short"));
        Assert.That(Decode(again), Is.EqualTo(Decode(live)));
        // Cover art is appended after the Tags; the picture reader walks past the Clusters of unknown size to find it.
        byte[] cover = File.ReadAllBytes(Fixture("artwork/cover.jpg"));
        byte[] pictured = Written(again, new MatroskaTagEdit(Artwork: new MatroskaArtworkEdit(null, cover)));
        Assert.That(MatroskaPictures.Read(new MemoryStream(pictured)).Single().Data, Is.EqualTo(cover));
        Assert.That(Tags(pictured).Title, Is.EqualTo("Short"));
        Assert.That(Decode(pictured), Is.EqualTo(Decode(live)));
    }

    [Test]
    public void FfmpegPipeOutput_IsTagged()
    {
        byte[] live = File.ReadAllBytes(Fixture("xiph-containers/tagged_vorbis_live.mka"));
        Assert.That(MatroskaTagWriter.Restriction(new MemoryStream(live)), Is.Null);
        byte[] written = Written(live, new MatroskaTagEdit(Title: new string('x', 400), Genre: "Live Genre"));
        Assert.That(Tags(written).Title, Is.EqualTo(new string('x', 400)));
        Assert.That(Tags(written).Genre, Is.EqualTo("Live Genre"));
        Assert.That(Tags(written).Album, Is.EqualTo("Tagged Album"));
        Assert.That(Decode(written), Is.EqualTo(Decode(live)));
        Probe(written, "Live Genre");
    }

    [TestCase(10)]
    [TestCase(400)]
    public void DataAfterTheSegment_IsKeptAfterIt(int titleLength)
    {
        byte[] original = File.ReadAllBytes(Fixture("xiph-containers/tagged_vorbis.mka"));
        // An ID3v1 tag, as some tools append to any file.
        byte[] trailing = [.. "TAG"u8, .. Enumerable.Range(0, 125).Select(i => (byte)i)];
        byte[] file = [.. original, .. trailing];
        Assert.That(MatroskaTagWriter.Restriction(new MemoryStream(file)), Is.Null);
        byte[] written = Written(file, new MatroskaTagEdit(Title: new string('y', titleLength)));
        Assert.That(written[^trailing.Length..], Is.EqualTo(trailing));
        Assert.That(Tags(written).Title, Is.EqualTo(new string('y', titleLength)));
        Assert.That(Decode(written), Is.EqualTo(Decode(original)));
        // The Segment ends where the trailing data starts.
        byte[] segment = written[..^trailing.Length];
        Assert.That(MatroskaTagWriter.Restriction(new MemoryStream(segment)), Is.Null);
        Assert.That(Tags(segment).Title, Is.EqualTo(new string('y', titleLength)));
        Probe(written, new string('y', titleLength));
    }

    [TestCase(new byte[] { 0x16, 0x54, 0xAE, 0x6B })] // Tracks
    [TestCase(new byte[] { 0x12, 0x54, 0xC3, 0x67 })] // Tags
    public void OtherTopLevelElementsOfUnknownSize_AreMeasuredAndTagged(byte[] id)
    {
        // A master element given an unknown size ends where the next top-level element starts (RFC 8794 section 6.2), as a Cluster does.
        byte[] live = LiveBuilt(true);
        int at = live.AsSpan().IndexOf(id);
        byte[] unknown = [.. live[..(at + 4)], 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, .. Body(live, at + 4)];
        Assert.That(MatroskaTagWriter.Restriction(new MemoryStream(unknown)), Is.Null);
        byte[] written = Written(unknown, new MatroskaTagEdit(Title: "Measured " + new string('m', 300)));
        Assert.That(Tags(written).Title, Is.EqualTo("Measured " + new string('m', 300)));
        Assert.That(Tags(written).Artist, Is.EqualTo("Old Artist"));
        Assert.That(Decode(written), Is.EqualTo(Decode(live)));
    }

    [Test]
    public void VoidsOfUnknownSize_AndCutOffFiles_AreRefused()
    {
        byte[] live = LiveBuilt(false);
        // A Void of unknown size has no children to measure it by.
        int tracks = live.AsSpan().IndexOf(new byte[] { 0x16, 0x54, 0xAE, 0x6B });
        byte[] voided = [.. live[..tracks], 0xEC, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0, 0, .. live[tracks..]];
        Assert.That(MatroskaTagWriter.Restriction(new MemoryStream(voided)), Is.Not.Null);
        Assert.Throws<NotSupportedException>(() => MatroskaTagWriter.Write(new MemoryStream(voided), new MatroskaTagEdit(Title: "x")));
        byte[] original = File.ReadAllBytes(Fixture("xiph-containers/tagged_vorbis.mka"));
        Assert.That(MatroskaTagWriter.Restriction(new MemoryStream(original[..^20])), Does.Contain("damaged"));
    }

    [Test]
    public void LongDataAfterTheSegment_IsMovedAPieceAtATime()
    {
        // More than the 64 MiB once held in memory, in pieces that do not fill the last one; it moves back towards the end when the Tags grow,
        // and forward when they shrink again.
        byte[] original = File.ReadAllBytes(Fixture("xiph-containers/tagged_vorbis.mka"));
        byte[] trailing = new byte[(65 << 20) + 12345];
        new Random(5).NextBytes(trailing);
        byte[] file = [.. original, .. trailing];
        byte[] longer = Written(file, new MatroskaTagEdit(Title: new string('z', 5000)));
        Assert.That(longer.AsSpan(longer.Length - trailing.Length).SequenceEqual(trailing), Is.True);
        Assert.That(Tags(longer).Title, Is.EqualTo(new string('z', 5000)));
        byte[] shorter = Written(longer, new MatroskaTagEdit(Title: "z"));
        Assert.That(shorter.AsSpan(shorter.Length - trailing.Length).SequenceEqual(trailing), Is.True);
        Assert.That(Tags(shorter).Title, Is.EqualTo("z"));
        Assert.That(Decode(shorter), Is.EqualTo(Decode(original)));
    }

    // The bytes after the size of the element whose size starts at `sizeAt`.
    private static byte[] Body(byte[] file, int sizeAt)
    {
        int length = System.Numerics.BitOperations.LeadingZeroCount((uint)file[sizeAt]) - 23;
        return file[(sizeAt + length)..];
    }

    // FFmpeg, when present, must read the written file's tags too.
    private static void Probe(byte[] file, string expected)
    {
        string path = Path.Combine(Path.GetTempPath(), $"aibell-{Guid.NewGuid():N}.mka");
        File.WriteAllBytes(path, file);
        try
        {
            System.Diagnostics.ProcessStartInfo start = new("ffprobe", ["-v", "error", "-show_entries", "format_tags", "-of", "default=nw=1", path])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            System.Diagnostics.Process process;
            try
            {
                process = System.Diagnostics.Process.Start(start)!;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return; // no FFmpeg
            }
            using (process)
            {
                string output = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                Assert.That(output, Does.Contain(expected));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }
}
