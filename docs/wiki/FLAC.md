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
| **Integrity** | CRC-8 (header) and CRC-16 (frame) | same, plus Ogg page CRC |
| **Chained streams** | — | yes, same format |

## Features

- Every subframe type: constant, verbatim, fixed predictors and LPC up to order 32.
- Partitioned Rice residuals (both parameter widths) and wasted bits.
- Left/side, right/side and mid/side stereo, exact for 32-bit samples.
- Damaged frames become silence; decoding resumes at the next valid frame header.
- `AudioMd5` exposes the STREAMINFO MD5 so you can verify a decode yourself.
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
finishes on the sample numbers in the frame headers.

## Limitations

- Metadata blocks other than STREAMINFO and SEEKTABLE (VORBIS_COMMENT, PICTURE, CUESHEET, APPLICATION) are skipped, not exposed.
- The MD5 signature is exposed but not verified by the decoder.
- Ogg FLAC mapping versions other than 1.x throw `NotSupportedException`.

## See also

[Ogg](Ogg.md) · [Matroska](Matroska.md) (A_FLAC) · [Home](Home.md)
