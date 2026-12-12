# TODO — missing capabilities

What the formats libaibell **already supports** do not cover yet. Each item was checked against the source; new formats are out of scope
here. Items are grouped by library and tagged by kind:

| Tag | Meaning |
| --- | --- |
| 🎵 **decode** | a stream variant or feature that cannot be played today |
| 🏷️ **metadata** | information in the file that is not exposed |
| 🧰 **API** | something you can only do through internals or a workaround |
| 🖥️ **platform** | an operating system that is not covered |

## Cross-cutting

- [ ] 🏷️ **A common metadata API.** Only Matroska (`MatroskaTags`, `MatroskaPictures`) and SPC (`SpcTags`) expose tags today. Add a shared
      model (title, artist, album, track, disc, year, genre, comment, cover art, ReplayGain) read by every format below.
- [ ] 🧰 **A built-in format dispatcher.** `AudioSniffer.Detect` identifies a file, but callers write the switch to the right decoder
      themselves ([Getting started](docs/articles/getting-started.md) has the helper). A `AudioDecoders.Open(Stream)` would remove that.
- [ ] 🏷️ **ReplayGain / R128 gain values** from Vorbis comments, ID3, APE, MP4 and Opus `output gain` tags, exposed for loudness-normalised
      playback.

## WAV / RF64 — `Aibell.Audio.Wav`

- [ ] 🎵 GSM 6.10 is played only as mono with 65-byte (two-frame) blocks; stereo or other block sizes are refused.
- [ ] 🎵 Other compressed format tags (for example G.721/G.723 ADPCM, Yamaha ADPCM, TrueSpeech) are refused.
- [ ] 🏷️ `LIST/INFO`, `id3 `, `bext` (Broadcast WAV), `cue ` and `smpl` loop chunks are not exposed.

## AIFF / AIFF-C — `Aibell.Audio.Aiff`

- [ ] 🎵 GSM is played as mono only.
- [ ] 🎵 Other AIFF-C compression types (for example `MAC3`/`MAC6`, `QDMC`, `Qclp`) are refused.
- [ ] 🏷️ `NAME`, `AUTH`, `ANNO`, `(c) `, `ID3 `, `MARK` and `INST` chunks are not exposed.

## FLAC — `Aibell.Audio.Flac`

- [ ] 🏷️ `VORBIS_COMMENT`, `PICTURE` and `CUESHEET` metadata blocks are skipped.
- [ ] 🧰 The STREAMINFO MD5 (`AudioMd5`) is exposed but never checked against the decoded audio; offer an opt-in verification.

## ALAC — `Aibell.Audio.Alac`

- [ ] 🎵 MP4 edit lists whose media rate is not 1 are ignored.
- [ ] 🎵 Core Audio Format (`.caf`) files, Apple's other ALAC container, are not read.
- [ ] 🏷️ iTunes `ilst` tags and cover art are not exposed (shared with AAC and Opus in MP4).

## TTA — `Aibell.Audio.Tta`

- [ ] 🏷️ ID3v1/ID3v2 and APEv2 tags are skipped, not exposed.

## DSD — `Aibell.Audio.Dsd`

- [ ] 🎵 DSF files carry raw DSD only (by specification); DST in DSDIFF is decoded only at DSD64, DSD128 and DSD256 (44.1 kHz family).
- [ ] 🧰 Output is always PCM; there is no DoP (DSD over PCM) or native 1-bit output for DACs that accept it.
- [ ] 🏷️ The ID3v2 tag of DSF files and the DSDIFF `DIIN` / comment chunks are not exposed.

## Audio CD — `Aibell.Audio.Cdda`

- [ ] 🖥️ macOS is not supported (`CdAudioReader.Open` throws `PlatformNotSupportedException`).
- [ ] 🧰 No table-of-contents reader: callers supply each track's start and end LBA.
- [ ] 🏷️ CD-Text, ISRC and subchannel data are not read.
- [ ] 🧰 No secure-rip features (re-reads, offset correction, AccurateRip / CRC checks).

## MP3 — `Aibell.Audio.Mp3`

- [ ] 🎵 Of a VBRI (Fraunhofer) header only the frame count is used: its seek table and encoder delay are ignored, so such files are not
      trimmed gaplessly.
