using System.Runtime.CompilerServices;
using System.Text;

namespace Aibell.Audio.Cdda.Tests;

[TestFixture]
public class CdTextTests
{
    // The packs of one pack type: the strings of tracks 0, 1, 2, ... each ended by a NUL, cut into 12-byte packs that carry the track of their
    // first character and its position in its string.
    private static List<byte[]> Packs(byte type, int block, ref int sequence, params string[] strings)
    {
        List<(byte Value, int Track, int Position)> text = [];
        for (int track = 0; track < strings.Length; track++)
        {
            byte[] bytes = Encoding.Latin1.GetBytes(strings[track]);
            for (int i = 0; i < bytes.Length; i++) text.Add((bytes[i], track, i));
            text.Add((0, track, bytes.Length));
        }
        List<byte[]> packs = [];
        for (int at = 0; at < text.Count; at += 12)
        {
            byte[] pack = new byte[18];
            pack[0] = type;
            pack[1] = (byte)text[at].Track;
            pack[2] = (byte)sequence++;
            pack[3] = (byte)(block << 4 | Math.Min(15, text[at].Position));
            for (int i = 0; i < 12 && at + i < text.Count; i++) pack[4 + i] = text[at + i].Value;
            packs.Add(pack);
        }
        return packs;
    }

    private static byte[] SizeInformation(int characterCode, int block = 0)
    {
        byte[] pack = new byte[18];
        pack[0] = 0x8F;
        pack[3] = (byte)(block << 4);
        pack[4] = (byte)characterCode;
        return pack;
    }

    // The READ TOC/PMA/ATIP format 5 response: the length of what follows it, two reserved bytes, the packs.
    private static byte[] Response(IEnumerable<byte[]> packs)
    {
        byte[] body = [.. packs.SelectMany(p => p)];
        return [(byte)((body.Length + 2) >> 8), (byte)(body.Length + 2), 0, 0, .. body];
    }

    private static CdText Disc()
    {
        int sequence = 0;
        List<byte[]> packs = [];
        packs.AddRange(Packs(0x80, 0, ref sequence, "An Album With A Long Title", "First Song", "Second", "Third"));
        packs.AddRange(Packs(0x81, 0, ref sequence, "The Band", "", "\t", "Guest Singer"));
        packs.AddRange(Packs(0x83, 0, ref sequence, "", "A. Composer"));
        packs.AddRange(Packs(0x8E, 0, ref sequence, "0123456789012", "USRC17607839"));
        packs.Add(SizeInformation(0x00));
        return CdText.Parse(Response(packs))!;
    }

    [Test]
    public void Parse_ReadsTheDiscAndTrackFields()
    {
        CdText text = Disc();
        Assert.That(text.Disc.Title, Is.EqualTo("An Album With A Long Title"));
        Assert.That(text.Disc.Performer, Is.EqualTo("The Band"));
        Assert.That(text.Disc.Code, Is.EqualTo("0123456789012"));
        Assert.That(text.TrackNumbers, Is.EqualTo(new[] { 1, 2, 3 }));
        Assert.That(text.Track(1), Is.EqualTo(new CdTextEntry("First Song", null, null, "A. Composer", null, null, "USRC17607839")));
        Assert.That(text.Track(3).Performer, Is.EqualTo("Guest Singer"));
        Assert.That(text.Track(42), Is.EqualTo(new CdTextEntry(null, null, null, null, null, null, null)));
    }

    [Test]
    public void Parse_TabRepeatsTheTrackBefore()
    {
        int sequence = 0;
        CdText text = CdText.Parse(Response(Packs(0x81, 0, ref sequence, "Disc", "Singer", "\t", "\t")))!;
        Assert.That(text.Track(2).Performer, Is.EqualTo("Singer"));
        Assert.That(text.Track(3).Performer, Is.EqualTo("Singer"));
    }

    [Test]
    public void Parse_ReadsPacksInSequenceOrder()
    {
        int sequence = 0;
        List<byte[]> packs = Packs(0x80, 0, ref sequence, "A Rather Long Album Title", "And An Equally Long Track Title");
        packs.Reverse();
        CdText text = CdText.Parse(Response(packs))!;
        Assert.That(text.Disc.Title, Is.EqualTo("A Rather Long Album Title"));
        Assert.That(text.Track(1).Title, Is.EqualTo("And An Equally Long Track Title"));
    }

