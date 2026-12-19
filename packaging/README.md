# 🔔 libaibell

**Audio decoders and container readers for .NET, written entirely in C#.** No FFmpeg, no native codec libraries, no P/Invoke into
codecs: add one package and turn about two dozen formats (FLAC, MP3, AAC, Opus, Vorbis, WMA, ALAC, DSD, MIDI and more) into floating-point samples.

[![NuGet](https://img.shields.io/nuget/v/libaibell?logo=nuget&color=004880)](https://www.nuget.org/packages/libaibell)
[![Downloads](https://img.shields.io/nuget/dt/libaibell?color=004880)](https://www.nuget.org/packages/libaibell)
[![CI](https://img.shields.io/github/actions/workflow/status/tiglate/libaibell/ci.yml?branch=main&label=CI&logo=github)](https://github.com/tiglate/libaibell/actions/workflows/ci.yml)
![.NET 10](https://img.shields.io/badge/.NET-10-512bd4?logo=dotnet)
![No native codecs](https://img.shields.io/badge/native%20codecs-none-16a34a)
[![License](https://img.shields.io/badge/license-MIT%20(mostly)-0891b2)](https://github.com/tiglate/libaibell/blob/main/LICENSE)

📖 [Getting started](https://github.com/tiglate/libaibell/blob/main/docs/articles/getting-started.md) ·
🎧 [Playing audio](https://github.com/tiglate/libaibell/blob/main/docs/articles/playback.md) ·
🎼 [Codec guide](https://github.com/tiglate/libaibell/blob/main/docs/wiki/Home.md) ·
🧑‍🍳 [Recipes](https://github.com/tiglate/libaibell/blob/main/docs/articles/recipes.md) ·
🏗️ [Architecture](https://github.com/tiglate/libaibell/blob/main/docs/articles/architecture.md) ·
💻 [Source](https://github.com/tiglate/libaibell)

---

## ✨ Why libaibell?

| | |
| --- | --- |
| 🧩 **Pure managed code** | Every codec is C#. Runs wherever .NET 10 runs (Windows, Linux, macOS; x64 and ARM64) with nothing to install, bundle or keep patched. |
| 🎧 **One interface for everything** | Every decoder is an `IAudioDecoder`: interleaved `float` in −1…+1, always in WAVE channel order. Learn it once. |
| 🔍 **Automatic format detection** | `AudioDecoders.Open("file")` sniffs the bytes (not the extension) and picks the right decoder. |
| 🎯 **Sample-exact seeking** | Seek tables, frame indexes, Ogg bisection, pre-roll and saved decoder states land on the exact sample a full decode gives. |
| 🔇 **Gapless playback** | Encoder delay and padding are trimmed: LAME/iTunes headers, MP4 edit lists, Opus pre-skip, Matroska `CodecDelay` and `DiscardPadding`. |
| ♻️ **No garbage on the audio thread** | Once a file is open, `Read` allocates nothing (asserted by tests for FLAC, Ogg FLAC, Opus, AIFF, Sun audio and WAV). |
| 🛡️ **Safe with untrusted files** | Every header field is validated with size caps; damaged frames play as silence of the right length instead of throwing. |
| 🌊 **Works on streams** | Pipes, HTTP bodies and radio streams play forward-only; seeking is simply refused where the stream cannot seek. |
| 🏷️ **Tags included** | ID3v1/v2, APEv2, Vorbis comments, MP4 `ilst`, ASF, RIFF INFO, Matroska tags and more, merged into one `AudioTags` model with cover art and ReplayGain. |
| 🔐 **Encrypted media, your keys** | MP4 Common Encryption (`cenc`, `cens`, `cbc1`, `cbcs`) and WebM encryption decrypt with keys you supply. The library never fetches keys. |
| 📚 **Built from specifications** | Written from RFCs, ISO/ITU standards and published bitstream specs, checked against conformance vectors and FFmpeg. |

---

## 📦 Install

```bash
dotnet add package libaibell
```

One package holds every library (22 assemblies, listed under *What's in the package*). It targets **.NET 10**.

---

## 🚀 Quick start

```csharp
using Aibell.Audio;

using IAudioDecoder decoder = AudioDecoders.Open("song.flac");   // or .mp3, .m4a, .opus, .ogg, .wma, .mka, .wav, .mid ...
Console.WriteLine($"{decoder.SampleRate} Hz · {decoder.Channels} ch · {decoder.TotalFrames} frames");

float[] buffer = new float[4096 * decoder.Channels];
int frames;
while ((frames = decoder.Read(buffer, 4096)) > 0)
{
    // buffer[..(frames * decoder.Channels)] holds interleaved samples in -1..+1
}
```

That's the whole model. `AudioDecoders.Open` also takes a `Stream`. To skip detection, open a format's decoder directly:
`FlacDecoder.Open(stream)`, `Mp3Decoder.Open(stream)`, `Mp4AacDecoder.Open(stream)`, `OggOpusDecoder.Open(stream)`…

### 🧭 The decoder contract

| Member | What it does |
| --- | --- |
| `SampleRate`, `Channels`, `ChannelMask` | the output format; the mask is the WAVE speaker mask |
| `TotalFrames` | the length in frames, or −1 when the stream doesn't say |
| `Read(Span<float> buffer, int frames)` | decodes up to `frames` interleaved frames; returns 0 at the end |
| `Seek(long frame)` | moves to an exact frame; returns false when the source can't seek |
| `Dispose()` | releases the decoder **and the stream it owns** |

> ⚠️ Once `Open` succeeds, the decoder owns the stream and disposes it. If `Open` throws, the stream is still yours.

---

## 🎼 Supported formats

🟢 PCM / lossless · 🟠 lossy · 🗣️ speech & telephony · 🟣 synthesized · 🔵 container / archive

### 🟢 PCM and lossless

| Format | Extensions | Highlights |
| --- | --- | --- |
| **WAV / RF64** | `.wav` `.rf64` `.bwf` | 8–32-bit integer and float, A-law, μ-law, IMA, Microsoft and Yamaha ADPCM, G.721/G.723, TrueSpeech, GSM 6.10; INFO/ID3 tags, `bext`, cue points, loops, `inst` |
| **AIFF / AIFF-C** | `.aif` `.aiff` `.aifc` | big/little-endian, float, A-law, μ-law, `ima4`, MACE, GSM; text and ID3 tags, markers, instrument data |
| **Sun audio** | `.au` | μ-law, A-law, 8–32-bit integer, float, G.721/G.723; forward-only streams |
| **FLAC** | `.flac` `.oga` | native and Ogg FLAC, 4–32-bit, CRC and MD5 checks, tags, pictures, cue sheets |
| **ALAC** | `.m4a` `.caf` | 16/20/24/32-bit, up to 8 channels, in MP4 (edit lists, iTunes tags and cover art, Common Encryption) and CAF |
| **TTA** | `.tta` | including password-protected files; ID3 and APE tags |
| **DSD** | `.dsf` `.dff` | DSF, DSDIFF and DST-compressed DSDIFF to PCM, DoP or native DSD; ID3 and DIIN tags, markers |
| **Audio CD** | a disc drive | digital extraction and secure rips (re-reads or, on Linux, C2 error pointers; read offset; AccurateRip lookup and verification), TOC, CD-Text, ISRCs, catalog number, raw sub-channel; Linux and Windows |

### 🟠 Lossy

| Format | Extensions | Highlights |
| --- | --- | --- |
| **MP3** | `.mp3` `.mp2` `.mp1` | MPEG-1/2/2.5 Layers I, II and III, gapless LAME trimming, Xing/VBRI, ID3v1/v2, APEv2 and Lyrics3 tags, ID3v2 chapters, LAME ReplayGain |
| **AAC** | `.m4a` `.mp4` `.aac` `.latm` `.ts` | LC, Main, LTP, HE-AAC v1/v2 in MP4 (also encrypted), ADTS and LOAS/LATM files and live streams, MPEG-TS, iTunes tags and cover art |
| **Opus** | `.opus` `.ogg` `.mp4` | SILK, CELT and hybrid, surround and ambisonics, in Ogg and MP4 (also encrypted), bare RTP/WebRTC packets with in-band FEC, R128 gains |
| **Vorbis** | `.ogg` `.oga` | floors 0 and 1, chained streams (converted or followed), comments |
| **WMA** | `.wma` `.asf` | WMA 1 and WMA 2–9 Standard in ASF; tags, pictures, markers |

### 🗣️ Speech and telephony

| Format | Where | Highlights |
| --- | --- | --- |
| **GSM 06.10** | `.gsm`, WAV, AIFF-C, QuickTime | full-rate GSM, exact seeks from saved decoder states |
| **G.711** | WAV, AIFF, CAF, Sun audio | A-law and μ-law |
| **G.721 / G.723 (G.726)** | WAV, Sun audio | 16/24/32/40 kbit/s, verified against every ITU-T test sequence |
| **MACE 3:1 / 6:1** | AIFF-C, CAF, QuickTime, Mac `snd ` resources | including resources in AppleDouble, AppleSingle, MacBinary or a bare resource fork |
| **QCELP** | `.qcp`, MP4 / 3G2 | Qualcomm PureVoice 13K, every rate, erasures |
| **TrueSpeech** | WAV | DSP Group TrueSpeech 8.5 |

### 🟣 Synthesis and emulation

| Format | Extensions | Highlights |
| --- | --- | --- |
| **MIDI** | `.mid` `.midi` `.rmi` | built-in General MIDI synthesizer or your SoundFont 2/3 bank, GS and XG messages, text and RMID INFO tags |
| **SPC** | `.spc` `.rsn` | SNES SPC700 + S-DSP emulation, ID666 tags, voice muting, `.rsn` sets |

### 🔵 Containers and archives

| Format | Extensions | Highlights |
| --- | --- | --- |
| **Matroska / WebM** | `.mka` `.mkv` `.webm` | nine codec families, track selection, chapters and ordered editions, tags and cover art, **tag writing**, WebM encryption |
| **CAF** | `.caf` | PCM, μ-law, A-law, IMA4, MACE, AAC, MPEG audio, ALAC, FLAC, Opus; gapless trimming, markers, regions, channel layouts |
| **MP4 / QuickTime** | `.mp4` `.m4a` `.mov` `.3g2` | AAC, ALAC, Opus, GSM, MACE and QCELP tracks, fragmented files, edit lists, Common Encryption |
| **Ogg** | `.ogg` `.oga` `.opus` | page and packet readers, bisection seeking |
| **RAR** | `.rar` | RAR 1.3 to 4.x and RAR 5: solid, multi-volume and encrypted archives, streaming extraction |

The [codec guide](https://github.com/tiglate/libaibell/blob/main/docs/wiki/Home.md) has a page per format with examples and the exact
limits of each.

---

## 🧪 Examples

### ⏩ Seek, then fold surround down to stereo

```csharp
using Aibell.Audio;

using IAudioDecoder decoder = AudioDecoders.Open("movie.mka");
TimeSpan length = TimeSpan.FromSeconds((double)decoder.TotalFrames / decoder.SampleRate);

decoder.Seek(decoder.SampleRate * 90L);                    // jump to 1:30, sample-exact

ChannelMixer mixer = new(decoder.Channels, decoder.ChannelMask);
float[] source = new float[1024 * decoder.Channels], stereo = new float[1024 * 2];
int frames = decoder.Read(source, 1024);
mixer.ToStereo(source, stereo, frames);                    // 5.1 / 7.1 / mono → stereo
```

### 🏷️ Read tags and cover art from any format

```csharp
using Aibell.Audio;

using IAudioDecoder decoder = AudioDecoders.Open("song.m4a");
if (decoder is IAudioTagSource { Tags: { IsEmpty: false } tags })
{
    Console.WriteLine($"{tags.Artist} – {tags.Title} ({tags.Album}, {tags.Year}), track {tags.TrackNumber}/{tags.TrackTotal}");
    if (tags.FrontCover is { } cover) File.WriteAllBytes(cover.MediaType == "image/png" ? "cover.png" : "cover.jpg", cover.Data);
    if (tags.ReplayGain.TrackGain is double gain) Console.WriteLine($"ReplayGain {gain:+0.00;-0.00} dB");
}
```

### 💾 Convert anything to a 16-bit WAV file

```csharp
using System.Buffers.Binary;
using Aibell.Audio;

using IAudioDecoder decoder = AudioDecoders.Open("song.opus");
using FileStream wav = File.Create("song.wav");
using BinaryWriter writer = new(wav);

int channels = decoder.Channels, rate = decoder.SampleRate;
writer.Write("RIFF"u8); writer.Write(0); writer.Write("WAVEfmt "u8);
writer.Write(16); writer.Write((short)1); writer.Write((short)channels);
writer.Write(rate); writer.Write(rate * channels * 2); writer.Write((short)(channels * 2)); writer.Write((short)16);
writer.Write("data"u8); writer.Write(0);

float[] buffer = new float[4096 * channels];
byte[] pcm = new byte[buffer.Length * 2];
int frames;
while ((frames = decoder.Read(buffer, 4096)) > 0)
{
    int samples = frames * channels;
    for (int i = 0; i < samples; i++)
        BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 2), (short)Math.Round(Math.Clamp(buffer[i], -1f, 1f) * 32767));
    writer.Write(pcm, 0, samples * 2);
}

writer.Seek(4, SeekOrigin.Begin); writer.Write((int)wav.Length - 8);
writer.Seek(40, SeekOrigin.Begin); writer.Write((int)wav.Length - 44);
```

### 🔐 Play encrypted MP4 or WebM with your own key

```csharp
using Aibell.Audio;

AudioDecryptionKeys keys = new AudioDecryptionKeys()
    .Add("eb676abbcb345e96bbcf616630f1a3da", "100b6c20940f779a4589152b57d2dacb");   // key ID → AES-128 key, in hex

using IAudioDecoder decoder = AudioDecoders.Open("protected.m4a", keys);
```

A missing key throws `AudioKeyException`, so you can tell it apart from an unsupported file.

### 🎹 Render MIDI with a SoundFont

```csharp
using Aibell.Audio.Midi;

SoundFont bank = SoundFont.Load("GeneralUser.sf2");
using MidiDecoder midi = MidiDecoder.Open(File.OpenRead("song.mid"), sampleRate: 48000, soundFont: bank);
```

Leave out `soundFont` to use the built-in General MIDI synthesizer.

### 🔁 Resample to the rate your device wants

```csharp
using Aibell.Audio;

using IAudioDecoder resampled = new AudioResampler(AudioDecoders.Open("track.spc"), 48000);   // SPC plays at 32 kHz
```

### 🗜️ Extract files from a RAR archive

```csharp
using Aibell.Archive.Rar;

using FileStream rar = File.OpenRead("soundtrack.rar");
RarArchive archive = RarArchive.Open(rar);
foreach (RarEntry entry in archive.Entries)
{
    if (entry.IsDirectory) continue;
    using FileStream output = File.Create(Path.GetFileName(entry.Name));
    archive.ExtractTo(entry, output);                      // streams to disk, also for encrypted entries with a password
}
```

### 🔎 Identify a file without opening a decoder

```csharp
using Aibell.Audio;

byte[] head = new byte[64];
using (FileStream file = File.OpenRead("mystery.bin")) file.ReadExactly(head, 0, (int)Math.Min(head.Length, file.Length));
AudioContainer kind = AudioSniffer.Detect(head);           // Flac, Mp4, Ogg, Matroska, Wav, Au, Midi, ...
```

### 🔊 Play it

libaibell decodes; your OS plays. On Linux, pipe the floats to `aplay`:

```csharp
using System.Diagnostics;
using System.Runtime.InteropServices;
using Aibell.Audio;

using IAudioDecoder decoder = AudioDecoders.Open("song.flac");
using Process aplay = Process.Start(new ProcessStartInfo("aplay",
    $"-q -t raw -f FLOAT_LE -c {decoder.Channels} -r {decoder.SampleRate} -") { RedirectStandardInput = true })!;
using Stream speakers = aplay.StandardInput.BaseStream;

float[] buffer = new float[4096 * decoder.Channels];
int frames;
while ((frames = decoder.Read(buffer, 4096)) > 0)
    speakers.Write(MemoryMarshal.AsBytes(buffer.AsSpan(0, frames * decoder.Channels)));
```

On Windows, wrap the decoder in an [NAudio](https://www.nuget.org/packages/NAudio) `ISampleProvider`, or call `winmm.dll` directly.
The [Playing audio](https://github.com/tiglate/libaibell/blob/main/docs/articles/playback.md) guide has complete players with pause and
seek for ALSA, `aplay`/`pw-play`/`paplay`, waveOut and NAudio.

---

## 📚 What's in the package

Each format is its own assembly, so you can see exactly what a feature depends on. The package includes them all.

| Assembly | Contents |
| --- | --- |
| `Aibell.Audio.Core` | `IAudioDecoder`, `AudioSniffer`, `AudioTags`, `ChannelMixer`, `AudioResampler`, decryption, GSM 6.10, MACE, G.711, G.726 |
| `Aibell.Audio.Decoders` | `AudioDecoders.Open`: detection and dispatch to every decoder |
| `Aibell.Audio.Wav` · `.Aiff` · `.Au` · `.Caf` | PCM and ADPCM containers |
| `Aibell.Audio.Flac` · `.Alac` · `.Tta` · `.Dsd` · `.Cdda` | lossless, DSD and Audio CD |
| `Aibell.Audio.Mp3` · `.Aac` · `.Opus` · `.Vorbis` · `.Wma` · `.Qcelp` | lossy and speech codecs |
| `Aibell.Audio.Ogg` · `.Matroska` | Ogg and Matroska/WebM |
| `Aibell.Audio.Midi` · `.Spc` | MIDI synthesis and SNES emulation |
| `Aibell.Archive.Rar` | RAR archives |

Every public type and member has XML documentation, so IntelliSense explains each one.

---

## 🚧 Good to know

- **.NET 10 only.** The libraries use current C# and runtime features.
- **Not included:** AC-3/E-AC-3, DTS, WMA Professional, WMA Lossless and WMA Voice, and DRM-protected files. These throw
  `NotSupportedException`; the [TODO list](https://github.com/tiglate/libaibell/blob/main/TODO.md) tracks every known gap.
- **Audio CD** reads the drive through operating-system calls, on Linux and Windows only. Everything else is platform-neutral.
- **Decoding only**, apart from Matroska tag writing. libaibell doesn't encode.
- ReplayGain values are exposed but never applied, so the choice stays yours.

---

## ⚖️ License

MIT, except three libraries that keep the license of the code they derive from:

| Assembly | License |
| --- | --- |
| `Aibell.Audio.Alac` | Apache-2.0 (from Apple's ALAC sources) |
| `Aibell.Audio.Opus` | BSD-3-Clause (follows the Opus reference decoder) |
| `Aibell.Archive.Rar` | BSD-2-Clause parts (from libarchive's RAR readers) and public-domain PPMd code |

The full notices ship in the package's `licenses/` folder.

---

🐛 [Report an issue](https://github.com/tiglate/libaibell/issues) · ⭐ [Star on GitHub](https://github.com/tiglate/libaibell) ·
📝 [Release notes](https://github.com/tiglate/libaibell/releases)
