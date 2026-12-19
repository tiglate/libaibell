# AAC (Advanced Audio Coding)

![Lossy](https://img.shields.io/badge/type-lossy-2563eb)
![Library](https://img.shields.io/badge/library-Aibell.Audio.Aac-7c3aed)
![Profiles](https://img.shields.io/badge/profiles-LC%20%7C%20Main%20%7C%20LTP%20%7C%20HE%20v1%2Fv2-0891b2)

AAC from ISO/IEC 14496-3, in MP4/M4A files, ADTS streams and MPEG transport streams.

## At a glance

| | |
| --- | --- |
| **File decoders** | `Mp4AacDecoder.Open(Stream)` — MP4, M4A, M4B, 3GP, fragmented MP4 · `AdtsAacDecoder.Open(Stream)` — raw `.aac` (ADTS) files · `LoasAacDecoder.Open(Stream)` — LOAS/LATM (`.latm`, `.loas`) files |
| **Frame decoder** | `AacDecoder` — raw data blocks from ADTS, LOAS/LATM, MPEG-TS, Matroska |
| **Stream helpers** | `AdtsFrameReader`, `LoasFrameReader`, `TransportStreamDemuxer`, `AacStreamInspector` |
| **Profiles** | AAC-LC, AAC Main (with prediction), AAC LTP, HE-AAC (SBR), HE-AAC v2 (parametric stereo) |
| **Channels** | 1–8 (configurations 1–7 and program config elements) |
| **Seeking** | exact in MP4, ADTS and LOAS files (the block before the target rebuilds the overlap; PNS noise is seeded per block) |
| **Gapless** | edit lists, iTunes `iTunSMPB`, SBR delay |

## Supported tools

| Tool | Supported |
| --- | :-: |
| Long, start, short and stop windows, sine and KBD shapes | ✅ |
| Temporal noise shaping (TNS) | ✅ |
| Mid/side and intensity stereo | ✅ |
| Perceptual noise substitution (PNS) | ✅ — the noise is seeded by each block's place in the stream, so seeks reproduce it |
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

### Encrypted M4A files

An M4A file encrypted with Common Encryption (ISO/IEC 23001-7: an `enca` sample entry, schemes `cenc`, `cens`, `cbc1` and `cbcs`) plays with the key you
hold for it, given by key ID. The library does not obtain keys; without the right one, `Open` throws `AudioKeyException`, whose `KeyId`
names the key needed. Plain and fragmented files, subsamples, 8- and 16-byte IVs, constant IVs and encryption patterns are understood, as
are key rotation through encryption sample groups (`seig`: give every key the file uses), auxiliary information located per chunk or per
track run, and PIFF's `uuid` sample encryption box; decoding stays allocation-free.

```csharp
AudioDecryptionKeys keys = new AudioDecryptionKeys().Add("0123456789abcdef0123456789abcdef", "00112233445566778899aabbccddeeff");
using Mp4AacDecoder m4a = Mp4AacDecoder.Open(File.OpenRead("protected.m4a"), keys);
```

`AudioDecoders.Open(stream, keys)` does the same for any MP4 codec, and ALAC, Opus and GSM in MP4 take keys too.

`m4a.Tags` holds the iTunes item list (`ilst`), with the `covr` cover art and the `----` ReplayGain items. `AdtsAacDecoder.Tags` holds
the ID3v2 tag at the start of an ADTS file, with gaps filled from the tags at the end (an appended ID3v2.4 tag, APEv2, Lyrics3, ID3v1).

## Playing an ADTS file

A raw `.aac` file is a run of ADTS frames. `AdtsAacDecoder` reads the file once when it opens to index the frames (skipping ID3 tags and
junk between frames), so `TotalFrames` is exact and `Seek` lands on the exact sample. The configuration comes from the first frame; with
channel configuration 0 the layout is the program config element that opens it. Playback then works as for an MP4 track, HE-AAC included.

```csharp
using AdtsAacDecoder aac = AdtsAacDecoder.Open(File.OpenRead("recording.aac"));
aac.Seek(aac.SampleRate * 60L); // 1:00, sample-exact
```

ADTS carries no gapless information, so the encoder delay and padding are played (the HE-AAC SBR delay is still removed). The stream must be
seekable; for a live stream use `AdtsFrameReader` with `AacDecoder` (next section).

## Playing a LOAS/LATM file

DVB broadcasts and some MPEG-TS streams carry AAC in LATM (ISO/IEC 14496-3 subclause 1.7) inside LOAS sync frames (syncword `0x2B7`, 13-bit
length). `LoasAacDecoder` indexes the file like the ADTS decoder does, then plays the access units through the same machinery:

```csharp
using LoasAacDecoder aac = LoasAacDecoder.Open(File.OpenRead("dvb-capture.latm"));
aac.Seek(aac.SampleRate * 60L);
```

| LATM feature | Support |
| --- | --- |
| `StreamMuxConfig` in band, repeated or reused (`useSameStreamMux`) | ✅ — elements before the first configuration are skipped |
| `audioMuxVersion` 0 and 1 (`LatmGetValue` lengths, ASC fill bits) | ✅ |
| Several access units per element (`numSubFrames`) | ✅ |
| Variable (type 0) and fixed (type 1) payload lengths | ✅ |
| Other data, StreamMuxConfig CRC | skipped (the CRC is not checked) |
| Several programs or layers, split time framing, CELP/HVXC payloads | ❌ `NotSupportedException` |
| An AudioSpecificConfig that changes part-way (a programme change) | ✅ — each stretch decoded on its own; converted to the first format, or followed |
| EPAudioSyncStream, AudioPointerStream, LATM without LOAS | ❌ |

A frame is taken only when the next one starts exactly where it ends (or the file ends there); other bytes, and elements whose lengths do not
fit, are skipped and counted in `SkippedBytes`. The stream must be seekable.

A broadcast can change its AudioSpecificConfig part-way: stereo to 5.1 when a film starts, say. Each stretch of one configuration is
decoded from a fresh decoder, and `Configurations` says how many there are. By default a stretch of another rate or channel count is
converted to the first one's format, as chained Vorbis links are. A player that calls `FollowFormatChanges()` before reading gets every
stretch in its own format instead, with `Read` returning 0 once at each change and `FormatVersion` already describing the stretch that
follows (the playback guide's "Streams whose format changes" shows the loop).

### Live LOAS streams

`LoasFrameReader` cuts a LOAS stream that arrives in pieces (a DVB capture, the elementary stream of an MPEG-TS whose program map gives
stream_type 0x11) into access units, with the same calls as `AdtsFrameReader`. Each access unit comes with the AudioSpecificConfig in force
for it; `ConfigVersion` grows when that changes, and a new `AacDecoder` takes over:

```csharp
LoasFrameReader frames = new();
AacDecoder? aac = null;
int version = 0;
float[] stereo = new float[2 * 2048];
// After frames.Advance(...) with the bytes received:
while (frames.TryRead(out ReadOnlySpan<byte> accessUnit))
{
    if (frames.ConfigVersion != version)
    {
        version = frames.ConfigVersion;
        aac = new AacDecoder();
        aac.Configure(frames.AudioSpecificConfig);
    }
    try { aac!.Decode(accessUnit); }
    catch (AacException) { aac!.Conceal(aac.Channels); }
    int count = aac.MixToStereo(stereo); // count frames at aac.OutputSampleRate
}
```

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

A program map with stream_type 0x11 (`TransportAudioKind.AacLatm`) carries LOAS/LATM instead: feed the elementary stream to a
`LoasFrameReader` the same way.

## Inspecting a stream

```csharp
AacStreamInfo info = AacStreamInspector.Inspect(head);
Console.WriteLine(info); // "Adts AAC-LC + SBR (HE-AAC) core 22.05 kHz 2 ch → 44.1 kHz 2 ch"
if (info.IsDecodable) { /* ... */ }
```

For a transport stream that carries LATM, `Latm` is true and the frames were read with `LoasFrameReader`; the configuration then comes
from the stream's StreamMuxConfig.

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

- LATM/LOAS is read for one program of one layer, in LOAS frames: EPAudioSyncStream, AudioPointerStream, CELP and HVXC payloads are
  refused, and the StreamMuxConfig CRC is not checked.
- ADTS frames that hold several raw data blocks and no CRC give no block positions, so `AdtsAacDecoder.Open` parses their blocks to find
  where each ends, which costs about as much as decoding them (protected frames give the positions in their header).
- Error-resilient, low-delay and USAC/xHE-AAC profiles are not supported.

## See also

[ALAC](ALAC.md) · [Matroska](Matroska.md) (A_AAC) · [Home](Home.md)
