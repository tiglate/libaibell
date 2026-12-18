# MACE 3:1 and 6:1

![Speech](https://img.shields.io/badge/type-ADPCM-2563eb)
![Library](https://img.shields.io/badge/library-Aibell.Audio.Core-7c3aed)
![Seeking](https://img.shields.io/badge/seeking-exact-0891b2)

Macintosh Audio Compression and Expansion, the sound codec of classic Mac OS: 6 frames per channel go into a 2-byte packet (3:1, `MAC3`) or
a 1-byte packet (6:1, `MAC6`), mono or stereo, with no headers. It lives in `Aibell.Audio.Core` because three containers share it. The output
matches FFmpeg's sample for sample.

## Where MACE appears

| Container | Packing | How to open |
| --- | --- | --- |
| AIFF-C (`MAC3`, `MAC6`, either case) | one packet per channel per block; `numSampleFrames` counts blocks | `AiffDecoder.Open(stream)` |
| CAF (`MAC3`, `MAC6`) | 6 frames and 2 × or 1 × channels bytes per CAF packet | `CafDecoder.Open(stream)` |
| QuickTime / MP4 (`MAC3`, `MAC6`, either case) | blocks back to back; the sample table either sizes each sample or, as QuickTime writes it, counts frames | `MaceDecoders.OpenMp4(stream)` |
| Classic Mac OS `snd ` resource (compressed sound header) | blocks back to back after the header | `MacSoundResources.Open(stream)` |

`AudioDecoders.Open` picks the right one, including QuickTime movies older than the `ftyp` box (they start with `moov`, `mdat`, `wide` or
`pnot`), and AppleSingle, AppleDouble and MacBinary files that carry sound resources.

## Quick start

```csharp
using Aibell.Audio;

using IAudioDecoder movie = MaceDecoders.OpenMp4(File.OpenRead("startup.mov"));
float[] buffer = new float[4096 * movie.Channels];
while (movie.Read(buffer, 4096) is int frames and > 0)
{
    // buffer[..(frames * movie.Channels)]
}
```

## Sound resources

Before QuickTime, a Mac kept its sounds (system alerts, game effects) as `snd ` resources in a file's resource fork. `MacSoundResources`
reads them, following Inside Macintosh: Sound (the `snd ` formats and sound headers), Inside Macintosh: More Macintosh Toolbox (the resource
fork) and, for how forks travel off a Mac, RFC 1740 (AppleSingle and AppleDouble) and the MacBinary II description.

| Where the resource fork is | How it is found |
| --- | --- |
| AppleDouble (`._name`, `__MACOSX/`) or AppleSingle | entry 2; `AudioSniffer.Detect` returns `AudioContainer.MacResource` |
| MacBinary (`.bin`) | after the 128-byte header and the data fork, padded to 128 bytes; recognized when `AudioDecoders.Open` falls back to sniffing |
| a bare resource fork (`.rsrc`, `name/..namedfork/rsrc`) | the whole file; it has no signature, so open it with `MacSoundResources` |
| one resource exported from a resource editor | `MacSoundResources.OpenResource(bytes)` |

```csharp
using FileStream file = File.OpenRead("Sounds.bin");
foreach (MacSoundResource sound in MacSoundResources.List(file))
{
    Console.WriteLine($"{sound.Id} {sound.Name}");
}
file.Position = 0;
using IAudioDecoder quack = MacSoundResources.Open(file, 8192);
```

A format 1 or format 2 resource plays the sound header its first `soundCmd` or `bufferCmd` points at:

| Header | Samples |
| --- | --- |
| standard (`stdSH`) | mono 8-bit, offset binary (`$80` is silence) |
| extended (`extSH`) | 1 to 32 channels, interleaved; 8-bit offset binary, 9 to 32 bits big-endian two's complement |
| compressed (`cmpSH`) | MACE 3:1 and 6:1 (`compressionID` 3 or 4, or `MAC3`/`MAC6` in the format field), or uncompressed (`NONE`) as above |

The book calls every width offset binary; wider samples are read as two's complement instead, as the files that use them are written. A
compressed header's frame count is taken as a count of packets, and no more packets are read than the resource holds, so a count of samples
plays the same. The sample rate is the header's unsigned 16.16 value rounded to whole hertz: the Mac's 22 254.545 Hz plays at 22 255 Hz.

## How it decodes

Each byte holds three symbols of 3, 2 and 3 bits, low bits first in 3:1 and high bits first in 6:1. A symbol picks a level from a table row
chosen by a step index that adapts to the symbols. In 3:1 each symbol gives one sample through a leaky integrator. In 6:1 each gives two,
through a predictor whose gain follows the signs of successive symbols, then a 2:1 interpolator. Samples are 8-bit values widened to 16 bits
by repeating the byte.

```mermaid
flowchart LR
    B[byte] --> S[3 symbols]
    S --> Q[step-indexed level]
    Q -->|3:1| L[leaky integrator] --> O[1 sample each]
    Q -->|6:1| P[sign-tracking predictor] --> I[2:1 interpolator] --> O2[2 samples each]
```

## Exact seeking with saved states

No state is ever sent: each channel's step index, predictor and interpolator carry from the first packet to the last. While playing, the
decoders save that state about every 24 576 frames (4096 blocks), in room set aside when the file opens, and a seek restores the last saved
state at or before its target and decodes on. A seek past what has been played decodes forward from the last saved state, saving more on
the way. Seeks land on the same samples as playing from the start, and reads allocate nothing.

## Limitations

- Mono and stereo only; more channels are refused.
- A QuickTime track counted in frames cannot be encrypted or fragmented (no file does that).
- Sound resources: only the first command that carries a sampled sound plays. Square-wave and note commands (the Simple Beep), samples kept
  outside the resource, and `ACE2`/`ACE8` compression are refused, as are resources other than format 1 and 2. The MacBinary header CRC is
  not checked, and the whole file (up to 64 MiB) is read into memory.

## See also

[AIFF](AIFF.md) · [CAF](CAF.md) · [GSM 06.10](GSM-610.md) · [Home](Home.md)
