namespace Aibell.Audio.Cdda.Tests;

public class CdSectorTests
{
    // A sector's raw sub-channel whose channel `channel` carries `bits` and whose other channels are all set.
    private static byte[] RawSubChannel(int channel, ReadOnlySpan<byte> bits)
    {
        byte[] raw = new byte[CdSector.SubChannelBytes];
        int mask = 1 << (7 - channel);
        for (int i = 0; i < raw.Length; i++)
        {
            bool set = (bits[i / 8] >> (7 - i % 8) & 1) != 0;
            raw[i] = (byte)(set ? 0xFF : 0xFF & ~mask);
        }
        return raw;
    }

    [Test]
    public void ExtractChannel_GathersOneBitOfEachByte()
    {
        // A Q sub-channel with ADR 1: track 2, index 1, relative 00:00:01, absolute 03:42:52 (made up, with a made-up CRC).
        byte[] q = [0x01, 0x02, 0x01, 0x00, 0x00, 0x01, 0x00, 0x03, 0x42, 0x52, 0xAB, 0xCD];
        for (int channel = 0; channel < 8; channel++)
        {
            byte[] got = new byte[CdSector.ChannelBytes];
            CdSector.ExtractChannel(RawSubChannel(channel, q), channel, got);
            Assert.That(got, Is.EqualTo(q), $"channel {channel}");
            CdSector.ExtractChannel(RawSubChannel(channel, q), (channel + 1) % 8, got);
            Assert.That(got, Is.All.EqualTo(0xFF));
        }
    }

    [Test]
    public void ExtractChannel_RefusesBadArguments()
    {
        byte[] raw = new byte[CdSector.SubChannelBytes], q = new byte[CdSector.ChannelBytes];
        Assert.Throws<ArgumentOutOfRangeException>(() => CdSector.ExtractChannel(raw, -1, q));
        Assert.Throws<ArgumentOutOfRangeException>(() => CdSector.ExtractChannel(raw, 8, q));
        Assert.Throws<ArgumentException>(() => CdSector.ExtractChannel(raw.AsSpan(1), 1, q));
        Assert.Throws<ArgumentException>(() => CdSector.ExtractChannel(raw, 1, q.AsSpan(1)));
    }

    [Test]
    public void HasErrors_IsTrueWhenAnyPointerBitIsSet()
    {
        byte[] pointers = new byte[CdSector.ErrorPointerBytes];
        Assert.That(CdSector.HasErrors(pointers), Is.False);
        pointers[^1] = 0x01;
        Assert.That(CdSector.HasErrors(pointers), Is.True);
        Assert.That(CdSector.ErrorPointerBytes, Is.EqualTo(294));
    }

    [Test]
    public void Split_SeparatesTheAudioFromWhatFollowsEachSector()
    {
        const int Extra = CdSector.SubChannelBytes, Stride = CddaDecoder.SectorBytes + Extra;
        byte[] sectors = new byte[3 * Stride];
        for (int s = 0; s < 3; s++)
        {
            sectors.AsSpan(s * Stride, CddaDecoder.SectorBytes).Fill((byte)(s + 1));
            sectors.AsSpan(s * Stride + CddaDecoder.SectorBytes, Extra).Fill((byte)(0x10 + s));
        }
        byte[] audio = new byte[3 * CddaDecoder.SectorBytes], extra = new byte[3 * Extra];
        CdSector.Split(sectors, Extra, audio, extra);
        for (int s = 0; s < 3; s++)
        {
            Assert.That(audio.AsSpan(s * CddaDecoder.SectorBytes, CddaDecoder.SectorBytes).ToArray(), Is.All.EqualTo(s + 1));
            Assert.That(extra.AsSpan(s * Extra, Extra).ToArray(), Is.All.EqualTo(0x10 + s));
        }
    }

    [Test]
    public void LinuxReadCd_AsksForC2AndSubChannel_WithinOneTransfer()
    {
        Assert.That(LinuxCdAudioReader.ReadCdCommand(16, 24, LinuxCdAudioReader.UserDataAndC2),
            Is.EqualTo(new byte[] { 0xBE, 0x04, 0, 0, 0, 16, 0, 0, 24, 0x12, 0, 0 }));
        Assert.That(LinuxCdAudioReader.ReadCdCommand(16, 26, LinuxCdAudioReader.UserData, LinuxCdAudioReader.RawSubChannel),
            Is.EqualTo(new byte[] { 0xBE, 0x04, 0, 0, 0, 16, 0, 0, 26, 0x10, 0x01, 0 }));
        Assert.That(LinuxCdAudioReader.MaxErrorPointerSectorsPerCommand * (CddaDecoder.SectorBytes + CdSector.ErrorPointerBytes), Is.LessThanOrEqualTo(64 * 1024));
        Assert.That(LinuxCdAudioReader.MaxSubChannelSectorsPerCommand * (CddaDecoder.SectorBytes + CdSector.SubChannelBytes), Is.LessThanOrEqualTo(64 * 1024));
    }

