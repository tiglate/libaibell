using Aibell.Audio.Ogg;

namespace Aibell.Audio.Opus.Tests;

public class OpusPacketDecoderTests
{
    private static List<byte[]> Packets(string name)
    {
        List<byte[]> packets = [];
        OggPacketReader reader = new(File.OpenRead(OpusFixtureTests.Path(name)), data => data.Length >= 8 && data[..8].SequenceEqual("OpusHead"u8));
        int index = 0;
        while (reader.ReadPacket(out OggPacket packet))
        {
            if (index++ >= 2) packets.Add(packet.Data.ToArray());
        }
        return packets;
    }

    [TestCase("hybrid_stereo_swb.opus")]
    [TestCase("silk_mono_nb.opus")]
    public void Decode_MatchesTheInternalDecoderExactly(string name)
    {
        OpusPacketDecoder decoder = new(2);
        OpusDecoder reference = new(2);
        float[] expected = new float[OpusDecoder.MaxPacketFrames * 2];
        float[] actual = new float[OpusPacketDecoder.MaxFramesPerPacket * 2];
        foreach (byte[] packet in Packets(name))
        {
            int frames = decoder.Decode(packet, actual);
            Assert.That(frames, Is.EqualTo(reference.Decode(packet, 0, packet.Length, expected, 0, OpusDecoder.MaxPacketFrames)));
            Assert.That(frames, Is.EqualTo(OpusPacketDecoder.GetFrameCount(packet)));
            Assert.That(actual.AsSpan(0, frames * 2).SequenceEqual(expected.AsSpan(0, frames * 2)), Is.True);
            Assert.That(decoder.FinalRange, Is.EqualTo(reference.FinalRange));
        }
    }

