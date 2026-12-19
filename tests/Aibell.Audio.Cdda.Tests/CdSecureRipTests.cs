namespace Aibell.Audio.Cdda.Tests;

public class CdSecureRipTests
{
    private const int Frames = CddaDecoder.FramesPerSector;

    // What a perfect copy of frames [first, first + count) holds; frames outside the disc of `sectors` sectors are silence.
    private static byte[] Expected(long first, long count, int sectors)
    {
        byte[] bytes = new byte[count * 4];
        for (long i = 0; i < count; i++)
        {
            long frame = first + i;
            if (frame < 0 || frame >= (long)sectors * Frames) continue;
            BitConverter.TryWriteBytes(bytes.AsSpan((int)i * 4, 2), FakeDisc.Left(frame));
            BitConverter.TryWriteBytes(bytes.AsSpan((int)i * 4 + 2, 2), (short)-FakeDisc.Left(frame));
        }
        return bytes;
    }

    private static (CdRipReport Report, byte[] Audio) Rip(FakeDisc disc, int start, int end, int leadOut, CdRipOptions? options = null)
    {
        MemoryStream output = new();
        CdRipReport report = CdSecureRip.Rip(disc, start, end, leadOut, output, options ?? new CdRipOptions { CacheDefeatSectors = 8, WindowSectors = 20 });
        return (report, output.ToArray());
    }

    [Test]
    public void ACleanDisc_IsCopiedExactly_AndReadTwice()
    {
        FakeDisc disc = new(200);
        (CdRipReport report, byte[] audio) = Rip(disc, 10, 70, 200);
        Assert.That(audio, Is.EqualTo(Expected(10L * Frames, 60L * Frames, 200)));
        Assert.That((report.IsSecure, report.Frames, report.Rereads, report.EdgeFrames), Is.EqualTo((true, 60L * Frames, 0, 0)));
        Assert.That(report.Crc32, Is.EqualTo(Crc(audio)));
        // Each track sector was requested twice; the cache-defeat reads go to the far end of the disc.
        int trackReads = disc.Requests.Where(r => r.Lba >= 10 && r.Lba < 70).Sum(r => r.Count);
        Assert.That(trackReads, Is.EqualTo(120));
        Assert.That(disc.Requests.Where(r => r.Lba < 10 || r.Lba >= 70).All(r => r.Lba >= 192), Is.True);
    }

    [Test]
    public void CacheDefeatReads_ComeBetweenTheTwoPassesOfAWindow()
    {
        FakeDisc disc = new(200);
        Rip(disc, 150, 170, 200, new CdRipOptions { CacheDefeatSectors = 16, WindowSectors = 20 });
        // First pass of the window (near the disc's end), then reads at the disc's start, then the second pass.
        List<int> order = [.. disc.Requests.Select(r => r.Lba)];
        int firstPassEnd = order.IndexOf(166);
        Assert.That(order.Skip(firstPassEnd + 1).First(), Is.EqualTo(0));
        Assert.That(order.Skip(firstPassEnd + 1).SkipWhile(lba => lba < 16).First(), Is.EqualTo(150));
    }

    [Test]
    public void SectorsThatReadDifferently_AreReadUntilTwoCopiesAgree()
    {
        FakeDisc disc = new(200);
        disc.CorruptReadsLeft[33] = 3;
        disc.CorruptReadsLeft[50] = 1;
        disc.FailuresLeft[60] = 4;
        (CdRipReport report, byte[] audio) = Rip(disc, 10, 70, 200);
        Assert.That(audio, Is.EqualTo(Expected(10L * Frames, 60L * Frames, 200)));
        Assert.That(report.IsSecure, Is.True);
        // 33: two bad passes, a bad reread, two good rereads. 50: one bad pass, one reread to match the good one. 60: the first chunk read and
        // the single read fail in both passes, then two good rereads.
        Assert.That(report.Rereads, Is.EqualTo(3 + 1 + 2));
    }

