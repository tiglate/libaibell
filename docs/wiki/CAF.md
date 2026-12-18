# CAF

![Container](https://img.shields.io/badge/type-container-0891b2)
![Library](https://img.shields.io/badge/library-Aibell.Audio.Caf-7c3aed)
![Spec](https://img.shields.io/badge/spec-Core%20Audio%20Format%201.0-0891b2)

Plays Apple's Core Audio Format (`.caf`) files whatever codec they hold, written from Apple's *Core Audio Format Specification* 1.0, with
the channel layout values of Apple's `CoreAudioBaseTypes.h`.

## At a glance

| | |
| --- | --- |
| **Class** | `CafDecoder` (returns a `CafTrack`: an `IAudioDecoder` and `IAudioTagSource` with the file's markers, regions, instruments and MIDI data) |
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
| `MAC3`, `MAC6` | [MACE](MACE.md) | MACE 3:1 and 6:1, mono or stereo, the same codec as AIFF-C's |
| `aac ` | [AAC](AAC.md) | the magic cookie holds the ES descriptor (`esds` contents; a bare descriptor or the whole box is taken too) |
| `.mp1`, `.mp2`, `.mp3` | [MP3](MP3.md) | the data chunk read as an MPEG audio stream |
| `alac` | [ALAC](ALAC.md) | decoded by `AlacDecoder` |
| `flac` | [FLAC](FLAC.md) | the magic cookie is a `dfLa` box (see below) |
| `opus` | [Opus](Opus.md) | 48 kHz; the packet table's priming frames are the pre-skip (see below) |

Other formats (AC-3, QDesign…) throw `NotSupportedException`.

## Quick start

```csharp
using Aibell.Audio.Caf;

using CafTrack caf = CafDecoder.Open(File.OpenRead("loop.caf"));
Console.WriteLine($"{caf.Channels} channels, speakers 0x{caf.ChannelMask:X}");

float[] buffer = new float[4096 * caf.Channels];
while (caf.Read(buffer, 4096) is int frames and > 0)
{
    // buffer[..(frames * caf.Channels)], in WAVE channel order
}

foreach (CafRegion region in caf.Regions)
    Console.WriteLine($"{region.Label}: {string.Join(", ", region.Markers.Select(m => $"{m.Type} at {m.Frame}"))}");
```

## Chunks

- `desc` must come first. `data` may have the size −1 of a file still being written; it then runs to the end of the file, and a cut-off last
  packet is left out. Its edit count only dates other chunks (`ovvw`, `peak`) and is skipped.
- `pakt` gives each packet's size and frame count where the description leaves them variable, and the priming and remainder frames, which
  are trimmed: `TotalFrames` is the table's valid frame count. An MP3 stream that a Xing/LAME frame already trims keeps that trim instead.
- `kuki` is the codec's magic cookie (AAC, ALAC, FLAC, and Opus when it holds an identification header).
- `info` strings become tags: title, artist, album, composer, genre, comments, copyright, track number and year.
- `chan` is a layout tag, a channel bitmap or a label per channel. For PCM, G.711 and IMA4 the channels are put in WAVE order and
  `ChannelMask` says which speakers they are. A layout with both surround and rear surround pairs (7.1) puts the rear pair at the back and
  the surround pair at the sides; a surround pair on its own is WAVE's back pair. A layout with a channel WAVE has no speaker for
  (ambisonics, mid/side, wide or top-middle speakers, discrete channels) keeps the stored order with a mask of 0. AAC, MPEG audio and ALAC
  order their channels themselves.

## Markers, regions, instruments and MIDI

`CafTrack` exposes the chunks the specification defines for them:

- `Markers` ('mark'): a type (`CafMarkerType`: generic, track and index marks, loop starts and ends…), a frame, a channel, an optional SMPTE
  time and a label from the strings chunk ('strg').
- `Regions` ('regn'): an identifier, a label, how the region plays (`CafRegionPlayback`: looped, forward, backward, both alternating) and its
  markers.
- `Instruments` ('inst'): the base note (with a fraction), the note and velocity ranges, the gain in decibels, the start, sustain and
  release regions, and a name.
- `Midi` ('midi'): the chunk as it is, which holds what a standard MIDI file does.

Marker positions are counted in the decoder's frames: the specification counts from the first frame of the file, so the priming frames the
decoder drops are subtracted. A damaged chunk gives what comes before the damage.

## FLAC and Opus

Apple's specification names neither, and Apple documents no magic cookie for them. They are read as FFmpeg reads them:

- **FLAC:** the magic cookie is the `dfLa` box of Xiph's *Encapsulation of FLAC in ISO Base Media File Format* (or its contents, or a native
  `fLaC` header): its metadata blocks, STREAMINFO first, head the frames of the data chunk.
- **Opus:** packets are counted by their TOC bytes (RFC 6716), and the packet table's priming frames are the pre-skip. Without a magic
  cookie the identification header is made from the description (one or two channels); a cookie holding an RFC 7845 `OpusHead` is used,
  which allows more channels. Packet table counts at a rate other than 48 kHz are scaled.

## Limitations

- MACE of more than two channels is refused.

## See also

[ALAC](ALAC.md) · [FLAC](FLAC.md) · [Opus](Opus.md) · [AIFF](AIFF.md) (the same IMA4, MACE and G.711 codecs) · [Matroska](Matroska.md) · [Home](Home.md)
