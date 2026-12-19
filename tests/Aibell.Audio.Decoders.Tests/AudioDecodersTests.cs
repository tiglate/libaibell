using Aibell.Audio.Aac;
using Aibell.Audio.Aiff;
using Aibell.Audio.Alac;
using Aibell.Audio.Au;
using Aibell.Audio.Caf;
using Aibell.Audio.Dsd;
using Aibell.Audio.Dsd.Tests;
using Aibell.Audio.Flac;
using Aibell.Audio.Midi;
using Aibell.Audio.Mp3;
using Aibell.Audio.Opus;
using Aibell.Audio.Spc;
using Aibell.Audio.Spc.Tests;
using Aibell.Audio.Tests;
using Aibell.Audio.Tta;
using Aibell.Audio.Vorbis;
using Aibell.Audio.Wav;
using Aibell.Audio.Wma;

namespace Aibell.Audio.Decoders.Tests;

public class AudioDecodersTests
{
    private static string Fixture(string path) => Path.Combine(TestContext.CurrentContext.TestDirectory, "fixtures", path);

    private static void AssertPlays(IAudioDecoder decoder)
    {
        float[] buffer = new float[1024 * decoder.Channels];
        Assert.That(decoder.Read(buffer, 1024), Is.GreaterThan(0));
    }

    [TestCase("generated/fixture.wav", typeof(WavDecoder))]
    [TestCase("generated/fixture.flac", typeof(FlacDecoder))]
    [TestCase("generated/fixture.mp3", typeof(Mp3Decoder))]
    [TestCase("generated/fixture.ogg", typeof(VorbisDecoder))]
    [TestCase("generated/fixture.opus", typeof(OggOpusDecoder))]
    [TestCase("generated/fixture.m4a", typeof(Mp4AacDecoder))]
    [TestCase("flac/s16_mono_8k.oga", typeof(OggFlacDecoder))]
    [TestCase("aac/ms_22k_stereo.aac", typeof(AdtsAacDecoder))]
    [TestCase("latm/ms_22k_stereo.latm", typeof(LoasAacDecoder))]
    [TestCase("alac/s16_stereo_44k.m4a", typeof(AlacDecoder))]
    [TestCase("alac/s16_mono_8k.caf", typeof(CafTrack))]
    [TestCase("gsm/tone_8k.aifc", typeof(AiffDecoder))]
    [TestCase("tta/id3v2-mono16-impulse.tta", typeof(TtaDecoder))]
    [TestCase("au/g721_mono_8k.au", typeof(AuDecoder))]
    [TestCase("wma/v2_stereo_44k_128.wma", typeof(WmaDecoder))]
    public void Open_PicksTheDecoderOfTheFormat(string path, Type expected)
    {
        using IAudioDecoder decoder = AudioDecoders.Open(Fixture(path));
        Assert.That(decoder, Is.TypeOf(expected));
        AssertPlays(decoder);
    }

    [Test]
    public void Open_LoasWhoseConfigurationChanges_CanFollowTheChange()
    {
        // Two LOAS files one after the other: 22.05 kHz stereo, then 4.0. The dispatcher's decoder passes FollowFormatChanges through.
        string folder = Path.Combine(TestContext.CurrentContext.TestDirectory, "fixtures", "latm");
        byte[] chained = [.. File.ReadAllBytes(Path.Combine(folder, "ms_22k_stereo.latm")), .. File.ReadAllBytes(Path.Combine(folder, "config_40.latm"))];
        using IAudioDecoder decoder = AudioDecoders.Open(new MemoryStream(chained));
        Assert.That(decoder.FollowFormatChanges(), Is.True);
        float[] buffer = new float[1024 * 8];
        while (decoder.Read(buffer, 1024) > 0)
        {
        }
        Assert.That((decoder.FormatVersion, decoder.Channels), Is.EqualTo((1, 4)));
        Assert.That(decoder.Read(buffer, 1024), Is.GreaterThan(0));
    }

    [Test]
    public void Open_PlaysMacSoundResources_FromAppleDoubleAndMacBinary()
    {
        byte[] fork = Core.Tests.MacResourceBuilder.Fork(("snd ", 128, "Quack", Core.Tests.MacResourceBuilder.Format2(Core.Tests.MacResourceBuilder.Standard([0x80, 0xC0, 0x40]))));
        foreach (byte[] file in new[] { Core.Tests.MacResourceBuilder.AppleFile(fork), Core.Tests.MacResourceBuilder.MacBinary(fork) })
        {
            using IAudioDecoder decoder = AudioDecoders.Open(new MemoryStream(file));
            float[] samples = new float[8];
            Assert.That((decoder.SampleRate, decoder.Channels, decoder.Read(samples, 8)), Is.EqualTo((22255, 1, 3)));
            Assert.That(samples[..3], Is.EqualTo(new[] { 0f, 0.5f, -0.5f }));
        }
    }

    [Test]
    public void Open_PlaysMatroska()
    {
        // MatroskaDecoder.Open returns the decoder of the track's codec.
        using IAudioDecoder decoder = AudioDecoders.Open(Fixture("matroska-codecs/flac_stereo.mka"));
        Assert.That(decoder.Channels, Is.EqualTo(2));
        AssertPlays(decoder);
    }

