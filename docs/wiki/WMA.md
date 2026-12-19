# WMA (Windows Media Audio)

![Lossy](https://img.shields.io/badge/type-lossy-2563eb)
![Library](https://img.shields.io/badge/library-Aibell.Audio.Wma-7c3aed)
![Versions](https://img.shields.io/badge/versions-WMA%201%20%7C%202%E2%80%939%20Standard-0891b2)

Windows Media Audio Standard in ASF files (`.wma`, `.asf`), from an independent bitstream specification and Microsoft's ASF specification.

## At a glance

| | |
| --- | --- |
| **Class** | `Aibell.Audio.Wma.WmaDecoder` |
| **Entry point** | `WmaDecoder.Open(Stream)` (seekable stream) |
| **Detection** | `AudioContainer.Asf` |
| **Versions** | WMA 1 (format tag `0x0160`), WMA 2–9 Standard (`0x0161`) |
| **Channels** | mono or stereo |
| **Seeking** | exact, from an index of codec packets learnt from the packet headers |
| **Stream info** | `WmaDecoder.Format` (`WmaFormat`: tag, rate, channels, bit rate, block align) |

## Version support

| Codec | Format tag | Supported |
| --- | --- | :-: |
| WMA 1 (Standard v1) | `0x0160` | ✅ |
| WMA 2–9 Standard (v2) | `0x0161` | ✅ |
| WMA 9 Professional | `0x0162` | ❌ |
| WMA 9 Lossless | `0x0163` | ❌ |
| WMA 9 Voice | `0x000A` | ❌ |
| DRM-protected files | — | ❌ |

## Quick start

```csharp
using Aibell.Audio.Wma;

using FileStream file = File.OpenRead("old.wma");
try
{
    using WmaDecoder wma = WmaDecoder.Open(file);
    Console.WriteLine($"WMA tag 0x{wma.Format.Tag:X4}, {wma.Format.AverageBytesPerSecond * 8 / 1000} kbit/s");
}
catch (NotSupportedException e)
{
    Console.WriteLine(e.Message); // WMA Pro, Lossless, Voice or DRM
}
```

## Metadata

| Property | Source |
| --- | --- |
| `Tags` | Content Description, Extended Content Description, and the whole-file records of the Metadata and Metadata Library Objects |
| `StreamAttributes` | the records of the Metadata and Metadata Library Objects for one stream (`IsVBR`, `WM/Language`…), with their stream number, language index, type and value; `StreamNumber` is the stream being decoded |
| `Markers` | the Marker Object: description, presentation time, position in frames (less the preroll), data offset and send time |

## Decoding

```mermaid
flowchart LR
    A[ASF header object<br/>stream properties] --> D[Data packets]
    D --> P[Codec packets<br/>block align bytes]
    P --> R[Bit reservoir:<br/>frames span packets]
    R --> B[Variable block sizes]
    B --> E[Exponents<br/>LSP or Huffman]
    E --> S[Spectral run-level<br/>coefficients + noise]
    S --> M[IMDCT + overlap]
    M --> O[float output]
```

## Limitations

- WMA Professional, Lossless and Voice, and DRM-protected files throw `NotSupportedException`.

## See also

[Home](Home.md)
