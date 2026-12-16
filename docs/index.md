---
title: libaibell — pure C# audio decoders for .NET
---

<div class="aibell-hero">

# libaibell

<p class="lead">Fifteen audio formats, three containers, one interface, zero native dependencies. Decoders and container readers written entirely in C# for .NET 10.</p>

<a class="btn btn-light btn-lg" href="articles/getting-started.md">Get started</a>
<a class="btn btn-outline-light btn-lg" href="articles/playback.md">Play a file</a>
<a class="btn btn-outline-light btn-lg" href="wiki/Home.md">Browse the codecs</a>
<a class="btn btn-outline-light btn-lg" href="api/index.md">API reference</a>

</div>

<div class="aibell-cards">
  <div class="aibell-card">
    <h3>🎧 One interface</h3>
    Every decoder implements <code>IAudioDecoder</code>: interleaved <code>float</code> samples in −1…+1, in WAVE channel order, whatever the source.
  </div>
  <div class="aibell-card">
    <h3>🧩 No native code</h3>
    No FFmpeg, no Media Foundation, no P/Invoke into codecs. It runs wherever .NET runs: Linux, Windows, macOS, ARM and x64.
  </div>
  <div class="aibell-card">
    <h3>🎯 Exact seeking</h3>
    Seeks land on the sample a full decode would produce, using seek tables, frame indexes, pre-roll or saved decoder states.
  </div>
  <div class="aibell-card">
    <h3>♻️ Allocation-free</h3>
    Once a file is open, decoding allocates nothing: steady memory and no GC pauses in your audio thread.
  </div>
  <div class="aibell-card">
    <h3>🛡️ Robust</h3>
    Damaged frames turn into silence of the right length, so a scratch costs a click, not the track. Headers are treated as untrusted input.
  </div>
  <div class="aibell-card">
    <h3>📚 Written from specifications</h3>
    Each decoder follows its RFC, ISO standard or reference document, and is tested against conformance vectors and FFmpeg.
  </div>
</div>

## Thirty seconds to sound

```csharp
using Aibell.Audio;
using Aibell.Audio.Flac;

using IAudioDecoder decoder = FlacDecoder.Open(File.OpenRead("song.flac"));
float[] buffer = new float[4096 * decoder.Channels];
int frames;
while ((frames = decoder.Read(buffer, 4096)) > 0)
{
    // buffer[..(frames * decoder.Channels)] holds interleaved samples in -1..+1
}
```

## Supported formats

| Format | Package | Kind | Highlights |
| --- | --- | --- | --- |
| [WAV / RF64](wiki/WAV.md) | `Aibell.Audio.Wav` | <span class="badge badge-lossless">PCM</span> | 8–32-bit integer, float, A-law, μ-law, IMA & MS ADPCM, GSM 6.10 |
| [AIFF / AIFF-C](wiki/AIFF.md) | `Aibell.Audio.Aiff` | <span class="badge badge-lossless">PCM</span> | big/little-endian, float, A-law, μ-law, `ima4`, GSM |
| [FLAC](wiki/FLAC.md) | `Aibell.Audio.Flac` | <span class="badge badge-lossless">lossless</span> | native and Ogg FLAC, up to 32-bit, CRC checks |
| [ALAC](wiki/ALAC.md) | `Aibell.Audio.Alac` | <span class="badge badge-lossless">lossless</span> | 16/20/24/32-bit, up to 8 channels, MP4 and CAF |
| [TTA](wiki/TTA.md) | `Aibell.Audio.Tta` | <span class="badge badge-lossless">lossless</span> | including password-protected files |
| [MP3](wiki/MP3.md) | `Aibell.Audio.Mp3` | <span class="badge badge-lossy">lossy</span> | MPEG-1/2/2.5 Layers I, II, III, gapless LAME trimming |
| [AAC](wiki/AAC.md) | `Aibell.Audio.Aac` | <span class="badge badge-lossy">lossy</span> | LC, Main, LTP, HE-AAC v1/v2 in MP4, ADTS, LOAS/LATM and MPEG-TS |
| [Opus](wiki/Opus.md) | `Aibell.Audio.Opus` | <span class="badge badge-lossy">lossy</span> | SILK, CELT, hybrid, surround, Ogg and MP4 |
| [Vorbis](wiki/Vorbis.md) | `Aibell.Audio.Vorbis` | <span class="badge badge-lossy">lossy</span> | floors 0 and 1, chained streams |
| [WMA](wiki/WMA.md) | `Aibell.Audio.Wma` | <span class="badge badge-lossy">lossy</span> | WMA 1 and WMA 2–9 Standard in ASF |
| [DSD](wiki/DSD.md) | `Aibell.Audio.Dsd` | <span class="badge badge-lossless">1-bit</span> | DSF, DSDIFF and DST-compressed DSDIFF to PCM |
| [Matroska / WebM](wiki/Matroska.md) | `Aibell.Audio.Matroska` | <span class="badge badge-container">container</span> | nine codec families, tags read & write, cover art |
| [Ogg](wiki/Ogg.md) | `Aibell.Audio.Ogg` | <span class="badge badge-container">container</span> | page and packet readers, bisection seeking |
| [MIDI](wiki/MIDI.md) | `Aibell.Audio.Midi` | <span class="badge badge-synth">synthesis</span> | built-in synthesizer or SoundFont 2/3 banks |
| [SPC](wiki/SPC.md) | `Aibell.Audio.Spc` | <span class="badge badge-synth">emulation</span> | SNES SPC700 + S-DSP, ID666 tags, `.rsn` sets |
| [Audio CD](wiki/CDDA.md) | `Aibell.Audio.Cdda` | <span class="badge badge-lossless">PCM</span> | digital extraction, secure rips and AccurateRip lookups and checks on Linux and Windows |
| [GSM 06.10](wiki/GSM-610.md) | `Aibell.Audio.Core` | <span class="badge badge-lossy">speech</span> | raw `.gsm`, WAV, AIFF-C, QuickTime, exact seeks |
| [RAR](wiki/RAR.md) | `Aibell.Archive.Rar` | <span class="badge badge-container">archive</span> | RAR 1.5–4.x and RAR 5, solid and multi-volume |

## How the pieces fit

```mermaid
flowchart LR
    F[(Audio file<br/>or stream)] --> S{AudioSniffer.Detect}
    S -->|Wav, Aiff, Flac, Tta...| D1[Format decoder<br/>e.g. FlacDecoder.Open]
    S -->|Mp4| D2[Mp4AacDecoder / AlacDecoder<br/>Mp4OpusDecoder]
    S -->|Matroska| D3[MatroskaDecoder.Open]
    D1 --> I[[IAudioDecoder]]
    D2 --> I
    D3 --> I
    I -->|Read| P[Interleaved float PCM<br/>WAVE channel order]
    I -->|Seek| I
    P --> M[ChannelMixer<br/>optional stereo fold-down]
    P --> O[Your audio output,<br/>file writer or analyser]
```

> [!TIP]
> New here? Read **[Getting started](articles/getting-started.md)** and **[Playing audio](articles/playback.md)**, then pick your format in the **[codec guide](wiki/Home.md)**. Every type and member is documented in the **[API reference](api/index.md)**.