    [Test]
    public void Parse_ReadsBlockZeroOnly()
    {
        int sequence = 0;
        List<byte[]> packs = Packs(0x80, 1, ref sequence, "Zweiter Block", "Lied");
        packs.AddRange(Packs(0x80, 0, ref sequence, "First Block", "Song"));
        packs.Add(SizeInformation(0x00));
        packs.Add(SizeInformation(0x80, block: 1));
        CdText text = CdText.Parse(Response(packs))!;
        Assert.That(text.Disc.Title, Is.EqualTo("First Block"));
        Assert.That(text.Track(1).Title, Is.EqualTo("Song"));
    }

    [Test]
    public void Parse_LatinOneText()
    {
        int sequence = 0;
        CdText text = CdText.Parse(Response(Packs(0x80, 0, ref sequence, "Café Noir", "Çà et là")))!;
        Assert.That(text.Disc.Title, Is.EqualTo("Café Noir"));
        Assert.That(text.Track(1).Title, Is.EqualTo("Çà et là"));
    }

    [Test]
    public void Parse_DoubleByteBlocksAndEmptyResponses_GiveNothing()
    {
        int sequence = 0;
        List<byte[]> packs = Packs(0x80, 0, ref sequence, "Album", "Track");
        Assert.That(CdText.Parse(Response([.. packs, SizeInformation(0x80)])), Is.Null);
        foreach (byte[] pack in packs) pack[3] |= 0x80;
        Assert.That(CdText.Parse(Response(packs)), Is.Null);
        Assert.That(CdText.Parse([]), Is.Null);
        Assert.That(CdText.Parse([0, 2, 0, 0]), Is.Null);
        Assert.That(CdText.Parse(Response([])), Is.Null);
    }

    [Test]
    public void Parse_DamagedResponses_DoNotThrow()
    {
        int sequence = 0;
        byte[] good = Response([.. Packs(0x80, 0, ref sequence, "Album", "Track"), .. Packs(0x81, 0, ref sequence, "Band", "\t"), SizeInformation(0)]);
        var random = new Random(7);
        for (int i = 0; i < 300; i++)
        {
            byte[] damaged = (byte[])good.Clone();
            for (int j = 0; j < 4; j++) damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
            Assert.DoesNotThrow(() => CdText.Parse(damaged.AsSpan(0, random.Next(damaged.Length + 1))));
        }
    }

    [Test]
    public void ToAudioTags_MapsTheFields()
    {
        AudioTags tags = Disc().ToAudioTags(1, trackTotal: 3);
        Assert.That(tags.Title, Is.EqualTo("First Song"));
        // No performer of its own: the disc's.
        Assert.That(tags.Artists, Is.EqualTo(new[] { "The Band" }));
        Assert.That(tags.Album, Is.EqualTo("An Album With A Long Title"));
        Assert.That(tags.AlbumArtist, Is.EqualTo("The Band"));
        Assert.That(tags.Composer, Is.EqualTo("A. Composer"));
        Assert.That((tags.TrackNumber, tags.TrackTotal), Is.EqualTo((1, 3)));
        Assert.That(Disc().ToAudioTags(3).Artists, Is.EqualTo(new[] { "Guest Singer" }));
    }

    [Test]
    public void ParseSubChannel_ReadsTheMcnAndIsrc()
    {
        // Header, format code, ADR/control, track, reserved, then MCVAL/TCVAL and the value.
        byte[] mcn = [0, 0, 0, 20, 2, 0, 0, 0, 0x80, .. "0724384260927"u8, 0, 0];
        Assert.That(CdText.ParseSubChannel(mcn, isrc: false), Is.EqualTo("0724384260927"));
        byte[] isrc = [0, 0, 0, 20, 3, 0x10, 5, 0, 0x80, .. "GBAYE0601498"u8, 0, 0, 0];
        Assert.That(CdText.ParseSubChannel(isrc, isrc: true), Is.EqualTo("GBAYE0601498"));
    }

