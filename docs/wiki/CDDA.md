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

## Secure rips

`CdSecureRip.Rip` copies a track to a stream as the disc's own bytes (16-bit little-endian stereo PCM) and checks every sector:

```csharp
using ICdAudioReader drive = CdAudioReader.Open("/dev/sr0");
CdTableOfContents toc = drive.ReadTableOfContents();
using FileStream pcm = File.Create("track01.pcm");
CdRipReport report = CdSecureRip.Rip(drive, toc, toc.AudioTracks.First(), pcm, new CdRipOptions { ReadOffset = 6 });
Console.WriteLine(report.IsSecure ? $"Secure, CRC {report.Crc32:X8}" : $"Suspect sectors: {string.Join(", ", report.SuspectSectors)}");
```

```mermaid
flowchart LR
    P1[Read a window<br/>≈ 2.4 MB] --> X[Read far away<br/>to empty the cache] --> P2[Read the window again]
    P2 --> M{Each sector:<br/>2 copies agree?}
    M -->|yes| W[Write it]
    M -->|no| R[Empty the cache,<br/>read it again]
    R --> M
    R -->|16 reads| S[Suspect: keep the<br/>most frequent copy]
    S --> W
```

| `CdRipOptions` | Default | Meaning |
| --- | --- | --- |
| `ReadOffset` | 0 | the drive's read offset correction in frames: track frame `n` is the drive's frame `n + ReadOffset` (±2,940 at most) |
| `MinimumMatches` | 2 | identical copies needed to accept a sector (1: no verification) |
| `MaximumReads` | 16 | reads of one sector before it is reported as suspect |
| `CacheDefeatSectors` | 2,048 | sectors read at the other end of the disc before each re-read (0: none) |
| `WindowSectors` | 1,024 | sectors read and compared at once |

Frames that the offset moves before the start of the disc or into the lead-out cannot be read by most drives; they are written as silence
and counted in `CdRipReport.EdgeFrames`. On a disc with a data session after the audio, frames moved past the last audio track are
reported as suspect instead. Check the sign of a read offset with a disc whose correct audio is known: a drive whose audio starts 6
frames early needs +6. `Crc32` is the CRC-32 of the bytes written, so two rips can be compared. Copies that agree show
that the drive gave the same audio each time, not that it is the disc's: that takes a comparison with other copies, such as AccurateRip.

## AccurateRip

AccurateRip compares a rip with checksums of other people's copies of the same disc. The library computes everything needed and checks a
database file offline; it does not fetch the file (its operator allows third-party access only by agreement) or submit results.

```csharp
CdRipReport report = CdSecureRip.Rip(drive, toc, track, pcm, new CdRipOptions { ReadOffset = 6 });
AccurateRipDiscId disc = AccurateRipDiscId.FromTableOfContents(toc);        // disc.LookupPath names the database file
AccurateRipDatabase database = AccurateRipDatabase.Parse(fileBytes, disc);
AccurateRipTrackResult result = AccurateRipVerifier.VerifyTrack(database, audioTrackPosition, report.AccurateRip!.Value);
```

| Type | Does |
| --- | --- |
| `AccurateRipChecksum` | the version 1 and 2 checksums and the offset checksum of a track, fed in pieces of any size, allocation-free; `CdSecureRip` reports them in `CdRipReport.AccurateRip` |
| `AccurateRipDiscId` | the disc's key (track count, two sums of the track starts, CDDB-style identifier), the file name and its path in the database |
| `AccurateRipDatabase` | the records of a database file for one disc; a file that ends inside a record is rejected whole |
| `AccurateRipVerifier.VerifyTrack` | verified, no match, or no reference; the confidence, the checksum version and the record that matched |
| `AccurateRipVerifier.FindOffsets` | the offsets at which a track matches (another pressing, or a wrong read offset), proposed by the offset checksums and confirmed by the whole-track checksum |

- **Checksums:** each stereo frame is one 32-bit word (left in the low half) weighted by its position in the track. The first 2,939 frames
  of the disc's first audio track and the last 2,940 of its last are left out, because drives read the edges differently; a match says
  nothing about them. Version 2 adds the high half of each product. Both are 32-bit sums: they catch read errors, not tampering.
- **Matching:** an entry counts only with a non-zero checksum and a positive confidence. Version 2 is tried first, and the first record in
  file order that matches gives the confidence; matches are never added up. Each track is matched on its own, so tracks of one disc can
  match different records or offsets.
- **Data tracks** are left out of the key's track count and sums but stay in its CDDB-style identifier. Tracks are numbered among the
  audio tracks, so on a disc that starts with a data track the first audio track is 1.
- **Offsets:** `FindOffsets` needs the audio around the track (ideally the whole disc in order), so that an offset takes its frames from the
  neighbouring tracks. It never treats missing audio as silence: an offset that needs it is counted in `UnavailableCandidates`. Read
  offsets of more than 2,939 frames bring silence written by `CdSecureRip` (`EdgeFrames`) into the checksums of the first or last track.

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
- No C2 error pointers. Whether the cache-defeat reads empty a drive's cache depends on the drive, and they have not run against a real
  one.
- AccurateRip is offline: the database file must be fetched by the caller, and results are not submitted. The key of an Enhanced CD ends
  at the last audio track; whether the database uses that end or the disc's lead-out is not confirmed. On a disc that starts with a data
  track, the first and last audio tracks are taken as the checksums' first and last. AccurateRip result tags are neither read nor
  written.
- macOS is not supported (`PlatformNotSupportedException`).

## See also

[WAV](WAV.md) · [Home](Home.md)
