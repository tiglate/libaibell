# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

libaibell is a set of pure-C# (.NET 10) audio decoders and container readers, with no native codecs or P/Invoke into codec libraries. It
was split out of the Aibell music player.

## Commands

`make.sh` (bash), `make.ps1` (PowerShell) and `Makefile` (a thin proxy to `make.sh`) expose the same actions. `make.ps1` must stay in sync
with `make.sh`: every action, environment variable and argument rule has to match.

```bash
./make.sh build                     # dotnet build libaibell.slnx
./make.sh test                      # all NUnit projects
./make.sh test --filter "FullyQualifiedName~Flac"   # one area, across all projects
dotnet test tests/Aibell.Audio.Flac.Tests            # one test project
dotnet test tests/Aibell.Audio.Flac.Tests --filter "FullyQualifiedName~FlacSeekAndRobustnessTests.Decoding_AllocatesNothingOnceRunning"   # one test
./make.sh format                    # dotnet format whitespace; add --verify-no-changes to only check
./make.sh coverage                  # Linux x64 + Debug only; enforced by tools/CoverageGate
./make.sh docs                      # docfx site into docs/_site; add --serve to preview on :8080
./make.sh clean
```

- The SDK is pinned in `global.json` (10.0.4xx). If `dotnet` resolves to an older SDK, put a .NET 10 SDK first on `PATH`.
- `CONFIGURATION=Release` overrides the default Debug configuration.
- `CI=true` turns warnings into errors (`Directory.Build.props`). That includes analyzer warnings (`AnalysisLevel` latest-recommended,
  `EnforceCodeStyleInBuild`) and CS1591: every public member in `src/` needs an XML doc comment. Build with `CI=true` before finishing a
  change. CI runs build and test on Linux and Windows.
- `./make.sh coverage` fails if any module drops below its floor in `tests/coverage-baseline.json`. Raise floors as coverage improves;
  lower one only with a recorded measurement.
- NuGet uses lock files (`packages.lock.json` per project) and central versions (`Directory.Packages.props`). Changing a package means
  updating both.

## Architecture

### One decoder contract

Every format implements `IAudioDecoder` (`src/Aibell.Audio.Core/IAudioDecoder.cs`):
- `SampleRate`, `Channels`, `ChannelMask` (WAVE speaker mask) and `TotalFrames` (−1 when unknown).
- `Read(Span<float>, frames)` returns interleaved float in −1…+1, always in **WAVE channel order**, and 0 at the end.
- `Seek(frame)` is expected to be sample-exact and returns false when it can't seek there.
- `FollowFormatChanges()` / `FormatVersion` are default members (false / 0). A decoder whose format can change part way (chained Vorbis, LOAS with a changing AAC configuration)
  converts to its first format unless the caller opts in before the first `Read`; then `Read` returns 0 once at each change, with the
  properties and `FormatVersion` already updated. Wrappers that are pure pass-throughs forward both; ones that assume a fixed format don't.

Conventions the decoders share:
- **Entry point:** a static `XxxDecoder.Open(Stream)` plus a `Sniff(ReadOnlySpan<byte> head)`.
- **Stream ownership:** on success the decoder owns the stream and disposes it; if `Open` throws, the caller still owns it. MIDI and SPC
  read the whole file and keep no stream; `MacSoundResources` (Classic Mac OS `snd ` resources) does too, and never takes the stream.
- **Format detection:** `AudioSniffer.Detect` / `Id3v2Length` in Core identify a file. `AudioDecoders.Open` in the separate
  `Aibell.Audio.Decoders` assembly maps it to a decoder; the format libraries never reference it, so callers who want fewer decoders do the
  mapping themselves. MacBinary has no signature `Detect` can trust, so the dispatcher tries it only in its fallback;
  AppleSingle and AppleDouble are `AudioContainer.MacResource`.
- **Damaged data:** bad frames play as silence of the same length rather than throwing. Every header field is validated as untrusted input
  (size caps such as `MaxFileBytes` and `MaxArchiveBytes` exist for this).
- **Allocations:** once a file is open, `Read` is expected to allocate nothing. Some test projects assert this with
  `GC.GetAllocatedBytesForCurrentThread`.
- **Gapless:** encoder delay and padding are trimmed (LAME/iTunes headers, MP4 edit lists, Opus pre-skip, Matroska `CodecDelay` and
  `DiscardPadding`).

### Shared decoding machinery in `Aibell.Audio.Core`

- `PacketTrackDecoder` + `IPacketCodec` / `IResumablePacketCodec` turn a packetized track (MP4, Matroska) into an `IAudioDecoder`, handling
  pre-roll and seeking.
