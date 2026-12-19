using System.Buffers.Binary;
using System.Text;

namespace Aibell.Audio.Aiff.Tests;

/// <summary>The AIFF metadata chunks (AIFF 1.3): text chunks, COMT, MARK, INST, and the ID3 chunk taggers add.</summary>
public class AiffMetadataTests
{
    private static byte[] Chunk(string id, byte[] data)
    {
        byte[] header = new byte[8];
        Encoding.ASCII.GetBytes(id).CopyTo(header, 0);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)data.Length);
        return [.. header, .. data, .. data.Length % 2 == 1 ? new byte[1] : []];
    }

    private static byte[] Be16(int value) => [(byte)(value >> 8), (byte)value];

    private static byte[] Be32(uint value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private static byte[] Samples() => AiffBuilder.Pcm16Be(1, 2, 3, 4, 5, 6, 7, 8);

    // Puts chunks after COMM (before SSND) and after SSND, and fixes the FORM size.
    private static byte[] With(byte[] before, byte[] after, bool ssndFirst = false)
    {
        byte[] aiff = AiffBuilder.Build(1, 8000, 16, Samples(), ssndFirst: ssndFirst);
        int ssnd = aiff.AsSpan().IndexOf("SSND"u8);
        int comm = aiff.AsSpan().IndexOf("COMM"u8);
        int at = ssndFirst ? comm : ssnd;
        byte[] file = [.. aiff[..at], .. before, .. aiff[at..], .. after];
        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(4), (uint)(file.Length - 8));
        return file;
    }

    private static byte[] Marker(int id, uint position, string name)
    {
        byte[] text = Encoding.ASCII.GetBytes(name);
        return [.. Be16(id), .. Be32(position), (byte)text.Length, .. text, .. (text.Length + 1) % 2 == 1 ? new byte[1] : []];
    }

    private static byte[] Id3v2(string title)
    {
        byte[] text = [3, .. Encoding.UTF8.GetBytes(title)];
        byte[] frame = [.. "TIT2"u8, 0, 0, 0, (byte)text.Length, 0, 0, .. text];
        return [.. "ID3"u8, 4, 0, 0, 0, 0, 0, (byte)frame.Length, .. frame];
    }

    [Test]
    public void TextChunks()
    {
        byte[] before = [.. Chunk("NAME", "Song Name"u8.ToArray()), .. Chunk("AUTH", "The Author"u8.ToArray()), .. Chunk("(c) ", "1991 Label"u8.ToArray()),
            .. Chunk("ANNO", "First note"u8.ToArray()), .. Chunk("ANNO", "Second"u8.ToArray())];
        using AiffDecoder decoder = AiffDecoder.Open(new MemoryStream(With(before, [])));
        AudioTags tags = decoder.Tags;
        Assert.That((tags.Title, tags.Artist, tags.Copyright, tags.Comment), Is.EqualTo(("Song Name", "The Author", "1991 Label", "First note\nSecond")));
    }

    [Test]
    public void Id3ChunkAfterTheSound_TakesPrecedence_AndCommentsFillIn()
    {
        byte[] comt = [.. Be16(2), .. Be32(0), .. Be16(0), .. Be16(5), .. "Hello"u8, 0, .. Be32(0), .. Be16(0), .. Be16(2), .. "Hi"u8];
        byte[] file = With([.. Chunk("NAME", "Old Name"u8.ToArray()), .. Chunk("COMT", comt)], Chunk("ID3 ", Id3v2("ID3 Name")));
        using AiffDecoder decoder = AiffDecoder.Open(new MemoryStream(file));
        Assert.That((decoder.Tags.Title, decoder.Tags.Comment), Is.EqualTo(("ID3 Name", "Hello\nHi")));
        float[] samples = new float[8];
        Assert.That(decoder.Read(samples, 8), Is.EqualTo(8));
        Assert.That(samples[7], Is.EqualTo(8 / 32768f));
    }

    [Test]
    public void SoundBeforeFormat_StillReadsTrailingChunks()
    {
        byte[] file = With([], Chunk("NAME", "Late"u8.ToArray()), ssndFirst: true);
        using AiffDecoder decoder = AiffDecoder.Open(new MemoryStream(file));
        Assert.That(decoder.Tags.Title, Is.EqualTo("Late"));
    }

    [Test]
    public void ForwardOnlyStream_ReadsOnlyTheChunksBeforeTheSound()
    {
        byte[] file = With(Chunk("AUTH", "Before"u8.ToArray()), Chunk("NAME", "After"u8.ToArray()));
        using AiffDecoder decoder = AiffDecoder.Open(new ForwardOnlyStream(file));
        Assert.That((decoder.Tags.Artist, decoder.Tags.Title), Is.EqualTo(("Before", (string?)null)));
    }

    [Test]
    public void MarkersAndInstrument()
    {
        byte[] mark = [.. Be16(3), .. Marker(1, 2, "Start"), .. Marker(2, 6, "End"), .. Marker(3, 7, "")];
        byte[] inst = [60, 0xFB, 36, 96, 1, 127, .. Be16(unchecked((ushort)-3)), .. Be16(1), .. Be16(1), .. Be16(2), .. Be16(2), .. Be16(2), .. Be16(9)];
        using AiffDecoder decoder = AiffDecoder.Open(new MemoryStream(With([.. Chunk("MARK", mark), .. Chunk("INST", inst)], [])));
        Assert.That(decoder.Markers, Is.EqualTo(new[] { new AudioCuePoint(1, 2, "Start"), new AudioCuePoint(2, 6, "End"), new AudioCuePoint(3, 7, null) }));
        AiffInstrument instrument = decoder.Instrument!;
        Assert.That((instrument.BaseNote, instrument.Detune, instrument.LowNote, instrument.HighNote, instrument.LowVelocity, instrument.HighVelocity, instrument.Gain),
            Is.EqualTo((60, -5, 36, 96, 1, 127, -3)));
        Assert.That(instrument.SustainLoop, Is.EqualTo(new AudioLoop(2, 6, AudioLoopMode.Forward, 0)));
        // The release loop names a marker that does not exist.
        Assert.That(instrument.ReleaseLoop, Is.Null);
        Assert.That(decoder.Tags, Is.SameAs(AudioTags.Empty));
    }

    [Test]
    public void DamagedChunks_AreIgnored()
    {
        byte[] before = [.. Chunk("MARK", [0, 5, 0, 1]), .. Chunk("INST", [1, 2, 3]), .. Chunk("COMT", [0, 3, 1]), .. Chunk("NAME", [0, 0])];
        using AiffDecoder decoder = AiffDecoder.Open(new MemoryStream(With(before, [.. "NAME"u8, 0, 0, 1, 0])));
        Assert.That((decoder.Tags, decoder.Markers.Count, decoder.Instrument), Is.EqualTo((AudioTags.Empty, 0, (AiffInstrument?)null)));
    }

    [Test]
    public void ApplicationMidiAndAesChunks()
    {
        byte[] aes = [.. Enumerable.Range(1, 24).Select(i => (byte)i)];
        byte[] before = [.. Chunk("APPL", [.. "stoc"u8, 9, 8, 7]), .. Chunk("MIDI", [0xF0, 0x7E, 0xF7]), .. Chunk("AESD", aes)];
        using AiffDecoder decoder = AiffDecoder.Open(new MemoryStream(With(before, [.. Chunk("APPL", [.. "pdos"u8]), .. Chunk("AESD", new byte[24])])));
        Assert.That(decoder.Applications.Select(a => (a.Signature, a.Data.ToArray())), Is.EqualTo(new[] { ("stoc", new byte[] { 9, 8, 7 }), ("pdos", Array.Empty<byte>()) }));
        Assert.That(decoder.MidiData.Select(m => m.ToArray()), Is.EqualTo(new[] { new byte[] { 0xF0, 0x7E, 0xF7 } }));
        Assert.That(decoder.AesChannelStatus.ToArray(), Is.EqualTo(aes));
    }

    [Test]
    public void ShortApplicationAndAesChunks_AreIgnored()
    {
        using AiffDecoder decoder = AiffDecoder.Open(new MemoryStream(With([.. Chunk("APPL", [1, 2]), .. Chunk("AESD", new byte[10]), .. Chunk("MIDI", [])], [])));
        Assert.That((decoder.Applications.Count, decoder.MidiData.Count, decoder.AesChannelStatus.IsEmpty), Is.EqualTo((0, 0, true)));
    }
}
