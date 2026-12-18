using System.Buffers.Binary;
using System.Text;

namespace Aibell.Audio.Wav.Tests;

/// <summary>The WAVE metadata chunks: LIST/INFO (FFmpeg's fixture), and id3, bext, cue, LIST/adtl and smpl chunks built here.</summary>
public class WavMetadataTests
{
    private static byte[] Chunk(string id, byte[] data) =>
        [.. Encoding.ASCII.GetBytes(id), .. BitConverter.GetBytes(data.Length), .. data, .. data.Length % 2 == 1 ? new byte[1] : []];

    private static byte[] Zstr(string text) => [.. Encoding.UTF8.GetBytes(text), 0];

    // Inserts chunks before the data chunk, or appends them after it, and fixes the RIFF size.
    private static byte[] With(byte[] wav, byte[] before, byte[] after)
    {
        int data = wav.AsSpan().IndexOf("data"u8);
        byte[] file = [.. wav[..data], .. before, .. wav[data..], .. after];
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), (uint)(file.Length - 8));
        return file;
    }

    private static byte[] Plain() => WavBuilder.Build(1, 1, 8000, 16, WavBuilder.Pcm16(1, 2, 3, 4, 5, 6, 7, 8));

    private static byte[] Id3v2(string title)
    {
        byte[] text = [3, .. Encoding.UTF8.GetBytes(title)];
        byte[] frame = [.. "TIT2"u8, 0, 0, 0, (byte)text.Length, 0, 0, .. text];
        return [.. "ID3"u8, 4, 0, 0, 0, 0, 0, (byte)frame.Length, .. frame];
    }

    [Test]
    public void FfmpegInfoList()
    {
        using WavDecoder decoder = WavDecoder.Open(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "fixtures", "generated", "fixture.wav")));
        AudioTags tags = decoder.Tags;
        Assert.That((tags.Title, tags.Artist, tags.Album, tags.Year, tags.TrackNumber), Is.EqualTo(("Fixture Tone", "Aibell Test Runner", "Synthetic Fixtures", 2026, 1)));
        Assert.That((decoder.BroadcastExtension, decoder.Sampler, decoder.CuePoints.Count), Is.EqualTo(((WavBroadcastExtension?)null, (WavSampler?)null, 0)));
    }

    [Test]
    public void Id3ChunkAfterTheData_TakesPrecedence_AndPlaybackIsUnchanged()
    {
        byte[] info = Chunk("LIST", [.. "INFO"u8, .. Chunk("INAM", Zstr("Info Title")), .. Chunk("IGNR", Zstr("Jazz")), .. Chunk("ITRK", Zstr("4/7"))]);
        byte[] file = With(Plain(), info, Chunk("id3 ", Id3v2("ID3 Title")));
        using WavDecoder decoder = WavDecoder.Open(new MemoryStream(file));
        Assert.That((decoder.Tags.Title, decoder.Tags.Genre, decoder.Tags.TrackNumber, decoder.Tags.TrackTotal), Is.EqualTo(("ID3 Title", "Jazz", 4, 7)));
        float[] samples = new float[8];
        Assert.That(decoder.Read(samples, 8), Is.EqualTo(8));
        Assert.That(samples[7], Is.EqualTo(8 / 32768f));
        Assert.That(decoder.Read(samples, 8), Is.Zero);
    }

    [Test]
    public void ForwardOnlyStream_ReadsOnlyTheChunksBeforeTheData()
    {
        byte[] info = Chunk("LIST", [.. "INFO"u8, .. Chunk("IART", Zstr("Before"))]);
        byte[] file = With(Plain(), info, Chunk("id3 ", Id3v2("After")));
        using WavDecoder decoder = WavDecoder.Open(new ForwardOnlyStream(file));
        Assert.That((decoder.Tags.Artist, decoder.Tags.Title), Is.EqualTo(("Before", (string?)null)));
    }

    [Test]
    public void CuePointsWithLabels()
    {
        byte[] Point(int id, uint offset) => [.. BitConverter.GetBytes(id), .. BitConverter.GetBytes(0), .. "data"u8, .. new byte[8], .. BitConverter.GetBytes(offset)];
        byte[] cue = Chunk("cue ", [.. BitConverter.GetBytes(2), .. Point(1, 2), .. Point(7, 5)]);
        byte[] adtl = Chunk("LIST", [.. "adtl"u8, .. Chunk("labl", [.. BitConverter.GetBytes(7), .. Zstr("Chorus")]), .. Chunk("note", [1, 0, 0, 0, 0])]);
        using WavDecoder decoder = WavDecoder.Open(new MemoryStream(With(Plain(), cue, adtl)));
        Assert.That(decoder.CuePoints, Is.EqualTo(new[] { new AudioCuePoint(1, 2, null), new AudioCuePoint(7, 5, "Chorus") }));
        Assert.That(decoder.Tags, Is.SameAs(AudioTags.Empty));
    }

    [Test]
    public void SamplerLoops()
    {
        byte[] Loop(uint type, uint start, uint end, uint count) => [.. new byte[4], .. BitConverter.GetBytes(type), .. BitConverter.GetBytes(start), .. BitConverter.GetBytes(end), .. new byte[4], .. BitConverter.GetBytes(count)];
        byte[] smpl = [.. new byte[12], .. BitConverter.GetBytes(60), .. BitConverter.GetBytes(0x80000000u), .. new byte[8], .. BitConverter.GetBytes(3), .. new byte[4],
            .. Loop(0, 1, 6, 0), .. Loop(1, 2, 3, 4), .. Loop(2, 5, 1, 0)];
        using WavDecoder decoder = WavDecoder.Open(new MemoryStream(With(Plain(), Chunk("smpl", smpl), [])));
        WavSampler sampler = decoder.Sampler!;
        Assert.That((sampler.UnityNote, sampler.PitchFraction), Is.EqualTo((60, 0x80000000u)));
        Assert.That(sampler.Loops, Is.EqualTo(new[] { new AudioLoop(1, 7, AudioLoopMode.Forward, 0), new AudioLoop(2, 4, AudioLoopMode.Alternating, 4) }));
    }

    [Test]
    public void AdtlNotesAndLabeledTexts()
    {
        byte[] Point(int id, uint offset) => [.. BitConverter.GetBytes(id), .. BitConverter.GetBytes(0), .. "data"u8, .. new byte[8], .. BitConverter.GetBytes(offset)];
        byte[] cue = Chunk("cue ", [.. BitConverter.GetBytes(2), .. Point(1, 0), .. Point(2, 4)]);
        byte[] ltxt = [.. BitConverter.GetBytes(2), .. BitConverter.GetBytes(3), .. "rgn "u8, .. BitConverter.GetBytes((ushort)1), .. BitConverter.GetBytes((ushort)9),
            .. BitConverter.GetBytes((ushort)1), .. BitConverter.GetBytes((ushort)437), .. Zstr("Bridge")];
        byte[] adtl = Chunk("LIST", [.. "adtl"u8, .. Chunk("note", [.. BitConverter.GetBytes(2), .. Zstr("Fade here")]), .. Chunk("ltxt", ltxt),
            .. Chunk("ltxt", [1, 0, 0])]);
        using WavDecoder decoder = WavDecoder.Open(new MemoryStream(With(Plain(), cue, adtl)));
        Assert.That(decoder.CuePoints, Is.EqualTo(new[] { new AudioCuePoint(1, 0, null), new AudioCuePoint(2, 4, null) { Note = "Fade here" } }));
        Assert.That(decoder.LabeledTexts, Is.EqualTo(new[] { new WavLabeledText(2, 3, "rgn ", 1, 9, 1, 437, "Bridge") }));
    }

    [Test]
    public void InstrumentChunk_AndSamplerHeaderAndData()
    {
        byte[] inst = Chunk("inst", [64, unchecked((byte)-12), unchecked((byte)-3), 40, 90, 1, 127]);
        byte[] smpl = [.. BitConverter.GetBytes(0x47u), .. BitConverter.GetBytes(0x1234u), .. BitConverter.GetBytes(125_000u), .. BitConverter.GetBytes(60),
            .. BitConverter.GetBytes(0u), .. BitConverter.GetBytes(25u), .. BitConverter.GetBytes(0x01020304u), .. BitConverter.GetBytes(1), .. BitConverter.GetBytes(3),
            .. new byte[4], .. new byte[4], .. BitConverter.GetBytes(1), .. BitConverter.GetBytes(6), .. new byte[8], 0xAA, 0xBB, 0xCC];
        using WavDecoder decoder = WavDecoder.Open(new MemoryStream(With(Plain(), inst, Chunk("smpl", smpl))));
        Assert.That(decoder.Instrument, Is.EqualTo(new WavInstrument(64, -12, -3, 40, 90, 1, 127)));
        WavSampler sampler = decoder.Sampler!;
        Assert.That((sampler.Manufacturer, sampler.Product, sampler.SamplePeriod, sampler.SmpteFormat, sampler.SmpteOffset),
            Is.EqualTo((0x47u, 0x1234u, 125_000u, 25u, 0x01020304u)));
        Assert.That(sampler.SamplerData.ToArray(), Is.EqualTo(new byte[] { 0xAA, 0xBB, 0xCC }));
        Assert.That(sampler.Loops, Has.Count.EqualTo(1));
    }

    [Test]
    public void ShortInstrumentChunk_IsIgnored()
    {
        using WavDecoder decoder = WavDecoder.Open(new MemoryStream(With(Plain(), Chunk("inst", [60, 0, 0]), [])));
        Assert.That(decoder.Instrument, Is.Null);
    }

    [Test]
    public void BroadcastExtension()
    {
        byte[] bext = new byte[602 + 13];
        Encoding.ASCII.GetBytes("Interview take 3").CopyTo(bext, 0);
        Encoding.ASCII.GetBytes("Field Recorder").CopyTo(bext, 256);
        Encoding.ASCII.GetBytes("REF-0042").CopyTo(bext, 288);
        Encoding.ASCII.GetBytes("2026-05-01").CopyTo(bext, 320);
        Encoding.ASCII.GetBytes("10-30-00").CopyTo(bext, 330);
        BinaryPrimitives.WriteUInt64LittleEndian(bext.AsSpan(338), 1_728_000_000);
        BinaryPrimitives.WriteUInt16LittleEndian(bext.AsSpan(346), 2);
        BinaryPrimitives.WriteInt16LittleEndian(bext.AsSpan(412), -2310);
        BinaryPrimitives.WriteInt16LittleEndian(bext.AsSpan(414), 0x7FFF);
        BinaryPrimitives.WriteInt16LittleEndian(bext.AsSpan(416), -150);
        Encoding.ASCII.GetBytes("A=PCM,F=48000").CopyTo(bext, 602);
        using WavDecoder decoder = WavDecoder.Open(new MemoryStream(With(Plain(), Chunk("bext", bext), [])));
        WavBroadcastExtension b = decoder.BroadcastExtension!;
        Assert.That((b.Description, b.Originator, b.OriginatorReference, b.OriginationDate, b.OriginationTime), Is.EqualTo(("Interview take 3", "Field Recorder", "REF-0042", "2026-05-01", "10-30-00")));
        Assert.That((b.TimeReference, b.Version, b.IntegratedLoudness, b.LoudnessRange, b.MaxTruePeakLevel), Is.EqualTo((1_728_000_000L, 2, (double?)-23.1, (double?)null, (double?)-1.5)));
        Assert.That(b.CodingHistory, Is.EqualTo("A=PCM,F=48000"));
    }

    [Test]
    public void DamagedChunks_AreIgnored()
    {
        byte[] badList = Chunk("LIST", [.. "INFO"u8, .. "INAM"u8, 0xFF, 0, 0, 0, 1]);
        byte[] shortChunks = [.. Chunk("bext", new byte[10]), .. Chunk("smpl", new byte[10]), .. Chunk("cue ", [9, 0, 0, 0])];
        byte[] file = With(Plain(), [.. badList, .. shortChunks], [.. "id3 "u8, 0xFF, 0, 0, 0]);
        using WavDecoder decoder = WavDecoder.Open(new MemoryStream(file));
        Assert.That((decoder.Tags, decoder.BroadcastExtension, decoder.Sampler, decoder.CuePoints.Count), Is.EqualTo((AudioTags.Empty, (WavBroadcastExtension?)null, (WavSampler?)null, 0)));
    }
}
