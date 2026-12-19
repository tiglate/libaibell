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
| In-band forward error correction (a lost packet recovered from the LBRR data of the next) | ✅ |
| Mono and stereo (mapping family 0) | ✅ |
| Surround up to 7.1 (mapping family 1), reordered to WAVE | ✅ |
| Discrete channels (mapping family 255) | ✅ |
| Pre-skip and output gain from the header | ✅ |
| End trimming by granule position / edit list | ✅ |
| Chained Ogg streams with the same channel count | ✅ |
| Fragmented MP4 | ✅ |
| `OpusTags` comments and `METADATA_BLOCK_PICTURE` cover art (`Comments`, Ogg only) | ✅ |
| Common tags (`Tags`): `OpusTags` in Ogg, the `ilst` item list in MP4, Matroska tags (with their R128 gains) in Matroska | ✅ |
| R128 track and album gains (converted to ReplayGain's −18 LUFS reference) and the header output gain (`OutputGainDecibels`) | ✅ |
| Ambisonics (mapping families 2 and 3, Ogg and Matroska; family 2 in MP4 too), in ACN order | ✅ |

## Quick start

```csharp
using Aibell.Audio.Opus;

using OggOpusDecoder opus = OggOpusDecoder.Open(File.OpenRead("voice.opus"));
using IAudioDecoder mp4Opus = Mp4OpusDecoder.Open(File.OpenRead("voice.mp4"));
```

Output is always 48 kHz, the rate Opus decodes at internally; the input sample rate in the header is informational.

`OggOpusDecoder.Comments` holds the `OpusTags` fields: `opus.Comments["TITLE"]`, `opus.Comments.GetValues("ARTIST")`, `opus.Comments.Pictures`.
`opus.Tags` maps them to the common model. Its ReplayGain values come from `R128_TRACK_GAIN` and `R128_ALBUM_GAIN` (RFC 7845 section 5.2.1):
those target −23 LUFS on top of the output gain the decoder already applies, so 5 dB is added to give ReplayGain's −18 LUFS reference.
Nothing is applied to the samples. Opus in MP4 (cast the decoder to `IAudioTagSource`) gives its `ilst` tags.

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
get after `Seek` match a decode from the start. In a chained stream the links are found when the file is opened, so `TotalFrames` covers
the whole chain and a seek goes straight to the link it lands in. MP4 Opus uses the sample table and the same pre-roll through `PacketTrackDecoder`.

## Bare packets

Opus from RTP (RFC 7587), WebRTC or a container of your own goes through `OpusPacketDecoder`: one packet in, 48 kHz interleaved float out,
with packet loss concealment for the gaps. Pre-skip and output gain are left to the caller.

```csharp
var decoder = new OpusPacketDecoder(channels: 2);
float[] pcm = new float[OpusPacketDecoder.MaxFramesPerPacket * 2];
int frames = packet.Length == 0 ? decoder.Conceal(pcm, 960) : decoder.Decode(packet, pcm);
```

`Decode` throws `InvalidDataException` for a packet that is not Opus, and the decoder carries on with the next one. `Conceal` fills a gap
of any multiple of 2.5 ms (silence before the first packet). When the packet after a gap has arrived, `Recover(nextPacket, pcm, frames)`
fills the gap from that packet's in-band forward error correction instead: a SILK or hybrid encoder with FEC on re-codes each frame at a
lower rate in the next packet, and the last frame's worth of the gap is decoded from it (the rest, and a packet without such data, is
concealed); then decode `nextPacket` as usual. Ogg Opus does the same on its own when pages are lost. None of them allocates. `FinalRange` gives the range coder's final state for
checking against an encoder's.

## Conformance

The decoder is tested against the official Opus test vectors through `OpusPacketDecoder` (set `AIBELL_OPUS_VECTORS` to run them).

## Limitations

- Ambisonic streams (families 2 and 3) come out as their ambisonic components in ACN order with SN3D normalization, plus the non-diegetic
  stereo pair when there is one (`OggOpusDecoder.Ambisonics` says which); they are not rendered to speakers, and `ChannelMask` is 0. Family 3
  in MP4 is refused: `dOps` has no room for its demixing matrix.
- Encrypted Opus in MP4 (Common Encryption: `cenc`, `cens`, `cbc1` or `cbcs`) plays with your key: `Mp4OpusDecoder.Open(stream, keys)`; see
  [AAC](AAC.md#encrypted-m4a-files).
- FEC recovers the SILK band of a hybrid packet; its CELT band is concealed, as libopus does. Concealment itself is not normative (RFC 6716
  section 4.4) and does not match libopus's sample for sample.
- `R128_TRACK_GAIN` and `R128_ALBUM_GAIN` are exposed as comment fields but not applied (the header's output gain is).

## See also

[Ogg](Ogg.md) · [Matroska](Matroska.md) (A_OPUS) · [CAF](CAF.md) · [Vorbis](Vorbis.md) · [Home](Home.md)
