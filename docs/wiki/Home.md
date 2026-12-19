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
| 🟢 | [Sun audio](AU.md) | `.au` | `Aibell.Audio.Au` | exact |
| 🟢 | [FLAC](FLAC.md) | `.flac` `.oga` | `Aibell.Audio.Flac` | exact |
| 🟢 | [ALAC](ALAC.md) | `.m4a` `.mp4` `.caf` | `Aibell.Audio.Alac` | exact |
| 🟢 | [TTA](TTA.md) | `.tta` | `Aibell.Audio.Tta` | exact |
| 🟢 | [DSD](DSD.md) | `.dsf` `.dff` | `Aibell.Audio.Dsd` | exact |
| 🟢 | [Audio CD](CDDA.md) | drive | `Aibell.Audio.Cdda` | exact |
| 🔵 | [MP3](MP3.md) | `.mp3` `.mp2` `.mp1` | `Aibell.Audio.Mp3` | exact |
| 🔵 | [AAC](AAC.md) | `.m4a` `.mp4` `.aac` `.latm` `.ts` | `Aibell.Audio.Aac` | exact (MP4, ADTS, LOAS files) |
| 🔵 | [Opus](Opus.md) | `.opus` `.ogg` `.mp4` | `Aibell.Audio.Opus` | exact |
| 🔵 | [Vorbis](Vorbis.md) | `.ogg` `.oga` | `Aibell.Audio.Vorbis` | exact |
| 🔵 | [WMA](WMA.md) | `.wma` `.asf` | `Aibell.Audio.Wma` | exact |
| 🔵 | [GSM 06.10](GSM-610.md) | `.gsm` `.wav` `.aifc` `.mov` | `Aibell.Audio.Core` | exact |
| 🔵 | [MACE](MACE.md) | `.aifc` `.caf` `.mov` | `Aibell.Audio.Core` | exact |
| 🔵 | [QCELP](QCELP.md) | `.qcp` `.3g2` | `Aibell.Audio.Qcelp` | yes² |
| 🟠 | [MIDI](MIDI.md) | `.mid` `.midi` `.rmi` | `Aibell.Audio.Midi` | yes¹ |
| 🟠 | [SPC](SPC.md) | `.spc` `.rsn` | `Aibell.Audio.Spc` | exact |
| 🟣 | [CAF](CAF.md) | `.caf` | `Aibell.Audio.Caf` | exact |
| 🟣 | [Matroska / WebM](Matroska.md) | `.mka` `.mkv` `.webm` | `Aibell.Audio.Matroska` | exact |
| 🟣 | [Ogg](Ogg.md) | `.ogg` `.oga` `.opus` | `Aibell.Audio.Ogg` | by page |
| 🟣 | [RAR](RAR.md) | `.rar` `.rsn` | `Aibell.Archive.Rar` | — |

🟢 PCM and lossless · 🔵 lossy · 🟠 synthesized · 🟣 container or archive

¹ Controllers are restored at the target, and notes still held there start again from their attack.
² From a second of pre-roll: the filter memories are rebuilt, but the first frames can differ slightly from a decode from the start.

## Which decoder do I need?

`AudioDecoders.Open(path)` (or `Open(stream)`), in the `Aibell.Audio.Decoders` library, makes this choice for you and returns the right
decoder. It references every format library; reference the individual libraries instead to ship only the decoders you need, and follow the
chart below:

```mermaid
flowchart TD
    A[First bytes of the file] --> B{AudioSniffer.Detect}
    B -->|Wav| WAV[WavDecoder.Open]
    B -->|Aiff| AIFF[AiffDecoder.Open]
    B -->|Au| AU[AuDecoder.Open]
    B -->|Flac| FLAC[FlacDecoder.Open]
    B -->|OggFlac| OF[OggFlacDecoder.Open]
    B -->|OggVorbis| V[VorbisDecoder.Open]
    B -->|OggOpus| O[OggOpusDecoder.Open]
    B -->|Mp4| MP4{Which codec?}
    MP4 -->|mp4a| AAC[Mp4AacDecoder.Open]
    MP4 -->|alac| ALAC[AlacDecoder.Open]
    MP4 -->|Opus| MO[Mp4OpusDecoder.Open]
    MP4 -->|agsm| G[GsmDecoders.OpenMp4]
    MP4 -->|MAC3 / MAC6| M[MaceDecoders.OpenMp4]
    MP4 -->|sqcp / 0xE1| Q[QcelpDecoder.OpenMp4]
    B -->|Caf| CAF[CafDecoder.Open]
    B -->|Asf| WMA[WmaDecoder.Open]
    B -->|Tta| TTA[TtaDecoder.Open]
    B -->|Qcp| QCP[QcelpDecoder.Open]
    B -->|Dsf / Dff| DSD[DsfDecoder / DffDecoder.Open]
    B -->|Matroska| MKV[MatroskaDecoder.Open]
    B -->|Midi| MIDI[MidiDecoder.Open]
    B -->|Spc| SPC[SpcDecoder.Open]
    B -->|Unknown| A2{AdtsAacDecoder.Sniff?}
    A2 -->|yes| ADTS[AdtsAacDecoder.Open]
    A2 -->|no| L{LoasAacDecoder.Sniff?}
    L -->|yes| LOAS[LoasAacDecoder.Open]
    L -->|no| U{Raw GSM frames?}
    U -->|yes| GR[GsmDecoders.OpenRaw]
    U -->|no| MP3[Mp3Decoder.Open]
```

