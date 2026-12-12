# ALAC (Apple Lossless)

![Lossless](https://img.shields.io/badge/type-lossless-059669)
![Library](https://img.shields.io/badge/library-Aibell.Audio.Alac-7c3aed)
![License](https://img.shields.io/badge/license-Apache--2.0-d97706)

Apple Lossless Audio Codec in MP4/M4A files, ported from Apple's open-source reference decoder.

> [!NOTE]
> `Aibell.Audio.Alac` is **Apache-2.0** licensed (derived from Apple's ALAC sources); see `src/Aibell.Audio.Alac/LICENSE.Alac` and `NOTICE`.
> The rest of libaibell is MIT.

## At a glance

| | |
| --- | --- |
| **Class** | `Aibell.Audio.Alac.AlacDecoder` |
| **Entry point** | `AlacDecoder.Open(Stream)` (seekable stream) |
| **Detection** | `AudioContainer.Mp4`, then try `AlacDecoder.Open` |
| **Bit depth** | 16, 20, 24 and 32 bits (`BitDepth`) |
| **Channels** | 1 to 8, output in WAVE order |
| **Sample rates** | any |
| **Seeking** | exact, no pre-roll (every packet stands alone) |
| **Gapless** | edit lists: trims, several pieces in order, empty edits and dwells as silence |

## Quick start

```csharp
using Aibell.Audio.Alac;

using AlacDecoder alac = AlacDecoder.Open(File.OpenRead("lossless.m4a"));
Console.WriteLine($"{alac.BitDepth}-bit ALAC, {alac.SampleRate} Hz, {alac.Channels} ch");
```

Integers up to 24 bits convert to `float` exactly.

## Lower-level API

| Type | Use |
| --- | --- |
| `AlacConfig` | The `ALACSpecificConfig` from the magic cookie: frame length, bit depth, Rice parameters, channels, rate. `AlacConfig.Parse(cookie)`. |
| `AlacFrameDecoder` | Decodes single ALAC packets into interleaved floats, e.g. for another container. Matroska's `A_ALAC` uses it. |

## Packet decoding

```mermaid
flowchart LR
    P[ALAC packet] --> E{element}
    E -->|SCE / CPE / LFE| H[header: shift,<br/>partial frame,<br/>uncompressed?]
    H --> G[adaptive Golomb<br/>residuals]
    G --> DP[dynamic predictor<br/>per channel]
    DP --> M[un-mix stereo pair]
    M --> O[WAVE order, float]
```

## Robustness

A damaged packet is replaced by silence of the same length. Sixteen damaged packets in a row end the stream with
`InvalidDataException`. A track that switches sample entries is decoded with each packet's own magic cookie (all at one rate and channel
count).

## Tags

`Tags` holds the iTunes item list (`ilst`): title, artist, album, album artist, composer, genre, comment, copyright, lyrics, date,
track and disc numbers, every `covr` image, and the `----` ReplayGain items.

## Limitations

- ALAC in other containers (CAF) is not read; Matroska `A_ALAC` is.
- A dwell (media rate 0) plays as silence for its duration. An edit list with any other rate than 0 or 1, which ISO/IEC 14496-12 does not
  allow, is ignored and the whole media plays.

## See also

[AAC](AAC.md) (the other MP4 codec) · [Matroska](Matroska.md) · [Home](Home.md)