    [TestCase("caf/s16le_stereo_44k.caf", 44100)]
    [TestCase("caf/ima4_stereo_44k.caf", 44100)]
    [TestCase("caf/mp3_stereo_44k.caf", 44100)]
    [TestCase("caf/flac_stereo_44k.caf", 44100)]
    [TestCase("caf/opus_stereo_48k.caf", 48000)]
    public void Open_PlaysCafFilesOfEveryCodec(string path, int rate)
    {
        using IAudioDecoder decoder = AudioDecoders.Open(Fixture(path));
        Assert.That((decoder.SampleRate, decoder.Channels), Is.EqualTo((rate, 2)));
        AssertPlays(decoder);
    }

    [TestCase("gsm/sine_8k.gsm")]
    [TestCase("gsm/tone_8k.mov")]
    [TestCase("qcelp/mixed.qcp")]
    [TestCase("qcelp/sqcp.3g2")]
    [TestCase("qcelp/mp4a.3g2")]
    public void Open_PlaysGsmAndQcelpFiles(string path)
    {
        using IAudioDecoder decoder = AudioDecoders.Open(Fixture(path));
        Assert.That((decoder.SampleRate, decoder.Channels), Is.EqualTo((8000, 1)));
        AssertPlays(decoder);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Open_PlaysMaceInQuickTime(bool ftyp)
    {
        byte[] packets = new byte[4 * 1000];
        new Random(1).NextBytes(packets);
        byte[] movie = Aibell.Audio.Core.Tests.QuickTimeMaceBuilder.Build("MAC3", 2, 22050, packets, true, 4 * 256, ftyp: ftyp);
        using IAudioDecoder decoder = AudioDecoders.Open(new MemoryStream(movie));
        Assert.That((decoder.Channels, decoder.SampleRate, decoder.TotalFrames), Is.EqualTo((2, 22050, 6000L)));
    }

    [Test]
    public void Open_PlaysDsdFiles()
    {
        byte[][] bits = DsdTestFiles.Modulate(2_822_400, 2, 28_224 * 4, (c, t) => 0.3 * Math.Sin(2 * Math.PI * 1000 * t));
        using (IAudioDecoder dsf = AudioDecoders.Open(new MemoryStream(DsdTestFiles.Dsf(2_822_400, bits)))) Assert.That(dsf, Is.TypeOf<DsfDecoder>());
        using IAudioDecoder dff = AudioDecoders.Open(new MemoryStream(DsdTestFiles.Dff(2_822_400, bits)));
        Assert.That(dff, Is.TypeOf<DffDecoder>());
    }

    [Test]
    public void Open_ReadsMidiAndSpcWholeAndReleasesTheStream()
    {
        byte[] midi = [.. "MThd"u8, 0, 0, 0, 6, 0, 0, 0, 1, 0, 96, .. "MTrk"u8, 0, 0, 0, 4, 0, 0xFF, 0x2F, 0];
        MemoryStream midiStream = new(midi);
        using (IAudioDecoder decoder = AudioDecoders.Open(midiStream)) Assert.That(decoder, Is.TypeOf<MidiDecoder>());
        Assert.That(midiStream.CanRead, Is.False);

        MemoryStream spcStream = new(SpcBuilder.SquareVoice().Build());
        using (IAudioDecoder decoder = AudioDecoders.Open(spcStream))
        {
            Assert.That(decoder, Is.TypeOf<SpcDecoder>());
            AssertPlays(decoder);
        }
        Assert.That(spcStream.CanRead, Is.False);
    }

    [Test]
    public void Open_PassesOnTheTtaPasswordException()
    {
        Assert.Throws<AudioPasswordException>(() => AudioDecoders.Open(Fixture("tta/encrypted-stereo16.tta")));
    }

    [TestCase("aac-cbcs.m4a", "aac.m4a", typeof(Mp4AacDecoder))]
    [TestCase("alac-cenc-ffmpeg.m4a", "alac.m4a", typeof(AlacDecoder))]
    [TestCase("opus-cenc-ffmpeg.mp4", "opus.mp4", typeof(PacketTrackDecoder))]
    public void Open_DecryptsEncryptedMp4WithTheKeys(string encryptedName, string clearName, Type type)
    {
        using IAudioDecoder clear = AudioDecoders.Open(Fixture("mp4-encrypted/" + clearName));
        using IAudioDecoder encrypted = AudioDecoders.Open(Fixture("mp4-encrypted/" + encryptedName), EncryptedMp4Fixtures.Keys());
        Assert.That(encrypted, Is.TypeOf(type));
        Assert.That(EncryptedMp4Fixtures.ReadAll(encrypted), Is.EqualTo(EncryptedMp4Fixtures.ReadAll(clear)));
    }

    [Test]
    public void Open_DecryptsEncryptedMatroskaWithTheKeys()
    {
        using IAudioDecoder clear = AudioDecoders.Open(Fixture("matroska-codecs/flac_stereo.mka"));
        using IAudioDecoder encrypted = AudioDecoders.Open(Fixture("matroska-encrypted/mka-flac.mka"), EncryptedMp4Fixtures.Keys());
        Assert.That(EncryptedMp4Fixtures.ReadAll(encrypted), Is.EqualTo(EncryptedMp4Fixtures.ReadAll(clear)));
        AudioKeyException? error = Assert.Throws<AudioKeyException>(() => AudioDecoders.Open(Fixture("matroska-encrypted/mka-flac.mka")));
        Assert.That(error!.KeyId, Is.EqualTo(EncryptedMp4Fixtures.KeyId));
        using FileStream stream = File.OpenRead(Fixture("matroska-encrypted/mka-flac.mka"));
        Assert.Throws<AudioKeyException>(() => AudioDecoders.Open(stream, new AudioDecryptionKeys()));
        Assert.That(stream.Position, Is.Zero, "a failed open leaves the stream where it was");
    }

    [TestCase("aac-cbcs.m4a")]
    [TestCase("alac-cenc-ffmpeg.m4a")]
    [TestCase("opus-cenc-ffmpeg.mp4")]
    public void Open_PassesOnTheMissingKeyException(string name)
    {
        // Not a NotSupportedException: the MP4 candidates must not swallow it and report a file without audio.
        AudioKeyException? error = Assert.Throws<AudioKeyException>(() => AudioDecoders.Open(Fixture("mp4-encrypted/" + name)));
        Assert.That(error!.KeyId, Is.EqualTo(EncryptedMp4Fixtures.KeyId));
        using FileStream stream = File.OpenRead(Fixture("mp4-encrypted/" + name));
        Assert.Throws<AudioKeyException>(() => AudioDecoders.Open(stream, new AudioDecryptionKeys()));
        Assert.That(stream.Position, Is.Zero, "a failed open leaves the stream where it was");
    }

    [Test]
    public void Open_StartsWhereTheStreamIsPositioned()
    {
        byte[] flac = File.ReadAllBytes(Fixture("generated/fixture.flac"));
        MemoryStream stream = new([.. new byte[100], .. flac]) { Position = 100 };
        using IAudioDecoder decoder = AudioDecoders.Open(stream);
        Assert.That(decoder, Is.TypeOf<FlacDecoder>());
    }

    [Test]
    public void Open_LeavesARefusedStreamToTheCaller()
    {
        MemoryStream stream = new(new byte[3000]) { Position = 10 };
        Assert.Catch(() => AudioDecoders.Open(stream));
        Assert.That(stream.CanRead, Is.True);
        Assert.That(stream.Position, Is.EqualTo(10));
    }

    [Test]
    public void Open_RefusesWhatItCannotRead()
    {
        Assert.Throws<ArgumentNullException>(() => AudioDecoders.Open((Stream)null!));
        Assert.Throws<ArgumentNullException>(() => AudioDecoders.Open((string)null!));
        Assert.Throws<NotSupportedException>(() => AudioDecoders.Open(new ForwardOnly(File.ReadAllBytes(Fixture("generated/fixture.flac")))));
        byte[] oggOther = File.ReadAllBytes(Fixture("generated/fixture.ogg"));
        "notvorbi"u8.CopyTo(oggOther.AsSpan(28));
        Assert.Throws<NotSupportedException>(() => AudioDecoders.Open(new MemoryStream(oggOther)));
    }

    [Test]
    public void Identify_NamesTheFormatAndRestoresThePosition()
    {
        using FileStream file = File.OpenRead(Fixture("generated/fixture.opus"));
        Assert.That(AudioDecoders.Identify(file), Is.EqualTo(AudioContainer.OggOpus));
        Assert.That(file.Position, Is.Zero);
        using FileStream mp3 = File.OpenRead(Fixture("generated/fixture.mp3"));
        Assert.That(AudioDecoders.Identify(mp3), Is.EqualTo(AudioContainer.Unknown));
        Assert.Throws<NotSupportedException>(() => AudioDecoders.Identify(new ForwardOnly([1, 2, 3])));
    }

    private sealed class ForwardOnly(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }

    [TestCase("fixture.flac")]
    [TestCase("fixture.mp3")]
    [TestCase("fixture.m4a")]
    [TestCase("fixture.ogg")]
    [TestCase("fixture.opus")]
    [TestCase("fixture.wav")]
    [TestCase("../wma/tags.wma")]
    public void Tags_ReachTheCallerThroughTheDispatcher(string name)
    {
        using IAudioDecoder decoder = AudioDecoders.Open(Fixture("generated/" + name));
        Assert.That(decoder, Is.InstanceOf<IAudioTagSource>());
        Assert.That(((IAudioTagSource)decoder).Tags.Title, Is.EqualTo("Fixture Tone"));
    }

    [Test]
    public void SpcTags_ReachTheCallerThroughTheDispatcher()
    {
        SpcBuilder builder = SpcBuilder.SquareVoice();
        builder.Title = "Dispatched";
        using IAudioDecoder decoder = AudioDecoders.Open(new MemoryStream(builder.Build()));
        Assert.That(decoder is IAudioTagSource { Tags.Title: "Dispatched" });
    }
}
