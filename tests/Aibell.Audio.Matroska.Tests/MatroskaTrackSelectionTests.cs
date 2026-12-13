using Aibell.Audio.Flac;
using Aibell.Audio.Opus;

namespace Aibell.Audio.Matroska.Tests;

public class MatroskaTrackSelectionTests
{
    private static string Fixture(string name) => Path.Combine(TestContext.CurrentContext.TestDirectory, "fixtures", "matroska-codecs", name);

    private static float[] DecodeAll(IAudioDecoder decoder)
    {
        List<float> all = [];
        float[] buffer = new float[4096 * decoder.Channels];
        int frames;
        while ((frames = decoder.Read(buffer, 4096)) > 0) all.AddRange(buffer.AsSpan(0, frames * decoder.Channels).ToArray());
        return [.. all];
    }

    [Test]
    public void GetAudioTracks_ListsEveryAudioTrack_AndRestoresThePosition()
    {
        using FileStream file = File.OpenRead(Fixture("multitrack.mka"));
        IReadOnlyList<MatroskaAudioTrack> tracks = MatroskaDecoder.GetAudioTracks(file);
        Assert.That(file.Position, Is.Zero);
        Assert.That(tracks.Select(t => t.Number), Is.EqualTo(new long[] { 1, 2, 3 }));
        Assert.That(tracks.Select(t => t.CodecId), Is.EqualTo(new[] { "A_AC3", "A_OPUS", "A_FLAC" }));
        Assert.That(tracks.Select(t => t.IsSupported), Is.EqualTo(new[] { false, true, true }));
        Assert.That(tracks.Select(t => t.IsDefault), Is.EqualTo(new[] { false, true, false }));
        Assert.That(tracks[2].Language, Is.EqualTo("fre"));
        Assert.That(tracks[1].Language, Is.EqualTo("eng"));
        Assert.That(tracks[2].Name, Is.EqualTo("Commentary"));
        Assert.That(tracks.All(t => t.IsEnabled), Is.True);
        Assert.That(tracks[2].SampleRate, Is.EqualTo(48000));
        Assert.That(tracks[2].Channels, Is.EqualTo(1));
    }

    [Test]
    public void Open_TakesTheFirstSupportedTrack()
    {
        using IAudioDecoder decoder = MatroskaDecoder.Open(File.OpenRead(Fixture("multitrack.mka")));
        using OggOpusDecoder reference = OggOpusDecoder.Open(File.OpenRead(Path.Combine(TestContext.CurrentContext.TestDirectory, "fixtures", "generated", "fixture.opus")));
        Assert.That(DecodeAll(decoder), Is.EqualTo(DecodeAll(reference)));
    }

    [Test]
    public void Open_WithANumber_PlaysThatTrack()
    {
        using IAudioDecoder decoder = MatroskaDecoder.Open(File.OpenRead(Fixture("multitrack.mka")), 3);
        using FlacDecoder reference = FlacDecoder.Open(File.OpenRead(Path.Combine(TestContext.CurrentContext.TestDirectory, "fixtures", "generated", "fixture.flac")));
        Assert.That(DecodeAll(decoder), Is.EqualTo(DecodeAll(reference)));
    }

    [Test]
    public void Open_WithABadNumber_Throws_AndTheCallerKeepsTheStream()
    {
        using FileStream file = File.OpenRead(Fixture("multitrack.mka"));
        Assert.Throws<NotSupportedException>(() => MatroskaDecoder.Open(file, 1), "AC-3 is not decoded");
        file.Position = 0;
        Assert.Throws<ArgumentException>(() => MatroskaDecoder.Open(file, 9));
        file.Position = 0;
        Assert.Throws<ArgumentOutOfRangeException>(() => MatroskaDecoder.Open(file, 0));
        Assert.That(file.CanRead, Is.True);
    }

    [Test]
    public void GetAudioTracks_RefusesWhatItCannotRead()
    {
        Assert.Throws<ArgumentNullException>(() => MatroskaDecoder.GetAudioTracks(null!));
        Assert.Throws<NotSupportedException>(() => MatroskaDecoder.GetAudioTracks(new MemoryStream([.. "RIFF"u8, .. new byte[60]])), "not an EBML document");
        Assert.Throws<InvalidDataException>(() => MatroskaDecoder.GetAudioTracks(new MemoryStream(new byte[64])), "zeros are not an element ID");
        using FileStream single = File.OpenRead(Fixture("flac_stereo.mka"));
        Assert.That(MatroskaDecoder.GetAudioTracks(single).Single().CodecId, Is.EqualTo("A_FLAC"));
    }
}
