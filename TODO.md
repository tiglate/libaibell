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

- [ ] 🎵 Other compressed format tags (for example raw G.726) are refused. G.726 itself is decoded (for G.721 and G.723, and in Sun audio
      files), but RFC 2361 registers WAVE_FORMAT_G726_ADPCM (0x0064, APICOM) without its packing, and 0x0045 is Sharp's tag
      (`WAVE_FORMAT_SHARP_G726` in `mmreg.h`), whose layout is only known from the files FFmpeg writes.

## Sun audio — `Aibell.Audio.Au`

- [ ] 🎵 G.721 and G.723 files of more than one channel are refused: Sun's reference decoder reads one channel, and no source says how the
      codes of several channels interleave.
- [ ] 🎵 G.722 (encoding 24) and every encoding outside Sun's published list are refused. G.722 would need a decoder of its own, from
      ITU-T G.722; the other encodings have no source.

## AIFF / AIFF-C — `Aibell.Audio.Aiff`

- [ ] 🎵 Other AIFF-C compression types (for example `QDMC`, `Qclp`) are refused. The QCELP codec itself is decoded
      (`Aibell.Audio.Qcelp`), but no public source says how AIFF-C or QuickTime packs `Qclp`.

## MACE and `snd ` resources — `Aibell.Audio.Core`

