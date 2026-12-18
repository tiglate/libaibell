using System.Buffers.Binary;
using System.Text;

namespace Aibell.Audio.Dsd.Tests;

/// <summary>The DSDIFF edited master information (DSDIFF 1.5, 3.7): markers and the edited master ID.</summary>
public class DffMarkerTests
{
    private const int Rate = DsdTestFiles.Dsd64;

    private static byte[][] Bits() => DsdTestFiles.Modulate(Rate, 2, 65536, (c, t) => 0.25 * Math.Sin(2 * Math.PI * 1000 * t));

    private static byte[] Chunk(string id, byte[] data)
    {
        byte[] header = new byte[12];
        Encoding.ASCII.GetBytes(id).CopyTo(header, 0);
        BinaryPrimitives.WriteInt64BigEndian(header.AsSpan(4), data.Length);
        return [.. header, .. data, .. data.Length % 2 == 1 ? new byte[1] : []];
    }

    // hours, minutes, seconds, samples: the time stamp ABSS and MARK share.
    private static byte[] Time(int hours, int minutes, int seconds, uint samples)
    {
        byte[] time = new byte[8];
        BinaryPrimitives.WriteUInt16BigEndian(time, (ushort)hours);
        (time[2], time[3]) = ((byte)minutes, (byte)seconds);
        BinaryPrimitives.WriteUInt32BigEndian(time.AsSpan(4), samples);
        return time;
    }

    private static byte[] Mark((int H, int M, int S, uint Samples) time, int offset, int type, int channel, int flags, string text, uint? count = null)
    {
        byte[] fields = new byte[14];
        BinaryPrimitives.WriteInt32BigEndian(fields, offset);
        BinaryPrimitives.WriteUInt16BigEndian(fields.AsSpan(4), (ushort)type);
        BinaryPrimitives.WriteUInt16BigEndian(fields.AsSpan(6), (ushort)channel);
        BinaryPrimitives.WriteUInt16BigEndian(fields.AsSpan(8), (ushort)flags);
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        BinaryPrimitives.WriteUInt32BigEndian(fields.AsSpan(10), count ?? (uint)bytes.Length);
        return Chunk("MARK", [.. Time(time.H, time.M, time.S, time.Samples), .. fields, .. bytes]);
    }

    // Appends chunks inside the FRM8 form and fixes its size.
    private static byte[] WithChunks(byte[] dff, params byte[][] chunks)
    {
        byte[] file = [.. dff, .. chunks.SelectMany(c => c)];
        BinaryPrimitives.WriteInt64BigEndian(file.AsSpan(4), file.Length - 12);
        return file;
    }

    private static byte[] Diin(params byte[][] chunks) => Chunk("DIIN", [.. chunks.SelectMany(c => c)]);

    [Test]
    public void MarkersAndTheEditedMasterId_AreRead_RelativeToTheAbsoluteStartTime()
    {
        // The sound data starts at 10:00:01:0; a marker's time is absolute.
        byte[] dff = DsdTestFiles.Dff(Rate, Bits(), properties: Chunk("ABSS", Time(10, 0, 1, 0)));
        byte[] file = WithChunks(dff, Diin(
            Chunk("EMID", "studio-7 2026-12-17"u8.ToArray()),
            Chunk("DITI", [0, 0, 0, 5, .. "Title"u8]),
            Mark((10, 0, 1, 0), 0, 2, 0, 0, ""),
            Mark((10, 0, 1, 3200), -64, 0, 0, 0x100, "One"),
            Mark((10, 0, 1, 64000), 33, 4, 2, 0, "Chorus"),
            Mark((10, 0, 2, 0), 0, 1, 0, 0, "End")));
        using DffDecoder decoder = DffDecoder.Open(new MemoryStream(file));
        Assert.Multiple(() =>
        {
            Assert.That(decoder.EditedMasterId.ToArray(), Is.EqualTo("studio-7 2026-12-17"u8.ToArray()));
            Assert.That(decoder.Tags.Title, Is.EqualTo("Title"));
            Assert.That(decoder.Markers, Is.EqualTo(new[]
            {
                new DffMarker(DffMarkerType.ProgramStart, 0, 0, 0, 0, null),
                new DffMarker(DffMarkerType.TrackStart, 3136, 98, 0, 0x100, "One"),
                new DffMarker(DffMarkerType.Index, 64033, 2001, 2, 0, "Chorus"),
                new DffMarker(DffMarkerType.TrackStop, Rate, Rate / 32, 0, 0, "End"),
            }));
        });
    }

