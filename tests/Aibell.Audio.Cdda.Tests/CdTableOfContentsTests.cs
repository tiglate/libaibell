using System.Runtime.InteropServices;

namespace Aibell.Audio.Cdda.Tests;

public class CdTableOfContentsTests
{
    [Test]
    public void Tracks_EndWhereTheNextStarts_AndTheLastAtTheLeadOut()
    {
        CdTableOfContents toc = CdTableOfContents.Build([(2, 0, 15000), (1, 0, 0), (3, 1, 30000)], 45000);
        Assert.That(toc.Tracks.Select(t => (t.Number, t.StartLba, t.EndLba)), Is.EqualTo(new[] { (1, 0, 15000), (2, 15000, 30000), (3, 30000, 45000) }));
        Assert.That(toc.Tracks[2].HasPreEmphasis, Is.True);
        Assert.That(toc.Tracks[0].HasPreEmphasis, Is.False);
        Assert.That(toc.Tracks[1].Frames, Is.EqualTo(15000L * 588));
        Assert.That(toc.Tracks[1].Duration, Is.EqualTo(TimeSpan.FromSeconds(200)));
        Assert.That(toc.LeadOutLba, Is.EqualTo(45000));
    }

    [Test]
    public void AnEnhancedCd_EndsItsLastAudioTrackBeforeTheSessionGap()
    {
        CdTableOfContents toc = CdTableOfContents.Build([(1, 0, 0), (2, 0, 20000), (3, 4, 60000)], 80000);
        Assert.That(toc.Tracks[1].EndLba, Is.EqualTo(60000 - 11400));
        Assert.That(toc.Tracks[2].IsAudio, Is.False);
        Assert.That(toc.AudioTracks.Select(t => t.Number), Is.EqualTo(new[] { 1, 2 }));
    }

    [Test]
    public void AMixedModeCd_StartsWithItsDataTrack()
    {
        CdTableOfContents toc = CdTableOfContents.Build([(1, 4, 0), (2, 0, 30000)], 50000);
        Assert.That(toc.Tracks[0].EndLba, Is.EqualTo(30000), "only audio before data loses the session gap");
        Assert.That(toc.Tracks[0].HasPreEmphasis, Is.False);
    }

    [TestCase(new[] { 0 }, new[] { 0 })]
    [TestCase(new[] { 100 }, new[] { 0 })]
    [TestCase(new[] { 1, 1 }, new[] { 0, 100 })]
    [TestCase(new[] { 1, 2 }, new[] { 100, 100 })]
    [TestCase(new[] { 1, 2 }, new[] { 100, 50 })]
    [TestCase(new[] { 1 }, new[] { -1 })]
    [TestCase(new[] { 1 }, new[] { 50000 })]
    [TestCase(new int[0], new int[0])]
    public void ImpossibleTables_AreRefused(int[] numbers, int[] starts)
    {
        Assert.Throws<InvalidDataException>(() => CdTableOfContents.Build(numbers.Select((n, i) => (n, 0, starts[i])), 50000));
    }

    [Test]
    public void TheLinuxStructs_MatchLinuxCdromH()
    {
        // From a C program compiled against linux/cdrom.h: sizeof(struct cdrom_tocentry) 12, cdte_addr at 4, cdte_datamode at 8,
        // adr 1 and ctrl 4 stored as 0x41; sizeof(struct cdrom_tochdr) 2.
        Assert.That(Marshal.SizeOf<LinuxCdAudioReader.TocEntry>(), Is.EqualTo(12));
        Assert.That((int)Marshal.OffsetOf<LinuxCdAudioReader.TocEntry>(nameof(LinuxCdAudioReader.TocEntry.Lba)), Is.EqualTo(4));
        Assert.That((int)Marshal.OffsetOf<LinuxCdAudioReader.TocEntry>(nameof(LinuxCdAudioReader.TocEntry.DataMode)), Is.EqualTo(8));
        Assert.That(Marshal.SizeOf<LinuxCdAudioReader.TocHeader>(), Is.EqualTo(2));
    }

    private static byte[] WindowsToc(params (int Track, int Control, int Lba)[] tracks)
    {
        byte[] toc = new byte[WindowsCdAudioReader.TocBytes];
        int length = 2 + 8 * tracks.Length;
        toc[0] = (byte)(length >> 8);
        toc[1] = (byte)length;
        toc[2] = (byte)tracks[0].Track;
        toc[3] = (byte)tracks[^2].Track;
        for (int i = 0; i < tracks.Length; i++)
        {
            int at = 4 + 8 * i, msf = tracks[i].Lba + 150;
            toc[at + 1] = (byte)(0x10 | tracks[i].Control);
            toc[at + 2] = (byte)tracks[i].Track;
            (toc[at + 5], toc[at + 6], toc[at + 7]) = ((byte)(msf / 75 / 60), (byte)(msf / 75 % 60), (byte)(msf % 75));
        }
        return toc;
    }

    [Test]
    public void TheWindowsToc_IsReadFromItsMsfAddresses()
    {
        CdTableOfContents toc = WindowsCdAudioReader.ParseToc(WindowsToc((1, 0, 0), (2, 1, 16123), (3, 4, 40000), (0xAA, 4, 61234)));
        Assert.That(toc.Tracks.Select(t => (t.Number, t.StartLba, t.EndLba, t.IsAudio)),
            Is.EqualTo(new[] { (1, 0, 16123, true), (2, 16123, 40000 - 11400, true), (3, 40000, 61234, false) }));
        Assert.That(toc.Tracks[1].HasPreEmphasis, Is.True);
        Assert.That(WindowsCdAudioReader.IoctlCdromReadTocEx, Is.EqualTo(0x24054u), "CTL_CODE(FILE_DEVICE_CD_ROM, 0x15, METHOD_BUFFERED, FILE_READ_ACCESS)");
    }

    [Test]
    public void ADamagedWindowsToc_IsRefused()
    {
        Assert.Throws<InvalidDataException>(() => WindowsCdAudioReader.ParseToc([0, 2]));
        byte[] noLeadOut = WindowsToc((1, 0, 0), (2, 0, 100));
        Assert.Throws<InvalidDataException>(() => WindowsCdAudioReader.ParseToc(noLeadOut));
        byte[] truncated = WindowsToc((1, 0, 0), (0xAA, 0, 1000));
        truncated[1] = 9; // the length covers only the first descriptor
        Assert.Throws<InvalidDataException>(() => WindowsCdAudioReader.ParseToc(truncated));
    }

    [Test]
    public void ADecoder_PlaysAnAudioTrack_AndRefusesADataTrack()
    {
        CdTableOfContents toc = CdTableOfContents.Build([(1, 0, 10), (2, 4, 40)], 50);
        using CddaDecoder decoder = new(new FakeDisc(60), toc.Tracks[0]);
        Assert.That(decoder.TotalFrames, Is.EqualTo(toc.Tracks[0].Frames));
        Assert.Throws<ArgumentException>(() => _ = new CddaDecoder(new FakeDisc(60), toc.Tracks[1]));
        Assert.Throws<ArgumentNullException>(() => _ = new CddaDecoder(new FakeDisc(60), null!));
    }

    [Test]
    public void AReaderOfYourOwn_NeedNotReadTheToc()
    {
        ICdAudioReader reader = new FakeDisc(10);
        Assert.Throws<NotSupportedException>(() => reader.ReadTableOfContents());
    }
}
