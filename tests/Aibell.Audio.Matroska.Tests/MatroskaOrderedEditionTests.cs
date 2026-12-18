using static Aibell.Audio.Matroska.Tests.MatroskaBuilder;

namespace Aibell.Audio.Matroska.Tests;

/// <summary>Ordered editions (RFC 9559 section 20.1.3) played as a timeline of their own.</summary>
public class MatroskaOrderedEditionTests
{
    // 1 kHz mono 16-bit PCM whose frame i holds the value i, so every output frame says where it came from: 2000 frames in 10 blocks.
    private const int Rate = 1000, Length = 2000;

    private static byte[] UInt(ulong value) => [.. Enumerable.Range(0, 8).Select(i => (byte)(value >> (8 * (7 - i))))];

    private static byte[] Atom(ulong startMs, ulong? endMs, bool hidden = false, byte[]? linked = null, params byte[][] nested)
    {
        List<byte[]> body = [Element(0x73C4, UInt(startMs + 1)), Element(0x91, UInt(startMs * 1_000_000))];
        if (endMs is { } end) body.Add(Element(0x92, UInt(end * 1_000_000)));
        if (hidden) body.Add(Element(0x98, [1]));
        if (linked is not null) body.Add(Element(0x6E67, linked));
        body.AddRange(nested);
        return Element(0xB6, [.. body]);
    }

    private static byte[] Chapters(bool ordered, params byte[][] atoms) =>
        Element(0x1043A770, Element(0x45B9, [.. Element(0x45DB, [1]), .. Element(0x45DD, [(byte)(ordered ? 1 : 0)]), .. atoms.SelectMany(a => a)]));

    private static byte[] File(byte[]? chapters)
    {
        List<byte[]> frames = [];
        for (int block = 0; block < Length / 200; block++)
        {
            byte[] frame = new byte[400];
            for (int i = 0; i < 200; i++) BitConverter.TryWriteBytes(frame.AsSpan(2 * i), (short)(block * 200 + i));
            frames.Add(frame);
        }
        return new MatroskaBuilder
        {
            CodecId = "A_PCM/INT/LIT",
            CodecPrivate = [],
            Frames = frames,
            SamplingFrequency = Rate,
            Channels = 1,
            BitDepth = 16,
            DocType = "matroska",
            Chapters = chapters
        }.Build();
    }

    // The source frame each output frame came from.
    private static int[] Positions(IAudioDecoder decoder)
    {
        List<int> positions = [];
        float[] buffer = new float[333];
        int got;
        while ((got = decoder.Read(buffer, buffer.Length)) > 0) positions.AddRange(buffer.Take(got).Select(v => (int)Math.Round(v * 32768)));
        return [.. positions];
    }

    private static IEnumerable<int> Range(int start, int end) => Enumerable.Range(start, end - start);

    [Test]
    public void OrderedEdition_PlaysItsChaptersInStoredOrder()
    {
        // The second half, then the first 300 ms, then a stretch from the middle (hidden chapters play too).
        byte[] file = File(Chapters(true, Atom(1000, 2000), Atom(0, 300), Atom(500, 700, hidden: true)));
        using IAudioDecoder decoder = MatroskaDecoder.Open(new MemoryStream(file));
        int[] expected = [.. Range(1000, 2000), .. Range(0, 300), .. Range(500, 700)];
        Assert.That(decoder.TotalFrames, Is.EqualTo(expected.Length));
        Assert.That(Positions(decoder), Is.EqualTo(expected));
        // Seeks count on the timeline, into each chapter and across chapter boundaries.
        foreach (int target in new[] { 0, 999, 1000, 1150, 1299, 1300, 1499, 1500 })
        {
            Assert.That(decoder.Seek(target), Is.True, $"seek {target}");
            Assert.That(Positions(decoder), Is.EqualTo(expected[target..]), $"after seeking to {target}");
        }
        Assert.That(decoder.Seek(-1), Is.False);
        // Tags still come with it.
        Assert.That(decoder, Is.InstanceOf<IAudioTagSource>());
    }

    [Test]
    public void NestedChapters_PlayTheirLowestLevel_AndTheAudioEndCutsAChapter()
    {
        // Parent times are ignored (section 20.2.4); a chapter past the end of the audio is cut there.
        byte[] file = File(Chapters(true,
            Atom(0, 9999, nested: [Atom(100, 200), Atom(1900, 2500)]),
            Atom(400, 450)));
        using IAudioDecoder decoder = MatroskaDecoder.Open(new MemoryStream(file));
        Assert.That(Positions(decoder), Is.EqualTo(Range(100, 200).Concat(Range(1900, 2000)).Concat(Range(400, 450)).ToArray()));
    }

    [Test]
    public void OtherEditions_PlayAsStored()
    {
        int[] all = [.. Range(0, Length)];
        // Not ordered; ordered but turned down by the caller; ordered with a chapter of another Segment; ordered with a chapter without an end.
        foreach ((byte[] chapters, bool ordered) in new[]
        {
            (Chapters(false, Atom(1000, 2000), Atom(0, 300)), true),
            (Chapters(true, Atom(1000, 2000), Atom(0, 300)), false),
            (Chapters(true, Atom(1000, 2000), Atom(0, 300, linked: new byte[16])), true),
            (Chapters(true, Atom(1000, 2000), Atom(0, null)), true)
        })
        {
            using IAudioDecoder decoder = MatroskaDecoder.Open(new MemoryStream(File(chapters)), 0, null, ordered);
            Assert.That(decoder.TotalFrames, Is.EqualTo(Length));
            Assert.That(Positions(decoder), Is.EqualTo(all));
        }
        using IAudioDecoder plain = MatroskaDecoder.Open(new MemoryStream(File(null)));
        Assert.That(Positions(plain), Is.EqualTo(all));
        Assert.Throws<ArgumentOutOfRangeException>(() => MatroskaDecoder.Open(new MemoryStream(File(null)), -1, null, true));
    }

    [Test]
    public void ChaptersOutsideTheAudio_LeaveItAsStored()
    {
        using IAudioDecoder decoder = MatroskaDecoder.Open(new MemoryStream(File(Chapters(true, Atom(5000, 6000)))));
        Assert.That(decoder.TotalFrames, Is.EqualTo(Length));
    }
}