    [Test]
    public void WithoutAbsoluteStartTime_TheSoundDataStartsAtMidnight_AndAnEarlierMarkerIsPastMidnight()
    {
        using (DffDecoder decoder = DffDecoder.Open(new MemoryStream(WithChunks(DsdTestFiles.Dff(Rate, Bits()), Diin(Mark((0, 0, 1, 64), 0, 4, 0, 0, ""))))))
            Assert.That(decoder.Markers.Single().DsdSample, Is.EqualTo(Rate + 64L));

        // 65536 DSD samples of sound starting 16 samples before midnight: a marker at 00:00:00:00 is within them.
        byte[] late = DsdTestFiles.Dff(Rate, Bits(), properties: Chunk("ABSS", Time(23, 59, 59, Rate - 16)));
        using (DffDecoder wrapped = DffDecoder.Open(new MemoryStream(WithChunks(late, Diin(Mark((0, 0, 0, 0), 0, 0, 0, 0, ""))))))
            Assert.That(wrapped.Markers.Single().DsdSample, Is.EqualTo(16));

        // A marker a second before a 10:00:00 start is not a day later: it stays before the sound data.
        byte[] morning = DsdTestFiles.Dff(Rate, Bits(), properties: Chunk("ABSS", Time(10, 0, 0, 0)));
        using DffDecoder early = DffDecoder.Open(new MemoryStream(WithChunks(morning, Diin(Mark((9, 59, 59, 0), 0, 0, 0, 0, "")))));
        Assert.That(early.Markers.Single().DsdSample, Is.EqualTo(-Rate));
    }

    [Test]
    public void MarkerChannels_FollowTheDecodersChannelOrder()
    {
        // The file stores the right channel first; the decoder puts it second.
        byte[] dff = DsdTestFiles.Dff(Rate, Bits(), ["SRGT", "SLFT"]);
        byte[] file = WithChunks(dff, Diin(Mark((0, 0, 0, 0), 0, 4, 1, 0, ""), Mark((0, 0, 0, 0), 0, 4, 2, 0, "")));
        using DffDecoder decoder = DffDecoder.Open(new MemoryStream(file));
        Assert.That(decoder.Markers.Select(m => m.Channel), Is.EqualTo(new[] { 2, 1 }));
    }

    [Test]
    public void DamagedMarkers_AreLeftOut_OrLoseTheirText()
    {
        byte[] file = WithChunks(DsdTestFiles.Dff(Rate, Bits()), Diin(
            Chunk("MARK", new byte[21]),
            Mark((0, 0, 0, 0), 0, 4, 3, 0, "no channel 3"),
            Mark((0, 0, 0, 0), -33, 7, 0, 0, "abc", count: 99),
            [.. "MARK"u8, 0, 0, 0, 0, 0, 0, 1, 0]));
        using DffDecoder decoder = DffDecoder.Open(new MemoryStream(file));
        Assert.Multiple(() =>
        {
            Assert.That(decoder.Markers, Is.EqualTo(new[] { new DffMarker((DffMarkerType)7, -33, -2, 0, 0, null) }));
            Assert.That(decoder.EditedMasterId.IsEmpty, Is.True);
        });
    }

    [Test]
    public void AFileWithout_HasNoMarkers()
    {
        using DffDecoder decoder = DffDecoder.Open(new MemoryStream(DsdTestFiles.Dff(Rate, Bits())));
        Assert.That((decoder.Markers.Count, decoder.EditedMasterId.Length), Is.EqualTo((0, 0)));
    }

    [Test]
    public void DstFiles_HaveTheirMarkersToo()
    {
        byte[] plainFrame = [0x00, .. new byte[2 * (Rate / 75 / 8)]];
        byte[] dst = DsdTestFiles.DstDff(Rate, 2, [plainFrame, plainFrame]);
        using DffDecoder decoder = DffDecoder.Open(new MemoryStream(WithChunks(dst, Diin(Chunk("EMID", "x"u8.ToArray()), Mark((0, 0, 0, 640), 0, 0, 0, 0, "")))));
        Assert.Multiple(() =>
        {
            Assert.That(decoder.Markers.Single().Frame, Is.EqualTo(20));
            Assert.That(decoder.EditedMasterId.ToArray(), Is.EqualTo("x"u8.ToArray()));
        });
    }
}
