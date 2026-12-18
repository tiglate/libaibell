using Aibell.Audio.Ogg;

namespace Aibell.Audio.Opus.Tests;

/// <summary>In-band forward error correction (RFC 6716 LBRR frames) through <see cref="OpusPacketDecoder.Recover"/>, against libopus's own FEC decode.</summary>
public class OpusFecTests
{
    // The packets the reference lost, which the generator chose among those whose successor carries LBRR data.
    internal static int[] LostPackets(string name) => [.. File.ReadAllText(OpusFixtureTests.Path(name + ".lost.txt")).Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries).Select(int.Parse)];

    private static List<byte[]> AudioPackets(string name)
    {
        List<byte[]> packets = [];
        OggPacketReader reader = new(File.OpenRead(OpusFixtureTests.Path(name + ".opus")), data => data.Length >= 8 && data[..8].SequenceEqual("OpusHead"u8));
        while (reader.ReadPacket(out OggPacket packet)) packets.Add(packet.Data.ToArray());
        return packets.Skip(2).ToList();
    }

    // Decodes the packets as a receiver would that lost some: recovered from the next packet's FEC when it has arrived, concealed otherwise.
    private static float[] Receive(List<byte[]> packets, int[] lost, int channels, bool useFec)
    {
        OpusPacketDecoder decoder = new(channels);
        float[] pcm = new float[OpusPacketDecoder.MaxFramesPerPacket * channels];
        List<float> output = [];
        for (int i = 0; i < packets.Count; i++)
        {
            int frames = OpusPacketDecoder.GetFrameCount(packets[i]);
            int got;
            if (!lost.Contains(i)) got = decoder.Decode(packets[i], pcm);
            else if (useFec && i + 1 < packets.Count && !lost.Contains(i + 1)) got = decoder.Recover(packets[i + 1], pcm, frames);
            else got = decoder.Conceal(pcm, frames);
            output.AddRange(pcm.AsSpan(0, got * channels).ToArray());
        }
        return [.. output];
    }

    // SILK recovers exactly what libopus does. A hybrid packet's LBRR data covers the SILK band only: its CELT band is concealed, and concealment
    // is not normative (RFC 6716 section 4.4), so there the recovery is close rather than exact.
    [TestCase("fec_silk_wb", 1, 0, 11, 80, 80)]
    [TestCase("fec_hybrid_stereo", 2, 12, 15, 50, 30)]
    public void LostPackets_AreRecoveredLikeLibopus(string name, int channels, int firstConfiguration, int lastConfiguration, double overallDb, double packetDb)
    {
        Assert.That(OpusFixtureTests.Configurations(OpusFixtureTests.Path(name + ".opus")).Max, Is.InRange(firstConfiguration, lastConfiguration));
        List<byte[]> packets = AudioPackets(name);
        int[] lost = LostPackets(name);
        Assert.That(lost, Has.Length.EqualTo(2));
        float[] reference = OpusFixtureTests.Reference(name + ".lost");
        float[] recovered = Receive(packets, lost, channels, useFec: true);
        Assert.That(recovered, Has.Length.EqualTo(reference.Length));
        Assert.That(OpusFixtureTests.SnrDb(recovered, reference), Is.GreaterThan(overallDb));

        // Over the first lost packet, FEC is what makes the difference: concealment alone strays from libopus's recovery.
        int start = lost[0] * 960 * channels, length = 960 * channels;
        float[] concealed = Receive(packets, lost, channels, useFec: false);
        double withFec = OpusFixtureTests.SnrDb(recovered.AsSpan(start, length).ToArray(), reference.AsSpan(start, length).ToArray());
        double withoutFec = OpusFixtureTests.SnrDb(concealed.AsSpan(start, length).ToArray(), reference.AsSpan(start, length).ToArray());
        TestContext.Out.WriteLine($"{name}: packet {lost[0]} at {withFec:F1} dB with FEC, {withoutFec:F1} dB concealed");
        Assert.That(withFec, Is.GreaterThan(packetDb));
        Assert.That(withFec, Is.GreaterThan(withoutFec + 10), "FEC must do far better than concealment");
    }

    [Test]
    public void Recover_FromACeltPacket_Conceals()
    {
        OpusPacketDecoder fec = new(2), plain = new(2);
        List<byte[]> packets = [];
        OggPacketReader reader = new(File.OpenRead(OpusFixtureTests.Path("celt_stereo_20ms.opus")), data => data.Length >= 8 && data[..8].SequenceEqual("OpusHead"u8));
        while (reader.ReadPacket(out OggPacket packet)) packets.Add(packet.Data.ToArray());
        float[] a = new float[5760 * 2], b = new float[5760 * 2];
        fec.Decode(packets[2], a);
        plain.Decode(packets[2], b);
        Assert.That(fec.Recover(packets[4], a, 960), Is.EqualTo(960));
        Assert.That(plain.Conceal(b, 960), Is.EqualTo(960));
        Assert.That(a.AsSpan(0, 1920).ToArray(), Is.EqualTo(b.AsSpan(0, 1920).ToArray()));
    }

    [Test]
    public void Recover_ChecksItsArguments()
    {
        OpusPacketDecoder decoder = new(1);
        float[] pcm = new float[5760];
        byte[] packet = AudioPackets("fec_silk_wb")[0];
        Assert.Throws<ArgumentException>(() => decoder.Recover([], pcm, 960));
        Assert.Throws<ArgumentOutOfRangeException>(() => decoder.Recover(packet, pcm, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => decoder.Recover(packet, pcm, 6000));
        Assert.Throws<ArgumentException>(() => decoder.Recover(packet, new float[10], 960));
        Assert.Throws<InvalidDataException>(() => decoder.Recover([0x03], pcm, 960));
    }
}
