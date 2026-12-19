using static Aibell.Audio.Core.Tests.MacResourceBuilder;

namespace Aibell.Audio.Core.Tests;

/// <summary>Classic Mac OS 'snd ' resources (<see cref="MacSoundResources"/>), built by <see cref="MacResourceBuilder"/>.</summary>
public class MacSoundResourcesTests
{
    private static float[] DecodeAll(IAudioDecoder decoder, int chunk = 1000)
    {
        List<float> all = [];
        float[] block = new float[decoder.Channels * chunk];
        int got;
        while ((got = decoder.Read(block, chunk)) > 0) all.AddRange(block.AsSpan(0, got * decoder.Channels).ToArray());
        return [.. all];
    }

    // MACE packets decoded on their own, as one stream.
    private static float[] MaceReference(int channels, bool sixToOne, byte[] data)
    {
        MaceCodec codec = new(channels, sixToOne, -1);
        codec.Seek(0);
        List<float> all = [];
        float[] block = new float[6 * channels];
        for (int at = 0; at + codec.BlockBytes <= data.Length; at += codec.BlockBytes)
        {
            codec.Load(data.AsSpan(at, codec.BlockBytes));
            all.AddRange(block.AsSpan(0, codec.Take(block, 6) * channels).ToArray());
        }
        return [.. all];
    }

    private static byte[] Random(int seed, int bytes)
    {
        byte[] data = new byte[bytes];
        new Random(seed).NextBytes(data);
        return data;
    }

    [Test]
    public void StandardHeader_IsMono8BitOffsetBinary_InBothFormats()
    {
        byte[] samples = [0x80, 0xFF, 0x00, 0xC0];
        float[] expected = [0, 127 / 128f, -1, 0.5f];
        foreach (byte[] resource in new[] { Format1(Standard(samples)), Format2(Standard(samples)) })
        {
            using IAudioDecoder decoder = MacSoundResources.OpenResource(resource);
            Assert.That((decoder.SampleRate, decoder.Channels, decoder.TotalFrames), Is.EqualTo((22255, 1, 4L)));
            Assert.That(DecodeAll(decoder), Is.EqualTo(expected));
        }
        // A length past the data plays the data there is.
        byte[] cut = Format2(Standard(samples));
        cut[18] = 0x10;
        Assert.That(DecodeAll(MacSoundResources.OpenResource(cut)), Is.EqualTo(expected));
    }

    [Test]
    public void ExtendedHeader_ReadsWiderSamplesAsTwosComplement()
    {
        // 16-bit stereo, big-endian two's complement (against the book's offset binary, as such resources are written).
        byte[] stereo16 = [0x40, 0x00, 0xC0, 0x00, 0x7F, 0xFF, 0x80, 0x00];
        using IAudioDecoder decoder = MacSoundResources.OpenResource(Format1(Extended(2, 16, 2, stereo16, 0xAC440000)));
        Assert.That((decoder.SampleRate, decoder.Channels, decoder.TotalFrames), Is.EqualTo((44100, 2, 2L)));
        Assert.That(DecodeAll(decoder), Is.EqualTo(new[] { 0.5f, -0.5f, 32767 / 32768f, -1f }));

        // 24-bit mono; numFrames shorter than the data ends the sound there.
        using IAudioDecoder wide = MacSoundResources.OpenResource(Format1(Extended(1, 24, 1, [0x20, 0x00, 0x00, 0xFF, 0xFF, 0xFF])));
        Assert.That(DecodeAll(wide), Is.EqualTo(new[] { 0.25f }));

        // 8 bits in an extended header stay offset binary.
        using IAudioDecoder narrow = MacSoundResources.OpenResource(Format1(Extended(2, 8, 100, [0x80, 0x40])));
        Assert.That((narrow.TotalFrames, DecodeAll(narrow)), Is.EqualTo((1L, new[] { 0f, -0.5f })));
    }