    [Test]
    public void ManySectorsInDoubt_AreReadAgainInRounds_WithOneCacheDefeatPerRound()
    {
        // 200 sectors read wrong (differently) in both passes: every round empties the cache once and reads all of them again.
        FakeDisc disc = new(3000);
        for (int lba = 300; lba < 500; lba++) disc.CorruptReadsLeft[lba] = 2;
        CdRipOptions options = new() { CacheDefeatSectors = 64, WindowSectors = 1024 };
        using MemoryStream output = new();
        CdRipReport report = CdSecureRip.Rip(disc, 0, 1024, 3000, output, options);
        Assert.That(output.ToArray(), Is.EqualTo(Expected(0, 1024L * Frames, 3000)));
        Assert.That(report.IsSecure, Is.True);
        // Each sector: two wrong passes, then two right re-reads (one per round).
        Assert.That(report.Rereads, Is.EqualTo(200 * 2));
        // Cache defeats: before the second pass and before each of the two rounds, 64 sectors in 4 reads each.
        Assert.That(disc.Requests.Count(r => r.Lba >= 3000 - 64), Is.EqualTo(3 * 4));
    }

    [Test]
    public void ASectorWithNoReadsLeft_IsNotReadAgain()
    {
        FakeDisc disc = new(200);
        disc.BadSectors.Add(20);
        (CdRipReport report, _) = Rip(disc, 10, 30, 200, new CdRipOptions { MinimumMatches = 1, MaximumReads = 1, CacheDefeatSectors = 0 });
        Assert.That((report.Rereads, report.SuspectSectors.Single(), report.UnreadableSectors.Single()), Is.EqualTo((0, 20, 20)));
    }

    [Test]
    public void SectorsWhoseCopiesNeverAgree_AreReportedAsSuspect()
    {
        FakeDisc disc = new(200);
        disc.AlwaysCorrupt[40] = 0;
        disc.BadSectors.Add(41);
        (CdRipReport report, byte[] audio) = Rip(disc, 10, 70, 200, new CdRipOptions { MaximumReads = 5, CacheDefeatSectors = 0, WindowSectors = 20 });
        Assert.That(report.IsSecure, Is.False);
        Assert.That(report.SuspectSectors, Is.EqualTo(new[] { 40, 41 }));
        Assert.That(report.UnreadableSectors, Is.EqualTo(new[] { 41 }));
        Assert.That(report.Rereads, Is.EqualTo(3 + 3));
        byte[] expected = Expected(10L * Frames, 60L * Frames, 200);
        // The unreadable sector is silence; every other sector but the corrupt one is exact.
        int at41 = 31 * CddaDecoder.SectorBytes;
        Assert.That(audio.AsSpan(at41, CddaDecoder.SectorBytes).ToArray(), Is.All.Zero);
        expected.AsSpan(at41, CddaDecoder.SectorBytes).Clear();
        int at40 = 30 * CddaDecoder.SectorBytes;
        Assert.That(audio.AsSpan(0, at40).SequenceEqual(expected.AsSpan(0, at40)) && audio.AsSpan(at41).SequenceEqual(expected.AsSpan(at41)), Is.True);
    }

    [Test]
    public void OneMatch_TakesTheFirstCopy_WithoutASecondPass()
    {
        FakeDisc disc = new(200);
        (CdRipReport report, byte[] audio) = Rip(disc, 10, 70, 200, new CdRipOptions { MinimumMatches = 1, CacheDefeatSectors = 8, WindowSectors = 20 });
        Assert.That(audio, Is.EqualTo(Expected(10L * Frames, 60L * Frames, 200)));
        Assert.That(disc.Requests.Sum(r => r.Count), Is.EqualTo(60));
        Assert.That(report.IsSecure, Is.True);
    }

