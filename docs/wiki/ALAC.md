# ALAC (Apple Lossless)

![Lossless](https://img.shields.io/badge/type-lossless-059669)
![Library](https://img.shields.io/badge/library-Aibell.Audio.Alac-7c3aed)
![License](https://img.shields.io/badge/license-Apache--2.0-d97706)

Apple Lossless Audio Codec in MP4/M4A and Core Audio Format (`.caf`) files, ported from Apple's open-source reference decoder.

> [!NOTE]
> `Aibell.Audio.Alac` is **Apache-2.0** licensed (derived from Apple's ALAC sources); see `src/Aibell.Audio.Alac/LICENSE.Alac` and `NOTICE`.
> The rest of libaibell is MIT.

## At a glance

| | |
| --- | --- |
| **Class** | `Aibell.Audio.Alac.AlacDecoder` |
| **Entry point** | `AlacDecoder.Open(Stream)` (seekable stream) |
| **Detection** | `AudioContainer.Mp4` (then try `AlacDecoder.Open`) or `AudioContainer.Caf` |
| **Bit depth** | 16, 20, 24 and 32 bits (`BitDepth`) |
| **Channels** | 1 to 8, output in WAVE order |
| **Sample rates** | any |
| **Seeking** | exact, no pre-roll (every packet stands alone) |
| **Gapless** | MP4 edit lists: trims, several pieces in order, empty edits and dwells as silence; CAF priming and remainder frames |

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

## CAF files

`AlacDecoder.Open` reads Core Audio Format files too (Apple, *Core Audio Format Specification* 1.0), recognised by their `caff` header:

- `desc` must come first and name `alac`; `AlacDecoder.Open` refuses CAF files of other codecs with `NotSupportedException`, and
  [`CafDecoder`](CAF.md) plays them.
- `kuki` is the magic cookie, bare or in its `frma`/`alac` atoms.
- `pakt` gives each packet's size (and frame count, when the description leaves it variable). Its priming and remainder frames are trimmed,
  so `TotalFrames` is the table's valid frame count. Writers that count the last, partial packet as whole (FFmpeg does) are corrected
  from that packet's own header.
- `data` may have the size −1 of a file still being written; it then runs to the end of the file.
- `info` strings become tags.
- A packet table or audio chunk that is cut off plays the packets it fully holds.

## Tags

In MP4, `Tags` holds the iTunes item list (`ilst`): title, artist, album, album artist, composer, genre, comment, copyright, lyrics, date,
track and disc numbers, every `covr` image, and the `----` ReplayGain items. In CAF it holds the `info` chunk's title, artist, album,
composer, genre, comments, copyright, track number and year.

## Limitations

- An encrypted MP4 file (Common Encryption: `cenc`, `cens`, `cbc1` or `cbcs`) plays with your key: `AlacDecoder.Open(stream, keys)`; see
  [AAC](AAC.md#encrypted-m4a-files).
- Matroska `A_ALAC` is read by `MatroskaDecoder`, and CAF files of other codecs by [`CafDecoder`](CAF.md). A CAF channel layout (`chan`)
  is not used: ALAC's own channel order applies.
- A dwell (media rate 0) plays as silence for its duration. An edit list with any other rate than 0 or 1, which ISO/IEC 14496-12 does not
  allow, is ignored and the whole media plays.

## See also

[AAC](AAC.md) (the other MP4 codec) · [CAF](CAF.md) · [Matroska](Matroska.md) · [Home](Home.md)
