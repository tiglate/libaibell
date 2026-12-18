# AIFF / AIFF-C

![PCM](https://img.shields.io/badge/type-PCM%20%2F%20ADPCM-059669)
![Library](https://img.shields.io/badge/library-Aibell.Audio.Aiff-7c3aed)
![Streams](https://img.shields.io/badge/forward--only%20streams-yes-0891b2)

`AiffDecoder` reads Apple's Audio Interchange File Format and its compressed variant AIFF-C.

## At a glance

| | |
| --- | --- |
| **Class** | `Aibell.Audio.Aiff.AiffDecoder` |
| **Entry point** | `AiffDecoder.Open(Stream)` |
| **Detection** | `AiffDecoder.Sniff(head)` or `AudioContainer.Aiff` |
| **Seeking** | exact (needs a seekable stream) |
| **Forward-only streams** | yes |
| **Specifications** | AIFF 1.3, AIFF-C (1991), Apple Sound Manager (ima4), IMA ADPCM recommended practice, ITU-T G.711 |

## Supported compression types

| Type | Encoding | Bit depths |
| --- | --- | --- |
| `AIFF` / `NONE` / `twos` | Big-endian signed PCM | 8–32 |
| `in24` / `in32` | Big-endian signed PCM | 24, 32 |
| `sowt` | Little-endian signed PCM | 8–32 |
| `raw ` | Unsigned 8-bit PCM | 8 |
| `fl32` / `fl64` (either case) | IEEE float | 32, 64 |
| `alaw` / `ulaw` (either case) | ITU-T G.711 | 8 |
| `ima4` | Apple IMA 4:1 ADPCM (34-byte packets, 64 samples) | 4 |
| `MAC3` / `MAC6` (either case) | MACE 3:1 and 6:1, mono or stereo — see [MACE](MACE.md) | 8 |
| `GSM ` | GSM 06.10, one 33-byte frame per block — see [GSM 06.10](GSM-610.md) | — |

## Quick start

```csharp
using Aibell.Audio.Aiff;

using AiffDecoder aiff = AiffDecoder.Open(File.OpenRead("sample.aiff"));
float[] buffer = new float[4096 * aiff.Channels];
while (aiff.Read(buffer, 4096) is int frames and > 0)
{
    // buffer[..(frames * aiff.Channels)]
}
```

## How it works

```mermaid
flowchart LR
    F[FORM AIFF / AIFC] --> COMM[COMM: channels,<br/>frames, bits, 80-bit rate,<br/>compression]
    F --> SSND[SSND: offset,<br/>block size, samples]
    COMM --> K{compression}
    SSND --> K
    K -->|PCM / float / G.711| P[convert]
    K -->|ima4| I[Ima4Codec<br/>per-packet IMA]
    K -->|MAC3 / MAC6| M[MaceCodec<br/>backward-adaptive]
    K -->|GSM| G[Gsm610BlockCodec]
    P & I & M & G --> O[interleaved float]
```

The `ima4` decoder rounds each step the way Apple's reference does (`ImaAdpcm.DecodeExact`), which differs by a few units from the WAVE
flavour of IMA ADPCM; the output matches the reference sample for sample.

MACE sends no state: each channel's step index, predictor and (6:1) interpolator carry from the first packet to the last, and
`numSampleFrames` counts blocks of 6 frames. A seek resumes from a state saved while decoding (every 4096 blocks) and decodes on to the
target, so it lands on the same samples as playing from the start. The output matches FFmpeg's sample for sample.

## Tags and metadata chunks

| Property | Chunk |
| --- | --- |
| `Tags` | `ID3 `, with gaps filled from `NAME` (title), `AUTH` (artist), `(c) ` (copyright) and `ANNO`, else `COMT` (comment) |
| `Markers` | `MARK`: ID, position and name of each marker |
| `Instrument` | `INST`: note and velocity range, gain, and the sustain and release loops resolved through the markers |
| `Applications` | `APPL`: each application signature and its data |
| `MidiData` | `MIDI`: the MIDI data of each chunk |
| `AesChannelStatus` | `AESD`: the 24 bytes of AES3 channel status data |

Chunks after `SSND` are read only when the stream's length is known.

## Limitations

- GSM must be mono.
- MACE must be mono or stereo.
- Other compression types (`QDMC`, `Qclp`, …) throw `NotSupportedException`. QCELP itself is decoded from `.qcp` and 3G2 files
  ([QCELP](QCELP.md)), but no public source describes its AIFF-C packing.

## See also

[WAV](WAV.md) · [GSM 06.10](GSM-610.md) · [Home](Home.md)
