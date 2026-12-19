# Sun audio (AU)

![PCM](https://img.shields.io/badge/type-PCM-059669)
![Library](https://img.shields.io/badge/library-Aibell.Audio.Au-7c3aed)
![Forward-only](https://img.shields.io/badge/forward--only%20streams-yes-0891b2)

Sun Microsystems' audio files (`.au`): G.711, linear PCM, float, and G.721 and G.723 ADPCM.

## At a glance

| | |
| --- | --- |
| **Class** | `Aibell.Audio.Au.AuDecoder` |
| **Entry point** | `AuDecoder.Open(Stream)` |
| **Detection** | `AudioContainer.Au` (the `.snd` magic number and a data offset of at least 24) |
| **Encodings** | μ-law, A-law, 8/16/24/32-bit signed PCM, 32/64-bit float, G.721 (4-bit), G.723 (3- and 5-bit) |
| **Seeking** | exact; G.721 and G.723 from decoder states saved while decoding |
| **Specifications** | Sun's `audio_filehdr.h` and audio file manual page (as the Open Group publishes them), ITU-T G.711, ITU-T G.726 (with Annex A and Corrigendum 1); for the bit order of the G.72x codes, Sun's public-domain G.72x reference decoder (sample code, not a format specification) |

## Quick start

```csharp
using Aibell.Audio.Au;

using AuDecoder au = AuDecoder.Open(File.OpenRead("chime.au"));
Console.WriteLine($"encoding {au.Encoding}, {au.SampleRate} Hz, {au.Channels} channel(s), {au.TotalFrames} frames");
float[] buffer = new float[4096 * au.Channels];
while (au.Read(buffer, 4096) is int frames and > 0)
{
    // Use buffer[..(frames * au.Channels)].
}
```

## Encodings

| Encoding | Format | Bits |
| --- | --- | --- |
| 1 | ISDN μ-law (G.711) | 8 |
| 2, 3, 4, 5 | Signed linear PCM, big-endian | 8, 16, 24, 32 |
| 6, 7 | IEEE floating point, big-endian, −1.0 to 1.0 | 32, 64 |
| 23 | CCITT G.721 ADPCM, decoded by ITU-T G.726 | 4 |
| 25, 26 | CCITT G.723 ADPCM, decoded by ITU-T G.726 | 3, 5 |
| 27 | ISDN A-law (G.711) | 8 |

## How the file is read

```mermaid
flowchart LR
    H[24-byte header] --> A[annotation<br/>to the data offset]
    A --> D{encoding}
    D -->|G.711, PCM, float| P[samples, frame by frame]
    D -->|G.721 / G.723| G[codes, least significant bit first,<br/>through G.726 and Annex A's LIMO]
```

- The header's data size may be `0xFFFFFFFF` (unknown), as when a file was written to a pipe. On a seekable stream the data then runs to
  the end of the file; on a forward-only stream `TotalFrames` is −1 and the data runs until the stream ends.
- `Annotation` holds the bytes between the header and the data (usually text ended by a zero byte; the format leaves them undefined), cut
  to 64 KiB.

## G.721 and G.723

The codes of one channel follow each other least significant bit first, as Sun's reference decoder reads them (and as RFC 3551 packs
G.726 for RTP). The output is the 14-bit uniform PCM of G.726 Annex A, scaled to 16 bits, as for WAVE's [G.721 and G.723](WAV.md). The
state carries through the whole stream, so a seek restores a state saved while decoding and decodes on to the target.

> [!NOTE]
> FFmpeg writes encoding 23 for every G.726 rate, 24 and 40 kbit/s included. Such a file decodes as G.721, so it plays wrong; Sun's own
> encodings are 25 (3-bit) and 26 (5-bit).

## Limitations

- G.721 and G.723 files of more than one channel throw `NotSupportedException`: no source says how the codes of several channels
  interleave.
- G.722 (encoding 24) and every encoding outside Sun's published list throw `NotSupportedException`.

## See also

[WAV](WAV.md) (G.721 and G.723 in WAVE) · [Home](Home.md)