    [TestCase(1, "MAC3", -1, false)]
    [TestCase(2, "MAC3", 3, false)]
    [TestCase(1, "MAC6", 4, true)]
    [TestCase(2, "MAC6", -1, true)]
    public void CompressedHeader_DecodesMace(int channels, string format, int compressionId, bool sixToOne)
    {
        int block = (sixToOne ? 1 : 2) * channels;
        byte[] packets = Random(channels * 7 + compressionId, 3000 * block);
        float[] expected = MaceReference(channels, sixToOne, packets);
        // numFrames as a count of packets, and as a count of samples (more than the data holds): both play every packet.
        foreach (long numFrames in new long[] { 3000, 3000 * 6 })
        {
            using IAudioDecoder decoder = MacSoundResources.OpenResource(Format1(Compressed(channels, numFrames, format, compressionId, packets)));
            Assert.That((decoder.Channels, decoder.TotalFrames), Is.EqualTo((channels, 3000L * 6)));
            Assert.That(DecodeAll(decoder, 777), Is.EqualTo(expected));
            foreach (long target in new long[] { 0, 5, 6, 1000, 17_000, 3000 * 6 - 1 })
            {
                Assert.That(decoder.Seek(target), Is.True);
                Assert.That(DecodeAll(decoder, 500), Is.EqualTo(expected[(int)(target * channels)..]), $"seek {target}");
            }
            Assert.That(decoder.Seek(3000 * 6 + 1), Is.False);
        }
        // A smaller numFrames, as packets, ends the sound early.
        using IAudioDecoder shorter = MacSoundResources.OpenResource(Format1(Compressed(channels, 100, format, compressionId, packets)));
        Assert.That(shorter.TotalFrames, Is.EqualTo(600));
    }

    [Test]
    public void CompressedHeader_NotCompressed_IsPcm()
    {
        using IAudioDecoder decoder = MacSoundResources.OpenResource(Format1(Compressed(1, 2, "NONE", -1, [0x40, 0x00, 0xC0, 0x00], sampleSize: 16)));
        Assert.That(DecodeAll(decoder), Is.EqualTo(new[] { 0.5f, -0.5f }));
    }

    [Test]
    public void ResourceForks_AreFoundInEveryWrapper()
    {
        byte[] mace = Random(5, 600);
        byte[] fork = Fork(
            ("STR ", 128, "not a sound", [3, (byte)'a', (byte)'b', (byte)'c']),
            ("snd ", 1, "Simple Beep", Beep()),
            ("snd ", 8192, "Wild Eep", Format1(Compressed(1, 300, "MAC3", -1, mace))),
            ("snd ", -16000, null, Format2(Standard([0x80, 0x90]))));
        float[] expected = MaceReference(1, false, mace);
        foreach ((string what, byte[] file) in new[] { ("bare", fork), ("AppleDouble", AppleFile(fork)), ("AppleSingle", AppleFile(fork, single: true)), ("MacBinary", MacBinary(fork)) })
        {
            IReadOnlyList<MacSoundResource> sounds = MacSoundResources.List(new MemoryStream(file));
            Assert.That(sounds, Is.EqualTo(new[] { new MacSoundResource(1, "Simple Beep"), new MacSoundResource(8192, "Wild Eep"), new MacSoundResource(-16000, null) }), what);
            // The beep holds no sampled sound: the first resource that does is played.
            using (IAudioDecoder first = MacSoundResources.Open(new MemoryStream(file))) Assert.That(DecodeAll(first), Is.EqualTo(expected), what);
            using (IAudioDecoder byId = MacSoundResources.Open(new MemoryStream(file), -16000)) Assert.That(byId.TotalFrames, Is.EqualTo(2), what);
            Assert.Throws<NotSupportedException>(() => MacSoundResources.Open(new MemoryStream(file), 1), what);
            Assert.Throws<ArgumentException>(() => MacSoundResources.Open(new MemoryStream(file), 2), what);
            Assert.That(MacSoundResources.Sniff(file), Is.EqualTo(what != "bare"), what);
        }
        Assert.That(AudioSniffer.Detect(AppleFile(fork).AsSpan(0, AudioSniffer.HeadLength)), Is.EqualTo(AudioContainer.MacResource));
        Assert.That(AudioSniffer.Detect(MacBinary(fork).AsSpan(0, AudioSniffer.HeadLength)), Is.EqualTo(AudioContainer.Unknown));
        Assert.That(MacSoundResources.List(new MemoryStream(Fork(("STR ", 1, null, [0])))), Is.Empty);
        Assert.Throws<NotSupportedException>(() => MacSoundResources.Open(new MemoryStream(Fork(("STR ", 1, null, [0])))));
    }

