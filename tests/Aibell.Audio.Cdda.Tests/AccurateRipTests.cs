using System.Globalization;
using System.Buffers.Binary;

namespace Aibell.Audio.Cdda.Tests;

/// <summary>
/// AccurateRip checksums, disc keys, database records and verification, on synthetic audio built from formulas, so that every expected value
/// can be recomputed.
/// </summary>
[TestFixture]
public sealed class AccurateRipTests
{
    // ---- Checksums ----

    private static byte[] Words(long frames, Func<long, uint> word)
    {
        byte[] pcm = new byte[frames * 4];
        for (long p = 1; p <= frames; p++) BinaryPrimitives.WriteUInt32LittleEndian(pcm.AsSpan((int)(p - 1) * 4), word(p));
        return pcm;
    }

    [TestCase(5879, "00000000", Description = "no frame is left between the two edges")]
    [TestCase(5880, "00000b7c", Description = "only position 2940 is left")]
    [TestCase(5881, "000016f9", Description = "positions 2940 and 2941")]
    public void SingleTrackDisc_LeavesOutBothEdges(long frames, string expected)
    {
        AccurateRipTrackChecksums sums = AccurateRipChecksum.Compute(Words(frames, _ => 1), firstTrack: true, lastTrack: true);
        Assert.That((sums.V1.ToString("x8", CultureInfo.InvariantCulture), sums.V2.ToString("x8", CultureInfo.InvariantCulture)), Is.EqualTo((expected, expected)));
        Assert.That(sums.HasOffsetChecksum, Is.False);
    }

    [Test]
    public void FirstTrack_StartsAtPosition2940_AndLastTrack_EndsAt2940BeforeTheEnd()
    {
        // Unequal impulses on each side of the boundary, so that including the wrong one gives a different sum.
        AccurateRipTrackChecksums first = AccurateRipChecksum.Compute(Words(6000, p => p == 2939 ? 1u : p == 2940 ? 2u : 0), true, false);
        AccurateRipTrackChecksums last = AccurateRipChecksum.Compute(Words(6000, p => p == 3060 ? 1u : p == 3061 ? 2u : 0), false, true);
        Assert.That(first.V1, Is.EqualTo(0x16f8u));
        Assert.That(last.V1, Is.EqualTo(0xbf4u));
    }

    [TestCase(264600, "269009ec", "00000000", 0)]
    [TestCase(264601, "26941385", "00000001", 1)]
    [TestCase(265187, "2fd4ab96", "0002a222", 587)]
    [TestCase(265188, "2fd8b77a", "0002a46e", 588)]
    [TestCase(265189, "2fdcc35f", "0002a46e", 588)]
    public void OffsetChecksum_IsTheSectorSixSecondsIn_ShortenedAtTheEndOfAShortTrack(long frames, string v1, string offset, int window)
    {
        AccurateRipTrackChecksums sums = AccurateRipChecksum.Compute(Words(frames, _ => 1), false, false);
        Assert.That((sums.V1.ToString("x8", CultureInfo.InvariantCulture), sums.OffsetChecksum.ToString("x8", CultureInfo.InvariantCulture), sums.OffsetWindowFrames), Is.EqualTo((v1, offset, window)));
        Assert.That(sums.HasOffsetChecksum, Is.EqualTo(window == 588));
    }

    [Test]
    public void Version2_AddsTheHighHalfOfEachProduct()
    {
        uint[] words = [0x00000001, 0x00010000, 0xffffffff, 0x80000000];
        AccurateRipTrackChecksums sums = AccurateRipChecksum.Compute(Words(4, p => words[p - 1]), false, false);
        Assert.That((sums.V1, sums.V2), Is.EqualTo((0x0001fffeu, 0x00020002u)));
    }