    [Test]
    public void ParseSubChannel_AbsentOrInvalidValues_AreNull()
    {
        byte[] noValue = [0, 0, 0, 20, 2, 0, 0, 0, 0x00, .. "0724384260927"u8, 0, 0];
        Assert.That(CdText.ParseSubChannel(noValue, isrc: false), Is.Null);
        byte[] zeros = [0, 0, 0, 20, 2, 0, 0, 0, 0x80, .. "0000000000000"u8, 0, 0];
        Assert.That(CdText.ParseSubChannel(zeros, isrc: false), Is.Null);
        byte[] lowerCase = [0, 0, 0, 20, 3, 0, 1, 0, 0x80, .. "gbaye0601498"u8, 0, 0, 0];
        Assert.That(CdText.ParseSubChannel(lowerCase, isrc: true), Is.Null);
        Assert.That(CdText.ParseSubChannel([0, 0, 0, 20, 2, 0, 0, 0, 0x80, 1, 2], isrc: false), Is.Null);
    }

    [Test]
    public void Readers_OfYourOwn_DoNotSupportSubChannelData()
    {
        ICdAudioReader reader = new SilentReader();
        Assert.Throws<NotSupportedException>(() => reader.ReadMediaCatalogNumber());
        Assert.Throws<NotSupportedException>(() => reader.ReadIsrc(1));
        Assert.Throws<NotSupportedException>(() => reader.ReadCdText());
        Assert.Throws<NotSupportedException>(() => reader.ReadSectorsWithErrorPointers(0, 1, new byte[CddaDecoder.SectorBytes], new byte[CdSector.ErrorPointerBytes]));
        Assert.Throws<NotSupportedException>(() => reader.ReadSectorsWithSubChannel(0, 1, new byte[CddaDecoder.SectorBytes], new byte[CdSector.SubChannelBytes]));
    }

    [Test]
    public void PlatformStructures_HaveTheirNativeLayout()
    {
        // struct sg_io_hdr is 88 bytes on 64-bit Linux (checked against scsi/sg.h with offsetof/sizeof).
        if (Environment.Is64BitProcess) Assert.That(Unsafe.SizeOf<LinuxCdAudioReader.SgIoHeader>(), Is.EqualTo(88));
        Assert.That(WindowsCdAudioReader.IoctlCdromReadQChannel, Is.EqualTo(0x2402Cu));
    }

    private static Func<string?> Answers(params string?[] answers)
    {
        int at = 0;
        return () => answers[Math.Min(at++, answers.Length - 1)];
    }

    [Test]
    public void SubChannelCodes_AreTrustedWhenOneAnswerOutvotesTheOthers()
    {
        // Absent answers at the start (as a drive gives before it finds the code) are no votes.
        Assert.That(CdText.ReadAgreed(Answers(null, null, "ZZAAA2600002", "ZZAAA2600002", "ZZAAA2600002")), Is.EqualTo("ZZAAA2600002"));
        // A stale code twice in a row, then among right ones: the right one needs twice its votes.
        Assert.That(CdText.ReadAgreed(Answers("ZZAAA2600001", "ZZAAA2600001", "ZZAAA2600002", "ZZAAA2600002", "ZZAAA2600001", "ZZAAA2600002")),
            Is.EqualTo("ZZAAA2600002"));
        int reads = 0;
        Assert.That(CdText.ReadAgreed(() => { reads++; return null; }), Is.Null);
        Assert.That(reads, Is.EqualTo(CdText.MaxSubChannelReads));
        // Two codes given as often: none is trusted.
        reads = 0;
        Assert.That(CdText.ReadAgreed(() => (reads++ % 2 == 0) ? "A" : "B"), Is.Null);
        Assert.That(reads, Is.EqualTo(CdText.MaxSubChannelReads));
        // Answers to ignore are no votes.
        string?[] staleFirst = ["ZZAAA2600001", "ZZAAA2600001", "ZZAAA2600001", "ZZAAA2600002"];
        Assert.That(CdText.ReadAgreed(Answers(staleFirst)), Is.EqualTo("ZZAAA2600001"));
        Assert.That(CdText.ReadAgreed(Answers(staleFirst), ignore: "ZZAAA2600001"), Is.EqualTo("ZZAAA2600002"));
    }