## Tags

Decoders that read tags implement `IAudioTagSource`. Its `Tags` property is an `AudioTags`: one model whatever the source format, never
null (`AudioTags.Empty` when the file has none).

```csharp
using IAudioDecoder decoder = AudioDecoders.Open("song.m4a");
if (decoder is IAudioTagSource { Tags: { IsEmpty: false } tags })
{
    Console.WriteLine($"{tags.Artist} – {tags.Title} · {tags.Album} ({tags.Year}) · {tags.TrackNumber}/{tags.TrackTotal}");
    AudioPicture? cover = tags.FrontCover;            // MediaType + Data
    double? gain = tags.ReplayGain.TrackGain;          // dB to reach −18 LUFS; not applied
}
```

| Format | Read from |
| --- | --- |
| FLAC, Ogg FLAC, Vorbis, Ogg Opus | Vorbis comments, PICTURE blocks and `METADATA_BLOCK_PICTURE`; Opus R128 gains |
| MP3, TTA, ADTS AAC | ID3v2 (2.2–2.4) at the start, then an appended ID3v2.4 tag, APEv2, Lyrics3 and ID3v1 at the end (seekable streams only); for MP3, the LAME header's ReplayGain fields |
| AAC, ALAC and Opus in MP4 | the iTunes item list (`ilst`), with `covr` cover art, `----` ReplayGain items and Sound Check (`iTunNORM`) |
| WAV | `id3 ` chunk, then `LIST/INFO` |
| CAF | the `info` chunk (with ALAC and AAC, also what their decoder reads) |
| AIFF / AIFF-C | `ID3 ` chunk, then `NAME`, `AUTH`, `(c) `, `ANNO` / `COMT` |
| DSF / DSDIFF | ID3v2 metadata chunk (DSF), `ID3 ` chunk then `DIIN` and `COMT` (DSDIFF) |
| WMA / ASF | Content Description, Extended Content Description (`WM/AlbumTitle`, `WM/Picture`…) and the Metadata Library |
| SPC | ID666 and xid6 |
| Matroska / WebM | the tags aimed at the track played or the whole file, with the attached pictures; chapters with `MatroskaChapters.Read(file)` |
| MIDI | the sequence name, copyright notice and text events; an RMID file's `LIST/INFO` |
| GSM in QuickTime / MP4 | the iTunes item list (`ilst`), as for AAC |
| Audio CD | CD-Text: `drive.ReadCdText()?.ToAudioTags(trackNumber)`; ISRCs and the catalog number from the drive reader |

When a file carries several tag formats, the first one listed wins field by field (`AudioTags.MergeWith`). The parsers are public too:
`Id3Tags.ReadV2`, `Id3Tags.ReadV1`, `ApeTags.Read`, `Mp4Metadata.Read` and `AudioTags.FromVorbisComments`. Format-specific data stays
on the decoder: `Comments` (Vorbis comments), FLAC `Pictures`, `SpcTags`, the WAV `bext` chunk, cue points and sampler loops, the AIFF
markers and instrument.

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
| `AudioKeyException` | An encrypted MP4 file (Common Encryption) or WebM file (WebM encryption) opened without the key for its key ID (`KeyId`). |

Damaged frames inside a file never throw: they play as silence of the same length.

## More

- **[Playing audio](https://github.com/tiglate/libaibell/blob/main/docs/articles/playback.md)**: complete players for Linux (ALSA, `aplay`, `pw-play`) and Windows (waveOut, NAudio).
- **API reference**: every type and member, generated with docfx from the source comments (`./make.sh docs`).
- **[README](https://github.com/tiglate/libaibell#readme)**: features, installation and build instructions.
- **[TODO](https://github.com/tiglate/libaibell/blob/main/TODO.md)**: what is not supported yet.