    // Ten synthetic three-track discs: track lengths 452+d, 454+2d and 456+3d sectors; frame p of track t holds
    // left ((d+1)p + 17t + 257d) mod 65536 and right ((2d+3)p + 31t + 509d) mod 65536.
    private static readonly string[][] DiscSums =
    [
        ["04997894 25b938b5 82931488", "77555174 9c0d5326 6c11ffd6", "ace9e43c cc836726 5590eb24"],
        ["e79726d8 030b5b3b e3ca5030", "236be030 4a176d2d cd493b7e", "1cd7aea8 3b9e711b b6c826cc"],
        ["1fe8f7ac 3fa0ee96 45018bd8", "df9f204c 180de969 2e807726", "f4a209a4 26024900 17ff6274"],
        ["66f1eaf0 90b8eb02 a638c780", "8deeaf48 d19c98d3 8fb7b2ce", "6a9e7490 ae44f716 79369e1c"],
        ["34cd9684 6a4593b9 07700328", "4c06daa4 947c3d37 f0eeee76", "c50a40cc 13f6deef da6dd9c4"],
        ["39202648 6aa06fd4 68a73ed0", "c9509fe0 1fd23e44 52262a1e", "706091b8 cc324919 3ba5156c"],
        ["2cf65c1c 63d7ddf1 c9de7a78", "57ceac7c b61b532d b35d65c6", "23ef5cb4 922701e9 9cdc5114"],
        ["49ad8fe0 8a3fa6aa 2b15b620", "40bb5df8 a69bfd77 1494a16e", "03586920 82f5bf5f fe138cbc"],
        ["bd55af74 fd070ef4 8c4cf1c8", "c398c1d4 361fa1ed 75cbdd16", "19ac505c a7d6c6b3 5f4ac864"],
        ["47a13eb8 90edbdf2 ed842d70", "62349590 e233c8eb d70318be", "2a797dc8 c4ee7a13 c082040c"],
    ];

    private static int[] DiscSectors(int d) => [452 + d, 454 + 2 * d, 456 + 3 * d];

    private static byte[] DiscTrack(int d, int t) =>
        Words(DiscSectors(d)[t - 1] * 588L, p => (uint)(((d + 1) * p + 17 * t + 257 * d) % 65536) | (uint)(((2 * d + 3) * p + 31 * t + 509 * d) % 65536) << 16);

    private static AccurateRipTrackChecksums[] DiscChecksums(int d) =>
        [.. Enumerable.Range(1, 3).Select(t => AccurateRipChecksum.Compute(DiscTrack(d, t), t == 1, t == 3))];

    private static AccurateRipDiscId DiscKey(int d)
    {
        int[] sectors = DiscSectors(d);
        return AccurateRipDiscId.Compute([(0, true), (sectors[0], true), (sectors[0] + sectors[1], true)], sectors.Sum());
    }

    [Test]
    public void SyntheticDiscs_GiveTheirChecksums([Range(0, 9)] int d)
    {
        AccurateRipTrackChecksums[] sums = DiscChecksums(d);
        for (int t = 0; t < 3; t++)
        {
            Assert.That($"{sums[t].V1:x8} {sums[t].V2:x8} {sums[t].OffsetChecksum:x8}", Is.EqualTo(DiscSums[d][t]), $"track {t + 1}");
            Assert.That(sums[t].HasOffsetChecksum, Is.True);
        }
    }

    [Test]
    public void Append_GivesTheSameChecksumsWhateverThePieces()
    {
        byte[] pcm = DiscTrack(3, 2);
        AccurateRipChecksum checksum = new(pcm.Length / 4, false, false);
        int at = 0;
        for (int size = 1; at < pcm.Length; size = size * 7 % 4099 + 1)
        {
            int n = Math.Min(size, pcm.Length - at);
            Assert.That(checksum.IsComplete, Is.False);
            checksum.Append(pcm.AsSpan(at, n));
            at += n;
        }
        Assert.That(checksum.Result, Is.EqualTo(AccurateRipChecksum.Compute(pcm, false, false)));
        Assert.That(checksum.FramesAppended, Is.EqualTo(checksum.TrackFrames));
    }

