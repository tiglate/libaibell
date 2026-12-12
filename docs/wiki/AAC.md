# AAC (Advanced Audio Coding)

![Lossy](https://img.shields.io/badge/type-lossy-2563eb)
![Library](https://img.shields.io/badge/library-Aibell.Audio.Aac-7c3aed)
![Profiles](https://img.shields.io/badge/profiles-LC%20%7C%20Main%20%7C%20LTP%20%7C%20HE%20v1%2Fv2-0891b2)

AAC from ISO/IEC 14496-3, in MP4/M4A files, ADTS streams and MPEG transport streams.

## At a glance

| | |
| --- | --- |
| **File decoder** | `Mp4AacDecoder.Open(Stream)` — MP4, M4A, M4B, 3GP, fragmented MP4 |
| **Frame decoder** | `AacDecoder` — raw data blocks from ADTS, LATM-free MPEG-TS, Matroska |
| **Stream helpers** | `AdtsFrameReader`, `TransportStreamDemuxer`, `AacStreamInspector` |
| **Profiles** | AAC-LC, AAC Main (with prediction), AAC LTP, HE-AAC (SBR), HE-AAC v2 (parametric stereo) |
| **Channels** | 1–8 (configurations 1–7 and program config elements) |
| **Seeking** | exact in MP4 (the block before the target rebuilds the overlap) |
| **Gapless** | edit lists, iTunes `iTunSMPB`, SBR delay |

## Supported tools

| Tool | Supported |
| --- | :-: |
| Long, start, short and stop windows, sine and KBD shapes | ✅ |
| Temporal noise shaping (TNS) | ✅ |
| Mid/side and intensity stereo | ✅ |
| Perceptual noise substitution (PNS) | ✅ |
| Pulse data | ✅ |
| Coupling channel elements | ✅ |
| Program config elements (custom layouts) | ✅ |
| Main-profile prediction | ✅ |
| Long-term prediction (LTP) | ✅ |
| SBR (dual-rate and downsampled) | ✅ |
| Parametric stereo | ✅ |
| CRC checks (ADTS) | ✅ |
| SSR gain control, scalable AAC, 960-sample frames, ER/LD/ELD | ❌ |

## Playing an M4A file

```csharp
using Aibell.Audio.Aac;

using Mp4AacDecoder m4a = Mp4AacDecoder.Open(File.OpenRead("song.m4a"));
Console.WriteLine($"{m4a.SampleRate} Hz, {m4a.Channels} ch, {m4a.Statistics.SbrFrames} SBR blocks");
```

HE-AAC output runs at twice the core rate; a mono HE-AAC v2 core comes out as stereo.

## Internet radio (ADTS)

```mermaid
flowchart LR
    N[Network bytes] --> R[AdtsFrameReader<br/>sync, confirm,<br/>skip junk & ID3]
    R -->|header + payload| D[AacDecoder.Decode]
    D -->|AacException| C[Conceal: silence]
    D --> M[MixToStereo / GetChannel]
    C --> M
    M --> P[Playback]
```

```csharp
AdtsFrameReader frames = new();
AacDecoder aac = new();
float[] stereo = new float[2 * 2048];
int read;
while ((read = network.Read(frames.GetWriteBuffer())) > 0)
{
    frames.Advance(read);
    while (frames.TryRead(out AdtsHeader header, out ReadOnlySpan<byte> payload))
    {
        try
        {
            aac.Decode(header, payload);
        }
        catch (AacException)
        {
            aac.Conceal(aac.Channels); // keep the timing: a frame of silence
        }
        int count = aac.MixToStereo(stereo); // frames at aac.OutputSampleRate
        // play stereo[..(count * 2)]
    }
}
```

> [!TIP]
> Watch `AacDecoder.FormatVersion`: it changes whenever the output format changes (SBR switching on, a new rate or channel count), so a
> player knows when to reconfigure its output.

## HLS segments (MPEG-TS)

```csharp
AdtsFrameReader frames = new();
TransportStreamDemuxer demuxer = new(es =>
{
    es.CopyTo(frames.GetWriteBuffer());
    frames.Advance(es.Length);
}, frames.MarkDiscontinuity);
demuxer.Push(segment);
demuxer.Complete();
if (demuxer.Kind == TransportAudioKind.AacAdts)
{
    // read frames as above
}
```

## Inspecting a stream

```csharp
AacStreamInfo info = AacStreamInspector.Inspect(head);
Console.WriteLine(info); // "Adts AAC-LC + SBR (HE-AAC) core 22.05 kHz 2 ch → 44.1 kHz 2 ch"
if (info.IsDecodable) { /* ... */ }
```

## SBR handling

`AacDecoder.SbrHandling` chooses what happens when a stream signals HE-AAC:

| Value | Effect |
| --- | --- |
| `SbrHandling.Decode` (default) | Run the SBR (and PS) stage: full bandwidth at twice the core rate. |
| `SbrHandling.CoreOnly` | Decode only the AAC core: half the rate, dull but cheaper. |
| `SbrHandling.Reject` | Throw `AacUnsupportedException`. |

## Exceptions

| Exception | Meaning |
| --- | --- |
| `AacException` | A frame failed to decode (base class). |
| `AacUnsupportedException` | The frame uses a tool this decoder does not implement. |
| `AacCrcException` | A protected frame's CRC did not match. |

## Limitations

- LATM/LOAS framing (DVB, some IPTV) is not parsed.
- ADTS files (`.aac`) have no ready-made `IAudioDecoder` with seeking; use `AdtsFrameReader` + `AacDecoder`.
- Error-resilient, low-delay and USAC/xHE-AAC profiles are not supported.
- iTunes metadata and cover art are not exposed.

## See also

[ALAC](ALAC.md) · [Matroska](Matroska.md) (A_AAC) · [Home](Home.md)
