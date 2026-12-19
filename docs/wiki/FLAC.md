# FLAC

![Lossless](https://img.shields.io/badge/type-lossless-059669)
![Library](https://img.shields.io/badge/library-Aibell.Audio.Flac-7c3aed)
![Spec](https://img.shields.io/badge/spec-RFC%209639-0891b2)

Free Lossless Audio Codec, native (`.flac`) and in Ogg (`.oga`), written from RFC 9639.

## At a glance

| | Native FLAC | Ogg FLAC |
| --- | --- | --- |
| **Class** | `FlacDecoder` | `OggFlacDecoder` |
| **Entry point** | `FlacDecoder.Open(Stream)` | `OggFlacDecoder.Open(Stream)` |
| **Detection** | `AudioContainer.Flac` | `AudioContainer.OggFlac` |
| **Bit depth** | 4–32 bits | 4–32 bits |
| **Channels** | 1–8, all stereo decorrelation modes | same |
| **Seeking** | SEEKTABLE, else bisection of frame headers | bisection of Ogg pages by granule |
| **Integrity** | CRC-8 (header), CRC-16 (frame), opt-in MD5 | same, plus Ogg page CRC |
| **Chained streams** | — | yes, same format |

## Features

- Every subframe type: constant, verbatim, fixed predictors and LPC up to order 32.
- Partitioned Rice residuals (both parameter widths) and wasted bits.
- Left/side, right/side and mid/side stereo, exact for 32-bit samples.
- Damaged frames become silence; decoding resumes at the next valid frame header.
- `AudioMd5` exposes the STREAMINFO MD5; `VerifyAudioMd5()` decodes the whole file and checks it (opt-in), on both classes.
- `Comments` holds the VORBIS_COMMENT tags and `Pictures` the PICTURE blocks (cover art), on both classes; `Tags` maps both to the
  common `AudioTags` model, ReplayGain included.
- `CueSheet` holds the CUESHEET block (RFC 9639 section 8.7): the media catalog number, lead-in, and every track with its offset,
  number, ISRC, type, pre-emphasis flag and index points, the lead-out last. A damaged block gives `null`.
- No allocation while decoding.

## Quick start

```csharp
using Aibell.Audio.Flac;

using FlacDecoder flac = FlacDecoder.Open(File.OpenRead("album.flac"));
Console.WriteLine($"{flac.BitsPerSample}-bit, MD5 {Convert.ToHexString(flac.AudioMd5)}");

float[] buffer = new float[4096 * flac.Channels];
while (flac.Read(buffer, 4096) is int frames and > 0)
{
    // buffer[..(frames * flac.Channels)]
}
```

Tags and cover art come with the decoder:

```csharp
Console.WriteLine($"{flac.Comments["ARTIST"]} – {flac.Comments["TITLE"]}");
foreach (string genre in flac.Comments.GetValues("GENRE")) Console.WriteLine(genre);
AudioPicture? cover = flac.Pictures.FirstOrDefault(p => p.Type == PictureType.FrontCover);
if (cover is { IsLink: false }) File.WriteAllBytes("cover" + (cover.MediaType == "image/png" ? ".png" : ".jpg"), cover.Data);
```

`VerifyAudioMd5()` checks the file against its signature: it reads the whole file, returns `true` or `false` (`null` when the encoder stored
no signature) and puts the decoder back where it was. It needs a seekable stream. In a chained Ogg FLAC stream only the first link is
checked, since each link carries its own signature.

```csharp
if (flac.VerifyAudioMd5() == false) Console.WriteLine("The audio does not match its MD5 signature.");
```

A CD rip that kept its cue sheet lists its tracks:

```csharp
if (flac.CueSheet is { } sheet)
{
    foreach (FlacCueSheetTrack track in sheet.Tracks.SkipLast(1)) // the last is the lead-out
        Console.WriteLine($"Track {track.Number} at {TimeSpan.FromSeconds((double)track.Offset / flac.SampleRate)} {track.Isrc}");
}
```

Ogg FLAC is the same with another class:

```csharp
using OggFlacDecoder oggFlac = OggFlacDecoder.Open(File.OpenRead("album.oga"));
```

## Frame decoding

```mermaid
flowchart LR
    S[Frame header<br/>sync, block size,<br/>rate, channels, CRC-8] --> SF{Subframe per channel}
    SF -->|CONSTANT| C[one value]
    SF -->|VERBATIM| V[raw samples]
    SF -->|FIXED 0–4| X[fixed predictor<br/>+ Rice residual]
    SF -->|LPC 1–32| L[quantized LPC<br/>+ Rice residual]
    C & V & X & L --> W[undo wasted bits]
    W --> D[stereo decorrelation<br/>L/S · R/S · M/S]
    D --> CRC[CRC-16 check]
    CRC --> O[float output]
```

## Seeking

The native decoder looks up the nearest SEEKTABLE point at or before the target. Without a seek table it bisects the file, recognizing
frame headers by their sync code and CRC-8, and then decodes forward to the exact sample. Ogg FLAC bisects pages by granule position and
finishes on the sample numbers in the frame headers. In a chained Ogg FLAC stream the links are found when the file is opened, so
`TotalFrames` covers the whole chain and a seek goes straight to the link it lands in.

## Limitations

- APPLICATION metadata blocks are skipped, not exposed.
- The MD5 signature is checked only when `VerifyAudioMd5()` is called. Pre-emphasis flagged in the cue sheet is reported, not undone.
- Ogg FLAC mapping versions other than 1.x throw `NotSupportedException`.

## See also

[Ogg](Ogg.md) · [Matroska](Matroska.md) (A_FLAC) · [CAF](CAF.md) · [Home](Home.md)
