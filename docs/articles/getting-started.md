# Getting started

This page takes you from an empty project to decoded samples in a few minutes.

## 1. Reference the libraries

libaibell is split into one assembly per format, so you only ship the decoders you use. Every format library depends on
`Aibell.Audio.Core`; a few depend on each other:

```mermaid
flowchart BT
    Core[Aibell.Audio.Core]
    Ogg[Aibell.Audio.Ogg] --> Core
    Wav[Wav] --> Core
    Aiff[Aiff] --> Core
    Flac[Flac] --> Ogg
    Vorbis[Vorbis] --> Ogg
    Opus[Opus] --> Ogg
    Mp3[Mp3] --> Core
    Aac[Aac] --> Core
    Alac[Alac] --> Core
    Tta[Tta] --> Core
    Wma[Wma] --> Core
    Dsd[Dsd] --> Core
    Cdda[Cdda] --> Core
    Midi[Midi] --> Vorbis
    Rar[Aibell.Archive.Rar]
    Spc[Spc] --> Core
    Spc --> Rar
    Mkv[Matroska] --> Aac & Alac & Flac & Mp3 & Opus & Vorbis & Wav & Tta
```

> [!NOTE]
> MIDI depends on Vorbis because SoundFont 3 banks store their samples as Ogg Vorbis.

Add the projects you need to your solution and reference them:

```xml
<ItemGroup>
  <ProjectReference Include="../libaibell/src/Aibell.Audio.Flac/Aibell.Audio.Flac.csproj" />
  <ProjectReference Include="../libaibell/src/Aibell.Audio.Mp3/Aibell.Audio.Mp3.csproj" />
</ItemGroup>
```

The libraries target **.NET 10** and need no native packages.

## 2. Open a file

Each format has a static `Open` method taking a `Stream`. It reads the headers and returns a decoder positioned at the first frame:

```csharp
using Aibell.Audio;
using Aibell.Audio.Flac;

using IAudioDecoder decoder = FlacDecoder.Open(File.OpenRead("song.flac"));
Console.WriteLine($"{decoder.SampleRate} Hz · {decoder.Channels} ch · {decoder.TotalFrames} frames");
```

> [!IMPORTANT]
> **Stream ownership.** When `Open` succeeds the decoder owns the stream and disposes it with itself. When `Open` throws, the stream is
> still yours to dispose. MIDI and SPC are the exception: they read the whole file into memory and never take the stream.

## 3. Read samples

All decoders produce **interleaved 32-bit float** samples in −1…+1, at the stream's own sample rate, in the **WAVE channel order**
(front left, front right, centre, LFE, back left, back right, …):

```csharp
float[] buffer = new float[4096 * decoder.Channels];
int frames;
while ((frames = decoder.Read(buffer, 4096)) > 0)
{
    Span<float> pcm = buffer.AsSpan(0, frames * decoder.Channels);
    // send pcm to your audio device, encoder or analyser
}
```

A *frame* is one sample for every channel. `Read` may return fewer frames than asked for; it returns 0 only at the end of the stream.

## 4. Seek

```csharp
decoder.Seek(decoder.SampleRate * 30L); // jump to 0:30
```

`Seek` takes a frame number and returns `false` when the source cannot seek there (for example a forward-only network stream).

## 5. Detect the format

When you don't know the format in advance, sniff the first bytes with
[`AudioSniffer`](xref:Aibell.Audio.AudioSniffer) and open the matching decoder:

```csharp
public static IAudioDecoder Open(string path)
{
    FileStream file = File.OpenRead(path);
    try
    {
        AudioContainer container = Sniff(file);
        file.Position = 0;
        switch (container)
        {
            case AudioContainer.Wav: return WavDecoder.Open(file);
            case AudioContainer.Aiff: return AiffDecoder.Open(file);
            case AudioContainer.Flac: return FlacDecoder.Open(file);
            case AudioContainer.OggFlac: return OggFlacDecoder.Open(file);
            case AudioContainer.OggVorbis: return VorbisDecoder.Open(file);
            case AudioContainer.OggOpus: return OggOpusDecoder.Open(file);
            case AudioContainer.Mp4: return OpenMp4(file);
            case AudioContainer.Asf: return WmaDecoder.Open(file);
            case AudioContainer.Tta: return TtaDecoder.Open(file);
            case AudioContainer.Dsf: return DsfDecoder.Open(file);
            case AudioContainer.Dff: return DffDecoder.Open(file);
            case AudioContainer.Matroska: return MatroskaDecoder.Open(file);
            case AudioContainer.Midi:
                using (file) return MidiDecoder.Open(file); // reads the whole file; the decoder keeps no stream
            case AudioContainer.Spc:
                using (file) return SpcDecoder.Open(file);
            default:
                // No signature: MP3 (with or without an ID3v2 tag) or raw GSM.
                byte[] head = new byte[66];
                int read = file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
                file.Position = 0;
                return GsmDecoders.StartsWithRawFrames(head.AsSpan(0, read)) ? GsmDecoders.OpenRaw(file) : Mp3Decoder.Open(file);
        }
    }
    catch
    {
        file.Dispose();
        throw;
    }
}

// Reads the first bytes, skipping an ID3v2 tag (TTA and MP3 files may start with one).
private static AudioContainer Sniff(Stream file)
{
    byte[] head = new byte[AudioSniffer.HeadLength];
    int read = file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
    int tag = AudioSniffer.Id3v2Length(head.AsSpan(0, read));
    if (tag > 0)
    {
        file.Position = tag;
        read = file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
    }
    return AudioSniffer.Detect(head.AsSpan(0, read));
}

// An MP4 file may hold AAC, ALAC, Opus or GSM: each decoder refuses the others with NotSupportedException.
private static IAudioDecoder OpenMp4(Stream file)
{
    Func<Stream, IAudioDecoder>[] candidates = [Mp4AacDecoder.Open, AlacDecoder.Open, Mp4OpusDecoder.Open, GsmDecoders.OpenMp4];
    foreach (Func<Stream, IAudioDecoder> open in candidates)
    {
        try
        {
            file.Position = 0;
            return open(file);
        }
        catch (NotSupportedException)
        {
        }
    }
    throw new NotSupportedException("The MP4 file has no audio track this library decodes.");
}
```

## 6. Handle errors

| Exception | Meaning | What to do |
| --- | --- | --- |
| `InvalidDataException` | The file is not the format, or it is damaged beyond concealment. | Report a broken file. |
| `NotSupportedException` | A valid file using something the decoder does not implement, or a stream that cannot seek where seeking is required. | Try another decoder, or tell the user the variant is unsupported. |
| [`AudioPasswordException`](xref:Aibell.Audio.AudioPasswordException) | A protected TTA file opened without, or with the wrong, password. | Ask for the password and open again. |

> [!TIP]
> Damaged frames *inside* a file do not throw: they decode as silence of the same length, so playback keeps its timing.

## Next steps

- [Playing audio](playback.md) sends the samples to the speakers on Linux (ALSA, `aplay`, `pw-play`) and Windows (waveOut, NAudio).
- [Architecture](architecture.md) explains the decoding model, channel order and seeking.
- [Recipes](recipes.md) has ready-made code: WAV export, stereo fold-down, background decoding, custom codecs.
- The [codec guide](../wiki/Home.md) has a page per format.
