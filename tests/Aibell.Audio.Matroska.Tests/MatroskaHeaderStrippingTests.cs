namespace Aibell.Audio.Matroska.Tests;

/// <summary>
/// Header stripping (RFC 9559, ContentCompAlgo 3) for the codecs that read their own packets: AAC, ALAC and TTA. Each test builds the same frames
/// twice, plain and with the bytes they share stripped, and requires the same samples from both.
/// </summary>
public class MatroskaHeaderStrippingTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", name);

    private static float[] DecodeAll(IAudioDecoder decoder)
    {
        using (decoder)
        {
            List<float> all = [];
            float[] buffer = new float[1000 * decoder.Channels];
            int frames;
            while ((frames = decoder.Read(buffer, 1000)) > 0) all.AddRange(buffer.AsSpan(0, frames * decoder.Channels).ToArray());
            return [.. all];
        }
    }

    private static (MatroskaTrack Track, List<byte[]> Frames) Frames(string name)
    {
        using FileStream stream = File.OpenRead(Fixture(name));
        MatroskaTrack track = MatroskaTrack.Read(stream);
        List<byte[]> frames = [];
        for (int i = 0; i < track.Offsets.Count; i++)
        {
            byte[] frame = new byte[track.Sizes[i]];
            stream.Seek(track.Offsets[i], SeekOrigin.Begin);
            stream.ReadExactly(frame);
            frames.Add(frame);
        }
        return (track, frames);
    }

    // The longest run of frames from `start` on whose first bytes agree, and the bytes all of them share (at least one, less than the shortest).
    private static (List<byte[]> Frames, byte[] Prefix) Shared(List<byte[]> frames, int start)
    {
        List<byte[]> run = [frames[start]];
        for (int i = start + 1; i < frames.Count && frames[i][0] == frames[start][0]; i++) run.Add(frames[i]);
        int length = 0, shortest = run.Min(f => f.Length);
        while (length + 1 < shortest && length < 8 && run.All(f => f[length] == run[0][length])) length++;
        return (run, run[0][..Math.Max(1, length)]);
    }

    private static MatroskaBuilder Builder(MatroskaTrack track, List<byte[]> frames, byte[] prefix) => new()
    {
        CodecId = track.CodecId,
        CodecPrivate = track.Private,
        Frames = frames,
        SamplingFrequency = track.SampleRate,
        Channels = track.Channels,
        BitDepth = track.BitDepth,
        StrippedPrefix = prefix,
    };

    private static void AssertSameAudio(MatroskaTrack track, List<byte[]> frames, byte[] prefix)
    {
        float[] plain = DecodeAll(MatroskaDecoder.Open(new MemoryStream(Builder(track, frames, []).Build())));
        float[] stripped = DecodeAll(MatroskaDecoder.Open(new MemoryStream(Builder(track, frames, prefix).Build())));
        Assert.That(plain, Is.Not.Empty);
        Assert.That(stripped, Is.EqualTo(plain));
    }

    [TestCase("matroska-codecs/alac_stereo.mka")]
    [TestCase("matroska-codecs/alac_6ch.mka")]
    public void Alac_EveryFrame_SharesItsElementHeader(string name)
    {
        (MatroskaTrack track, List<byte[]> frames) = Frames(name);
        (List<byte[]> run, byte[] prefix) = Shared(frames, 0);
        Assume.That(run, Has.Count.EqualTo(frames.Count), "every ALAC frame starts with the same element header");
        Assert.That(prefix, Has.Length.GreaterThanOrEqualTo(2));
        AssertSameAudio(track, frames, prefix);
        // And it is the fixture's own audio.
        float[] stripped = DecodeAll(MatroskaDecoder.Open(new MemoryStream(Builder(track, frames, prefix).Build())));
        float[] original = DecodeAll(MatroskaDecoder.Open(File.OpenRead(Fixture(name))));
        Assert.That(stripped, Is.EqualTo(original));
    }

    [TestCase("matroska-codecs/aac_stereo.mka", 1)]
    [TestCase("matroska-codecs/aac_6ch.mka", 1)]
    [TestCase("tta/stereo_44k_s16.mka", 0)]
    public void FramesWithASharedStart_DecodeAsWithoutStripping(string name, int start)
    {
        (MatroskaTrack track, List<byte[]> frames) = Frames(name);
        (List<byte[]> run, byte[] prefix) = Shared(frames, start);
        AssertSameAudio(track, run, prefix);
    }

    [Test]
    public void StrippedTta_Seeks()
    {
        (MatroskaTrack track, List<byte[]> frames) = Frames("tta/stereo_44k_s16.mka");
        (List<byte[]> run, byte[] prefix) = Shared(frames, 0);
        byte[] file = Builder(track, run, prefix).Build();
        float[] whole = DecodeAll(MatroskaDecoder.Open(new MemoryStream(file)));
        using IAudioDecoder decoder = MatroskaDecoder.Open(new MemoryStream(file));
        float[] buffer = new float[100 * decoder.Channels];
        Assert.That(decoder.Seek(1234), Is.True);
        int got = decoder.Read(buffer, 100);
        Assert.That(buffer.AsSpan(0, got * decoder.Channels).ToArray(), Is.EqualTo(whole.AsSpan(1234 * decoder.Channels, got * decoder.Channels).ToArray()));
    }
}