    [Test]
    public void LinuxCapabilities_TellWhetherTheDriveGivesC2Pointers()
    {
        // Mode parameter header (8 bytes, no block descriptors), then page 0x2A with bit 4 of its byte 5.
        byte[] response = new byte[40];
        response[8] = 0x2A;
        response[8 + 5] = 0x10;
        Assert.That(LinuxCdAudioReader.SupportsErrorPointers(response), Is.True);
        response[8 + 5] = 0xEF;
        Assert.That(LinuxCdAudioReader.SupportsErrorPointers(response), Is.False);
        // Block descriptors move the page.
        byte[] withDescriptor = new byte[48];
        withDescriptor[7] = 8;
        withDescriptor[16] = 0x2A | 0x80;
        withDescriptor[16 + 5] = 0x10;
        Assert.That(LinuxCdAudioReader.SupportsErrorPointers(withDescriptor), Is.True);
        // Another page, or too short a response.
        response[8] = 0x2B;
        response[8 + 5] = 0x10;
        Assert.That(LinuxCdAudioReader.SupportsErrorPointers(response), Is.False);
        Assert.That(LinuxCdAudioReader.SupportsErrorPointers(response.AsSpan(0, 12)), Is.False);
        Assert.That(LinuxCdAudioReader.SupportsErrorPointers(response.AsSpan(0, 4)), Is.False);
    }
}

public class LinuxReaderWithoutADriveTests
{
    private static ICdAudioReader NotADrive()
    {
        if (!OperatingSystem.IsLinux()) Assert.Ignore("Linux only.");
        // /dev/null opens like a device but takes no SCSI commands: every query fails as a drive that refuses them would.
        return CdAudioReader.Open("/dev/null");
    }

    [Test]
    public void BuffersThatAreTooSmall_AreRefusedBeforeTheDriveIsAsked()
    {
        using ICdAudioReader reader = NotADrive();
        byte[] audio = new byte[2 * CddaDecoder.SectorBytes];
        Assert.Throws<ArgumentException>(() => reader.ReadSectorsWithErrorPointers(0, 2, audio.AsSpan(1), new byte[2 * CdSector.ErrorPointerBytes]));
        Assert.Throws<ArgumentException>(() => reader.ReadSectorsWithErrorPointers(0, 2, audio, new byte[CdSector.ErrorPointerBytes]));
        Assert.Throws<ArgumentException>(() => reader.ReadSectorsWithSubChannel(0, 2, audio.AsSpan(1), new byte[2 * CdSector.SubChannelBytes]));
        Assert.Throws<ArgumentException>(() => reader.ReadSectorsWithSubChannel(0, 2, audio, new byte[CdSector.SubChannelBytes]));
        Assert.Throws<ArgumentException>(() => reader.ReadSectors(0, 2, audio.AsSpan(1)));
    }

    [Test]
    public void CommandsTheDeviceDoesNotTake_ThrowIOException()
    {
        using ICdAudioReader reader = NotADrive();
        byte[] audio = new byte[CddaDecoder.SectorBytes];
        Assert.Throws<IOException>(() => reader.ReadSectors(0, 1, audio));
        Assert.Throws<IOException>(() => reader.ReadSectorsWithErrorPointers(0, 1, audio, new byte[CdSector.ErrorPointerBytes]));
        Assert.Throws<IOException>(() => reader.ReadSectorsWithSubChannel(0, 1, audio, new byte[CdSector.SubChannelBytes]));
        Assert.Throws<IOException>(() => reader.ReadMediaCatalogNumber());
        Assert.Throws<IOException>(() => reader.ReadIsrc(2));
        Assert.Throws<IOException>(() => reader.ReadCdText());
        Assert.Throws<IOException>(() => reader.ReadTableOfContents());
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.ReadIsrc(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => reader.ReadIsrc(100));
    }
}
