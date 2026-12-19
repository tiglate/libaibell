# WAV / RF64

![PCM](https://img.shields.io/badge/type-PCM%20%2F%20ADPCM-059669)
![Library](https://img.shields.io/badge/library-Aibell.Audio.Wav-7c3aed)
![Streams](https://img.shields.io/badge/forward--only%20streams-yes-0891b2)

`WavDecoder` reads RIFF/WAVE and RF64 files: uncompressed PCM, floating point, telephony companding and the classic ADPCM codecs.

## At a glance

| | |
| --- | --- |
| **Class** | `Aibell.Audio.Wav.WavDecoder` |
| **Entry point** | `WavDecoder.Open(Stream)` |
| **Detection** | `WavDecoder.Sniff(head)` or `AudioSniffer.Detect(head) == AudioContainer.Wav` |
| **Channels** | any; speaker mask from `WAVE_FORMAT_EXTENSIBLE` |
| **Seeking** | exact (needs a seekable stream) |
| **Forward-only streams** | yes — an unknown data size runs to the end of the stream |
| **Specifications** | Microsoft WAVE format notes, Microsoft Multimedia Standards Update (1994), EBU Tech 3306 (RF64), ITU-T G.711, ITU-T G.726 (with Annex A and Corrigendum 1), IMA ADPCM recommended practice, Yamaha Y8950 Application Manual, ETSI EN 300 961, RFC 2361 |

## Supported encodings

| Format tag | Encoding | Bit depths |
| --- | --- | --- |
| `0x0001` PCM | Signed integer (unsigned for 8-bit) | 8, 16, 24, 32 |
| `0x0003` IEEE float | Floating point | 32, 64 |
| `0x0006` A-law | ITU-T G.711 | 8 |
| `0x0007` μ-law | ITU-T G.711 | 8 |
| `0x0011` IMA ADPCM | 4-bit adaptive differential PCM | 4 |
| `0x0002` MS ADPCM | Microsoft adaptive differential PCM | 4 |
| `0x0020` Yamaha ADPCM | Yamaha Y8950 / YM2608 ADPCM, mono or stereo | 4 |
| `0x0040` G.721 ADPCM | CCITT G.721 (32 kbit/s at 8 kHz), decoded by ITU-T G.726, mono or stereo | 4 |
| `0x0014` G.723 ADPCM | CCITT G.723 (24 or 40 kbit/s at 8 kHz), decoded by ITU-T G.726, mono or stereo | 3, 5 |
| `0x0022` TrueSpeech | DSP Group TrueSpeech 8.5 speech codec, mono, 32-byte frames of 240 samples | — |
| `0x0031` GSM 6.10 | Speech codec, 65-byte blocks — see [GSM 06.10](GSM-610.md) | — |
| `0xFFFE` Extensible | Any of the above, with a speaker mask | — |

RF64 (`ds64` chunk) lifts the 4 GiB RIFF limit; broadcast WAVE (BWF) files are ordinary RIFF/WAVE and play too.

## Quick start

```csharp
using Aibell.Audio.Wav;

using WavDecoder wav = WavDecoder.Open(File.OpenRead("surround.wav"));
Console.WriteLine($"{wav.SampleRate} Hz, {wav.Channels} ch, mask 0x{wav.ChannelMask:X}");

float[] buffer = new float[4096 * wav.Channels];
while (wav.Read(buffer, 4096) is int frames and > 0)
{
    // buffer[..(frames * wav.Channels)]
}
```

### Tags and metadata chunks

| Property | Chunk |
| --- | --- |
| `Tags` | `id3 `, with gaps filled from `LIST/INFO` (`INAM`, `IART`, `IPRD`, `IGNR`, `ICMT`, `ICOP`, `ICRD`, `ITRK`/`IPRT`) |
| `BroadcastExtension` | `bext` (EBU Tech 3285 v0–v2): description, originator, time reference, loudness, coding history |
| `CuePoints` | `cue `, labelled from `LIST/adtl` `labl` and with comments from `note` |
| `LabeledTexts` | `LIST/adtl` `ltxt`: text for a region starting at a cue point, with its purpose, country, language, dialect and code page |
| `Sampler` | `smpl`: unity note, pitch fraction, loops, manufacturer, product, sample period, SMPTE format and offset, and the sampler-specific data |
| `Instrument` | `inst`: unshifted note, fine tune, gain, and the note and velocity ranges |

Chunks after the `data` chunk are read only when the stream's length is known; on a pipe only the chunks before the audio are read.

### Reading from a pipe or the network

The decoder never needs to seek just to play, so it works on forward-only streams:

```csharp
using WavDecoder piped = WavDecoder.Open(Console.OpenStandardInput());
```

`Seek` returns `false` on such streams, and `TotalFrames` is −1 when the header does not give the data size.

## How it works

```mermaid
flowchart LR
    H[RIFF / RF64 header] --> C{chunks}
    C -->|fmt | F[format tag, rate,<br/>channels, block align]
    C -->|ds64| R[64-bit sizes]
    C -->|data| D[samples]
    F --> K{codec}
    K -->|PCM / float / G.711| P[convert to float]
    K -->|IMA / MS / Yamaha / G.72x ADPCM,<br/>TrueSpeech| B[BlockCodec:<br/>decode whole blocks]
    K -->|GSM 6.10| G[Gsm610 blocks<br/>+ saved seek states]
    D --> P & B & G
    P & B & G --> O[interleaved float]
```

## Seeking

- **PCM, float, A-law, μ-law**: computed directly from the frame number.
- **IMA and MS ADPCM**: every block decodes on its own; the decoder jumps to the block and drops the frames before the target.
- **Yamaha, G.721 and G.723 ADPCM**: the decoder state carries from the first sample to the last, so the decoder restores a
  state saved while playing (every 16 384 frames, further apart in very long files) and decodes on to the target. Seeks land on the same samples as playing from
  the start.
- **TrueSpeech**: the same, with a state saved every 512 frames (about 15 s; further apart in very long files).
- **GSM 6.10**: the decoder state carries from frame to frame, so the decoder restores a state saved while playing (or by a background
  scan of the file) — see [GSM 06.10](GSM-610.md).

## Limitations

- Other compressed format tags (MP3-in-WAV `0x0055`, G.722, the raw G.726 tags `0x0045` and `0x0064`…) throw
  `NotSupportedException`.
- Yamaha ADPCM must be 4-bit mono or stereo. Its low-nibble-first code order and left–right alternation follow OxideAV's MIT-licensed
  decoder, since no Yamaha document describes the WAVE layout.
- G.721 and G.723 play the 14-bit uniform PCM of G.726 Annex A (the reconstructed signal through its output limiter, scaled to 16 bits),
  not the A-law or μ-law code a telephone link would carry: the format names no PCM law, so, as that annex does, the Recommendation's log
  PCM conversion and synchronous coding adjustment are left out. The decoder matches all 80 G.726
  Appendix II test sequences bit for bit: both laws, from reset and after homing, the cross-law sets, and all four rates, 16 kbit/s
  included, though no WAVE format carries it (set `AIBELL_G726_VECTORS` to run them). The auxiliary bytes at the start of each block are
  skipped unread.
- TrueSpeech must be mono, in 32-byte frames of 240 samples, revision 1. A frame whose pulse positions or pitch delay are out of range
  plays as 240 samples of silence and leaves the decoder state as it was. The arithmetic follows the Windows decoder; older FFmpeg
  releases (6.1, for one) decode a slightly different variant, which the tests also check bit for bit against FFmpeg.
- GSM 6.10 must be mono in 65-byte blocks of 320 samples (the Microsoft packing).

## See also

[AIFF](AIFF.md) · [GSM 06.10](GSM-610.md) · [Home](Home.md)
