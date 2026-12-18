# DSD (DSF and DSDIFF)

![1-bit](https://img.shields.io/badge/type-1--bit%20DSD%20%E2%86%92%20PCM-059669)
![Library](https://img.shields.io/badge/library-Aibell.Audio.Dsd-7c3aed)
![DST](https://img.shields.io/badge/DST%20compressed-yes-0891b2)

Direct Stream Digital — the 1-bit format of the SACD — converted to PCM at 1/32 of the DSD rate.

## At a glance

| | DSF | DSDIFF |
| --- | --- | --- |
| **Class** | `DsfDecoder` | `DffDecoder` |
| **Entry point** | `DsfDecoder.Open(Stream)` | `DffDecoder.Open(Stream)` |
| **Detection** | `AudioContainer.Dsf` | `AudioContainer.Dff` |
| **Compression** | raw DSD | raw DSD and **DST** (lossless, ISO/IEC 14496-3 Subpart 10) |
| **Specification** | Sony DSF 1.01 | Philips DSDIFF 1.5 |
| **Channels** | 1–8, WAVE order | 1–8, reordered to WAVE order |
| **Seeking** | exact | exact (DST frames are 1/75 s and stand alone) |

Both need a seekable stream.

## Output rates

| DSD rate | Name | PCM output |
| --- | --- | --- |
| 2.8224 MHz | DSD64 | 88.2 kHz |
| 5.6448 MHz | DSD128 | 176.4 kHz |
| 11.2896 MHz | DSD256 | 352.8 kHz |
| 3.072 MHz (48 kHz family) | DSD64 × 48k | 96 kHz |

Any DSD rate that is a multiple of 32 works: `SampleRate = DsdRate / 32`.

## Quick start

```csharp
using Aibell.Audio.Dsd;

using DsfDecoder dsf = DsfDecoder.Open(File.OpenRead("track.dsf"));
Console.WriteLine($"DSD{dsf.DsdRate / 44100} → {dsf.SampleRate} Hz PCM");

using DffDecoder dff = DffDecoder.Open(File.OpenRead("track.dff")); // plain or DST
```

## DoP and native DSD

For a DAC that plays DSD itself, the conversion to PCM can be skipped:

- `DsdDecoder.ReadDsd` returns the 1-bit data: bytes interleaved by channel, the earliest sample in bit 7 (DSF files are converted). It
  has its own position (`SeekDsd`, `DsdBytesPerChannel`); `Read` and `Seek` do not move it.
- `DopDecoder` wraps a DSD decoder as an `IAudioDecoder` of DoP frames (DoP open standard 1.1): 24-bit words at 1/16 of the DSD rate
  (176.4 kHz for DSD64), the marker 0x05 / 0xFA alternating in the top byte, then 16 DSD samples with the oldest in the most significant
  bit. A sample is the word divided by 2²³, exact in a float, so it must reach the DAC untouched (no volume, resampling or dither). The
  markers keep alternating across reads and seeks.

```csharp
using DopDecoder dop = new(DsfDecoder.Open(File.OpenRead("track.dsf")));
// Send the samples to a DoP-capable DAC as 24-bit PCM at dop.SampleRate.
```

## How the conversion works

```mermaid
flowchart LR
    B[1-bit DSD<br/>per channel] --> T[8 bits at a time<br/>through per-byte tables]
    T --> F[2048-tap linear-phase<br/>Kaiser-windowed sinc<br/>cut-off 0.3 × output rate]
    F --> D[÷32 decimation]
    D --> O[float PCM]
```

- **No filter delay**: output sample *m* is centred on DSD sample 32*m*, so the PCM keeps the DSD's timing and seeks land exactly.
- **No gain**: 50 % modulation (the SACD 0 dB reference) comes out at 0.5.
- Checked against FFmpeg's DSD decoder: 73.5 dB agreement below 20 kHz at unity gain.

## Extending

`DsdDecoder` is an abstract base: derive from it and implement `ReadBytes` and `DisposeStream` to convert DSD from another container.

## Tags

`Tags` (on both classes, through `DsdDecoder`) holds the ID3v2 tag a DSF header's metadata pointer leads to. In DSDIFF it holds the
`ID3 ` chunk most tools add, with gaps filled from the `DIIN` title (`DITI`) and artist (`DIAR`) and the first general `COMT` comment.

## DSDIFF markers

`DffDecoder.Markers` lists the `MARK` chunks of the edited master information (`DIIN`, DSDIFF 1.5 §3.7.2) in file order: track starts and
stops, the program start and indexes (`DffMarkerType`), each with its description, its channel (in the decoder's WAVE order; 0 for all) and
its track flags. A marker's time is absolute, so its position is the time plus its offset less the absolute start time of the sound data
(`ABSS`, or midnight without one), given both in DSD samples (`DsdSample`) and in PCM frames (`Frame`). Times are on a 24-hour axis: a
marker earlier than the start counts as past midnight when that puts it within the sound data, and is negative otherwise (the
specification does not say). A marker damaged beyond use is left out. `DffDecoder.EditedMasterId` holds the bytes of the `EMID`
identifier, whose content each application chooses.

```csharp
using DffDecoder dff = DffDecoder.Open(File.OpenRead("album.dff"));
foreach (DffMarker marker in dff.Markers.Where(m => m.Type == DffMarkerType.TrackStart))
    Console.WriteLine($"{marker.Text}: {TimeSpan.FromSeconds((double)marker.Frame / dff.SampleRate)}");
```

## Limitations

- DSF files whose `fmt ` chunk declares anything but raw DSD are refused.
- DST is decoded at DSD64, DSD128 and DSD256 (44.1 kHz family), the rates the standard defines; others throw `NotSupportedException`.

## See also

[Home](Home.md)