    [Test]
    public void Append_AllocatesNothing()
    {
        byte[] pcm = DiscTrack(0, 2);
        // The fewest bytes of several passes are kept, as the runtime now and then allocates while it recompiles running code; an
        // allocation of the checksum shows in each. Each pass warms up on a first append, then measures the rest of the track.
        long allocated = long.MaxValue;
        for (int attempt = 0; attempt < 3 && allocated > 0; attempt++)
        {
            AccurateRipChecksum checksum = new(pcm.Length / 4, false, false);
            checksum.Append(pcm.AsSpan(0, 4099));
            long before = GC.GetAllocatedBytesForCurrentThread();
            checksum.Append(pcm.AsSpan(4099));
            allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        Assert.That(allocated, Is.Zero);
    }

    [Test]
    public void Checksum_RejectsMisuse()
    {
        AccurateRipChecksum checksum = new(2, false, false);
        checksum.Append(new byte[7]);
        Assert.Throws<InvalidOperationException>(() => _ = checksum.Result);
        Assert.Throws<ArgumentException>(() => checksum.Append(new byte[2]));
        checksum.Append(new byte[1]);
        Assert.That(checksum.IsComplete, Is.True);
        Assert.Throws<ArgumentException>(() => checksum.Append(new byte[1]));
        Assert.Throws<ArgumentException>(() => AccurateRipChecksum.Compute(new byte[6], false, false));
        Assert.Throws<ArgumentException>(() => AccurateRipChecksum.Compute([], false, false));
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new AccurateRipChecksum(0, false, false));
    }

    // ---- Disc keys ----

    [TestCase(new[] { 0 }, 15000, "dBAR-001-00003a98-00007531-0200c801.bin")]
    [TestCase(new[] { 32, 15032, 30032 }, 45032, "dBAR-003-00016010-00049520-0c025803.bin")]
    [TestCase(new[] { 150, 15150, 30150 }, 45150, "dBAR-003-000161e8-000499bc-12025803.bin")]
    [TestCase(new[] { 0, 15000, 30000 }, 45000, "dBAR-003-00015f90-000493e1-0c025803.bin")]
    [TestCase(new[] { 0 }, 450, "dBAR-001-000001c2-00000385-02000601.bin")]
    public void DiscKey_OfAnAudioDisc(int[] starts, int leadOut, string fileName)
    {
        AccurateRipDiscId key = AccurateRipDiscId.Compute([.. starts.Select(s => (s, true))], leadOut);
        Assert.That(key.FileName, Is.EqualTo(fileName));
        Assert.That(key.TrackCount, Is.EqualTo(starts.Length));
    }

    [Test]
    public void DiscKey_NamesItsPathAfterTheLastDigitsOfTheFirstSum()
    {
        AccurateRipDiscId key = AccurateRipDiscId.Compute([(0, true), (15000, true), (30000, true)], 45000);
        Assert.That(key.LookupPath, Is.EqualTo("/accuraterip/0/9/f/dBAR-003-00015f90-000493e1-0c025803.bin"));
        Assert.That(key.ToString(), Is.EqualTo("003-00015f90-000493e1-0c025803"));
        Assert.That(DiscKey(0).LookupPath, Is.EqualTo("/accuraterip/0/a/a/dBAR-003-00000aa0-0000236f-0f001203.bin"));
    }

    [Test]
    public void DiscKey_Of99Tracks()
    {
        AccurateRipDiscId key = AccurateRipDiscId.Compute([.. Enumerable.Range(0, 99).Select(i => (450 * i, true))], 44550);
        Assert.That(key.FileName, Is.EqualTo("dBAR-099-0021fd2c-08f096e9-3c025263.bin"));
    }

    [Test]
    public void DiscKey_LeavesALeadingDataTrackOutOfTheAccurateRipPart()
    {
        AccurateRipDiscId key = AccurateRipDiscId.Compute([(0, false), (15000, true), (30000, true)], 45000);
        Assert.That(key.FileName, Is.EqualTo("dBAR-002-00015f90-00033450-0c025803.bin"));
    }

