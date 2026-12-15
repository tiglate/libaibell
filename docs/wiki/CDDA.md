# Audio CD

![PCM](https://img.shields.io/badge/type-Red%20Book%20PCM-059669)
![Library](https://img.shields.io/badge/library-Aibell.Audio.Cdda-7c3aed)
![Platforms](https://img.shields.io/badge/platforms-Linux%20%7C%20Windows-0891b2)

Plays tracks straight off an audio CD by digital audio extraction.

## At a glance

| | |
| --- | --- |
| **Classes** | `CddaDecoder`, `CdAudioReader`, `ICdAudioReader`, `CdTableOfContents`, `CdText` |
| **Disc information** | table of contents, CD-Text, ISRCs, media catalog number (UPC/EAN) |
| **Format** | 44.1 kHz, 16-bit, stereo; 2352-byte sectors, 75 per second |
| **Platforms** | Linux (`/dev/sr0`, needs read access — usually the `cdrom` group) and Windows (`E:`) |
| **Seeking** | exact, by sector |

## Quick start

```csharp
using Aibell.Audio.Cdda;

ICdAudioReader drive = CdAudioReader.Open(OperatingSystem.IsWindows() ? "E:" : "/dev/sr0");
CdTableOfContents toc = drive.ReadTableOfContents();
foreach (CdTrack t in toc.AudioTracks) Console.WriteLine($"{t.Number,2}  {t.Duration:m\\:ss}");
using CddaDecoder track = new(drive, toc.AudioTracks.First()); // the decoder owns the drive reader
```

`ReadTableOfContents` uses `CDROMREADTOCHDR` / `CDROMREADTOCENTRY` on Linux and `IOCTL_CDROM_READ_TOC_EX` on Windows. Each `CdTrack`
gives its first sector (`StartLba`; 0 is the position `00:02:00`, just after the lead-in), the sector after its last (`EndLba`), whether it
is audio, and whether it was recorded with pre-emphasis. A track ends where the next begins, so the pause before a track plays at the end
of the one before it, as on a CD player. On an Enhanced CD the last audio track ends 11,400 sectors before the data track of the second
session (the lead-out, lead-in and pregap between them). The `CddaDecoder(reader, startLba, endLba)` constructor still takes any sector
range, from a cue sheet for example.

## CD-Text, ISRCs and the catalog number

```csharp
CdText? text = drive.ReadCdText();                  // null when the disc has none
AudioTags tags = text?.ToAudioTags(1, toc.Tracks.Count) ?? AudioTags.Empty;
Console.WriteLine($"{text?.Disc.Performer} – {text?.Disc.Title}");
string? isrc = drive.ReadIsrc(1);                     // e.g. "USRC17607839", or null
string? barcode = drive.ReadMediaCatalogNumber();     // 13 digits, or null (most discs have none)
```

`CdText` holds the disc's fields (`Disc`: title, performer, songwriter, composer, arranger, message, UPC) and each track's (`Track(n)`), from
the first language block when it is written in ISO 8859-1 or ASCII. `ToAudioTags` maps them to the common tag model: the track's title and
performer (else the disc performer), the disc title as the album.

| Query | Linux | Windows |
| --- | --- | --- |
| Catalog number | `CDROM_GET_MCN` | `IOCTL_CDROM_READ_Q_CHANNEL` |
| ISRC | READ SUB-CHANNEL through `SG_IO` | `IOCTL_CDROM_READ_Q_CHANNEL` |
| CD-Text | READ TOC/PMA/ATIP format 5 through `SG_IO` | `IOCTL_CDROM_READ_TOC_EX` (CD-Text format) |

`SG_IO` sends SCSI commands to the drive; the kernel allows these read-only ones on a device opened for reading, so the `cdrom` group is
still all that is needed.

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

- Raw sub-channel data (P–W, such as CD+G graphics) is not read. CD-Text in MS-JIS is skipped, and the CD-Text CRC is not checked.
- Pre-emphasis is reported (`CdTrack.HasPreEmphasis`) but not undone.
- None of the drive queries (table of contents, CD-Text, ISRCs, catalog number) has run against a real drive yet: only the parsing, the
  struct layouts and the constants are tested.
- No C2 error pointers or AccurateRip-style verification.
- macOS is not supported (`PlatformNotSupportedException`).

## See also

[WAV](WAV.md) · [Home](Home.md)
