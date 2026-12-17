using System.Buffers.Binary;
using System.Text;

namespace Aibell.Audio.Caf.Tests;

public class CafMetadataTests
{
    private const uint SustainStart = 0x736C6267; // 'slbg'
    private const uint SustainEnd = 0x736C656E; // 'slen'

    // A CAFMarker: type, Float64 position, string ID, SMPTE time (all 0xFF: none), channel.
    private static byte[] Marker(uint type, double frame, uint id, int channel = 0, byte[]? smpte = null)
    {
        byte[] marker = new byte[28];
        BinaryPrimitives.WriteUInt32BigEndian(marker, type);
        BinaryPrimitives.WriteDoubleBigEndian(marker.AsSpan(4), frame);
        BinaryPrimitives.WriteUInt32BigEndian(marker.AsSpan(12), id);
        (smpte ?? [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF]).CopyTo(marker, 16);
        BinaryPrimitives.WriteUInt32BigEndian(marker.AsSpan(24), (uint)channel);
        return marker;
    }

    private static byte[] U32(uint value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static byte[] Strings(params (uint Id, string Text)[] entries)
    {
        List<byte> ids = [.. U32((uint)entries.Length)];
        List<byte> text = [];
        foreach ((uint id, string value) in entries)
        {
            byte[] offset = new byte[8];
            BinaryPrimitives.WriteInt64BigEndian(offset, text.Count);
            ids.AddRange([.. U32(id), .. offset]);
            text.AddRange([.. Encoding.UTF8.GetBytes(value), 0]);
        }
        return [.. ids, .. text];
    }

    private static byte[] Instrument(float baseNote, byte low, byte high, byte lowVelocity, byte highVelocity, float gain, uint start, uint sustain,
        uint release, uint name)
    {
        byte[] inst = new byte[28];
        BinaryPrimitives.WriteSingleBigEndian(inst, baseNote);
        (inst[4], inst[5], inst[6], inst[7]) = (low, high, lowVelocity, highVelocity);
        BinaryPrimitives.WriteSingleBigEndian(inst.AsSpan(8), gain);
        BinaryPrimitives.WriteUInt32BigEndian(inst.AsSpan(12), start);
        BinaryPrimitives.WriteUInt32BigEndian(inst.AsSpan(16), sustain);
        BinaryPrimitives.WriteUInt32BigEndian(inst.AsSpan(20), release);
        BinaryPrimitives.WriteUInt32BigEndian(inst.AsSpan(24), name);
        return inst;
    }

    private static CafBuilder Pcm(int frames) => new CafBuilder().Desc("lpcm", 44100, 0, 4, 1, 2, 16).Data(new byte[frames * 4]);

    [Test]
    public void MarkersRegionsInstrumentsAndMidi_AreRead()
    {
        byte[] midi = [.. "MThd"u8, 0, 0, 0, 6, 0, 0, 0, 1, 0, 96];
        byte[] file = Pcm(1000)
            .Chunk("strg", Strings((1, "Attack"), (2, "Loop"), (7, "Sustain"), (9, "Flute")))
            .Chunk("mark", [.. U32(4), .. U32(2), .. Marker(0, 10.4, 1, 0, [1, 2, 3, 4, 0, 0, 0, 5]), .. Marker(0x696E6478, 500, 2, 2)])
            .Chunk("regn", [.. U32(0), .. U32(1), .. U32(7), .. U32(3), .. U32(2), .. Marker(SustainStart, 100, 0), .. Marker(SustainEnd, 900, 0)])
            .Chunk("inst", Instrument(60.5f, 48, 72, 1, 127, -3f, 0, 7, 99, 9))
            .Chunk("midi", midi)
            .ToArray();
        using CafTrack caf = CafDecoder.Open(new MemoryStream(file));
        Assert.That(caf.Markers, Is.EqualTo(new[]
        {
            new CafMarker(CafMarkerType.Generic, 10, 1, "Attack", 0, new CafSmpteTime(CafSmpteTimeType.Fps30, 1, 2, 3, 4, 5)),
            new CafMarker(CafMarkerType.Index, 500, 2, "Loop", 2, null),
        }));
        CafRegion region = caf.Regions.Single();
        Assert.Multiple(() =>
        {
            Assert.That((region.Id, region.Label, region.Playback), Is.EqualTo((7u, "Sustain", CafRegionPlayback.LoopEnable | CafRegionPlayback.PlayForward)));
            Assert.That(region.Markers.Select(m => (m.Type, m.Frame)), Is.EqualTo(new[] { (CafMarkerType.SustainLoopStart, 100L), (CafMarkerType.SustainLoopEnd, 900L) }));
        });
        CafInstrument instrument = caf.Instruments.Single();
        Assert.Multiple(() =>
        {
            Assert.That(instrument.BaseNote, Is.EqualTo(60.5f));
            Assert.That((instrument.LowNote, instrument.HighNote, instrument.LowVelocity, instrument.HighVelocity), Is.EqualTo((48, 72, 1, 127)));
            Assert.That(instrument.GainDecibels, Is.EqualTo(-3f));
            Assert.That(instrument.StartRegion, Is.Null);
            Assert.That(instrument.SustainRegion, Is.SameAs(region));
            Assert.That(instrument.ReleaseRegion, Is.Null); // no region 99
            Assert.That(instrument.Name, Is.EqualTo("Flute"));
            Assert.That(caf.Midi.ToArray(), Is.EqualTo(midi));
        });
    }

    [Test]
    public void AFileWithout_HasEmptyMetadata()
    {
        using CafTrack caf = CafDecoder.Open(Pcm(10).ToStream());
        Assert.That((caf.Markers.Count, caf.Regions.Count, caf.Instruments.Count, caf.Midi.Length), Is.EqualTo((0, 0, 0, 0)));
    }

    [Test]
    public void MarkerPositions_AreMovedPastThePrimingFrames()
    {
        // 2048 priming frames: a marker at frame 3000 of the file is frame 952 of what plays.
        byte[] file = new CafBuilder()
            .Desc("lpcm", 44100, 0, 4, 1, 2, 16)
            .PacketTable(0, 4000, 2048, 0)
            .Data(new byte[6048 * 4])
            .Chunk("mark", [.. U32(0), .. U32(1), .. Marker(0, 3000, 0)])
            .ToArray();
        using CafTrack caf = CafDecoder.Open(new MemoryStream(file));
        Assert.That(caf.Markers.Single().Frame, Is.EqualTo(952));
    }

    [Test]
    public void DamagedChunks_GiveWhatComesBefore()
    {
        byte[] file = Pcm(10)
            .Chunk("strg", [.. U32(1000), 0, 0])
            .Chunk("mark", [.. U32(0), .. U32(5), .. Marker(0, 1, 3), .. Marker(0, double.NaN, 0), 0, 1])
            .Chunk("regn", [.. U32(0), .. U32(2), .. U32(1), .. U32(0), .. U32(3), .. Marker(0, 2, 0)])
            .Chunk("inst", new byte[10])
            .ToArray();
        using CafTrack caf = CafDecoder.Open(new MemoryStream(file));
        Assert.Multiple(() =>
        {
            Assert.That(caf.Markers.Select(m => (m.Frame, m.Label)), Is.EqualTo(new[] { (1L, (string?)null), (0L, null) }));
            Assert.That(caf.Regions.Single().Markers, Has.Count.EqualTo(1));
            Assert.That(caf.Instruments, Is.Empty);
        });
    }

    [Test]
    public void AppleLossless_KeepsItsMetadata()
    {
        byte[] alac = File.ReadAllBytes(System.IO.Path.Combine(TestContext.CurrentContext.TestDirectory, "fixtures", "alac", "s16_mono_8k.caf"));
        byte[] file = CafBuilder.Join([.. CafBuilder.Chunks(alac), ("mark", [.. U32(0), .. U32(1), .. Marker(0, 100, 0)])]);
        using CafTrack caf = CafDecoder.Open(new MemoryStream(file));
        Assert.That(caf.Markers, Has.Count.EqualTo(1));
    }
}