    [Test]
    public void Arguments_AreChecked()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new OpusPacketDecoder(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new OpusPacketDecoder(3));
        OpusPacketDecoder decoder = new(2);
        byte[] packet = Packets("hybrid_stereo_swb.opus")[0];
        Assert.That(OpusPacketDecoder.GetFrameCount(packet), Is.EqualTo(960));
        Assert.Throws<ArgumentException>(() => decoder.Decode([], new float[4000]));
        Assert.Throws<ArgumentException>(() => decoder.Decode(packet, new float[960 * 2 - 1]));
        Assert.Throws<ArgumentOutOfRangeException>(() => decoder.Conceal(new float[4000], 119));
        Assert.Throws<ArgumentOutOfRangeException>(() => decoder.Conceal(new float[20000], OpusPacketDecoder.MaxFramesPerPacket + 1));
        Assert.Throws<ArgumentException>(() => decoder.Conceal(new float[100], 960));
        Assert.Throws<ArgumentOutOfRangeException>(() => decoder.Conceal(new float[4000], 1000), "not a multiple of 2.5 ms");
        Assert.That(decoder.Channels, Is.EqualTo(2));
        Assert.That(OpusPacketDecoder.SampleRate, Is.EqualTo(48000));
    }

    [Test]
    public void InvalidPackets_Throw_AndTheDecoderCarriesOn()
    {
        OpusPacketDecoder decoder = new(1);
        float[] pcm = new float[OpusPacketDecoder.MaxFramesPerPacket];
        Assert.That(OpusPacketDecoder.GetFrameCount([0x03]), Is.EqualTo(-1), "code 3 without its count byte");
        Assert.Throws<InvalidDataException>(() => decoder.Decode([0x03], pcm));
        Assert.Throws<InvalidDataException>(() => decoder.Decode([0x03, 0x00], pcm), "zero frames");
        Assert.Throws<InvalidDataException>(() => decoder.Decode([0x02, 0xFF], pcm), "a code 2 length past the end");
        byte[] good = Packets("silk_mono_nb.opus")[0];
        Assert.That(decoder.Decode(good, pcm), Is.GreaterThan(0));
    }

    [Test]
    public void Conceal_GivesSilenceFirst_ThenExtendsTheAudio()
    {
        OpusPacketDecoder decoder = new(2);
        float[] pcm = new float[OpusPacketDecoder.MaxFramesPerPacket * 2];
        Array.Fill(pcm, 1f);
        Assert.That(decoder.Conceal(pcm, 960), Is.EqualTo(960));
        Assert.That(pcm.AsSpan(0, 1920).ToArray(), Has.All.EqualTo(0f));

        List<byte[]> packets = Packets("hybrid_stereo_swb.opus");
        for (int i = 0; i < 20; i++) decoder.Decode(packets[i], pcm);
        int concealed = decoder.Conceal(pcm, 2880);
        Assert.That(concealed, Is.EqualTo(2880), "the whole gap, in steps of the last frame's length");
        Assert.That(pcm.AsSpan(0, concealed * 2).ToArray(), Has.All.Matches<float>(float.IsFinite));
        Assert.That(pcm.AsSpan(0, concealed * 2).ToArray().Any(v => v != 0), Is.True);

        decoder.Reset();
        Array.Fill(pcm, 1f);
        Assert.That(decoder.Conceal(pcm, 480), Is.EqualTo(480));
        Assert.That(pcm.AsSpan(0, 960).ToArray(), Has.All.EqualTo(0f), "after Reset there is nothing to extend");
    }

    [Test]
    public void PaddedPackets_LongerThanAnyUnpaddedOne_AreDecoded()
    {
        byte[] frame = Packets("silk_mono_nb.opus")[0];
        // RFC 6716 §3.2.5 code 3: TOC, count byte with the padding flag (0x40) and one frame, padding lengths (255 = 254 bytes and continue).
        const int padding = 70000;
        List<byte> padded = [(byte)(frame[0] | 3), 0x41];
        int left = padding;
        while (left >= 254) { padded.Add(255); left -= 254; }
        padded.Add((byte)left);
        padded.AddRange(frame.AsSpan(1).ToArray());
        padded.AddRange(new byte[padding]);
        OpusPacketDecoder decoder = new(1);
        OpusDecoder reference = new(1);
        float[] pcm = new float[OpusPacketDecoder.MaxFramesPerPacket], expected = new float[OpusDecoder.MaxPacketFrames];
        int frames = decoder.Decode(padded.ToArray(), pcm);
        Assert.That(frames, Is.EqualTo(reference.Decode(frame, 0, frame.Length, expected, 0, OpusDecoder.MaxPacketFrames)));
        Assert.That(pcm.AsSpan(0, frames).SequenceEqual(expected.AsSpan(0, frames)), Is.True);
    }

    [Test]
    [Retry(3)]
    public void Decoding_AllocatesNothingOnceRunning()
    {
        List<byte[]> packets = Packets("hybrid_stereo_swb.opus");
        OpusPacketDecoder decoder = new(2);
        float[] pcm = new float[OpusPacketDecoder.MaxFramesPerPacket * 2];
        for (int i = 0; i < 5; i++) decoder.Decode(packets[i], pcm);
        decoder.Conceal(pcm, 960);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 5; i < packets.Count; i++) decoder.Decode(packets[i], pcm);
        decoder.Conceal(pcm, 960);
        Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.Zero);
    }

    [TestCase("celt_stereo_20ms.opus")]
    [TestCase("celt_mono_wb.opus")]
    [Retry(3)]
    public void ConcealingCelt_AllocatesNothing(string name)
    {
        // The first packet lost after a decoded one searches for the pitch of the history.
        List<byte[]> packets = Packets(name);
        OpusPacketDecoder decoder = new(2);
        float[] pcm = new float[OpusPacketDecoder.MaxFramesPerPacket * 2];
        decoder.Decode(packets[0], pcm);
        decoder.Conceal(pcm, 960);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 1; i < packets.Count; i++)
        {
            decoder.Decode(packets[i], pcm);
            if (i % 3 == 0) decoder.Conceal(pcm, 960);
        }
        Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.Zero);
    }

    [Test]
    [Retry(3)]
    public void SwitchingModesAndChannels_AllocatesNothing()
    {
        // Runs of CELT, SILK and hybrid packets, mono and stereo, in one stream: every switch resets part of the decoder.
        string[] names = ["celt_stereo_20ms.opus", "silk_mono_nb.opus", "hybrid_stereo_swb.opus", "silk_stereo_mb.opus", "hybrid_mono_fb.opus", "celt_mono_wb.opus", "silk_mono_wb_60ms.opus"];
        List<byte[]> packets = [.. names.SelectMany(name => Packets(name).Skip(5).Take(20))];
        OpusPacketDecoder decoder = new(2);
        float[] pcm = new float[OpusPacketDecoder.MaxFramesPerPacket * 2];
        foreach (byte[] packet in packets) decoder.Decode(packet, pcm);
        decoder.Reset();
        long before = GC.GetAllocatedBytesForCurrentThread();
        foreach (byte[] packet in packets) decoder.Decode(packet, pcm);
        Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.Zero);
    }
}