    [Test]
    public void ErrorPointers_ACleanDisc_IsReadOnce()
    {
        FakeDisc disc = new(200);
        (CdRipReport report, byte[] audio) = Rip(disc, 10, 70, 200, new CdRipOptions { UseErrorPointers = true, CacheDefeatSectors = 8, WindowSectors = 20 });
        Assert.That(audio, Is.EqualTo(Expected(10L * Frames, 60L * Frames, 200)));
        Assert.That((report.IsSecure, report.Rereads), Is.EqualTo((true, 0)));
        // No second pass and no cache-defeat reads.
        Assert.That(disc.Requests.Sum(r => r.Count), Is.EqualTo(60));
    }

    [Test]
    public void ErrorPointers_FlaggedSectors_AreReadUntilAReadIsClean()
    {
        FakeDisc disc = new(200);
        disc.FlaggedReadsLeft[20] = 3;
        disc.FlaggedReadsLeft[21] = 1;
        disc.FailuresLeft[45] = 2;
        (CdRipReport report, byte[] audio) = Rip(disc, 10, 70, 200, new CdRipOptions { UseErrorPointers = true, CacheDefeatSectors = 8, WindowSectors = 20 });
        Assert.That(audio, Is.EqualTo(Expected(10L * Frames, 60L * Frames, 200)));
        Assert.That(report.IsSecure, Is.True);
        // 20: three flagged reads, then a clean one. 21: one flagged read, then a clean one. 45: the chunk and the single read fail, then a
        // clean reread.
        Assert.That(report.Rereads, Is.EqualTo(3 + 1 + 1));
    }

    [Test]
    public void ErrorPointers_SectorsNeverReadClean_AreSuspect_AndKeepTheCommonestCopy()
    {
        FakeDisc disc = new(200);
        disc.AlwaysFlagged.Add(30);
        disc.BadSectors.Add(31);
        (CdRipReport report, byte[] audio) = Rip(disc, 10, 70, 200, new CdRipOptions { UseErrorPointers = true, MaximumReads = 4, CacheDefeatSectors = 0, WindowSectors = 20 });
        Assert.That(report.SuspectSectors, Is.EqualTo(new[] { 30, 31 }));
        Assert.That(report.UnreadableSectors, Is.EqualTo(new[] { 31 }));
        Assert.That(report.Rereads, Is.EqualTo(3 + 3));
        byte[] expected = Expected(10L * Frames, 60L * Frames, 200);
        int at30 = 20 * CddaDecoder.SectorBytes, at32 = 22 * CddaDecoder.SectorBytes;
        Assert.That(audio.AsSpan(at30 + CddaDecoder.SectorBytes, CddaDecoder.SectorBytes).ToArray(), Is.All.Zero);
        Assert.That(audio.AsSpan(0, at30).SequenceEqual(expected.AsSpan(0, at30)) && audio.AsSpan(at32).SequenceEqual(expected.AsSpan(at32)), Is.True);
        // The flagged sector is wrong only in the flagged sample.
        Assert.That(audio.AsSpan(at30, 200).SequenceEqual(expected.AsSpan(at30, 200)), Is.True);
    }

    [Test]
    public void ErrorPointers_WithOneReadAllowed_AFlaggedSectorIsSuspectAtOnce()
    {
        FakeDisc disc = new(200);
        disc.FlaggedReadsLeft[25] = 1;
        (CdRipReport report, _) = Rip(disc, 10, 70, 200, new CdRipOptions { UseErrorPointers = true, MinimumMatches = 1, MaximumReads = 1, CacheDefeatSectors = 8, WindowSectors = 20 });
        Assert.That((report.SuspectSectors.Single(), report.UnreadableSectors.Count, report.Rereads), Is.EqualTo((25, 0, 0)));
    }

    [Test]
    public void ErrorPointers_FromAReaderWithout_AreRefused()
    {
        FakeDisc disc = new(200) { ErrorPointers = false };
        Assert.Throws<NotSupportedException>(() => Rip(disc, 10, 70, 200, new CdRipOptions { UseErrorPointers = true }));
    }

