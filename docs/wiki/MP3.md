# MP3 (MPEG audio Layers I, II, III)

![Lossy](https://img.shields.io/badge/type-lossy-2563eb)
![Library](https://img.shields.io/badge/library-Aibell.Audio.Mp3-7c3aed)
![Gapless](https://img.shields.io/badge/gapless-LAME%20tag-0891b2)

MPEG-1, MPEG-2 and MPEG-2.5 audio, Layers I, II and III, written from ISO/IEC 11172-3 and 13818-3.

## At a glance

| | |
| --- | --- |
| **Class** | `Aibell.Audio.Mp3.Mp3Decoder` |
| **Entry point** | `Mp3Decoder.Open(Stream)` |
| **Detection** | no fixed signature: `AudioContainer.Unknown`, then `Mp3Decoder.Sniff(head)` |
| **Versions** | MPEG-1 (32/44.1/48 kHz), MPEG-2 (16/22.05/24 kHz), MPEG-2.5 (8/11.025/12 kHz) |
| **Layers** | I, II, III, including free-format bit rates |
| **Channels** | mono, stereo, joint stereo (M/S and intensity), dual channel |
| **Seeking** | exact, through an index of the frames (seekable streams) |
| **Forward-only streams** | yes (plays from the start; no seeking) |
| **Gapless** | Xing/Info/LAME tag: encoder delay and padding are trimmed (a VBRI header gives the frame count only) |

## Quick start

```csharp
using Aibell.Audio.Mp3;

using Mp3Decoder mp3 = Mp3Decoder.Open(File.OpenRead("podcast.mp3"));
Console.WriteLine($"{mp3.SampleRate} Hz, {mp3.Channels} ch, {mp3.TotalFrames} frames");
```

A leading ID3v2 tag is read into `Tags`, whether or not the stream can seek. On a seekable stream the tags at the end are read too and
fill the fields the leading tag leaves empty, in this order: an ID3v2.4 tag appended with a footer, an APEv2 tag, a Lyrics3 (v1 or v2.00)
tag and an ID3v1 tag. `Chapters` holds the chapters (`CHAP`) and tables of contents (`CTOC`) of the leading tag, each with the tags of its
embedded frames; `Id3Tags.ReadChapters` reads them from any ID3v2 tag. ReplayGain values that no tag gives come from the LAME extension of the
Xing/Info frame (its radio gain, audiophile gain and peak), and an iTunes Sound Check comment (`iTunNORM`) gives the track gain when there
are no ReplayGain frames:

```csharp
AudioTags tags = mp3.Tags;
Console.WriteLine($"{tags.Artist} – {tags.Title} ({tags.Year}), {tags.Genre}");
```

ID3v2.2, 2.3 and 2.4 are read with unsynchronisation, the extended header, zlib-compressed frames and v2.4 tags whose frame sizes were
written as plain numbers. Encrypted frames are skipped.

### Sniffing helpers

| Method | True when |
| --- | --- |
| `Mp3Decoder.Sniff(head)` | the bytes start with an ID3v2 tag or two valid frame headers in a row |
| `Mp3Decoder.StartsWithFrame(head)` | the bytes start with a valid Layer III header |
| `Mp3Decoder.StartsWithFrameAfterPadding(head)` | the same, after zero padding some taggers write |
| `Mp3Decoder.ContainsFrameRun(data)` | three frames follow one another anywhere — a live stream joined mid-frame |

## Decoding pipeline (Layer III)

```mermaid
flowchart LR
    S[Sync + header] --> SI[Side info]
    SI --> R[Bit reservoir<br/>main data]
    R --> SF[Scale factors]
    SF --> H[Huffman decode<br/>big values + count1]
    H --> Q[Requantize]
    Q --> ST[Stereo: M/S,<br/>intensity]
    ST --> RO[Reorder short blocks]
    RO --> AA[Alias reduction]
    AA --> IM[IMDCT<br/>long / short / mixed]
    IM --> PS[Polyphase<br/>synthesis]
    PS --> O[float PCM]
```

Layers I and II skip the Huffman and IMDCT stages: subband samples go straight to the synthesis filterbank.

## Gapless playback

When the first frame is a Xing/Info frame with a LAME extension, the decoder drops the encoder delay (plus the decoder's own 529-sample
delay) at the start and the padding at the end, and `TotalFrames` is the original length. Albums mastered gaplessly then play gaplessly.

A Fraunhofer VBRI frame is skipped like a Xing frame and its frame count (version 1) gives the length of a forward-only stream. Its seek
table is not used, since the frame index already seeks exactly. Its delay field (a big-endian 16-bit number) is not applied either: no
available source says what it counts or from where, and FFmpeg, mpg123 and MediaInfo ignore it too. A VBRI file plays with its encoder
delay and padding. Fraunhofer encoders can also store the original length in the ancillary data of the next frame (Original File Length,
OFL); it is not read.

## Robustness

The decoder resynchronizes after damage by requiring consecutive compatible frame headers. A frame that cannot be decoded is replaced by
silence, so timing is preserved.

## Limitations

- An ID3v2.3 tag appended at the end of the file has no footer to find it by, and is not read.
- The delay of a VBRI (Fraunhofer) header is not applied, and Original File Length (OFL) data is not read, so Fraunhofer files are not
  trimmed gaplessly.
- The MPEG-2 BC multichannel extension is not decoded; such files play as their backwards-compatible stereo.

## See also

[Matroska](Matroska.md) (A_MPEG/L1–L3) · [AAC](AAC.md) (MPEG-TS can carry MP3) · [Home](Home.md)
