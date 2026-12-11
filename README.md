# libaibell

Audio decoders and container readers written entirely in C# (.NET 10), with no native codecs or system decoders.
They were split out of the Aibell music player so they can be used on their own.

## Projects

| Project | What it decodes / reads |
| --- | --- |
| `Aibell.Audio.Core` | Shared decoder interfaces, format sniffing, MP4 track reading, MDCT/FFT, IMA ADPCM and GSM 6.10 |
| `Aibell.Audio.Aac` | AAC (LC, Main, LTP, HE-AAC/SBR) in ADTS, MP4/M4A and with program config elements |
| `Aibell.Audio.Aiff` | AIFF and AIFF-C (including `ima4` and GSM) |
| `Aibell.Audio.Alac` | Apple Lossless (Apache-2.0, see below) |
| `Aibell.Audio.Cdda` | Audio CD tracks (Linux and Windows drive readers) |
| `Aibell.Audio.Dsd` | DSD (`.dsf`, `.dff`, DST-compressed `.dff`) to PCM |
| `Aibell.Audio.Flac` | FLAC, native and in Ogg |
| `Aibell.Audio.Matroska` | Matroska/WebM audio with the codecs above |
| `Aibell.Audio.Midi` | MIDI synthesis with SF2/SF3 sound fonts |
| `Aibell.Audio.Mp3` | MPEG-1/2/2.5 Layer I, II and III |
| `Aibell.Audio.Ogg` | Ogg container |
| `Aibell.Audio.Opus` | Opus (SILK, CELT, hybrid, multichannel) |
| `Aibell.Audio.Spc` | SNES SPC (also `.rsn` RAR sets) |
| `Aibell.Audio.Tta` | TTA (True Audio), including password-protected files |
| `Aibell.Audio.Vorbis` | Ogg Vorbis |
| `Aibell.Audio.Wav` | WAV/RF64 (PCM, float, A-law, mu-law, ADPCM, GSM) |
| `Aibell.Audio.Wma` | Windows Media Audio 1 to 9 Standard in ASF |
| `Aibell.Archive.Rar` | RAR 3.x/4.x and RAR 5 decompression (used by `Aibell.Audio.Spc`) |

Each project has a matching NUnit project under `tests/`. Test media lives in `tests/fixtures/`; its
[README](tests/fixtures/README.md) explains how each set was made, and the `generate-*.sh` scripts next to it regenerate them.
The Python scripts in `scripts/` regenerate the decoders' constant tables.

## Build and test

```bash
./make.sh build       # or: make build, ./make.ps1 build
./make.sh test        # make test ARGS="--filter FullyQualifiedName~Flac"
./make.sh format      # add --verify-no-changes to only check
./make.sh clean
```

`CONFIGURATION=Release` overrides the default Debug configuration, and `CI=true` treats warnings as errors. Some tests compare against FFmpeg run as an external process and are skipped
when it is not installed.

## Licenses

The library is MIT licensed (see [LICENSE](LICENSE)), except:

- `Aibell.Audio.Alac` is derived from Apple's ALAC sources and is Apache-2.0 (`src/Aibell.Audio.Alac/LICENSE.Alac`, `NOTICE`).
- `Aibell.Audio.Opus` follows the Opus reference decoder; its notice is in `src/Aibell.Audio.Opus/COPYING.Opus`.
- `Aibell.Archive.Rar` is written from libarchive's BSD-licensed RAR readers and public-domain PPMd code; see
  `src/Aibell.Archive.Rar/COPYING.Rar`.
