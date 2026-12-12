# libaibell codec guide

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![Pure C#](https://img.shields.io/badge/native%20code-none-059669)
![License](https://img.shields.io/badge/license-MIT-0891b2)

Welcome! This wiki has one page per format that **libaibell** decodes: what it supports, how to open it, worked examples, how seeking
works and what is not supported yet.

## Pick your format

| | Format | Extensions | Library | Seeking |
| :-: | --- | --- | --- | --- |
| 🟢 | [WAV / RF64](WAV.md) | `.wav` `.rf64` `.bwf` | `Aibell.Audio.Wav` | exact |
| 🟢 | [AIFF / AIFF-C](AIFF.md) | `.aif` `.aiff` `.aifc` | `Aibell.Audio.Aiff` | exact |
| 🟢 | [FLAC](FLAC.md) | `.flac` `.oga` | `Aibell.Audio.Flac` | exact |
| 🟢 | [ALAC](ALAC.md) | `.m4a` `.mp4` | `Aibell.Audio.Alac` | exact |
| 🟢 | [TTA](TTA.md) | `.tta` | `Aibell.Audio.Tta` | exact |
| 🟢 | [DSD](DSD.md) | `.dsf` `.dff` | `Aibell.Audio.Dsd` | exact |
| 🟢 | [Audio CD](CDDA.md) | drive | `Aibell.Audio.Cdda` | exact |
| 🔵 | [MP3](MP3.md) | `.mp3` `.mp2` `.mp1` | `Aibell.Audio.Mp3` | exact |
| 🔵 | [AAC](AAC.md) | `.m4a` `.mp4` `.aac` `.ts` | `Aibell.Audio.Aac` | exact (MP4) |
| 🔵 | [Opus](Opus.md) | `.opus` `.ogg` `.mp4` | `Aibell.Audio.Opus` | exact |
| 🔵 | [Vorbis](Vorbis.md) | `.ogg` `.oga` | `Aibell.Audio.Vorbis` | exact |
| 🔵 | [WMA](WMA.md) | `.wma` `.asf` | `Aibell.Audio.Wma` | exact |
| 🔵 | [GSM 06.10](GSM-610.md) | `.gsm` `.wav` `.aifc` `.mov` | `Aibell.Audio.Core` | exact |
| 🟠 | [MIDI](MIDI.md) | `.mid` `.midi` `.rmi` | `Aibell.Audio.Midi` | yes¹ |
| 🟠 | [SPC](SPC.md) | `.spc` `.rsn` | `Aibell.Audio.Spc` | exact |
| 🟣 | [Matroska / WebM](Matroska.md) | `.mka` `.mkv` `.webm` | `Aibell.Audio.Matroska` | exact |
| 🟣 | [Ogg](Ogg.md) | `.ogg` `.oga` `.opus` | `Aibell.Audio.Ogg` | by page |
| 🟣 | [RAR](RAR.md) | `.rar` `.rsn` | `Aibell.Archive.Rar` | — |

🟢 PCM and lossless · 🔵 lossy · 🟠 synthesized · 🟣 container or archive

¹ Controllers are restored at the target; notes already sounding there are not restarted.

## Which decoder do I need?

```mermaid
flowchart TD
    A[First bytes of the file] --> B{AudioSniffer.Detect}
    B -->|Wav| WAV[WavDecoder.Open]
    B -->|Aiff| AIFF[AiffDecoder.Open]
    B -->|Flac| FLAC[FlacDecoder.Open]
    B -->|OggFlac| OF[OggFlacDecoder.Open]
    B -->|OggVorbis| V[VorbisDecoder.Open]
    B -->|OggOpus| O[OggOpusDecoder.Open]
    B -->|Mp4| MP4{Which codec?}
    MP4 -->|mp4a| AAC[Mp4AacDecoder.Open]
    MP4 -->|alac| ALAC[AlacDecoder.Open]
    MP4 -->|Opus| MO[Mp4OpusDecoder.Open]
    MP4 -->|agsm| G[GsmDecoders.OpenMp4]
    B -->|Asf| WMA[WmaDecoder.Open]
    B -->|Tta| TTA[TtaDecoder.Open]
    B -->|Dsf / Dff| DSD[DsfDecoder / DffDecoder.Open]
    B -->|Matroska| MKV[MatroskaDecoder.Open]
    B -->|Midi| MIDI[MidiDecoder.Open]
    B -->|Spc| SPC[SpcDecoder.Open]
    B -->|Unknown| U{Raw GSM frames?}
    U -->|yes| GR[GsmDecoders.OpenRaw]
    U -->|no| MP3[Mp3Decoder.Open]
```

## The common contract

Every decoder implements `IAudioDecoder`:

```csharp
using IAudioDecoder decoder = FlacDecoder.Open(File.OpenRead("song.flac"));

float[] buffer = new float[4096 * decoder.Channels];
int frames;
while ((frames = decoder.Read(buffer, 4096)) > 0)
{
    // buffer[..(frames * decoder.Channels)]: interleaved float in -1..+1, WAVE channel order
}
decoder.Seek(decoder.SampleRate * 30L); // 0:30
```

| Member | Meaning |
| --- | --- |
| `SampleRate` | Output rate in Hz (never resampled). |
| `Channels` | Interleaved channels per frame. |
| `ChannelMask` | WAVE speaker mask, or 0 for the default layout. |
| `TotalFrames` | Length in frames, or −1 when unknown. |
| `Read(Span<float>, int)` | Decodes up to *n* frames; 0 at the end. |
| `Seek(long)` | Moves to a frame; `false` when the source cannot seek. |

> [!IMPORTANT]
> A decoder **owns** the stream it was opened on and disposes it with itself. If `Open` throws, the stream is still yours.

## Errors at a glance

| Exception | When |
| --- | --- |
| `InvalidDataException` | Not this format, or damaged beyond concealment. |
| `NotSupportedException` | A valid file using a feature this decoder does not implement, or a non-seekable stream where seeking is needed. |
| `AudioPasswordException` | A protected TTA file without, or with the wrong, password. |

Damaged frames inside a file never throw: they play as silence of the same length.

## More

- **[Playing audio](https://github.com/tiglate/libaibell/blob/main/docs/articles/playback.md)**: complete players for Linux (ALSA, `aplay`, `pw-play`) and Windows (waveOut, NAudio).
- **API reference**: every type and member, generated with docfx from the source comments (`./make.sh docs`).
- **[README](https://github.com/tiglate/libaibell#readme)**: features, installation and build instructions.
- **[TODO](https://github.com/tiglate/libaibell/blob/main/TODO.md)**: what is not supported yet.
