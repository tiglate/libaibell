# TODO — missing capabilities

What the formats libaibell **already supports** do not cover yet. Each item was checked against the source; new formats are out of scope
here, and so are limits set by a format itself (GSM 06.10 is mono, DSF holds raw DSD only, DST is defined for the 44.1 kHz family
only, WebM has no attachments) or by design (DRM is not handled). Items are grouped by library and tagged by kind:

| Tag | Meaning |
| --- | --- |
| 🎵 **decode** | a stream variant or feature that cannot be played today |
| 🏷️ **metadata** | information in the file that is not exposed |
| 🧰 **API** | something you can only do through internals or a workaround |
| 🖥️ **platform** | an operating system that is not covered |

[Ranking by effort and usefulness](#ranking-by-effort-and-usefulness), at the end, orders the items by how much work they take.

## WAV / RF64 — `Aibell.Audio.Wav`

- [ ] 🎵 Other compressed format tags (for example G.721/G.723 ADPCM, Yamaha ADPCM, TrueSpeech) are refused: no available source gives
      their WAVE packing or, for Yamaha, the algorithm.
- [ ] 🏷️ `LIST/adtl` `note` and `ltxt` entries, the `inst` chunk and the `smpl` sampler-specific data are not exposed.

## AIFF / AIFF-C — `Aibell.Audio.Aiff`

- [ ] 🎵 Other AIFF-C compression types (for example `QDMC`, `Qclp`) are refused. The QCELP codec itself is decoded
      (`Aibell.Audio.Qcelp`), but no public source says how AIFF-C or QuickTime packs `Qclp`.
- [ ] 🏷️ The `APPL`, `MIDI` and `AESD` chunks are not exposed.

## MACE — `Aibell.Audio.Core`

- [ ] 🎵 Classic Mac OS `snd ` resources (MACE or plain sound in a resource fork) are not read. AIFF-C, CAF and QuickTime are.

## Audio CD — `Aibell.Audio.Cdda`

- [ ] 🖥️ macOS is not supported (`CdAudioReader.Open` throws `PlatformNotSupportedException`).
- [ ] 🧰 The Windows reader has not run against a real drive: only its parsing, struct layouts and constants are tested. The Linux reader
      has (a USB slim DVD writer and a pressed CD): the table of contents, ISRCs, the AccurateRip key and lookup, and a secure rip that
      AccurateRip verified. The media catalog number and CD-Text were only seen absent, since that disc has neither.
- [ ] 🏷️ Raw sub-channel data (the P–W channels, such as CD+G graphics) is not read.
- [ ] 🏷️ CD-Text blocks in MS-JIS (double-byte) are skipped, and the CD-Text CRC is not checked: no source this library is written from
      gives its algorithm.
- [ ] 🧰 Secure rip (`CdSecureRip`) does not use C2 error pointers, so every sector is read at least twice: on the drive tested, a
      3:45 track took about 11 minutes.
- [ ] 🧰 AccurateRip results are not submitted: the library fetches (`AccurateRipLookup`) and verifies against the database, but never
      sends rips back to it.
- [ ] 🧰 The AccurateRip key of an Enhanced CD (audio, then a data session) ends at the last audio track; whether the database uses that
      end or the disc's lead-out for these discs is not confirmed. Which tracks count as the first and last for the checksums on a disc
      that starts with a data track is not confirmed either: the first and last audio tracks are used.
- [ ] 🏷️ AccurateRip result tags are neither read nor written. Files from a common ripper show two text tags, `AccurateRipDiscID` (the
      disc key followed by `-` and the track number, such as `005-00041205-0012f356-3f049205-5`) and `AccurateRipResult` (a status
      followed by the file's v2 checksum in uppercase hex in square brackets). They are stored as Vorbis comments, as ID3v2.3 `TXXX` frames
      (UTF-16 with BOM, the key as description) and as MP4 `----` items (mean `com.apple.iTunes`, the key as name, UTF-8 data). Only the
      "not in database" status has been seen: the wording of a verified or mismatched result, and the APE form, are not known, so writing
      them would be a guess. Verification never needs them: it reads the audio.

## MP3 — `Aibell.Audio.Mp3`

- [ ] 🎵 The delay field of a VBRI (Fraunhofer) header is not applied, so VBRI files are not trimmed gaplessly. The field is a big-endian
      16-bit number, but no available source says what it counts or where it counts from, and FFmpeg, mpg123, Rockbox and MediaInfo skip
      it too. A VBRI header has no padding field or original length either. (Its seek table is not needed: the frame index seeks exactly.)
- [ ] 🎵 Fraunhofer's Original File Length (OFL) data, carried in the ancillary data of the frame after a VBRI frame, is not read. It is
      the likelier route to gapless Fraunhofer files: it records the encoder delay and the original length. Its description (AES
      Convention Paper 5830, "Original File Length (OFL) for mp3, mp3PRO and Other Audio Codecs") is not available to this project.
- [ ] 🏷️ ID3v2 chapters (`CHAP`/`CTOC`), Lyrics3 tags and a second ID3v2 tag appended at the end of the file are not read.

## AAC — `Aibell.Audio.Aac`

- [ ] 🎵 `AdtsAacDecoder` refuses ADTS frames holding several raw data blocks (the frame-by-frame `AacDecoder.DecodeBlock` route plays them).
- [ ] 🎵 LOAS/LATM is read from seekable files only (`LoasAacDecoder`), for one program of one layer with in-band configuration: no frame
      reader for live LOAS streams, `AacStreamInspector` does not look inside LATM streams of MPEG-TS, and EPAudioSyncStream,
      AudioPointerStream, CELP/HVXC payloads and configurations that change part-way are refused. The StreamMuxConfig CRC is not checked.
- [ ] 🎵 AAC SSR, scalable and error-resilient (ER) object types, and the 960-sample frame length, are refused.

## Opus — `Aibell.Audio.Opus`

- [ ] 🎵 Channel mapping families 2 and 3 (ambisonics) are refused.
- [ ] 🎵 In-band forward error correction (recovering a lost packet from the LBRR data of the next one) is not decoded: a lost packet is
      concealed.
- [ ] 🏷️ The `OpusTags` comments of Opus in Matroska are not read. Ogg Opus exposes them as `OggOpusDecoder.Comments`; Opus in MP4 gives
      its `ilst` tags.

## Vorbis — `Aibell.Audio.Vorbis`

- [ ] 🧰 A chained link with another sample rate or channel count is converted to the first link's format (resampled, and folded through
      stereo when the channel count differs); it cannot be played in its own format through `IAudioDecoder`.
- [ ] 🧰 Seeking past the first link of a chained stream decodes forward from the end of the first link: only its pages are searched
      (Opus and Ogg FLAC do the same).

## WMA — `Aibell.Audio.Wma`

- [ ] 🎵 WMA Pro, WMA Lossless and WMA Voice are refused.
- [ ] 🏷️ The Metadata Object's per-stream attributes and the ASF Marker Object are not read.

## MIDI — `Aibell.Audio.Midi`

- [ ] 🎵 GS master volume, key shift, pan and tune are ignored (no published GS parameter table was available to write them from), as are
      GS and XG parameters other than the resets, the drum part assignment and the XG master volume, transpose and tune.
- [ ] 🎵 The built-in synthesizer stores bank select but has one bank; drum kits and variation tones other than the GM set are not
      available without a SoundFont.
- [ ] 🎵 The soft pedal (CC 67) and NRPNs are ignored: no available source gives the soft pedal's effect or the GS/XG NRPN tables.
- [ ] 🎵 Portamento glides in a straight line over times read from measurements of GS and XG modules (quoted in a FluidSynth comment),
      not over a curve from a Roland or Yamaha document.
- [ ] 🎵 SoundFont ROM samples, and SoundFont 3 samples that are not mono Ogg Vorbis, are skipped; SoundFont versions other than 2.x and 3
      are refused; DLS banks are not read.

## SPC — `Aibell.Audio.Spc`

- [ ] 🧰 The xid6 mixing-level field is not applied: the format description gives it no range or meaning (the muted-voice field is).

## Matroska / WebM — `Aibell.Audio.Matroska`

- [ ] 🎵 zlib, bzlib and LZO1X content compression is refused (header stripping is undone for every codec).
- [ ] 🎵 Encrypted tracks play with the caller's keys when they use WebM encryption (`ContentEncAlgo` 5, AES-CTR); other ciphers,
      encrypted CodecPrivate, and encryption combined with header stripping are refused. No second tool has decrypted the fixtures (FFmpeg
      cannot decrypt WebM): the frame format was checked against the specification and Chromium's WebM parser by reading only.
- [ ] 🏷️ `MatroskaTags.Read` (its track-level tags, `SampleRate` and `Duration`) describes the first supported audio track; it takes no
      track number. The `Tags` of a decoder from `MatroskaDecoder.Open(stream, trackNumber)` do follow the track it plays.
- [ ] 🏷️ Live files whose top-level elements other than Clusters have an unknown size cannot be tagged, and data after the Segment is moved
      (to make room for appended tags) only up to 64 MiB.
- [ ] 🧰 Ordered editions (chapters played as a timeline of their own) are listed by `MatroskaChapters.Read` but not played in that order.

## RAR — `Aibell.Archive.Rar`

- [ ] 🧰 The RAR 1.3, 1.5 and 2.x ciphers take the password one byte per character (Latin-1): a password with characters outside ASCII
      may not match the bytes the archiver used, which depended on its system.
- [ ] 🧰 The only RAR 2.9–4.x archive with encrypted headers among the fixtures is written by `generate-rar3-aes.py` (RAR 7 no longer
      writes the format); archives made by RAR were checked against UnRAR locally, but no volume set with encrypted headers has been read.
- [ ] 🧰 The RAR 2.x test archives are generated (`generate-rar20.py`), checked by UnRAR; the only archive written by RAR itself is a 4-byte
      file.
- [ ] 🧰 A few paths of the RAR 1.3-1.5 decoder have met no test data: the long-distance table chosen at the highest distance mean, the
      short-match codes lengthened by the toggle, and the reserved rank 256.
- [ ] 🎵 RAR 3.x custom filter programs (RarVM bytecode other than the standard filters) are refused.
- [ ] 🧰 The RAR 3.x Itanium filter is tested only on synthetic bundles: no archive that uses it has been extracted, since RAR 7
      no longer writes RAR 3.x archives.
- [ ] 🧰 RAR 5 entries of unknown size are refused, and the packed archive is read into memory, up to 1 GiB (`MaxArchiveBytes`).
      `ExtractTo` streams its output, so only `Extract`, which unpacks into memory, is limited to 512 MiB (`MaxEntryBytes`).

## Ranking by effort and usefulness

Every item above, ordered from least to most effort; items of the same effort are ordered by usefulness. Items marked *Blocked* wait
on a source or a specification, and items marked *Test data* only need a file or a device to check code that already exists. The
estimates are rough and were made without prototyping.

- **Effort:** XS = under a day · S = 1–3 days · M = about 1–2 weeks · L = several weeks · XL = a month or more
- **Usefulness:** ★ (niche) to ★★★★★ (most users will notice)
- **Ready:** Y = every resource needed to start (specifications, test files, tools) is at hand or can be obtained; N = something is
  missing that cannot be obtained here, such as an unpublished specification or a device

| # | Feature | Library | Effort | Usefulness | Ready (Y/N) | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| 1 | Run the Windows reader against a real drive | CDDA | XS | ★★★ | N | Needs a Windows machine with an optical drive; the Linux reader has been run |
| 2 | `LIST/adtl` `note` and `ltxt`, the `inst` chunk, `smpl` sampler-specific data | WAV | XS | ★ | Y |  |
| 3 | `APPL`, `MIDI` and `AESD` chunks | AIFF | XS | ★ | Y |  |
| 4 | `OpusTags` comments of Opus in Matroska | Opus | XS | ★ | Y | Ogg Opus and Opus in MP4 already expose their tags |
| 5 | A track number for `MatroskaTags.Read` | Matroska | XS | ★ | Y | Decoders opened on a given track already carry that track's tags |
| 6 | Metadata Object per-stream attributes and the ASF Marker Object | WMA | XS | ★ | Y |  |
| 7 | Confirm the AccurateRip key and checksum range of Enhanced CDs and discs that start with data | CDDA | XS | ★ | N | Needs such discs to compare against the database |
| 8 | Read a RAR 2.9–4.x volume set with encrypted headers | RAR | XS | ★ | Y | Test data: RAR 6, still available from RARLAB, writes the format |
| 9 | RAR 2.x archives written by RAR itself | RAR | XS | ★ | N | Test data: the current fixtures are generated and checked by UnRAR. Needs RAR 2.x itself, which is no longer distributed |
| 10 | RAR 1.3–1.5 decoder paths with no test data | RAR | XS | ★ | Y | Test data: archives that reach the highest distance mean, the toggled short-match codes and rank 256 |
| 11 | An archive that uses the RAR 3.x Itanium filter | RAR | XS | ★ | Y | Test data: RAR 7 no longer writes RAR 3.x archives, but RAR 6 does, given an IA-64 executable to pack |
| 12 | xid6 mixing level | SPC | XS | ★ | N | Blocked: the format description gives the field no range or meaning |
| 13 | CD-Text in MS-JIS and the CD-Text CRC | CDDA | XS–S | ★ | N | The CRC is blocked: no source gives its algorithm. MS-JIS alone: Y |
| 14 | ID3v2 chapters (`CHAP`/`CTOC`), Lyrics3 and an ID3v2 tag appended at the end | MP3 | S | ★★ | Y |  |
| 15 | ADTS frames holding several raw data blocks in `AdtsAacDecoder` | AAC | S | ★★ | Y | `AacDecoder.DecodeBlock` already plays them frame by frame |
| 16 | VBRI encoder delay | MP3 | S | ★★ | N | Blocked: no source says what the delay counts or from where; OFL data (#26) is the likelier route |
| 17 | GS master volume, key shift, pan and tune, and other GS/XG parameters | MIDI | S | ★★ | N | Blocked: no published GS parameter table |
| 18 | Read and write AccurateRip result tags | CDDA | S | ★ | N | Writing is blocked: only the "not in database" wording has been seen. Verification does not need the tags. Reading alone: Y |
| 19 | Seek past the first link of a chained stream without decoding forward | Vorbis | S | ★ | Y | Opus and Ogg FLAC share the limit |
| 20 | Non-ASCII passwords for the RAR 1.3, 1.5 and 2.x ciphers | RAR | S | ★ | Y | The bytes depended on the archiver's system, so the caller would have to name a code page |
| 21 | Classic Mac OS `snd ` resources | MACE | S | ★ | Y | Resource forks off a Mac come as AppleDouble or MacBinary |
| 22 | Soft pedal (CC 67) and NRPNs | MIDI | S | ★ | N | Blocked: no source gives the soft pedal's effect or the GS/XG NRPN tables |
| 23 | Portamento over a documented curve | MIDI | S | ★ | N | Blocked: no Roland or Yamaha document; the straight-line glide uses measured times |
| 24 | Yamaha, G.721 and G.723 ADPCM, TrueSpeech | WAV | S each | ★ | N | Blocked: G.726 covers the codec only; no available source gives the WAVE packing, Yamaha's algorithm or TrueSpeech |
| 25 | C2 error pointers in secure rip | CDDA | M | ★★ | Y | Would avoid reading every sector twice (a 3:45 track takes about 11 minutes) |
| 26 | Fraunhofer Original File Length (OFL) data | MP3 | M | ★★ | N | Blocked: AES Convention Paper 5830 is not available. Gives gapless playback of Fraunhofer files |
| 27 | zlib, bzlib and LZO1X content compression | Matroska | M | ★ | N | zlib must inflate into a reused buffer to keep `Read` allocation-free; bzlib and LZO need decoders of their own. zlib alone: Y (RFC 1950/1951); bzlib and LZO1X have no specification |
| 28 | Content encryption beyond WebM AES-CTR | Matroska | M | ★ | N | Other ciphers, encrypted CodecPrivate, encryption with header stripping. A second tool to check the fixtures would also help. Matroska names the other ciphers but defines no mode for them, and no files use them |
| 29 | LOAS/LATM: live streams, MPEG-TS inspection, other payloads, changing configurations, StreamMuxConfig CRC | AAC | M | ★ | Y | Only matters for broadcast and MPEG-TS |
| 30 | Opus channel mapping families 2 and 3 (ambisonics) | Opus | M | ★ | Y | Family 2 is easy; family 3 adds a demixing matrix |
| 31 | Opus in-band forward error correction | Opus | M | ★ | Y | Only matters when packets are lost; they are concealed today |
| 32 | Play chained links in their own format | Vorbis | M | ★ | Y | Needs a way for `IAudioDecoder` to report a format change; today links are converted to the first one's |
| 33 | Tag live files with unknown-size elements other than Clusters, and move more than 64 MiB after the Segment | Matroska | M | ★ | Y |  |
| 34 | Play ordered editions as their own timeline | Matroska | M | ★ | Y | `MatroskaChapters.Read` already lists them |
| 35 | Submit rips to AccurateRip | CDDA | M | ★ | N | Lookup and verification exist; the submission protocol is not published |
| 36 | Raw P–W sub-channel data (CD+G) | CDDA | M | ★ | Y | Linux and Windows each need their own read call |
| 37 | RAR 5 entries of unknown size, and reading the packed archive without holding it in memory | RAR | M | ★ | Y | Output already streams through `ExtractTo` |
| 38 | macOS support | CDDA | L | ★★ | N | IOKit from C# is a lot of OS plumbing. Needs a Mac with an optical drive |
| 39 | GS/XG banks and drum kits in the built-in synth | MIDI | L | ★★ | Y | Needs new synthesized instrument data |
| 40 | SoundFont ROM samples, SF3 samples beyond mono Vorbis, DLS banks | MIDI | L | ★ | N | DLS is most of the work. DLS and SF3: Y; ROM samples need the ROM of the hardware they belong to |
| 41 | `QDMC` and `Qclp` in AIFF-C | AIFF | S (`Qclp`) – L (`QDMC`) | ★ | N | Blocked: no published specification of `QDMC`, nor of how AIFF-C or QuickTime packs `Qclp` (the QCELP codec itself is decoded in `.qcp` and 3G2) |
| 42 | WMA Pro, Lossless and Voice | WMA | XL | ★★★ | N | Blocked: no approved public specification |
| 43 | AAC 960-sample frames, ER, SSR and scalable profiles | AAC | XL (960 alone: M) | ★★ | Y | The 960 frame length (DAB+) is the useful part |
| 44 | RarVM custom filter programs | RAR | XL | ★ | Y | A bytecode VM for a near-empty set of files |

The only ★★★ items left are WMA Pro, Lossless and Voice, blocked on a specification, and a run of the Windows CD reader on a real drive.

---

Found something missing that is not listed? Open an issue, or tick an item off with a pull request.