    [Test]
    public void DiscKey_OfAnEnhancedCd_EndsAtTheAudio()
    {
        // Audio at 0 and 15000, a data track at 41400 in the second session, the disc's lead-out at 60000: the audio ends 11400 sectors
        // before the data track.
        Assert.That(AccurateRipDiscId.Compute([(0, true), (15000, true), (41400, false)], 60000).FileName,
            Is.EqualTo("dBAR-002-000124f8-00033451-14032003.bin"));
        CdTableOfContents toc = CdTableOfContents.Build([(1, 0, 0), (2, 0, 15000), (3, 4, 41400)], 60000);
        Assert.That(toc.Tracks[1].EndLba, Is.EqualTo(30000));
        Assert.That(AccurateRipDiscId.FromTableOfContents(toc).FileName, Is.EqualTo("dBAR-002-0000afc8-0001d4c1-14019003.bin"));
        CdTableOfContents audio = CdTableOfContents.Build([(1, 0, 0), (2, 0, 15000), (3, 0, 30000)], 45000);
        Assert.That(AccurateRipDiscId.FromTableOfContents(audio).FileName, Is.EqualTo("dBAR-003-00015f90-000493e1-0c025803.bin"));
    }

    [Test]
    public void DiscKey_RejectsWhatIsNotADisc()
    {
        Assert.Throws<ArgumentException>(() => AccurateRipDiscId.Compute([], 100));
        Assert.Throws<ArgumentException>(() => AccurateRipDiscId.Compute([(0, false)], 100));
        Assert.Throws<ArgumentException>(() => AccurateRipDiscId.Compute([(0, true), (0, true)], 100));
        Assert.Throws<ArgumentException>(() => AccurateRipDiscId.Compute([(-1, true)], 100));
        Assert.Throws<ArgumentException>(() => AccurateRipDiscId.Compute([(0, true), (100, true)], 100));
        Assert.Throws<ArgumentException>(() => AccurateRipDiscId.Compute([.. Enumerable.Range(0, 100).Select(i => (i, true))], 1000));
        Assert.Throws<ArgumentException>(() => AccurateRipDiscId.Compute([(0, true)], int.MaxValue - 200));
        Assert.Throws<ArgumentException>(() => AccurateRipDiscId.FromTableOfContents(new CdTableOfContents([new CdTrack(1, 0, 100, false, false)], 100)));
        Assert.Throws<ArgumentNullException>(() => AccurateRipDiscId.FromTableOfContents(null!));
    }

    // ---- Database records ----

