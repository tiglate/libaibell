# TODO — missing capabilities

What the formats libaibell **already supports** do not cover yet. Each item was checked against the source; new formats are out of scope
here. Items are grouped by library and tagged by kind:

| Tag | Meaning |
| --- | --- |
| 🎵 **decode** | a stream variant or feature that cannot be played today |
| 🏷️ **metadata** | information in the file that is not exposed |
| 🧰 **API** | something you can only do through internals or a workaround |
| 🖥️ **platform** | an operating system that is not covered |

[Ranking by effort and usefulness](#ranking-by-effort-and-usefulness), at the end, orders the items by how much work they take.

## Cross-cutting

- [ ] 🎵 Encrypted MP4 audio (ISO/IEC 23001-7 Common Encryption) is decrypted for the `cenc` and `cbcs` schemes with keys the caller
      supplies (AAC, ALAC, Opus and GSM). Still refused: the `cens` and `cbc1` schemes, encryption sample groups (`seig`, used for key
      rotation), auxiliary information split per chunk or per track run (`saio` with several entries), and auxiliary information that is
      only in PIFF's `uuid` sample encryption box. Seek points of an encrypted GSM track are not scanned ahead (a seek decodes the pre-roll).

- [ ] 🏷️ The decoders `MatroskaDecoder.Open` returns report empty `Tags` (use `MatroskaTags.ToAudioTags`). The MIDI and GSM decoders do
      not implement `IAudioTagSource`.
- [ ] 🏷️ The ReplayGain fields of the LAME/Info header and iTunes Sound Check (`iTunNORM`) are not read. The ReplayGain and R128 tags are
      read; nothing is applied to the samples.

## WAV / RF64 — `Aibell.Audio.Wav`

- [ ] 🎵 GSM 6.10 is played only as mono with 65-byte (two-frame) blocks; stereo or other block sizes are refused (no available source
      defines them).
- [ ] 🎵 Other compressed format tags (for example G.721/G.723 ADPCM, Yamaha ADPCM, TrueSpeech) are refused: no available source gives
      their WAVE packing or, for Yamaha, the algorithm.
- [ ] 🏷️ `LIST/adtl` `note` and `ltxt` entries, the `inst` chunk and the `smpl` sampler-specific data are not exposed.

## AIFF / AIFF-C — `Aibell.Audio.Aiff`

- [ ] 🎵 GSM is played as mono only.
- [ ] 🎵 Other AIFF-C compression types (for example `MAC3`/`MAC6`, `QDMC`, `Qclp`) are refused.
- [ ] 🏷️ The `APPL`, `MIDI` and `AESD` chunks are not exposed.

## FLAC — `Aibell.Audio.Flac`

- [ ] 🏷️ `CUESHEET` metadata blocks are skipped.
- [ ] 🧰 Ogg FLAC has no MD5 check (`FlacDecoder.VerifyAudioMd5` covers native FLAC only).

## ALAC — `Aibell.Audio.Alac`

- [ ] 🎵 Core Audio Format (`.caf`) files are read for ALAC only; CAF files holding other codecs (PCM, AAC, IMA ADPCM…) are refused, and
      their edit list (`data` chunk edit count) and channel layout (`chan`) are not used.

## DSD — `Aibell.Audio.Dsd`

- [ ] 🎵 DSF files carry raw DSD only (by specification); DST in DSDIFF is decoded only at DSD64, DSD128 and DSD256 (44.1 kHz family).
- [ ] 🏷️ The DSDIFF `DIIN` markers (`MARK`) and edited master ID (`EMID`) are not exposed.

## Audio CD — `Aibell.Audio.Cdda`

- [ ] 🖥️ macOS is not supported (`CdAudioReader.Open` throws `PlatformNotSupportedException`).
- [ ] 🧰 The Windows reader has not run against a real drive: only its parsing, struct layouts and constants are tested. The Linux reader
      has (a USB slim DVD writer and a pressed CD): the table of contents, ISRCs, the AccurateRip key and lookup, and a secure rip that
      AccurateRip verified. The media catalog number and CD-Text were only seen absent, since that disc has neither.
- [ ] 🏷️ Raw sub-channel data (the P–W channels, such as CD+G graphics) is not read. CD-Text blocks in MS-JIS (double-byte) are skipped,
      and the CD-Text CRC is not checked: no source this library is written from gives its algorithm.
- [ ] 🧰 Secure rip (`CdSecureRip`) does not use C2 error pointers, so every sector is read at least twice: on the drive tested, a
      3:45 track took about 11 minutes.
- [ ] 🌐 AccurateRip results are not submitted: the library fetches (`AccurateRipLookup`) and verifies against the database, but never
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
- [ ] 🎵 DRM-protected files are refused (by design: no key handling).
- [ ] 🏷️ The Metadata Object's per-stream attributes and the ASF Marker Object are not read.

## GSM 06.10 — `Aibell.Audio.Core`

- [ ] 🎵 GSM in WAV and AIFF-C is mono only (see above).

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

- [ ] 🎵 zlib, bzlib and LZO1X content compression is refused (header stripping is undone for every codec). Encrypted tracks play with
      the caller's keys when they use WebM encryption (`ContentEncAlgo` 5, AES-CTR); other ciphers, encrypted CodecPrivate, and encryption
      combined with header stripping are refused. The specification forbids lacing; laced frames are decrypted one by one all the same.
      No second tool has decrypted the fixtures (FFmpeg cannot decrypt WebM): the frame format was checked against the specification and
      Chromium's WebM parser by reading only.
- [ ] 🏷️ `MatroskaTags` (its track-level tags, `SampleRate` and `Duration`) describes the first supported audio track, even when another
      track is played with `MatroskaDecoder.Open(stream, trackNumber)`.
- [ ] 🏷️ Live files whose top-level elements other than Clusters have an unknown size cannot be tagged, and data after the Segment is moved
      (to make room for appended tags) only up to 64 MiB.
- [ ] 🏷️ WebM pictures cannot be written (WebM has no attachments).
- [ ] 🧰 Ordered editions (chapters played as a timeline of their own) are listed by `MatroskaChapters.Read` but not played in that order.

## RAR — `Aibell.Archive.Rar`

- [ ] 🎵 Encrypted entries and headers are refused, except files encrypted with the RAR 1.3/1.4 cipher (`Extract(entry, password)`).
- [ ] 🎵 The RAR 1.5 and 2.x ciphers are refused.
- [ ] 🧰 The RAR 2.x test archives are generated (`generate-rar20.py`), checked by UnRAR; the only archive written by RAR itself is a 4-byte
      file. A table change that keeps the previous code lengths while switching between LZ and audio, or changing the channel count, has
      met no test data.
- [ ] 🎵 RAR 5 symbolic links, junctions, hard links and file copies (the redirection record) are not read: extracting one fails as a damaged
      stored file. File copies have no data of their own, and links are not exposed as such.
- [ ] 🧰 A few paths of the RAR 1.3-1.5 decoder have met no test data: the long-distance table chosen at the highest distance mean, the
      short-match codes lengthened by the toggle, and the reserved rank 256.
- [ ] 🎵 RAR 3.x custom filter programs (RarVM bytecode other than the standard filters) are refused.
- [ ] 🧰 The RAR 3.x Itanium filter is tested only on synthetic bundles: no archive that uses it has been extracted, since RAR 7
      no longer writes RAR 3.x archives.
- [ ] 🧰 Entries of unknown size and entries over 512 MiB (`MaxEntryBytes`) are refused; archives are limited to 1 GiB (`MaxArchiveBytes`)
      and extracted in memory, with no streaming extraction.

## Ranking by effort and usefulness

The items above, ordered from least to most effort; items of the same effort are ordered by usefulness. Rows marked ✅ are done and
keep their number so the ☞ references stay valid; items added later take the next number and sit at their place in the order. The estimates are rough and were
made without prototyping. Duplicate entries are merged: GSM in WAV and AIFF, and the MP4 `ilst` tags shared by ALAC, AAC and Opus.

- **Effort:** XS = under a day · S = 1–3 days · M = about 1–2 weeks · L = several weeks · XL = a month or more
- **Usefulness:** ★ (niche) to ★★★★★ (most users will notice)
- **☞ #n:** cheap only once item #n exists. The common model (`AudioTags`, #21) and the ID3/APE parser (#22) now exist: a new tag
  source only needs its own parser plus a mapper to `AudioTags`.

| # | Feature | Library | Effort | Usefulness | Notes |
| --- | --- | --- | --- | --- | --- |
| 1 | ✅ ~~Optional check of the STREAMINFO MD5~~ | FLAC | XS | ★★ | .NET's incremental MD5 over the decoded samples |
| 2 | ✅ ~~Apply xid6 muted-voice field~~ (mixing level still open: no meaning in the source) | SPC | XS | ★ | |
| 3 | ✅ ~~MP4 edit lists whose media rate is not 1~~ | ALAC | XS | ★ | Almost never seen in audio files |
| 46 | ✅ ~~RAR 5 compression algorithm version 1 (RAR 7.0)~~ | RAR | XS | ★ | 80 distance slots, the fractional dictionary size and the flag that keeps the version 0 algorithm; was decoded with the version 0 tables |
| 4 | ✅ ~~Built-in dispatcher `AudioDecoders.Open(Stream)`~~ | Cross-cutting | S | ★★★★★ | Needs a new umbrella assembly, because Core can't reference the decoders |
| 5 | ✅ ~~`IAudioDecoder` for raw ADTS `.aac` files~~ | AAC | S | ★★★★★ | The frame reader exists; add seeking by scanning plus a length estimate |
| 6 | ✅ ~~Vorbis comment and `PICTURE` reader (FLAC, then Vorbis and Opus)~~ | FLAC / Vorbis / Opus | S | ★★★★★ | One parser covers three formats; each extra format is about XS. Best done after #21 |
| 7 | ✅ ~~MP4 `ilst` tags and cover art~~ | ALAC / AAC / Opus | S–M | ★★★★ | The MP4 box reader already exists |
| 8 | ✅ ~~ReplayGain / R128 values~~ | Cross-cutting | S ☞ #6, #7, #22 | ★★★★ | Opus output gain is already in the header |
| 9 | ✅ ~~Make the raw `OpusDecoder` public~~ (as `OpusPacketDecoder`) | Opus | S | ★★★ | Mainly API hardening, docs and tests |
| 10 | ✅ ~~Track selection~~ | Matroska | S | ★★★ | |
| 11 | ✅ ~~Header-stripped (content compression) tracks~~ (zlib still open) | Matroska | S | ★★★ | zlib would inflate every frame, so `Read` would allocate |
| 12 | ✅ ~~ASF content description and extended description tags~~ | WMA | S | ★★★ | Includes the Metadata Library Object, where large pictures go |
| 13 | ✅ ~~GS and XG SysEx~~ (GS master volume, key shift, pan and tune still open: no published table) | MIDI | S | ★★ | Reset messages plus the common parameters |
| 14 | VBRI encoder delay (the seek table is not needed: the frame index seeks exactly) | MP3 | S | ★★ | Blocked: no source says what the delay counts or from where; OFL data (AES paper 5830) is the likelier route |
| 15 | ✅ ~~Variable-size ASF data packets~~ | WMA | S | ★★ | |
| 16 | ✅ ~~Chapters~~ (`MatroskaChapters`) | Matroska | S | ★★ | |
| 17 | ✅ ~~`LIST/INFO`, `bext`, `cue ` and `smpl` chunks~~ | WAV | S | ★★ | `id3 ` chunk ☞ #22 |
| 18 | ✅ ~~`NAME`/`AUTH`/`ANNO`/`MARK`/`INST` chunks~~ | AIFF | S | ★★ | `ID3 ` chunk ☞ #22 |
| 19 | Stereo GSM and other block sizes | WAV / AIFF | S | ★ | Blocked: no available source defines the stereo layout or other block sizes |
| 47 | ✅ ~~Itanium filter~~ | RAR | XS–S | ★ | Recognized by its program like the other five standard filters; no archive using it tested yet |
| 20 | Yamaha ADPCM, and G.721/G.723 ADPCM | WAV | S each | ★ | Blocked: G.726 covers the codec only; no available source gives the WAVE packing (Microsoft's RIFF additions could not be read) or Yamaha's algorithm |
| 21 | ✅ ~~**Common metadata model**~~ | Cross-cutting | M | ★★★★★ | Mostly design work; every tag item depends on it |
| 22 | ✅ ~~ID3v1, ID3v2 (2.2/2.3/2.4) and APEv2 parser~~ | MP3 | M | ★★★★★ | Reused by TTA, DSF, AIFF and WAV |
| 23 | ✅ ~~Table-of-contents reader~~ | CDDA | M | ★★★★ | Separate system call per OS (Linux and Windows) |
| 24 | ✅ ~~Resampler (the 32 kHz output)~~ (`AudioResampler` in Core) | SPC (better in Core) | S–M | ★★★ | Serves every format |
| 25 | ✅ ~~Restart notes still sounding after a seek~~ | MIDI | M | ★★★ | |
| 26 | ✅ ~~TTA tags~~ | TTA | XS ☞ #22 | ★★ | |
| 27 | ✅ ~~DSF ID3v2 and DSDIFF `DIIN` / comment chunks~~ | DSD | XS–S ☞ #22 | ★ | |
| 28 | ✅ ~~Backward seek with snapshots~~ | SPC | M | ★★ | |
| 29 | ✅ ~~Sostenuto, portamento and tuning RPNs~~ (soft pedal and NRPN still open) | MIDI | M | ★★ | No available source gives the soft pedal's effect or the GS/XG NRPN tables |
| 30 | ✅ ~~Chained streams that change sample rate or channel count~~ | Vorbis | M | ★★ | Converted to the first link's format |
| 31 | ✅ ~~DoP and native 1-bit output~~ | DSD | M | ★★ | `DopDecoder`, `DsdDecoder.ReadDsd` |
| 32 | ✅ ~~CAF container~~ (ALAC only) | ALAC | M | ★★ | |
| 33 | ✅ ~~CD-Text, ISRC and the media catalog number~~ (raw P–W sub-channel still open) | CDDA | M | ★★ | Uses the same OS plumbing as #23 |
| 34 | DST at 48 kHz-family rates | DSD | S–M | ★ | Blocked: the DST standard's Frame_Length table covers the 44.1 kHz family only |
| 35 | ✅ ~~LATM/LOAS~~ (`LoasAacDecoder`; live streams and MPEG-TS inspection still open) | AAC | M | ★ | Only matters for broadcast and MPEG-TS |
| 36 | Opus channel mapping families 2 and 3 (ambisonics) | Opus | M | ★ | Family 2 is easy; family 3 adds a demixing matrix |
| 37 | ✅ ~~Tagging live files and files with data after the Segment~~ | Matroska | M | ★ | |
| 48 | Encrypted entries and headers (AES in RAR 3.x–5.0, the RAR 1.5 and 2.x ciphers) (RAR 1.3/1.4 cipher done) | RAR | M | ★ | The password goes to `Extract(entry, password)`, as for RAR 1.3/1.4; RAR writes encrypted test archives |
| 38 | Streaming extraction and higher size limits | RAR | M–L | ★ | `.rsn` sets are tiny, so the current limits rarely matter |
| 39 | macOS support | CDDA | L | ★★ | IOKit from C# is a lot of OS plumbing |
| 40 | ✅ ~~Secure rip: re-reads, offset correction and AccurateRip~~ (`CdSecureRip`, `AccurateRipVerifier`, `AccurateRipLookup`) | CDDA | L | ★★ | Results are not submitted |
| 41 | GS/XG banks and drum kits in the built-in synth | MIDI | L | ★★ | Needs new synthesized instrument data |
| 42 | SoundFont ROM samples, SF3 samples beyond mono Vorbis, DLS banks | MIDI | L | ★ | DLS is most of the work |
| 43 | ✅ ~~RAR 1.x/2.x compression~~ | RAR | L | ★ | Test archives for both are generated by scripts and checked with UnRAR, since current RAR writes neither |
| 44 | AAC 960-sample frames, ER, SSR and scalable profiles | AAC | XL (960 alone: M) | ★★ | The 960 frame length (DAB+) is the useful part |
| 45 | RarVM custom filter programs | RAR | XL | ★ | A bytecode VM for a near-empty set of files |

Blocked by policy or by the format itself, so not ranked:

| Feature | Why |
| --- | --- |
| WMA Pro, Lossless and Voice | Useful (★★★), but there is no approved public specification |
| WMA DRM | Proprietary, with no public specification; refused by design |
| TrueSpeech (WAV), `QDMC` / `Qclp` / `MAC3` / `MAC6` (AIFF-C) | No published specification |
| WebM pictures | The WebM specification has no attachments |

Every item rated ★★★ or more is done. The open items left are blocked on sources (#14, #19, #20, #34) or are large (codecs and
containers that are not read yet).

---

Found something missing that is not listed? Open an issue, or tick an item off with a pull request.
