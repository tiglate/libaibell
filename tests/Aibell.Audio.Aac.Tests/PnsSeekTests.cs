namespace Aibell.Audio.Aac.Tests;

/// <summary>
/// Seeking reproduces a decode from the start sample for sample on files that use perceptual noise substitution: the noise of each raw data
/// block is seeded by the block's place in the stream (ISO/IEC 14496-3 subclause 4.6.13.3 leaves the random generator open).
/// </summary>
[TestFixture]
public sealed class PnsSeekTests
{
    private static string Fixture(string folder, string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", folder, name);

    private static IAudioDecoder Open(string folder, string name)
    {
        Stream file = File.OpenRead(Fixture(folder, name));
        return Path.GetExtension(name) switch
        {
            ".aac" => AdtsAacDecoder.Open(file),
            ".latm" => LoasAacDecoder.Open(file),
            _ => Mp4AacDecoder.Open(file)
        };
    }

    private static float[] DecodeAll(IAudioDecoder decoder)
    {
        List<float> all = [];
        float[] buffer = new float[1000 * decoder.Channels];
        int got;
        while ((got = decoder.Read(buffer, 1000)) > 0) all.AddRange(buffer.AsSpan(0, got * decoder.Channels).ToArray());
        return [.. all];
    }

    [TestCase("aac-pce", "config_40.aac")]
    [TestCase("aac-pce", "config_40.m4a")]
    [TestCase("latm", "config_40.latm")]
    [TestCase("aac", "pns_22k_stereo.aac")]
    public void Seek_ReproducesTheNoiseOfADecodeFromTheStart(string folder, string name)
    {
        using IAudioDecoder decoder = Open(folder, name);
        float[] all = DecodeAll(decoder);
        int channels = decoder.Channels;
        long total = decoder.TotalFrames;
        float[] block = new float[600 * channels];
        foreach (long target in new long[] { 0, 1, 1023, 1024, 3000, total / 2, total / 3 + 17, total - 600, 2047, 0 })
        {
            Assert.That(decoder.Seek(target), Is.True);
            int got = decoder.Read(block, 600);
            Assert.That(got, Is.EqualTo((int)Math.Min(600, total - target)));
            Assert.That(block.AsSpan(0, got * channels).ToArray(), Is.EqualTo(all.AsSpan((int)target * channels, got * channels).ToArray()), $"frame {target}");
        }
    }

    [Test]
    public void TheFixturesUseNoiseSubstitution()
    {
        using AdtsAacDecoder pce = AdtsAacDecoder.Open(File.OpenRead(Fixture("aac-pce", "config_40.aac")));
        DecodeAll(pce);
        using AdtsAacDecoder pns = AdtsAacDecoder.Open(File.OpenRead(Fixture("aac", "pns_22k_stereo.aac")));
        DecodeAll(pns);
        Assert.That(pce.Statistics.NoiseBands, Is.GreaterThan(0));
        Assert.That(pns.Statistics.NoiseBands, Is.GreaterThan(0));
    }

    [Test]
    public void BlockSeeds_DifferFromBlockToBlock()
    {
        HashSet<uint> seeds = [.. Enumerable.Range(0, 10000).Select(i => AacDecoder.NoiseSeedFor(i))];
        Assert.That(seeds, Has.Count.EqualTo(10000));
    }
}