    private static byte[] Record(AccurateRipDiscId key, params (byte Confidence, uint Checksum, uint Offset)[] entries)
    {
        byte[] record = new byte[13 + 9 * entries.Length];
        record[0] = (byte)entries.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(1), key.Id1);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(5), key.Id2);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(9), key.CddbId);
        for (int i = 0; i < entries.Length; i++)
        {
            record[13 + 9 * i] = entries[i].Confidence;
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(14 + 9 * i), entries[i].Checksum);
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(18 + 9 * i), entries[i].Offset);
        }
        return record;
    }

    private static byte[] Records(AccurateRipTrackChecksums[] sums, AccurateRipDiscId key, Func<AccurateRipTrackChecksums, uint> checksum, params byte[] confidences) =>
        Record(key, [.. sums.Select((s, i) => (confidences[i], checksum(s), s.OffsetChecksum))]);

    [Test]
    public void Verify_PrefersVersion2_AndTakesTheMatchingRecordsConfidence()
    {
        AccurateRipTrackChecksums[] sums = DiscChecksums(0);
        AccurateRipDiscId key = DiscKey(0);
        byte[] file = [.. Records(sums, key, s => s.V1, 3, 5, 7), .. Records(sums, key, s => s.V2, 2, 4, 6)];
        AccurateRipDatabase database = AccurateRipDatabase.Parse(file, key);
        Assert.That(database.Records, Has.Count.EqualTo(2));
        for (int t = 1; t <= 3; t++)
        {
            AccurateRipTrackResult result = AccurateRipVerifier.VerifyTrack(database, t, sums[t - 1]);
            Assert.That(result, Is.EqualTo(new AccurateRipTrackResult(AccurateRipStatus.Verified, AccurateRipVersions.V2, 2 * t, 1, 0)));
        }
        AccurateRipDatabase v1Only = AccurateRipDatabase.Parse(Records(sums, key, s => s.V1, 3, 5, 7), key);
        Assert.That(AccurateRipVerifier.VerifyTrack(v1Only, 2, sums[1]),
            Is.EqualTo(new AccurateRipTrackResult(AccurateRipStatus.Verified, AccurateRipVersions.V1, 5, 0, 0)));
    }

    [Test]
    public void Verify_TakesTheFirstMatchingRecordInFileOrder_AndAddsNothingUp()
    {
        AccurateRipDiscId key = AccurateRipDiscId.Compute([(0, true)], 1000);
        AccurateRipTrackChecksums sums = new(0x11111111, 0x22222222, 0, 0);
        byte[] file = [.. Record(key, (3, 0x11111111, 0)), .. Record(key, (12, 0x22222222, 0)), .. Record(key, (9, 0x11111111, 0))];
        AccurateRipDatabase database = AccurateRipDatabase.Parse(file, key);
        Assert.That(AccurateRipVerifier.VerifyTrack(database, 1, sums).Confidence, Is.EqualTo(12));
        Assert.That(AccurateRipVerifier.VerifyTrack(database, 1, sums with { V2 = 0x33333333 }),
            Is.EqualTo(new AccurateRipTrackResult(AccurateRipStatus.Verified, AccurateRipVersions.V1, 3, 0, 0)));
        Assert.That(AccurateRipVerifier.VerifyTrack(database, 1, new AccurateRipTrackChecksums(0x44, 0x44, 0, 0)).Status, Is.EqualTo(AccurateRipStatus.NoMatch));
        AccurateRipDatabase both = AccurateRipDatabase.Parse(Record(key, (4, 0x55, 0)), key);
        Assert.That(AccurateRipVerifier.VerifyTrack(both, 1, new AccurateRipTrackChecksums(0x55, 0x55, 0, 0)).Versions,
            Is.EqualTo(AccurateRipVersions.V1 | AccurateRipVersions.V2));
    }

    [Test]
    public void Verify_NeverCountsZeroChecksumsOrZeroConfidence()
    {
        AccurateRipTrackChecksums[] sums = DiscChecksums(0);
        AccurateRipDiscId key = DiscKey(0);
        AccurateRipDatabase database = AccurateRipDatabase.Parse(Record(key, (7, 0, 0), (0, sums[1].V2, 0), (5, 0, 0)), key);
        for (int t = 1; t <= 3; t++) Assert.That(AccurateRipVerifier.VerifyTrack(database, t, sums[t - 1]).Status, Is.EqualTo(AccurateRipStatus.NoReference));
        Assert.That(AccurateRipVerifier.VerifyTrack(AccurateRipDatabase.Parse([], key), 1, sums[0]).Status, Is.EqualTo(AccurateRipStatus.NoReference));
        // A local zero checksum never matches anything.
        AccurateRipDatabase zero = AccurateRipDatabase.Parse(Record(AccurateRipDiscId.Compute([(0, true)], 10), (5, 1, 0)), AccurateRipDiscId.Compute([(0, true)], 10));
        Assert.That(AccurateRipVerifier.VerifyTrack(zero, 1, default).Status, Is.EqualTo(AccurateRipStatus.NoMatch));
    }

    [TestCase((byte)200)]
    [TestCase((byte)255)]
    public void Parse_KeepsTheConfidenceByteAsStored(byte confidence)
    {
        AccurateRipTrackChecksums[] sums = DiscChecksums(0);
        AccurateRipDiscId key = DiscKey(0);
        AccurateRipDatabase database = AccurateRipDatabase.Parse(Records(sums, key, s => s.V1, confidence, confidence, confidence), key);
        Assert.That(database.Records[0].Tracks.Select(e => e.Confidence), Is.All.EqualTo(confidence));
        Assert.That(AccurateRipVerifier.VerifyTrack(database, 3, sums[2]).Confidence, Is.EqualTo(confidence));
    }

    [Test]
    public void Parse_SkipsRecordsOfAnotherKeyByTheirOwnLength()
    {
        AccurateRipTrackChecksums[] sums = DiscChecksums(0);
        AccurateRipDiscId key = DiscKey(0);
        byte[] valid = Records(sums, key, s => s.V1, 3, 5, 7);
        byte[] twoTracks = Record(key with { TrackCount = 2 }, (9, 1, 1), (9, 2, 2));
        byte[] otherId = Records(sums, key with { Id2 = key.Id2 + 1 }, s => s.V1, 9, 9, 9);
        foreach (byte[] file in new[] { (byte[])[.. twoTracks, .. valid], [.. otherId, .. valid] })
        {
            AccurateRipDatabase database = AccurateRipDatabase.Parse(file, key);
            Assert.That((database.Records.Count, database.SkippedRecords), Is.EqualTo((1, 1)));
            Assert.That(database.Records[0].Tracks[0], Is.EqualTo(new AccurateRipEntry(3, sums[0].V1, sums[0].OffsetChecksum)));
            Assert.That(database.Disc, Is.EqualTo(key));
        }
    }

    [Test]
    public void Parse_RejectsAFileThatEndsInsideARecord()
    {
        AccurateRipDiscId key = DiscKey(0);
        byte[] valid = Records(DiscChecksums(0), key, s => s.V1, 3, 5, 7);
        Assert.Throws<InvalidDataException>(() => AccurateRipDatabase.Parse(valid.AsSpan(0, 39), key));
        Assert.Throws<InvalidDataException>(() => AccurateRipDatabase.Parse([.. valid, 3], key));
        Assert.Throws<InvalidDataException>(() => AccurateRipDatabase.Parse(new byte[AccurateRipDatabase.MaxBytes + 1], key));
        Assert.Throws<ArgumentNullException>(() => AccurateRipDatabase.Parse(valid, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => AccurateRipVerifier.VerifyTrack(AccurateRipDatabase.Parse(valid, key), 4, default));
    }

    // ---- Offsets ----

    // A three-track disc of 457, 459 and 461 sectors whose frame g (counted over the whole disc, from 0) holds left (5g + 123) mod 65536 and
    // right (11g + 456) mod 65536; its records were made from a copy 7 frames later.
    private static readonly int[] ShiftedSectors = [457, 459, 461];
    private static readonly (string Nominal, uint V2At7, uint OffsetAt7)[] ShiftedSums =
    [
        ("fd162df0 34413c82", 0x78bbbf77, 0xa25d13e0),
        ("b7b5bfea f18928eb", 0x013ada28, 0x5c7f2b68),
        ("771b8af0 a2c3e7c6", 0xc4f2ea8b, 0x85540180),
    ];

    private static byte[] ShiftedDisc() =>
        Words(ShiftedSectors.Sum() * 588L, p => (uint)((5 * (p - 1) + 123) % 65536) | (uint)((11 * (p - 1) + 456) % 65536) << 16);

    private static AccurateRipDatabase ShiftedRecords(out AccurateRipDiscId key)
    {
        key = AccurateRipDiscId.Compute([(0, true), (457, true), (916, true)], 1377);
        Assert.That(key.FileName, Is.EqualTo("dBAR-003-00000abe-000023d3-0f001203.bin"));
        return AccurateRipDatabase.Parse(Record(key, [.. ShiftedSums.Select((s, i) => ((byte)(10 + i), s.V2At7, s.OffsetAt7))]), key);
    }

    [Test]
    public void FindOffsets_FindsTheTracksOfACopy7FramesLater()
    {
        byte[] disc = ShiftedDisc();
        AccurateRipDatabase database = ShiftedRecords(out _);
        long start = 0;
        for (int t = 1; t <= 3; t++)
        {
            long frames = ShiftedSectors[t - 1] * 588L;
            AccurateRipTrackChecksums nominal = AccurateRipChecksum.Compute(disc.AsSpan((int)start * 4, (int)frames * 4), t == 1, t == 3);
            Assert.That($"{nominal.V1:x8} {nominal.V2:x8}", Is.EqualTo(ShiftedSums[t - 1].Nominal));
            Assert.That(AccurateRipVerifier.VerifyTrack(database, t, nominal).Status, Is.EqualTo(AccurateRipStatus.NoMatch));

            AccurateRipOffsetSearch search = AccurateRipVerifier.FindOffsets(database, t, disc, start, frames, t == 1, t == 3, 2351);
            Assert.That(search.Matches, Is.EqualTo(new[] { new AccurateRipTrackResult(AccurateRipStatus.Verified, AccurateRipVersions.V2, 9 + t, 0, 7) }), $"track {t}");
            Assert.That((search.Candidates, search.UnavailableCandidates), Is.EqualTo((1, 0)));
            start += frames;
        }
    }

    [Test]
    public void FindOffsets_DoesNotTreatMissingAudioAsSilence()
    {
        // Track 2 alone: at +7 its last included frames are the first 7 of track 3, which are not supplied.
        byte[] disc = ShiftedDisc();
        long start = 457 * 588L, frames = 459 * 588L;
        byte[] alone = disc.AsSpan((int)start * 4, (int)frames * 4).ToArray();
        AccurateRipOffsetSearch search = AccurateRipVerifier.FindOffsets(ShiftedRecords(out _), 2, alone, 0, frames, false, false, 2351);
        Assert.That(search.Matches, Is.Empty);
        Assert.That((search.Candidates, search.UnavailableCandidates), Is.EqualTo((1, 1)));
    }

    [Test]
    public void FindOffsets_StaysWithinItsRange()
    {
        byte[] disc = ShiftedDisc();
        AccurateRipDatabase database = ShiftedRecords(out _);
        Assert.That(AccurateRipVerifier.FindOffsets(database, 1, disc, 0, 457 * 588L, true, false, 6).Candidates, Is.Zero);
        Assert.That(AccurateRipVerifier.FindOffsets(database, 1, disc, 0, 457 * 588L, true, false, 7).Matches, Has.Count.EqualTo(1));
        // A track shorter than the offset window proposes nothing.
        Assert.That(AccurateRipVerifier.FindOffsets(database, 1, disc, 0, 265187, true, false, 100).Candidates, Is.Zero);
        Assert.Throws<ArgumentOutOfRangeException>(() => AccurateRipVerifier.FindOffsets(database, 1, disc, 0, 457 * 588L, true, false, AccurateRipVerifier.MaxSearchOffset + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => AccurateRipVerifier.FindOffsets(database, 1, disc, 1, disc.Length / 4, true, false, 7));
        Assert.Throws<ArgumentException>(() => AccurateRipVerifier.FindOffsets(database, 1, disc.AsSpan(0, 6), 0, 1, true, false, 7));
    }

    // ---- Secure rips ----

    [Test]
    public void SecureRip_ReportsTheChecksumsOfWhatItWrote()
    {
        FakeDisc disc = new(1200);
        CdTableOfContents toc = new([new CdTrack(1, 0, 450, true, false), new CdTrack(2, 450, 900, true, false), new CdTrack(3, 900, 1200, true, false)], 1200);
        for (int t = 0; t < 3; t++)
        {
            using MemoryStream output = new();
            CdRipReport report = CdSecureRip.Rip(disc, toc, toc.Tracks[t], output, new CdRipOptions { ReadOffset = 30, CacheDefeatSectors = 0 });
            Assert.That(report.AccurateRip, Is.EqualTo(AccurateRipChecksum.Compute(output.ToArray(), t == 0, t == 2)), $"track {t + 1}");
        }
        Assert.That(CdSecureRip.Rip(disc, 0, 450, 1200, new MemoryStream(), new CdRipOptions { CacheDefeatSectors = 0 }).AccurateRip, Is.Null);
    }
}
