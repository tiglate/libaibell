# Recipes

Copy-and-paste solutions for everyday tasks. Each one is compiled against the library.

## Convert any file to a 16-bit WAV

```csharp
public static void Convert(string input, string output)
{
    using IAudioDecoder decoder = AudioDecoders.Open(input); // Aibell.Audio.Decoders
    using BinaryWriter wav = new(File.Create(output));
    int channels = decoder.Channels;

    // A canonical 44-byte header; the sizes are patched at the end.
    wav.Write("RIFF"u8); wav.Write(0); wav.Write("WAVEfmt "u8);
    wav.Write(16); wav.Write((short)1); wav.Write((short)channels);
    wav.Write(decoder.SampleRate); wav.Write(decoder.SampleRate * channels * 2);
    wav.Write((short)(channels * 2)); wav.Write((short)16);
    wav.Write("data"u8); wav.Write(0);

    float[] buffer = new float[4096 * channels];
    int frames;
    while ((frames = decoder.Read(buffer, 4096)) > 0)
    {
        foreach (float sample in buffer.AsSpan(0, frames * channels))
            wav.Write((short)Math.Clamp(MathF.Round(sample * 32767f), -32768, 32767));
    }

    long length = wav.BaseStream.Length;
    wav.Seek(4, SeekOrigin.Begin); wav.Write((int)(length - 8));
    wav.Seek(40, SeekOrigin.Begin); wav.Write((int)(length - 44));
}
```

## Play at another sample rate

[`AudioResampler`](xref:Aibell.Audio.AudioResampler) wraps any decoder and plays it at the rate you ask for, with a band-limited windowed-sinc
filter. It seeks exactly, allocates nothing while reading, and passes the source's tags and channel mask through:

```csharp
using IAudioDecoder decoder = new AudioResampler(SpcDecoder.Open(File.OpenRead("castle.spc")), 48000);
```

## Fold surround down to stereo

[`ChannelMixer`](xref:Aibell.Audio.ChannelMixer) mixes any layout to stereo with standard −3 dB centre and surround weights, honouring the
decoder's speaker mask:

```csharp
ChannelMixer mixer = new(decoder.Channels, decoder.ChannelMask);
float[] source = new float[1024 * decoder.Channels];
float[] stereo = new float[1024 * 2];
int frames = decoder.Read(source, 1024);
mixer.ToStereo(source, stereo, frames);
```

| Input channel | Left weight | Right weight |
| --- | --- | --- |
| Front left | 1 | — |
| Front right | — | 1 |
| Centre | 0.707 (−3 dB) | 0.707 (−3 dB) |
| Back or side left | 0.707 (−3 dB) | — |
| Back or side right | — | 0.707 (−3 dB) |
| Back centre | 0.5 (−6 dB) | 0.5 (−6 dB) |
| LFE | — | — |

With more than two channels the weights are normalized so the mix cannot clip louder than its loudest input.

## Show a duration

```csharp
public static TimeSpan Duration(IAudioDecoder decoder) =>
    decoder.TotalFrames < 0 ? TimeSpan.Zero : TimeSpan.FromSeconds((double)decoder.TotalFrames / decoder.SampleRate);
```

## Decode on a background thread

Decoders allocate nothing while decoding, so they are safe to run next to a real-time audio callback. Keep each decoder on one thread:

```csharp
public static async Task DecodeInBackground(string path, CancellationToken cancel)
{
    await Task.Run(() =>
    {
        using IAudioDecoder decoder = AudioDecoders.Open(path);
        float[] buffer = new float[4096 * decoder.Channels];
        while (!cancel.IsCancellationRequested && decoder.Read(buffer, 4096) is int frames and > 0)
        {
            // hand buffer[..(frames * decoder.Channels)] to the audio callback through a lock-free queue
        }
    }, cancel);
}
```

## Stream internet radio (AAC)

Shoutcast/Icecast AAC arrives as ADTS frames. Cut the bytes into frames with
[`AdtsFrameReader`](xref:Aibell.Audio.Aac.AdtsFrameReader) and decode them with [`AacDecoder`](xref:Aibell.Audio.Aac.AacDecoder):

```csharp
AdtsFrameReader frames = new();
AacDecoder aac = new();
float[] stereo = new float[2 * 2048];
int read;
while ((read = network.Read(frames.GetWriteBuffer())) > 0)
{
    frames.Advance(read);
    while (frames.TryRead(out AdtsHeader header, out ReadOnlySpan<byte> payload))
    {
        try
        {
            aac.Decode(header, payload);
        }
        catch (AacException)
        {
            aac.Conceal(aac.Channels); // keep the timing: a frame of silence
        }
        int count = aac.MixToStereo(stereo); // frames at aac.OutputSampleRate
        // play stereo[..(count * 2)]
    }
}
```

MP3 streams need nothing special: `Mp3Decoder.Open` works on a forward-only network stream.

## Read tags and cover art from any format

```csharp
using IAudioDecoder decoder = AudioDecoders.Open("song.mp3");
AudioTags tags = decoder is IAudioTagSource source ? source.Tags : AudioTags.Empty;
Console.WriteLine($"{tags.Artist ?? "Unknown artist"} – {tags.Title ?? Path.GetFileNameWithoutExtension("song.mp3")}");
if (tags.FrontCover is { IsLink: false } cover) File.WriteAllBytes("cover.img", cover.Data);

// ReplayGain is reported, never applied: scale the samples yourself.
float scale = tags.ReplayGain.TrackGain is double db ? MathF.Pow(10, (float)db / 20) : 1f;
```

## Read Matroska tags and cover art

```csharp
using FileStream file = File.OpenRead("concert.mka");
MatroskaTags tags = MatroskaTags.Read(file);
file.Position = 0;
IReadOnlyList<MatroskaPicture> pictures = MatroskaPictures.Read(file);
MatroskaPicture? cover = pictures.FirstOrDefault(p => p.IsFrontCover);
```

## Add your own codec

Containers that index their packets drive any [`IPacketCodec`](xref:Aibell.Audio.IPacketCodec) through
[`PacketTrackDecoder`](xref:Aibell.Audio.PacketTrackDecoder). A codec only has to decode one packet at a time:

```csharp
public sealed class Pcm16Codec(int sampleRate, int channels) : IPacketCodec
{
    public int SampleRate => sampleRate;
    public int Channels => channels;
    public int MaxPacketFrames => 4096;
    public int PreRollPackets => 0;
    public int PreRollFrames => 0;
    public void Reset() { }
    public int Decode(ReadOnlySpan<byte> packet, Span<float> output)
    {
        int samples = packet.Length / 2;
        for (int i = 0; i < samples; i++) output[i] = BinaryPrimitives.ReadInt16LittleEndian(packet[(2 * i)..]) / 32768f;
        return samples / channels;
    }
}

long[] offsets = [44, 4140, 8236];
int[] sizes = [4096, 4096, 4096];
long[] starts = [0, 1024, 2048, 3072]; // one more entry than packets: the end of the media
using PacketTrackDecoder decoder = new(stream, new Pcm16Codec(44100, 2), offsets, sizes, starts, presentStart: 0, presentLength: 3072);
```

`PacketTrackDecoder` then handles seeking (with your pre-roll), presentation trimming, and turns packets your codec rejects (a negative
return) into silence.