- [ ] 🎵 `snd ` resources that play square-wave or note commands (the System's Simple Beep) are refused; only sampled sounds play.
- [ ] 🎵 ACE 2:1 and 8:3 (`ACE2`, `ACE8`) are refused, in `snd ` resources and AIFF-C alike.
- [ ] 🛡️ The MacBinary header CRC is not checked.
- [ ] 🖥️ `MacSoundResources` reads the whole file into memory (up to 64 MiB), so an AppleSingle file with a large data fork is refused even
      when its resource fork is small.

## Audio CD — `Aibell.Audio.Cdda`

- [ ] 🖥️ macOS is not supported (`CdAudioReader.Open` throws `PlatformNotSupportedException`).
- [ ] 🧰 The Windows reader has not run against a real drive: only its parsing, struct layouts and constants are tested, and its raw
      sub-channel read (`RawWithSubCode`) is new and untested. The Linux reader has (USB slim DVD writers, pressed CDs): the table of
      contents, ISRCs, the media catalog number, CD-Text, the raw sub-channel, the AccurateRip key and lookup, and secure rips with and
      without C2 error pointers that AccurateRip verified.
- [ ] 🏷️ The R–W sub-channel (CD+G graphics) is read raw but not decoded (de-interleaving and error correction), and the CRC of the Q
      sub-channel is not checked: no source this library is written from gives it.
- [ ] 🏷️ CD-Text blocks in MS-JIS (double-byte) are skipped, and the CD-Text CRC is not checked: no source this library is written from
      gives its algorithm.
- [ ] 🧰 C2 error pointers (`CdRipOptions.UseErrorPointers`) are read on Linux only: the Windows reader would need the layout of the
      `RawWithC2` modes of `IOCTL_CDROM_RAW_READ`, which is not documented, or SCSI pass-through. C2 mode has been checked on one drive,
      whose C2 reports were reliable; others may not be. Where most reads come back flagged, C2 mode re-reads nearly every sector up to
      `MaximumReads` times: a track whose sectors that drive flagged 87% of the time had not finished after 50 minutes. Whether compare mode
      does better on such a track was not measured.
- [ ] 🧰 A disc that gives two tracks in a row the same ISRC reads as having none on the second: the readers leave out answers that repeat
      the previous track's ISRC, since drives give those by mistake. One recording has one ISRC, so such a disc would itself be in error.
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
- [ ] 🏷️ An ID3v2.3 (or older) tag appended at the end of the file is not read: only ID3v2.4 gives a footer to find it by.

## AAC — `Aibell.Audio.Aac`

- [ ] 🎵 LOAS/LATM is read for one program of one layer with in-band configuration, in LOAS frames: EPAudioSyncStream, AudioPointerStream
      and CELP/HVXC payloads are refused. The StreamMuxConfig CRC is not checked.
- [ ] 🎵 AAC SSR, scalable and error-resilient (ER) object types, and the 960-sample frame length, are refused.

## WMA — `Aibell.Audio.Wma`

- [ ] 🎵 WMA Pro, WMA Lossless and WMA Voice are refused.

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
- [ ] 🧰 Ordered editions that play other Segments (`ChapterSegmentUUID`, medium linking) play as stored: linked Segments are not looked for.
- [ ] 🧰 Block timestamps are not kept: an ordered edition's chapter times are taken as frames from the start of the track, which is off when
      the track's first block does not start at timestamp 0 (a file cut from a longer one).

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
| 2 | Confirm the AccurateRip key and checksum range of Enhanced CDs and discs that start with data | CDDA | XS | ★ | N | Needs such discs to compare against the database |
| 3 | Read a RAR 2.9–4.x volume set with encrypted headers | RAR | XS | ★ | Y | Test data: RAR 6, still available from RARLAB, writes the format |
| 4 | RAR 2.x archives written by RAR itself | RAR | XS | ★ | N | Test data: the current fixtures are generated and checked by UnRAR. Needs RAR 2.x itself, which is no longer distributed |
| 5 | RAR 1.3–1.5 decoder paths with no test data | RAR | XS | ★ | Y | Test data: archives that reach the highest distance mean, the toggled short-match codes and rank 256 |
| 6 | An archive that uses the RAR 3.x Itanium filter | RAR | XS | ★ | Y | Test data: RAR 7 no longer writes RAR 3.x archives, but RAR 6 does, given an IA-64 executable to pack |
| 7 | Read only the resource fork of a large AppleSingle file | MACE | XS | ★ | Y | Seek to entry 2 instead of reading the whole file into memory |
| 8 | Check the MacBinary header CRC | MACE | XS | ★ | N | Blocked: the MacBinary II description names a CRC but not its polynomial |
| 9 | xid6 mixing level | SPC | XS | ★ | N | Blocked: the format description gives the field no range or meaning |
| 10 | More than one channel of G.721 or G.723 in Sun audio files | AU | XS | ★ | N | Blocked: no source says how the codes of several channels interleave |
| 11 | CD-Text in MS-JIS and the CD-Text CRC | CDDA | XS–S | ★ | N | The CRC is blocked: no source gives its algorithm. MS-JIS alone: Y |
| 12 | VBRI encoder delay | MP3 | S | ★★ | N | Blocked: no source says what the delay counts or from where; OFL data (#23) is the likelier route |
| 13 | GS master volume, key shift, pan and tune, and other GS/XG parameters | MIDI | S | ★★ | N | Blocked: no published GS parameter table |
| 14 | Read and write AccurateRip result tags | CDDA | S | ★ | N | Writing is blocked: only the "not in database" wording has been seen. Verification does not need the tags. Reading alone: Y |
| 15 | Non-ASCII passwords for the RAR 1.3, 1.5 and 2.x ciphers | RAR | S | ★ | Y | The bytes depended on the archiver's system, so the caller would have to name a code page |
| 16 | Find an ID3v2.3 (or older) tag appended at the end of a file | MP3 | S | ★ | Y | Only ID3v2.4 has a footer to find it by; the tag would have to be searched for backwards |
| 17 | Place ordered-edition chapters by block timestamp | Matroska | S | ★ | Y | Matters only for files whose first block is not at timestamp 0 |
| 18 | Square-wave and note commands in `snd ` resources | MACE | S | ★ | N | Plays the Simple Beep and similar system sounds. Not yet checked whether Inside Macintosh: Sound defines the synthesizer output exactly enough |
| 19 | Soft pedal (CC 67) and NRPNs | MIDI | S | ★ | N | Blocked: no source gives the soft pedal's effect or the GS/XG NRPN tables |
| 20 | Portamento over a documented curve | MIDI | S | ★ | N | Blocked: no Roland or Yamaha document; the straight-line glide uses measured times |
| 21 | Raw G.726 (0x0045, 0x0064) | WAV | S | ★ | N | Blocked: no source found for either tag's packing (RFC 2361 only registers 0x0064; 0x0045 is Sharp's). The codec and both bit orders exist |
| 22 | C2 error pointers on Windows | CDDA | S | ★ | N | Linux has them. Needs the `RawWithC2` layout documented, or SCSI pass-through, and a Windows drive |
| 23 | Fraunhofer Original File Length (OFL) data | MP3 | M | ★★ | N | Blocked: AES Convention Paper 5830 is not available. Gives gapless playback of Fraunhofer files |
| 24 | zlib, bzlib and LZO1X content compression | Matroska | M | ★ | N | zlib must inflate into a reused buffer to keep `Read` allocation-free; bzlib and LZO need decoders of their own. zlib alone: Y (RFC 1950/1951); bzlib and LZO1X have no specification |
| 25 | Content encryption beyond WebM AES-CTR | Matroska | M | ★ | N | Other ciphers, encrypted CodecPrivate, encryption with header stripping. A second tool to check the fixtures would also help. Matroska names the other ciphers but defines no mode for them, and no files use them |
| 26 | LOAS/LATM: other sync layers and payloads, StreamMuxConfig CRC | AAC | M | ★ | Y | No encoder at hand writes them; the CRC is read but not checked |
| 27 | Play ordered editions that link other Segments | Matroska | M | ★ | Y | Needs a way to find the linked files |
| 28 | Submit rips to AccurateRip | CDDA | M | ★ | N | Lookup and verification exist; the submission protocol is not published |
| 29 | Decode CD+G from the raw R–W sub-channel | CDDA | M | ★ | N | The raw read exists. Needs a source for the R–W de-interleaving and Reed–Solomon code, and for the CD+G commands |
| 30 | RAR 5 entries of unknown size, and reading the packed archive without holding it in memory | RAR | M | ★ | Y | Output already streams through `ExtractTo` |
| 31 | ACE 2:1 and 8:3 in AIFF-C and `snd ` resources | MACE | M | ★ | N | Blocked: no source describes the codec |
| 32 | G.722 in Sun audio files (encoding 24) | AU | M | ★ | N | A decoder of its own. Needs ITU-T G.722 approved as a source (free from the ITU, which also lists its 1987 Appendix II as freely available; not yet checked) |
| 33 | macOS support | CDDA | L | ★★ | N | IOKit from C# is a lot of OS plumbing. Needs a Mac with an optical drive |
| 34 | GS/XG banks and drum kits in the built-in synth | MIDI | L | ★★ | Y | Needs new synthesized instrument data |
| 35 | SoundFont ROM samples, SF3 samples beyond mono Vorbis, DLS banks | MIDI | L | ★ | N | DLS is most of the work. DLS and SF3: Y; ROM samples need the ROM of the hardware they belong to |
| 36 | `QDMC` and `Qclp` in AIFF-C | AIFF | S (`Qclp`) – L (`QDMC`) | ★ | N | Blocked: no published specification of `QDMC`, nor of how AIFF-C or QuickTime packs `Qclp` (the QCELP codec itself is decoded in `.qcp` and 3G2) |
| 37 | WMA Pro, Lossless and Voice | WMA | XL | ★★★ | N | Blocked: no approved public specification |
| 38 | AAC 960-sample frames, ER, SSR and scalable profiles | AAC | XL (960 alone: M) | ★★ | Y | The 960 frame length (DAB+) is the useful part |
| 39 | RarVM custom filter programs | RAR | XL | ★ | Y | A bytecode VM for a near-empty set of files |

The only ★★★ items left are WMA Pro, Lossless and Voice, blocked on a specification, and a run of the Windows CD reader on a real drive.

---

Found something missing that is not listed? Open an issue, or tick an item off with a pull request.
