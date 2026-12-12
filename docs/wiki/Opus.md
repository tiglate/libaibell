# Opus

![Lossy](https://img.shields.io/badge/type-lossy-2563eb)
![Library](https://img.shields.io/badge/library-Aibell.Audio.Opus-7c3aed)
![Spec](https://img.shields.io/badge/spec-RFC%206716%20%7C%207845-0891b2)

The Opus codec (RFC 6716) in Ogg (RFC 7845) and MP4, following the reference decoder.

## At a glance

| | Ogg Opus | MP4 Opus |
| --- | --- | --- |
| **Class** | `OggOpusDecoder` | `Mp4OpusDecoder` (static factory) |
| **Entry point** | `OggOpusDecoder.Open(Stream)` | `Mp4OpusDecoder.Open(Stream)` → `IAudioDecoder` |
| **Detection** | `AudioContainer.OggOpus` | `AudioContainer.Mp4`, then try |
| **Output** | 48 kHz float, WAVE channel order | same |
| **Seeking** | page bisection + 80 ms pre-roll | sample table + pre-roll |
| **Forward-only streams** | yes | no (MP4 needs seeking) |

## Features

| Feature | Supported |
| --- | :-: |
| SILK (speech), CELT (music) and hybrid modes | ✅ |
| All frame sizes 2.5–60 ms, code 0–3 packets | ✅ |
| Mode transitions and redundancy frames | ✅ |
| DTX and packet loss concealment | ✅ |
| Mono and stereo (mapping family 0) | ✅ |
| Surround up to 7.1 (mapping family 1), reordered to WAVE | ✅ |
| Discrete channels (mapping family 255) | ✅ |
| Pre-skip and output gain from the header | ✅ |
| End trimming by granule position / edit list | ✅ |
| Chained Ogg streams with the same channel count | ✅ |
| Fragmented MP4 | ✅ |
| Ambisonics (mapping families 2 and 3) | ❌ |

## Quick start

```csharp
using Aibell.Audio.Opus;

using OggOpusDecoder opus = OggOpusDecoder.Open(File.OpenRead("voice.opus"));
using IAudioDecoder mp4Opus = Mp4OpusDecoder.Open(File.OpenRead("voice.mp4"));
```

Output is always 48 kHz, the rate Opus decodes at internally; the input sample rate in the header is informational.

## Inside an Opus packet

```mermaid
flowchart LR
    P[Packet] --> TOC[TOC byte:<br/>mode, bandwidth,<br/>frame size, stereo]
    TOC --> F[Split into frames<br/>code 0–3]
    F --> RC[Range decoder]
    RC -->|SILK-only| S[SILK: LPC + LTP<br/>→ resample to 48 kHz]
    RC -->|CELT-only| C[CELT: band energies,<br/>PVQ, MDCT]
    RC -->|Hybrid| S & C
    S & C --> O[48 kHz output]
```

## Seeking

Ogg Opus bisects the pages by granule position and decodes 80 ms before the target so the decoder state has converged; the samples you
get after `Seek` match a decode from the start. MP4 Opus uses the sample table and the same pre-roll through `PacketTrackDecoder`.

## Conformance

The decoder is tested against the official Opus test vectors (set `AIBELL_OPUS_VECTORS` to run them).

## Limitations

- Ambisonic channel mappings (families 2 and 3) throw `NotSupportedException`.
- The raw packet decoder is internal: there is no public API to decode bare Opus packets (WebRTC/RTP) yet.
- `OpusTags` comments are skipped, not exposed.

## See also

[Ogg](Ogg.md) · [Matroska](Matroska.md) (A_OPUS) · [Vorbis](Vorbis.md) · [Home](Home.md)
