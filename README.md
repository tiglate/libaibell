<div align="center">

# 🔔 libaibell

**Audio decoders and container readers written entirely in C# — no FFmpeg, no native codecs, no system decoders.**

[![CI](https://github.com/tiglate/libaibell/actions/workflows/ci.yml/badge.svg)](https://github.com/tiglate/libaibell/actions/workflows/ci.yml)
![.NET 10](https://img.shields.io/badge/.NET-10-512bd4?logo=dotnet)
![Formats](https://img.shields.io/badge/formats-15%20%2B%203%20containers-7c3aed)
![Native code](https://img.shields.io/badge/native%20code-none-16a34a)
[![License: MIT](https://img.shields.io/badge/license-MIT-0891b2)](LICENSE)

[Getting started](docs/articles/getting-started.md) ·
[Playing audio](docs/articles/playback.md) ·
[Codec guide](docs/wiki/Home.md) ·
[Recipes](docs/articles/recipes.md) ·
[Architecture](docs/articles/architecture.md) ·
[TODO](TODO.md)

</div>

libaibell turns audio files into floating-point samples. It was split out of the Aibell music player so that any .NET application —
a player, a game, a tagger, an analyser, a server — can read FLAC, MP3, AAC, Opus, Vorbis, WMA, ALAC, DSD, MIDI and more with nothing
but managed code.

## ✨ Highlights

| | |
| --- | --- |
| 🎧 **One interface** | Every decoder is an `IAudioDecoder`: interleaved `float` samples in −1…+1, WAVE channel order, `Read` and `Seek`. |
| 🧩 **Pure C#** | No P/Invoke into codecs. Runs wherever .NET 10 runs: Windows, Linux, macOS, x64 and ARM64. |
| 🎯 **Sample-exact seeking** | Seek tables, frame indexes, pre-roll and saved decoder states land on the exact sample a full decode would give. |
| 🔇 **Gapless** | Encoder delay and padding are trimmed: LAME/iTunes headers, MP4 edit lists, Opus pre-skip, Matroska `CodecDelay`. |
| ♻️ **Allocation-free decoding** | Once a file is open, `Read` allocates nothing — no GC pauses on your audio thread (asserted by tests for FLAC, Ogg FLAC, Opus, AIFF, Sun audio and WAV). |
| 🛡️ **Robust** | Damaged frames play as silence of the right length; every header field is validated as untrusted input. |
| 📚 **Built from specifications** | RFCs, ISO standards and reference documents, verified against conformance vectors and FFmpeg. |

## 🎼 Supported formats

| Format | Project | Kind | Highlights |
| --- | --- | :-: | --- |
| [WAV / RF64](docs/wiki/WAV.md) | `Aibell.Audio.Wav` | 🟢 PCM | 8–32-bit integer, float, A-law, μ-law, IMA, MS & Yamaha ADPCM, G.721/G.723, TrueSpeech, GSM 6.10, INFO/ID3 tags, `bext`, cue points, loops, `inst` |
| [AIFF / AIFF-C](docs/wiki/AIFF.md) | `Aibell.Audio.Aiff` | 🟢 PCM | big/little-endian, float, A-law, μ-law, `ima4`, MACE, GSM, text/ID3 tags, markers, instrument, `APPL`/`MIDI`/`AESD` |
| [Sun audio (AU)](docs/wiki/AU.md) | `Aibell.Audio.Au` | 🟢 PCM | μ-law, A-law, 8–32-bit integer, float, G.721/G.723, forward-only streams |
| [FLAC](docs/wiki/FLAC.md) | `Aibell.Audio.Flac` | 🟢 lossless | native and Ogg FLAC, 4–32-bit, CRC and MD5 checks, tags, pictures and cue sheets |
| [ALAC](docs/wiki/ALAC.md) | `Aibell.Audio.Alac` | 🟢 lossless | 16/20/24/32-bit, up to 8 channels, in MP4 (edit lists, iTunes tags and cover art, encrypted with your key) and CAF |
| [TTA](docs/wiki/TTA.md) | `Aibell.Audio.Tta` | 🟢 lossless | including password-protected files, ID3 and APE tags |
| [DSD](docs/wiki/DSD.md) | `Aibell.Audio.Dsd` | 🟢 1-bit | DSF, DSDIFF and DST-compressed DSDIFF to PCM, DoP or native DSD, ID3 and DIIN tags, DSDIFF markers |
| [Audio CD](docs/wiki/CDDA.md) | `Aibell.Audio.Cdda` | 🟢 PCM | digital extraction, secure rips (re-reads or, on Linux, C2 error pointers; read offset; AccurateRip lookup and verification), the table of contents, CD-Text, ISRCs, the catalog number and the raw sub-channel on Linux and Windows |
| [MP3](docs/wiki/MP3.md) | `Aibell.Audio.Mp3` | 🟠 lossy | MPEG-1/2/2.5 Layers I, II, III, gapless LAME trimming, Xing and VBRI headers, ID3v1/v2, APEv2 and Lyrics3 tags, ID3v2 chapters, LAME ReplayGain |
| [AAC](docs/wiki/AAC.md) | `Aibell.Audio.Aac` | 🟠 lossy | LC, Main, LTP, HE-AAC v1/v2 in MP4 (also encrypted with your key: `cenc`, `cens`, `cbc1`, `cbcs`), ADTS and LOAS/LATM files and streams, MPEG-TS, iTunes tags and cover art |
| [Opus](docs/wiki/Opus.md) | `Aibell.Audio.Opus` | 🟠 lossy | SILK, CELT, hybrid, surround, ambisonics, in Ogg and MP4 (also encrypted with your key), bare packets (RTP/WebRTC) with in-band FEC, OpusTags, R128 gains |
| [Vorbis](docs/wiki/Vorbis.md) | `Aibell.Audio.Vorbis` | 🟠 lossy | floors 0 and 1, chained streams (other formats converted, or followed), comments |
| [WMA](docs/wiki/WMA.md) | `Aibell.Audio.Wma` | 🟠 lossy | WMA 1 and WMA 2–9 Standard in ASF, ASF tags and pictures, per-stream attributes, markers |
| [GSM 06.10](docs/wiki/GSM-610.md) | `Aibell.Audio.Core` | 🟠 speech | raw `.gsm`, WAV, AIFF-C, QuickTime |
| [MACE](docs/wiki/MACE.md) | `Aibell.Audio.Core` | 🟠 speech | 3:1 and 6:1 in AIFF-C, CAF and QuickTime; Classic Mac OS `snd ` resources (also plain samples) from AppleDouble, AppleSingle, MacBinary or a bare resource fork |
| [QCELP](docs/wiki/QCELP.md) | `Aibell.Audio.Qcelp` | 🟠 speech | Qualcomm PureVoice 13K: `.qcp` files, MP4 / 3G2 (`sqcp` and `mp4a`), every rate, erasures |
| [MIDI](docs/wiki/MIDI.md) | `Aibell.Audio.Midi` | 🟣 synthesis | built-in GM synthesizer or SoundFont 2/3 banks, GS and XG system messages, text and RMID INFO tags |
| [SPC](docs/wiki/SPC.md) | `Aibell.Audio.Spc` | 🟣 emulation | SNES SPC700 + S-DSP, ID666 tags, voice muting, `.rsn` sets, any output rate through `AudioResampler` |
| [CAF](docs/wiki/CAF.md) | `Aibell.Audio.Caf` | 🔵 container | linear PCM, μ-law, A-law, IMA4, MACE, AAC, MPEG audio, ALAC, FLAC and Opus; gapless trimming, `info` tags, markers, regions and instruments, channel layouts in WAVE order |
| [Matroska / WebM](docs/wiki/Matroska.md) | `Aibell.Audio.Matroska` | 🔵 container | nine codec families, track selection, chapters and ordered editions, tags and cover art, read **and write**; WebM encryption with your key |
| [Ogg](docs/wiki/Ogg.md) | `Aibell.Audio.Ogg` | 🔵 container | page and packet readers, bisection seeking |
| [RAR](docs/wiki/RAR.md) | `Aibell.Archive.Rar` | 🔵 archive | RAR 1.3–4.x and RAR 5, solid, multi-volume and encrypted |

🟢 PCM / lossless · 🟠 lossy · 🟣 synthesized · 🔵 container / archive

## 🚀 Quick start

Install the `libaibell` package in a .NET 10 project. It includes all decoder and container reader assemblies.

```bash
dotnet package add libaibell
```

Open a file, read samples:

```csharp
using Aibell.Audio;
using Aibell.Audio.Flac;

using IAudioDecoder decoder = FlacDecoder.Open(File.OpenRead("song.flac"));
Console.WriteLine($"{decoder.SampleRate} Hz, {decoder.Channels} channels, {decoder.TotalFrames} frames");

float[] buffer = new float[4096 * decoder.Channels];
int frames;
while ((frames = decoder.Read(buffer, 4096)) > 0)
{
    // buffer[..(frames * decoder.Channels)] holds interleaved samples in -1..+1
}
```

Every format works the same way — swap `FlacDecoder` for `Mp3Decoder`, `VorbisDecoder`, `Mp4AacDecoder`, `MatroskaDecoder`… To open
*any* file, reference `Aibell.Audio.Decoders` and call `AudioDecoders.Open(path)`: it detects the format and returns the right decoder
([Getting started](docs/articles/getting-started.md#5-open-any-format)).

## 🔊 Play a file

libaibell decodes; the operating system plays. Hand the samples to any sound API.

**🐧 Linux** — no packages, just pipe to `aplay` (or `pw-play`, `paplay`):

```csharp
using System.Diagnostics;
using System.Runtime.InteropServices;
using Aibell.Audio;
using Aibell.Audio.Flac;

using IAudioDecoder decoder = FlacDecoder.Open(File.OpenRead("song.flac"));

using Process aplay = Process.Start(new ProcessStartInfo("aplay",
    $"-q -t raw -f FLOAT_LE -c {decoder.Channels} -r {decoder.SampleRate} -") { RedirectStandardInput = true })!;
using Stream speakers = aplay.StandardInput.BaseStream;

float[] buffer = new float[4096 * decoder.Channels];
int frames;
while ((frames = decoder.Read(buffer, 4096)) > 0)
    speakers.Write(MemoryMarshal.AsBytes(buffer.AsSpan(0, frames * decoder.Channels)));
```

**🪟 Windows** — with the [NAudio](https://www.nuget.org/packages/NAudio) package:

```csharp
using Aibell.Audio;
using Aibell.Audio.Flac;
using NAudio.Wave;

using IAudioDecoder decoder = FlacDecoder.Open(File.OpenRead("song.flac"));
using WaveOutEvent output = new();
output.Init(new DecoderProvider(decoder));
output.Play();
while (output.PlaybackState == PlaybackState.Playing) Thread.Sleep(100);

sealed class DecoderProvider(IAudioDecoder decoder) : ISampleProvider
{
    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(decoder.SampleRate, decoder.Channels);
    public int Read(float[] buffer, int offset, int count) =>
        decoder.Read(buffer.AsSpan(offset, count), count / decoder.Channels) * decoder.Channels;
}
```

> **More players:** the [Playing audio](docs/articles/playback.md) guide has complete console players with pause and seek for
> **ALSA** (`libasound`), **`aplay` / `pw-play` / `paplay`**, **waveOut** (`winmm.dll`, no packages) and **NAudio**, plus surround
> fold-down. All of them compile; the Linux ones were run against the test fixtures, the Windows ones are not yet tested on Windows.

## 🧪 More examples

**Seek and fold down to stereo**

```csharp
TimeSpan length = TimeSpan.FromSeconds((double)decoder.TotalFrames / decoder.SampleRate);
decoder.Seek(decoder.SampleRate * 90L);               // jump to 1:30, sample-exact

ChannelMixer mixer = new(decoder.Channels, decoder.ChannelMask);
float[] source = new float[1024 * decoder.Channels], stereo = new float[1024 * 2];
int frames = decoder.Read(source, 1024);
mixer.ToStereo(source, stereo, frames);               // 5.1 / 7.1 / mono → stereo
```

**Render MIDI with a SoundFont**

```csharp
using Aibell.Audio.Midi;

SoundFont bank = SoundFont.Load("GeneralUser.sf2");
using FileStream file = File.OpenRead("song.mid");
using MidiDecoder midi = MidiDecoder.Open(file, sampleRate: 48000, soundFont: bank);
```

**Read tags from any format**

```csharp
using IAudioDecoder decoder = AudioDecoders.Open("song.flac");
if (decoder is IAudioTagSource { Tags: { IsEmpty: false } tags })
{
    Console.WriteLine($"{tags.Artist} – {tags.Title} ({tags.Album}, {tags.Year}), track {tags.TrackNumber}/{tags.TrackTotal}");
    if (tags.FrontCover is { } cover) File.WriteAllBytes("cover" + (cover.MediaType == "image/png" ? ".png" : ".jpg"), cover.Data);
    if (tags.ReplayGain.TrackGain is double gain) Console.WriteLine($"ReplayGain {gain:+0.00;-0.00} dB");
}
```

**Read and write Matroska tags**

```csharp
using Aibell.Audio.Matroska;

using (FileStream original = File.OpenRead("song.mka"))
{
    MatroskaTags tags = MatroskaTags.Read(original);
    Console.WriteLine($"{tags.Artist} – {tags.Title} ({tags.Duration:m\\:ss})");
}

File.Copy("song.mka", "song.tagged.mka", overwrite: true);          // the writer edits in place: work on a copy
using FileStream file = new("song.tagged.mka", FileMode.Open, FileAccess.ReadWrite);
if (MatroskaTagWriter.Restriction(file) is string reason) throw new NotSupportedException(reason);
file.Position = 0;
MatroskaTagWriter.Write(file, new MatroskaTagEdit(Title: "New title", Year: 2026));
```

The [Recipes](docs/articles/recipes.md) page adds WAV export, background decoding, ADTS radio streams and custom codecs; each
[codec page](docs/wiki/Home.md) has its own examples.

## 🏗️ How it fits together

```mermaid
flowchart LR
    F[(File or stream)] --> S{AudioDecoders.Open<br/>AudioSniffer.Detect}
    S -->|Wav, Flac, Ogg, Asf...| D1[FlacDecoder, Mp3Decoder,<br/>VorbisDecoder, WmaDecoder...]
    S -->|Mp4| D2[Mp4AacDecoder, AlacDecoder,<br/>Mp4OpusDecoder]
    S -->|no signature| D5[AdtsAacDecoder, Mp3Decoder,<br/>raw GSM]
    S -->|Matroska| D3[MatroskaDecoder]
    S -->|Midi, Spc| D4[MidiDecoder, SpcDecoder]
    D1 & D2 & D3 & D4 & D5 --> I[[IAudioDecoder]]
    I -->|Read| P[float PCM,<br/>WAVE channel order]
    P --> M[ChannelMixer]
    P --> O[🔊 Sound device · 💾 file · 📈 analyser]
    M --> O
```

| Member | Meaning |
| --- | --- |
| `SampleRate`, `Channels`, `ChannelMask` | the output format (WAVE speaker mask) |
| `TotalFrames` | the length in frames, or −1 when the stream does not say |
| `Read(Span<float>, int frames)` | decodes up to `frames` interleaved frames; 0 at the end |
| `Seek(long frame)` | moves to an exact frame; false when the source cannot seek |
| `Dispose()` | releases the decoder and the stream it owns |

> [!IMPORTANT]
> A decoder **owns** the stream you give it once `Open` succeeds, and disposes it with itself. If `Open` throws, the stream is still yours.

## 📖 Documentation

| | |
| --- | --- |
| [Getting started](docs/articles/getting-started.md) | references, opening files, reading, seeking, errors |
| [Playing audio](docs/articles/playback.md) | Linux and Windows players |
| [Architecture](docs/articles/architecture.md) | decoding models, channel order, seeking and gapless strategies |
| [Recipes](docs/articles/recipes.md) | ready-made code for common jobs |
| [Codec guide](docs/wiki/Home.md) | one page per format: features, examples, limitations |
| API reference | every public type and member, generated by docfx: `./make.sh docs --serve` |
| [TODO](TODO.md) | what the supported formats do not cover yet |

## 🛠️ Build and test

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download) (see `global.json`).

```bash
./make.sh build       # or: make build, ./make.ps1 build
./make.sh test        # make test ARGS="--filter FullyQualifiedName~Flac"
./make.sh docs        # documentation site in docs/_site; add --serve to preview it
./make.sh format      # add --verify-no-changes to only check
./make.sh clean
```

`CONFIGURATION=Release` overrides the default Debug configuration, and `CI=true` treats warnings — including a public member without a
documentation comment — as errors. Some tests compare against FFmpeg run as an external process and are skipped when it is not
installed.

| Folder | Contents |
| --- | --- |
| `src/` | one project per format, plus `Aibell.Audio.Core` and the `Aibell.Audio.Decoders` dispatcher |
| `tests/` | a matching NUnit project per library; test media in `tests/fixtures/` (its [README](tests/fixtures/README.md) explains how each set was made, and the `generate-*.sh` scripts regenerate them) |
| `scripts/` | Python scripts that regenerate the decoders' constant tables; `publish-wiki.sh` publishes `docs/wiki` to the GitHub wiki |
| `docs/` | the docfx site: guide, codec pages, theme |

## Publishing to NuGet

Publishing a GitHub release from a tag like `v1.4.0` or `v1.5.0-rc.1` runs the tests and publishes the matching `libaibell` package to NuGet.org. The tagged commit must contain `.github/workflows/publish-nuget.yml`.

The workflow uses the `nuget` GitHub environment with `NUGET_USER` set to the NuGet.org profile name. Set up a [NuGet.org Trusted Publishing policy](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing) with owner `tiglate`, repository `libaibell`, workflow `publish-nuget.yml`, and environment `nuget`. Scope it to the `libaibell` package and allow publishing new packages and versions.

To build a package locally, run `dotnet pack packaging/libaibell.csproj --configuration Release --output artifacts/nuget`.

## ⚖️ Licenses

The library is MIT licensed (see [LICENSE](LICENSE)), except:

- `Aibell.Audio.Alac` is derived from Apple's ALAC sources and is Apache-2.0 (`src/Aibell.Audio.Alac/LICENSE.Alac`, `NOTICE`).
- `Aibell.Audio.Opus` follows the Opus reference decoder; its notice is in `src/Aibell.Audio.Opus/COPYING.Opus`.
- `Aibell.Archive.Rar` is partially written from libarchive's BSD-licensed RAR readers and public-domain PPMd code; see
  `src/Aibell.Archive.Rar/COPYING.Rar`.