- [ ] 🏷️ ID3v1, ID3v2 and APEv2 tags are skipped, not exposed.

## AAC — `Aibell.Audio.Aac`

- [ ] 🧰 **No `IAudioDecoder` for raw `.aac` (ADTS) files.** ADTS is decoded frame by frame with `AacDecoder` and `AdtsFrameReader`;
      a seekable file decoder with a length estimate would match the other formats.
- [ ] 🎵 LATM/LOAS (used in DVB and some MPEG-TS streams) is not supported.
- [ ] 🎵 AAC SSR, scalable and error-resilient (ER) object types, and the 960-sample frame length, are refused.
- [ ] 🎵 Encrypted MP4 tracks (`enca`, common encryption) are refused.
- [ ] 🏷️ iTunes `ilst` metadata and cover art in MP4 are not exposed.

## Opus — `Aibell.Audio.Opus`

- [ ] 🎵 Channel mapping families 2 and 3 (ambisonics) are refused.
- [ ] 🧰 The raw packet decoder (`OpusDecoder`) is internal: Opus from RTP, WebRTC or a custom container cannot be decoded through the
      public API.
- [ ] 🏷️ `OpusTags` comments are not exposed.

## Vorbis — `Aibell.Audio.Vorbis`

- [ ] 🎵 Chained streams must keep the same sample rate and channel count; a link that changes them is not played.
- [ ] 🏷️ Vorbis comments (including `METADATA_BLOCK_PICTURE`) are not exposed.

## WMA — `Aibell.Audio.Wma`

- [ ] 🎵 WMA Pro, WMA Lossless and WMA Voice are refused.
- [ ] 🎵 DRM-protected files are refused (by design: no key handling).
- [ ] 🎵 ASF files with variable-size data packets are refused.
- [ ] 🏷️ ASF content description and extended content description objects (title, artist, WM/AlbumTitle, WM/Picture…) are not exposed.

## GSM 06.10 — `Aibell.Audio.Core`

- [ ] 🎵 GSM in WAV and AIFF-C is mono only (see above).

## MIDI — `Aibell.Audio.Midi`

- [ ] 🎵 GS and XG SysEx messages are ignored; only GM System On is recognised.
- [ ] 🎵 The built-in synthesizer stores bank select but has one bank; drum kits and variation tones other than the GM set are not
      available without a SoundFont.
- [ ] 🎵 Sostenuto (CC 66), soft pedal (CC 67), portamento (CC 5/65) and NRPN / fine and coarse tuning RPNs are ignored.
- [ ] 🎵 SoundFont ROM samples, and SoundFont 3 samples that are not mono Ogg Vorbis, are skipped; SoundFont versions other than 2.x and 3
      are refused; DLS banks are not read.
- [ ] 🎵 After a seek, notes that would still be sounding at the target are not restarted.

## SPC — `Aibell.Audio.Spc`

- [ ] 🎵 Output is fixed at the S-DSP's 32 kHz; there is no built-in resampler.
- [ ] 🧰 The xid6 muted-voice and mixing-level fields are not applied.
- [ ] 🧰 Seeking backwards replays from the start (the emulator has no snapshots).

## Matroska / WebM — `Aibell.Audio.Matroska`

- [ ] 🧰 Only the first playable audio track is decoded; there is no track selection.
- [ ] 🎵 Header-stripped (content compression) tracks, including the AAC, ALAC and TTA cases muxers produce, and encrypted tracks are not
      played.
- [ ] 🏷️ Live files (unknown-size Segment or elements) or files with data after the Segment cannot be tagged.
- [ ] 🏷️ WebM pictures cannot be written (WebM has no attachments).
- [ ] 🏷️ Chapters are not exposed.

## RAR — `Aibell.Archive.Rar`

- [ ] 🎵 Encrypted entries and headers are refused.
- [ ] 🎵 RAR 1.x/2.x compression is refused.
- [ ] 🎵 RAR 3.x custom filter programs (RarVM bytecode other than the standard filters) are refused.
- [ ] 🧰 Entries of unknown size and entries over 512 MiB (`MaxEntryBytes`) are refused; archives are limited to 1 GiB (`MaxArchiveBytes`)
      and extracted in memory, with no streaming extraction.

---

Found something missing that is not listed? Open an issue, or tick an item off with a pull request.
