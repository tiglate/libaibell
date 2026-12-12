# Audio CD

![PCM](https://img.shields.io/badge/type-Red%20Book%20PCM-059669)
![Library](https://img.shields.io/badge/library-Aibell.Audio.Cdda-7c3aed)
![Platforms](https://img.shields.io/badge/platforms-Linux%20%7C%20Windows-0891b2)

Plays tracks straight off an audio CD by digital audio extraction.

## At a glance

| | |
| --- | --- |
| **Classes** | `CddaDecoder`, `CdAudioReader`, `ICdAudioReader` |
| **Format** | 44.1 kHz, 16-bit, stereo; 2352-byte sectors, 75 per second |
| **Platforms** | Linux (`/dev/sr0`, needs read access — usually the `cdrom` group) and Windows (`E:`) |
| **Seeking** | exact, by sector |

## Quick start

```csharp
using Aibell.Audio.Cdda;

ICdAudioReader drive = CdAudioReader.Open(OperatingSystem.IsWindows() ? "E:" : "/dev/sr0");
using CddaDecoder track = new(drive, startLba: 0, endLba: 75 * 60 * 4); // the decoder owns the drive reader
```

`startLba` is the track's first sector (0 is the position `00:02:00`, just after the lead-in) and `endLba` the sector after its last.

> [!WARNING]
> The library does not read the disc's table of contents yet, so track boundaries must come from elsewhere (a TOC reader, a cue sheet, or
> a disc database). See [TODO](https://github.com/tiglate/libaibell/blob/main/TODO.md).

## Scratches

```mermaid
flowchart LR
    R[Read 16 sectors<br/>≈ 0.2 s] -->|ok| C[convert to float]
    R -->|fails| Y[retry each sector 3×]
    Y -->|still bad| S[play the sector as silence]
    S --> K{2 s of bad sectors<br/>in a row?}
    K -->|yes| E[stop: disc gone or damaged]
    K -->|no| R
    C --> R
```

A scratch costs a click instead of the track.

## Custom drives

Implement `ICdAudioReader.ReadSectors` to play from an image file, a network drive or a test double:

| `ReadSectors` returns | Meaning |
| --- | --- |
| `true` | sectors read |
| `false` | not readable now (scratch, busy drive): retried, then silence |
| throws `IOException` | the drive or disc is gone |

## Limitations

- No TOC, CD-Text or subchannel (ISRC, MCN) reading.
- No C2 error pointers or AccurateRip-style verification.
- macOS is not supported (`PlatformNotSupportedException`).

## See also

[WAV](WAV.md) · [Home](Home.md)
