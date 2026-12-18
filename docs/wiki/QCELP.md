# QCELP 13K (Qualcomm PureVoice)

![Speech](https://img.shields.io/badge/type-speech%20codec-2563eb)
![Library](https://img.shields.io/badge/library-Aibell.Audio.Qcelp-7c3aed)
![Spec](https://img.shields.io/badge/3GPP2%20C.S0020--0-decoder-0891b2)

QCELP 13K is the 13 kbit/s variable-rate speech codec of CDMA phones (TIA/EIA/IS-733, published as 3GPP2 C.S0020-0), also known as
Qualcomm PureVoice. It is 8 kHz mono: every 20 ms frame of 160 samples comes from a packet of Rate 1 (266 bits), Rate 1/2 (124),
Rate 1/4 (54) or Rate 1/8 (20), and blank and erasure packets fill gaps. The decoder is written from section 2.4 of C.S0020-0: LSP
dequantization and interpolation, pitch synthesis, codebook excitation, the pitch pre-filter and adaptive postfilter, and the handling of
erasures and bad packets.

## Where QCELP appears

| Container | Packing | How to open |
| --- | --- | --- |
| `.qcp` (RFC 3625) | RIFF `QLCM`; each packet a rate octet and its frame (variable rate), or packets of one size (fixed rate) | `QcelpDecoder.Open(stream)` |
| MP4 / 3G2, `sqcp` sample entry | 3GPP2 C.S0050-B section 8.4.6: rate octet and frame, several frames to a sample | `QcelpDecoder.OpenMp4(stream)` |
| MP4 / 3G2, `mp4a` with object type `0xE1` | the same frames; the decoder configuration holds the `.qcp` header | `QcelpDecoder.OpenMp4(stream)` |

`AudioDecoders.Open` recognizes all three. EVRC and SMV `.qcp` files share the container and are refused with `NotSupportedException`.

## Quick start

```csharp
using Aibell.Audio;
using Aibell.Audio.Qcelp;

using IAudioDecoder memo = QcelpDecoder.Open(File.OpenRead("memo.qcp"));
using IAudioDecoder clip = QcelpDecoder.OpenMp4(File.OpenRead("clip.3g2"));
```

Frames from RTP (RFC 2658) or any other source go straight to the frame decoder:

```csharp
QcelpFrameDecoder decoder = new();
float[] speech = new float[QcelpFrameDecoder.FrameSamples];
decoder.Decode((QcelpRate)packet[0], packet.AsSpan(1), speech);
```

## Behaviour

- Seeking decodes 50 frames (one second) before the target, which rebuilds the filter memories.
- A packet the standard declares bad is played as an erasure: reserved bits set, an all-ones Rate 1/8 packet, a fractional pitch lag of 140.5
  or more, or LSP frequencies and Rate 1/4 gains outside the bounds of section 2.4.8.7.3. A packet cut short plays as an erasure too.
- In a `.qcp` file, a rate octet the standard does not define ends the audio, since the frames after it cannot be found.
- The output is the standard's 14-bit speech scaled to −1…+1, and clipped there.

## Differences from FFmpeg

The decoder follows the equations of C.S0020-0 as printed. FFmpeg's `qcelp` decoder departs from them in a few places, so the two outputs
are close (a median correlation per frame of about 0.98) but not identical:

| Where | C.S0020-0 | FFmpeg |
| --- | --- | --- |
| Postfilter anti-tilt, Equation 2.4.8.6-2 | 1 / (1 + 0.3z⁻¹) | 1 − 0.3z⁻¹ |
| Postfilter gain control, Equation 2.4.8.6-7 | one smoothed gain per 40-sample subframe | smoothed every sample |
| Postfilter coefficients, section 2.4.8.4 | the interpolated LPC coefficients of each subframe | the frame's final coefficients |
| Rate 1/4 and 1/8 excitation, sections 2.4.8.1.2 and 2.4.8.1.3 | rounded to integers | not rounded |

FFmpeg also decodes some Rate 1/4 frames differently: those whose LSP frequencies lie closer than about 0.08 to the frequency two places
below. Section 2.4.8.7.3 does not reject these frames, and the spacing step of section 2.4.3.3.2 applies only to Rate 1/8, so this decoder
plays them as the standard describes. FFmpeg also does not clip, drops blank frames, and in a 3G2 file decodes only the first frame of each
sample.

## Limitations

- QCELP in AIFF-C or QuickTime (`Qclp`) and in CAF is not read: no public document describes how those containers pack it.
- Only QCELP 13K; QCELP 8K (IS-96), EVRC and SMV are different codecs.

## See also

[AIFF](AIFF.md) · [GSM 06.10](GSM-610.md) · [Home](Home.md)
