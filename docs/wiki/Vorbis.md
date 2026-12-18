# Vorbis

![Lossy](https://img.shields.io/badge/type-lossy-2563eb)
![Library](https://img.shields.io/badge/library-Aibell.Audio.Vorbis-7c3aed)
![Spec](https://img.shields.io/badge/spec-Vorbis%20I-0891b2)

Ogg Vorbis I, written from the Vorbis I specification and RFC 3533.

## At a glance

| | |
| --- | --- |
| **Class** | `Aibell.Audio.Vorbis.VorbisDecoder` |
| **Entry point** | `VorbisDecoder.Open(Stream)` |
| **Detection** | `AudioContainer.OggVorbis` |
| **Channels** | as many as the stream declares, output in WAVE order |
| **Seeking** | page bisection by granule position, exact |
| **Forward-only streams** | yes |
| **Gapless** | granule positions trim the start and end |

## Features

- Header parsing (identification, comment, setup) and codebooks with lookup types 1 and 2.
- **Floor 1** and **floor 0** — the LSP envelope of encoders before libVorbis 1.0.
- Residue types 0, 1 and 2, channel coupling.
- Inverse MDCT with window overlap-add for both block sizes.
- Chained streams play on. A link with another sample rate or channel count is converted to the first link's format: resampled with
  `AudioResampler` and, when the channel count differs, folded to stereo with `ChannelMixer` and from there to the first link's channels
  (averaged for mono; front left and right, the rest silent, for more). Call `FollowFormatChanges()` before the first `Read` to play each
  link in its own format instead: `Read` returns 0 once at each change, with `SampleRate`, `Channels` and `FormatVersion` already updated,
  and `TotalFrames` and `Seek` count each link in its own frames.
- The links of a chained stream are found when the file is opened, by bisecting for each link's end, so `TotalFrames` covers the whole chain
  and a seek goes straight to the link it lands in.
- `Comments` holds the comment header's tags, with `METADATA_BLOCK_PICTURE` cover art decoded into `Comments.Pictures`; `Tags` maps
  them to the common `AudioTags` model, ReplayGain included.
- No allocation once a block of each size has played.

## Quick start

```csharp
using Aibell.Audio.Vorbis;

using VorbisDecoder vorbis = VorbisDecoder.Open(File.OpenRead("game.ogg"));
float[] buffer = new float[4096 * vorbis.Channels];
while (vorbis.Read(buffer, 4096) is int frames and > 0)
{
    // buffer[..(frames * vorbis.Channels)]
}
```

Tags are read from the comment header (those of the first link of a chained stream):

```csharp
Console.WriteLine($"{vorbis.Comments["ARTIST"]} – {vorbis.Comments["TITLE"]} ({vorbis.Comments.Vendor})");
```

## Decoding an audio packet

```mermaid
flowchart LR
    P[Packet] --> M[Mode → block size,<br/>mapping]
    M --> FL[Floor per channel<br/>type 0 or 1]
    M --> RS[Residue vectors<br/>type 0 / 1 / 2]
    RS --> CP[Inverse coupling]
    FL --> MUL[floor × residue]
    CP --> MUL
    MUL --> IM[IMDCT + window]
    IM --> OA[Overlap-add with<br/>previous block]
    OA --> O[WAVE order float]
```

## Limitations

- `REPLAYGAIN_*` values are exposed as comment fields but not applied.
- Unless `FollowFormatChanges()` was called, a chained link of another format plays converted: `SampleRate` and `Channels` are the first
  link's, and a link whose rate is more than 16 times higher or lower than the first link's ends the stream.
- Vorbis in Matroska is supported through [Matroska](Matroska.md); Vorbis in MP4 is not.

## See also

[Ogg](Ogg.md) · [Opus](Opus.md) · [MIDI](MIDI.md) (SoundFont 3 samples are Vorbis) · [Home](Home.md)
