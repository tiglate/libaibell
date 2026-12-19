# Getting started

This page takes you from an empty project to decoded samples in a few minutes.

## 1. Reference the libraries

Install `libaibell` in a .NET 10 project to get all decoder and container reader assemblies.

```bash
dotnet package add libaibell
```

When building from source, you can reference individual projects to ship only the decoders you use. Every format library
depends on `Aibell.Audio.Core`, and a few depend on each other:

```mermaid
flowchart BT
    Core[Aibell.Audio.Core]
    Ogg[Aibell.Audio.Ogg] --> Core
    Wav[Wav] --> Core
    Aiff[Aiff] --> Core
    Au[Au] --> Core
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
    Dec[Decoders] --> Mkv & Aiff & Au & Dsd & Midi & Spc & Wma
```

> [!NOTE]
> MIDI depends on Vorbis because SoundFont 3 banks store their samples as Ogg Vorbis. `Aibell.Audio.Decoders` holds only the
> `AudioDecoders` dispatcher and references every decoder library (Audio CD aside).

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

## 5. Open any format

When you don't know the format in advance, let [`AudioDecoders`](xref:Aibell.Audio.AudioDecoders) pick the decoder. It comes with the NuGet package and is available in `Aibell.Audio.Decoders` when building from source.

```csharp
using Aibell.Audio;

using IAudioDecoder decoder = AudioDecoders.Open("unknown-file");
Console.WriteLine($"{decoder.GetType().Name}: {decoder.SampleRate} Hz, {decoder.Channels} ch");
```

It identifies the file with [`AudioSniffer`](xref:Aibell.Audio.AudioSniffer) (after any ID3v2 tag), tries the AAC, ALAC, Opus and GSM
decoders on an MP4 file, and opens a file without a signature as ADTS AAC, raw GSM or MP3. `AudioDecoders.Identify(stream)` names the
format without opening it. The stream must be seekable; ownership follows the usual rule, except that the MIDI and SPC decoders read the
whole file, so the stream is disposed as soon as they are open.

If you reference only some decoders from source, you can dispatch to them yourself:

```csharp
public static IAudioDecoder Open(Stream file)
{
    byte[] head = new byte[AudioSniffer.HeadLength];
    int read = file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
    int tag = AudioSniffer.Id3v2Length(head.AsSpan(0, read));
    if (tag > 0)
    {
        file.Position = tag;
        read = file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
    }
    AudioContainer container = AudioSniffer.Detect(head.AsSpan(0, read));
    file.Position = 0;
    return container switch
    {
        AudioContainer.Flac => FlacDecoder.Open(file),
        AudioContainer.OggVorbis => VorbisDecoder.Open(file),
        // ... the formats you ship
        _ => Mp3Decoder.Open(file), // no signature: MP3 (or ADTS AAC, raw GSM)
    };
}
```

### Tags

Decoders that read tags implement [`IAudioTagSource`](xref:Aibell.Audio.IAudioTagSource): test for it and read
[`AudioTags`](xref:Aibell.Audio.AudioTags), the same model for every format (title, artists, album, track and disc numbers, date, genres,
pictures, ReplayGain).

```csharp
if (decoder is IAudioTagSource { Tags: { IsEmpty: false } tags }) Console.WriteLine($"{tags.Artist} – {tags.Title}");
```

## 6. Handle errors

| Exception | Meaning | What to do |
| --- | --- | --- |
| `InvalidDataException` | The file is not the format, or it is damaged beyond concealment. | Report a broken file. |
| `NotSupportedException` | A valid file using something the decoder does not implement, or a stream that cannot seek where seeking is required. | Try another decoder, or tell the user the variant is unsupported. |
| [`AudioPasswordException`](xref:Aibell.Audio.AudioPasswordException) | A protected TTA file opened without, or with the wrong, password. | Ask for the password and open again. |
| [`AudioKeyException`](xref:Aibell.Audio.AudioKeyException) | An encrypted MP4 or WebM file opened without the key for its key ID. | Get the key for `KeyId` and open again with [`AudioDecryptionKeys`](xref:Aibell.Audio.AudioDecryptionKeys). |

> [!TIP]
> Damaged frames *inside* a file do not throw: they decode as silence of the same length, so playback keeps its timing.

## Next steps

- [Playing audio](playback.md) sends the samples to the speakers on Linux (ALSA, `aplay`, `pw-play`) and Windows (waveOut, NAudio).
- [Architecture](architecture.md) explains the decoding model, channel order and seeking.
- [Recipes](recipes.md) has ready-made code: WAV export, stereo fold-down, background decoding, custom codecs.
- The [codec guide](../wiki/Home.md) has a page per format.
