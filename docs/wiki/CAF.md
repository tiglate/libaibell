# CAF

![Container](https://img.shields.io/badge/type-container-0891b2)
![Library](https://img.shields.io/badge/library-Aibell.Audio.Caf-7c3aed)
![Spec](https://img.shields.io/badge/spec-Core%20Audio%20Format%201.0-0891b2)

Plays Apple's Core Audio Format (`.caf`) files whatever codec they hold, written from Apple's *Core Audio Format Specification* 1.0, with
the channel layout values of Apple's `CoreAudioBaseTypes.h`.

## At a glance

| | |
| --- | --- |
| **Class** | `CafDecoder` (returns an `IAudioDecoder` that is also an `IAudioTagSource`) |
| **Entry point** | `CafDecoder.Open(Stream)`: seekable stream at the file start |
| **Detection** | `AudioContainer.Caf`; `AudioDecoders.Open` uses `CafDecoder` |
| **Seeking** | exact |
| **Gapless** | the packet table's priming and remainder frames are trimmed |
| **Channels** | `chan` puts PCM, G.711 and IMA4 channels in WAVE order and sets `ChannelMask` |

## Codecs inside CAF

| `desc` format | Played by | Notes |
| --- | --- | --- |
| `lpcm` | built in | signed integers of 8 to 32 bits in 1 to 4 bytes (high-aligned, either byte order), 32 and 64-bit floats |
| `ulaw`, `alaw` | built in | ITU-T G.711 |
| `ima4` | built in | Apple IMA 4:1 ADPCM, the same codec as AIFF-C's |
| `aac ` | [AAC](AAC.md) | the magic cookie holds the ES descriptor (`esds` contents; a bare descriptor or the whole box is taken too) |
| `.mp1`, `.mp2`, `.mp3` | [MP3](MP3.md) | the data chunk read as an MPEG audio stream |
| `alac` | [ALAC](ALAC.md) | `CafDecoder.Open` returns the `AlacDecoder` |

Other formats (MACE, Opus, FLAC, AC-3…) throw `NotSupportedException`.

## Quick start

```csharp
using Aibell.Audio.Caf;

using IAudioDecoder caf = CafDecoder.Open(File.OpenRead("loop.caf"));
Console.WriteLine($"{caf.Channels} channels, speakers 0x{caf.ChannelMask:X}");

float[] buffer = new float[4096 * caf.Channels];
while (caf.Read(buffer, 4096) is int frames and > 0)
{
    // buffer[..(frames * caf.Channels)], in WAVE channel order
}
```

## Chunks

- `desc` must come first. `data` may have the size −1 of a file still being written; it then runs to the end of the file, and a cut-off last
  packet is left out. Its edit count only dates other chunks (`ovvw`, `peak`) and is skipped.
- `pakt` gives each packet's size and frame count where the description leaves them variable, and the priming and remainder frames, which
  are trimmed: `TotalFrames` is the table's valid frame count. An MP3 stream that a Xing/LAME frame already trims keeps that trim instead.
- `kuki` is the codec's magic cookie (AAC, ALAC).
- `info` strings become tags: title, artist, album, composer, genre, comments, copyright, track number and year.
- `chan` is a layout tag, a channel bitmap or a label per channel. For PCM, G.711 and IMA4 the channels are put in WAVE order and
  `ChannelMask` says which speakers they are. A layout with both surround and rear surround pairs (7.1) puts the rear pair at the back and
  the surround pair at the sides; a surround pair on its own is WAVE's back pair. A layout with a channel WAVE has no speaker for
  (ambisonics, mid/side, wide or top-middle speakers, discrete channels) keeps the stored order with a mask of 0. AAC, MPEG audio and ALAC
  order their channels themselves.

## Limitations

- MACE 3:1 and 6:1 have no published specification; Opus and FLAC in CAF are not in the CAF specification.
- Markers, regions, instrument and MIDI chunks are not read.

## See also

[ALAC](ALAC.md) · [AIFF](AIFF.md) (the same IMA4 and G.711 codecs) · [Matroska](Matroska.md) · [Home](Home.md)
