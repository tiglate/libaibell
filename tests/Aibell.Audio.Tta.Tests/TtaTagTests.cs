using System.Text;

namespace Aibell.Audio.Tta.Tests;

/// <summary>Tags around a TTA stream (clause 4.1): a leading ID3v2 tag, and an APEv2 tag and an ID3v1 tag at the end.</summary>
public class TtaTagTests
{
    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "tta", name));

    private static byte[] Id3v2(string title)
    {
        byte[] text = [3, .. Encoding.UTF8.GetBytes(title)];
        byte[] frame = [.. "TIT2"u8, 0, 0, 0, (byte)text.Length, 0, 0, .. text];
        return [.. "ID3"u8, 4, 0, 0, 0, 0, 0, (byte)frame.Length, .. frame];
    }

    private static byte[] Ape(string key, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        byte[] item = [.. BitConverter.GetBytes(bytes.Length), 0, 0, 0, 0, .. Encoding.ASCII.GetBytes(key), 0, .. bytes];
        return [.. item, .. "APETAGEX"u8, .. BitConverter.GetBytes(2000), .. BitConverter.GetBytes(item.Length + 32), .. BitConverter.GetBytes(1), 0, 0, 0, 0, .. new byte[8]];
    }

    private static byte[] Id3v1(string artist)
    {
        byte[] tag = new byte[128];
        "TAG"u8.CopyTo(tag);
        Encoding.Latin1.GetBytes(artist).CopyTo(tag, 33);
        tag[127] = 255;
        return tag;
    }

    [Test]
    public void AllThreeTags_AreMerged_AndTheAudioIsUnchanged()
    {
        byte[] audio = Fixture("mono16-impulse.tta");
        byte[] file = [.. Id3v2("Leading Title"), .. audio, .. Ape("Album", "Ape Album"), .. Id3v1("V1 Artist")];

        using TtaDecoder plain = TtaDecoder.Open(new MemoryStream(audio));
        using TtaDecoder decoder = TtaDecoder.Open(new MemoryStream(file));

        Assert.That((decoder.Tags.Title, decoder.Tags.Album, decoder.Tags.Artist), Is.EqualTo(("Leading Title", "Ape Album", "V1 Artist")));
        float[] expected = new float[(int)plain.TotalFrames * plain.Channels], actual = new float[expected.Length];
        Assert.That(plain.Read(expected, (int)plain.TotalFrames), Is.EqualTo(decoder.Read(actual, (int)plain.TotalFrames)));
        Assert.That(actual, Is.EqualTo(expected));
    }

    [Test]
    public void EmptyId3v2Tag_GivesNoTags()
    {
        using TtaDecoder decoder = TtaDecoder.Open(new MemoryStream(Fixture("id3v2-mono16-impulse.tta")));
        Assert.That(decoder.Tags, Is.SameAs(AudioTags.Empty));
        Assert.That(decoder, Is.InstanceOf<IAudioTagSource>());
    }
}