    [Test]
    public void Isrcs_LeaveOutThePreviousTracksCode_AndReadEachTrackOnceInOrder()
    {
        // Track 2's answers are track 1's code more often than its own, as a drive gave on one track.
        Dictionary<int, int> asked = [];
        int track2Reads = 0;
        string? Read(int track)
        {
            asked[track] = asked.GetValueOrDefault(track) + 1;
            if (track == 1) return "ZZAAA2600001";
            return track2Reads++ % 3 == 2 ? "ZZAAA2600002" : "ZZAAA2600001";
        }
        (int, string?) last = default;
        Assert.That(CdText.ReadIsrc(Read, 1, ref last), Is.EqualTo("ZZAAA2600001"));
        Assert.That(CdText.ReadIsrc(Read, 2, ref last), Is.EqualTo("ZZAAA2600002"));
        // Track 1 was asked about for its own ISRC only, not again for track 2's.
        Assert.That(asked[1], Is.EqualTo(CdText.RequiredVotes));
        // Out of order, the previous track is read first.
        last = default;
        asked.Clear();
        Assert.That(CdText.ReadIsrc(Read, 2, ref last), Is.EqualTo("ZZAAA2600002"));
        Assert.That(asked[1], Is.EqualTo(CdText.RequiredVotes));
        // A track whose only answers repeat the previous track's code has none.
        Assert.That(CdText.ReadIsrc(t => "ZZAAA2600002", 3, ref last), Is.Null);
    }

    [Test]
    public void LinuxCommands_HaveTheirMmcBytes()
    {
        Assert.That(LinuxCdAudioReader.IsrcCommand(7), Is.EqualTo(new byte[] { 0x42, 0, 0x40, 3, 0, 0, 7, 0, 24, 0 }));
        Assert.That(LinuxCdAudioReader.McnCommand(), Is.EqualTo(new byte[] { 0x42, 0, 0x40, 2, 0, 0, 0, 0, 24, 0 }));
        Assert.That(LinuxCdAudioReader.CapabilitiesCommand(64), Is.EqualTo(new byte[] { 0x5A, 0x08, 0x2A, 0, 0, 0, 0, 0, 64, 0 }));
        Assert.That(LinuxCdAudioReader.CdTextCommand(4), Is.EqualTo(new byte[] { 0x43, 0, 5, 0, 0, 0, 0, 0, 4, 0 }));
        Assert.That(LinuxCdAudioReader.CdTextCommand(0x1234), Is.EqualTo(new byte[] { 0x43, 0, 5, 0, 0, 0, 0, 0x12, 0x34, 0 }));
        // The length counts what follows itself; a response of the header alone has no packs, and a huge one is capped at 8 blocks.
        Assert.That(LinuxCdAudioReader.CdTextLength([0x00, 0x26, 0, 0]), Is.EqualTo(40));
        Assert.That(LinuxCdAudioReader.CdTextLength([0x00, 0x02, 0, 0]), Is.Zero);
        Assert.That(LinuxCdAudioReader.CdTextLength([0xFF, 0xFF, 0, 0]), Is.EqualTo(4 + 8 * 256 * 18));
    }

    [Test]
    public unsafe void LinuxSgIoRequest_ReadsFromTheDevice()
    {
        byte* command = stackalloc byte[10];
        byte* data = stackalloc byte[24];
        byte* sense = stackalloc byte[32];
        LinuxCdAudioReader.SgIoHeader io = LinuxCdAudioReader.Request(command, 10, data, 24, sense);
        Assert.That((io.InterfaceId, io.DxferDirection, io.CmdLen, io.MxSbLen, io.DxferLen), Is.EqualTo(((int)'S', -3, (byte)10, (byte)32, 24u)));
        Assert.That(io.Cmdp == command && io.Dxferp == data && io.Sbp == sense, Is.True);
        Assert.That(io.Timeout, Is.GreaterThan(0u));
        Assert.That(LinuxCdAudioReader.Succeeded(io), Is.True);
        io.Status = 2; // CHECK CONDITION: a disc without CD-Text
        Assert.That(LinuxCdAudioReader.Succeeded(io), Is.False);
        io.Status = 0;
        io.HostStatus = 1;
        Assert.That(LinuxCdAudioReader.Succeeded(io), Is.False);
    }

    private sealed class SilentReader : ICdAudioReader
    {
        public bool ReadSectors(int lba, int count, Span<byte> destination) => false;

        public void Dispose()
        {
        }
    }
}