    [TestCase(6)]
    [TestCase(-30)]
    [TestCase(667)]
    [TestCase(-1200)]
    public void TheReadOffset_ShiftsTheCopy(int offset)
    {
        (CdRipReport report, byte[] audio) = Rip(new FakeDisc(200), 10, 70, 200, new CdRipOptions { ReadOffset = offset, CacheDefeatSectors = 4, WindowSectors = 7 });
        Assert.That(audio, Is.EqualTo(Expected(10L * Frames + offset, 60L * Frames, 200)));
        Assert.That((report.EdgeFrames, report.IsSecure), Is.EqualTo((0, true)));
    }

    [TestCase(0, 20, -100, 100)]
    [TestCase(180, 200, 250, 250)]
    public void FramesTheOffsetMovesOffTheDisc_AreSilence(int start, int end, int offset, int edge)
    {
        (CdRipReport report, byte[] audio) = Rip(new FakeDisc(200), start, end, 200, new CdRipOptions { ReadOffset = offset, CacheDefeatSectors = 4, WindowSectors = 7 });
        Assert.That(audio, Is.EqualTo(Expected((long)start * Frames + offset, (long)(end - start) * Frames, 200)));
        Assert.That(report.EdgeFrames, Is.EqualTo(edge));
        Assert.That(report.IsSecure, Is.True);
    }

    [Test]
    public void TrackOverload_UsesTheLeadOut_AndRefusesDataTracks()
    {
        FakeDisc disc = new(200);
        CdTableOfContents toc = new([new CdTrack(1, 0, 150, true, false), new CdTrack(2, 150, 200, false, false)], 200);
        MemoryStream output = new();
        CdRipReport report = CdSecureRip.Rip(disc, toc, toc.Tracks[0], output, new CdRipOptions { ReadOffset = 10, CacheDefeatSectors = 0 });
        Assert.That(output.ToArray(), Is.EqualTo(Expected(10, 150L * Frames, 200)));
        Assert.That(report.IsSecure, Is.True);
        Assert.Throws<ArgumentException>(() => CdSecureRip.Rip(disc, toc, toc.Tracks[1], new MemoryStream()));
    }

    [Test]
    public void BadArguments_AreRefused()
    {
        FakeDisc disc = new(200);
        Assert.Throws<ArgumentException>(() => CdSecureRip.Rip(disc, 0, 10, 200, new MemoryStream(), new CdRipOptions { ReadOffset = 2941 }));
        Assert.Throws<ArgumentException>(() => CdSecureRip.Rip(disc, 0, 10, 200, new MemoryStream(), new CdRipOptions { MinimumMatches = 0 }));
        Assert.Throws<ArgumentException>(() => CdSecureRip.Rip(disc, 0, 10, 200, new MemoryStream(), new CdRipOptions { MinimumMatches = 3, MaximumReads = 2 }));
        Assert.Throws<ArgumentException>(() => CdSecureRip.Rip(disc, 0, 10, 200, new MemoryStream(), new CdRipOptions { CacheDefeatSectors = -1 }));
        Assert.Throws<ArgumentException>(() => CdSecureRip.Rip(disc, 0, 10, 200, new MemoryStream(), new CdRipOptions { WindowSectors = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => CdSecureRip.Rip(disc, 0, 201, 200, new MemoryStream()));
        Assert.Throws<ArgumentOutOfRangeException>(() => CdSecureRip.Rip(disc, 5, 5, 200, new MemoryStream()));
        disc.Gone = true;
        Assert.Throws<IOException>(() => CdSecureRip.Rip(disc, 0, 10, 200, new MemoryStream()));
    }

    [Test]
    public void Crc32_MatchesTheStandardCheckValue()
    {
        // The check value of CRC-32/ISO-HDLC for "123456789".
        Assert.That(~CdSecureRip.Crc32(0xFFFFFFFF, "123456789"u8), Is.EqualTo(0xCBF43926u));
    }

    private static uint Crc(byte[] data) => ~CdSecureRip.Crc32(0xFFFFFFFF, data);
}