    [Test]
    public void DamagedOrUnsupportedResources_AreRefused()
    {
        Assert.Throws<NotSupportedException>(() => MacSoundResources.OpenResource(Format2(Standard([0x80], samplePtr: 0x1000))));
        Assert.Throws<NotSupportedException>(() => MacSoundResources.OpenResource([0, 3, 0, 0, 0, 0]));
        Assert.Throws<NotSupportedException>(() => MacSoundResources.OpenResource(Beep()));
        Assert.Throws<NotSupportedException>(() => MacSoundResources.OpenResource(Format1(Compressed(1, 10, "ACE2", -1, new byte[20]))));
        Assert.Throws<NotSupportedException>(() => MacSoundResources.OpenResource(Format1(Compressed(1, 10, "MAC3", 7, new byte[20]))));
        Assert.Throws<NotSupportedException>(() => MacSoundResources.OpenResource(Format1(Compressed(3, 10, "MAC3", -1, new byte[60]))));
        // A data-offset-less bufferCmd points at memory, not into the resource.
        Assert.Throws<NotSupportedException>(() => MacSoundResources.OpenResource(Format1(Standard([0x80]), command: 0x0051)));
        Assert.Throws<InvalidDataException>(() => MacSoundResources.OpenResource([0, 1]));
        Assert.Throws<InvalidDataException>(() => MacSoundResources.OpenResource(Format1(Standard([0x80])).AsSpan(0, 20)));
        Assert.Throws<InvalidDataException>(() => MacSoundResources.OpenResource(Format1(Extended(0, 16, 1, [0, 0]))));
        Assert.Throws<InvalidDataException>(() => MacSoundResources.OpenResource(Format1(Extended(1, 40, 1, [0, 0, 0, 0, 0]))));
        Assert.Throws<InvalidDataException>(() => MacSoundResources.OpenResource(Format2(Standard([0x80], rate: 0))));
        Assert.Throws<InvalidDataException>(() => MacSoundResources.List(new MemoryStream(new byte[40])));
        Assert.Throws<InvalidDataException>(() => MacSoundResources.List(new MemoryStream(AppleFile(Fork())[..30])));
        Assert.Throws<ArgumentNullException>(() => MacSoundResources.List(null!));
        Assert.That(MacSoundResources.Sniff("FORM\0\0\0\0AIFF"u8), Is.False);
    }

    [Test]
    public void Read_AllocatesNothing()
    {
        using IAudioDecoder mace = MacSoundResources.OpenResource(Format1(Compressed(2, 4000, "MAC3", -1, Random(9, 16000))));
        using IAudioDecoder pcm = MacSoundResources.OpenResource(Format1(Extended(2, 16, 4000, Random(10, 16000))));
        float[] buffer = new float[2 * 512];
        foreach (IAudioDecoder decoder in new[] { mace, pcm })
        {
            decoder.Read(buffer, 512);
            Assert.That(Allocations(() => decoder.Read(buffer, 512)), Is.Zero);
        }
    }

    private static long Allocations(Action body)
    {
        long least = long.MaxValue;
        for (int i = 0; i < 3 && least > 0; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            body();
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        return least;
    }
}