- `BlockCodec` is the per-block codec model used inside WAV and AIFF (ADPCM, GSM, A-law/μ-law).
- `Mp4AudioTrack` / `Mp4Fragments` read MP4 sample tables for the AAC, ALAC, Opus and GSM MP4 decoders.
- **Encryption:** MP4 Common Encryption (ISO/IEC 23001-7, `cenc`, `cens`, `cbc1` and `cbcs`) and WebM encryption (AES-CTR, read through
  `MatroskaEncryptedStream`, a decrypting view of the frames) are decrypted with keys the caller passes in
  (`AudioDecryptionKeys`); the library never obtains keys. `Mp4Protection` reads an `enca` entry's `sinf`, `Mp4TrackEncryption` the
  per-sample IVs and subsamples (`senc`, else PIFF's `uuid` box, else `saiz`/`saio`, in the sample table and in each fragment) and the
  key of each sample (encryption sample groups, `seig`, for key rotation), and `Mp4SampleDecryptor` (an
  `IPacketDecryptor`) decrypts packets in place without allocating. A missing key throws `AudioKeyException`, which is deliberately not a
  `NotSupportedException`, so the MP4 candidates in `AudioDecoders` do not swallow it.
- `Mdct` and `ComplexFft` serve the transform codecs; `ChannelMixer` folds any layout down to stereo; `AudioResampler` wraps any decoder to
  play it at another rate (SPC's 32 kHz, for instance).
- **Tags:** `AudioTags` is the one tag model, exposed through `IAudioTagSource.Tags` (never null; `AudioTags.Empty` when there are
  none). Core holds the parsers that feed it: `VorbisComments`, `Id3Tags` (ID3v1/v2), `ApeTags`, `Mp4Metadata` (`ilst`), plus `AudioPicture`
  and `ReplayGain`. Tags are untrusted input: a damaged tag gives partial tags, never an exception from `Open`. When a file has several tag
  formats, `AudioTags.MergeWith` fills gaps in priority order. Tags at the end of a file are read only when the stream's length is known,
  so forward-only streams keep working. ReplayGain values are exposed, never applied.

### Project dependencies

Each format is its own assembly with a matching `tests/<Project>.Tests`. Some projects reuse others:
- `Matroska` references most decoders. It hands `A_MS/ACM` tracks to `WavDecoder` through a synthesized RIFF header.
- `Caf` references `Aac`, `Alac`, `Flac`, `Mp3` and `Opus`. Core's internal `CafFile` (chunks) and `CafChannelLayout` (`chan` to WAVE order) serve it and
  `Alac`; Core also holds the `ima4` codec and G.711 tables that `Aiff` and `Caf` share, and the G.726 decoder (`G726`, `G72xCodec`)
  that `Wav` and `Au` share.
- `Flac` uses `Ogg` (for Ogg FLAC).
- `Midi` uses `Vorbis` (SoundFont 3 samples).
- `Spc` uses `Archive.Rar` (`.rsn` sets).
- `Decoders` (the `AudioDecoders` dispatcher) references every decoder library except `Cdda`.

`InternalsVisibleTo` exposes internals to each library's own test project.

### Generated code and sources

- `*.g.cs` files (for example `Mp3Tables.g.cs`, `CeltTables.g.cs`, `SilkTables.g.cs`, `WmaTables.g.cs`) are produced by the Python scripts
  in `scripts/` from the text of the specifications. Regenerate them; never hand-edit.
- Decoders are written from specifications and reference documents (RFCs, ISO standards, published bitstream specs). Doc comments cite
  them. Features with no approved source, such as WMA Pro, are refused with `NotSupportedException`.

## Tests

- **Framework:** NUnit 5. `NUnit.Framework` is a global using in every test project.
- **Fixtures:** test media lives in `tests/fixtures/<set>/`. Each test `.csproj` copies the sets it needs into the output folder through
  `<None Include="../fixtures/<set>/*" Link="fixtures/<set>/..." CopyToOutputDirectory=...>`. A new fixture set needs that line, and tests
  locate files under `TestContext.CurrentContext.TestDirectory/fixtures`.
- **Regenerating fixtures:** `tests/fixtures/README.md` documents how every set was made; the `generate-*.sh` scripts beside it rebuild
  them. Fixtures must be synthetic and redistributable.
- **Shared helpers:** projects share helpers by linking source files, for example
  `<Compile Include="../Aibell.Audio.Wav.Tests/WavBuilder.cs" Link=... />`, not through a shared project.
- **Optional tests:** some compare against FFmpeg run as an external process and are skipped when it is missing. Others call
  `Assert.Ignore` unless an environment variable points at external material: `AIBELL_OPUS_VECTORS`, `AIBELL_G726_VECTORS`, `AIBELL_SPC_SAMPLES`, `AIBELL_DSD_DIR`,
  `AIBELL_DST_DUMP`, `AIBELL_WMA_COMPARE_DIR` and others under the `AIBELL_` prefix.

## Documentation

- **docfx:** a local tool (`.config/dotnet-tools.json`). `docs/docfx.json` builds the API reference from the XML comments, plus
  `docs/articles` (guide), `docs/wiki` (one page per codec), `docs/namespaces` (namespace summaries) and the theme in
  `docs/template/public/main.css`. Generated `docs/api/*.yml` and `docs/_site` are git-ignored.
- **Doc comments:** present-tense `<summary>`; `<param>`, `<returns>` and `<exception>` for what the member really throws;
  `<inheritdoc />` on interface implementations; an `<example>` on main entry points.
- **Wiki:** `docs/wiki` is also the GitHub wiki. `scripts/publish-wiki.sh` copies it, rewrites `Page.md` links to `Page`, builds
  `_Sidebar.md` from `docs/wiki/toc.yml`, and asks before pushing. Wiki pages use plain relative links (no `xref:`) so they work on GitHub.
- **README and TODO:** `TODO.md` lists the missing capabilities of the supported formats. Update it when a gap is closed or found, and keep
  the README's format table in step with the code.

## Licensing

The repository is MIT, except:
- `Aibell.Audio.Alac` is Apache-2.0 (`LICENSE.Alac`, `NOTICE`).
- `Aibell.Audio.Opus` carries `COPYING.Opus`.
- `Aibell.Archive.Rar` carries `COPYING.Rar`.

Keep those notices when touching these projects.
