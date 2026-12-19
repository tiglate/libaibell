# Matroska and WebM

![Container](https://img.shields.io/badge/type-container-0891b2)
![Library](https://img.shields.io/badge/library-Aibell.Audio.Matroska-7c3aed)
![Tags](https://img.shields.io/badge/tags-read%20%2B%20write-16a34a)

Plays the audio of `.mka`, `.mkv` and `.webm` files, reads their tags and cover art, and edits both in place without moving the audio.

## At a glance

| | |
| --- | --- |
| **Classes** | `MatroskaDecoder`, `MatroskaTags`, `MatroskaPictures`, `MatroskaPicture`, `MatroskaTagWriter`, `MatroskaTagEdit`, `MatroskaArtworkEdit` |
| **Entry point** | `MatroskaDecoder.Open(Stream)` — seekable stream at the file start |
| **Detection** | `AudioContainer.Matroska` (any EBML document) |
| **Track chosen** | the first audio track with a codec listed below |
| **Seeking** | exact, on every codec (Opus decodes 160 ms of pre-roll) |
| **Gapless** | `CodecDelay` trims the start, `DiscardPadding` of the last block trims the end |

## Codecs inside Matroska

| Codec ID | Played by | Notes |
| --- | --- | --- |
| `A_OPUS` | [Opus](Opus.md) | pre-skip taken from `CodecDelay` |
| `A_VORBIS` | [Vorbis](Vorbis.md) | three Xiph-laced headers |
| `A_AAC`, legacy `A_AAC/MPEG2/…`, `A_AAC/MPEG4/…` | [AAC](AAC.md) | config rebuilt for legacy IDs |
| `A_FLAC` | [FLAC](FLAC.md) | |
| `A_ALAC` | [ALAC](ALAC.md) | |
| `A_TTA1` | [TTA](TTA.md) | |
| `A_MPEG/L1`, `L2`, `L3` | [MP3](MP3.md) | |
| `A_PCM/INT/LIT`, `A_PCM/INT/BIG`, `A_PCM/FLOAT/IEEE` | built in | |
| `A_MS/ACM` | [WAV](WAV.md) | any WAVE format the WAV decoder plays (PCM, float, ADPCM, GSM…) |

## Quick start

```csharp
using Aibell.Audio.Core;
using Aibell.Audio.Matroska;

using IAudioDecoder mka = MatroskaDecoder.Open(File.OpenRead("concert.mka"));

using FileStream file = File.OpenRead("concert.mka");
MatroskaTags tags = MatroskaTags.Read(file);
Console.WriteLine($"{tags.Artist} – {tags.Title} ({tags.Duration:m\\:ss}), {tags.SampleRate} Hz");

file.Position = 0;
IReadOnlyList<MatroskaPicture> pictures = MatroskaPictures.Read(file);
MatroskaPicture? cover = pictures.FirstOrDefault(p => p.IsFrontCover);
if (cover is not null) File.WriteAllBytes(cover.FileName, cover.Data);
```

## Choosing a track

`MatroskaDecoder.Open(stream)` plays the first audio track with a supported codec. `GetAudioTracks` lists every audio track from the track
list, without reading frames, and `Open(stream, trackNumber)` plays the one you pick:

```csharp
using FileStream file = File.OpenRead("film.mka");
foreach (MatroskaAudioTrack t in MatroskaDecoder.GetAudioTracks(file))
    Console.WriteLine($"{t.Number}: {t.CodecId} {t.Language} {t.Name} {(t.IsDefault ? "(default)" : "")} {(t.IsSupported ? "" : "not supported")}");
using IAudioDecoder commentary = MatroskaDecoder.Open(file, trackNumber: 3);
```

A number with no audio track behind it throws `ArgumentException`; a track whose codec this library does not decode throws
`NotSupportedException`.

## Reading tags

| `MatroskaTags` field | Matroska tag (track level, then album level) |
| --- | --- |
| `Title` | `TITLE`, else the segment title |
| `Artist`, `Genre`, `Composer`, `Comment` | `ARTIST`, `GENRE`, `COMPOSER`, `COMMENT` |
| `Album` | `ALBUM`, else `TITLE` of the album Tag (TargetTypeValue 50) |
| `AlbumArtist` | `ALBUM_ARTIST`, else `ARTIST` of the album Tag |
| `TrackNumber` / `DiscNumber` | `PART_NUMBER` / `DISC` |
| `Year` | `DATE_RELEASED`, `DATE_RECORDED`, `DATE` or `YEAR` |
| `Duration`, `SampleRate`, `Channels` | from the decoder when it can play the track |
| `ReplayGain` | `REPLAYGAIN_GAIN` / `REPLAYGAIN_PEAK` at the track and album levels; for an Opus track, `R128_TRACK_GAIN` / `R128_ALBUM_GAIN` first |

`MatroskaTags.Read(file)` describes the first audio track; `MatroskaTags.Read(file, trackNumber)` describes another (its track-level tags,
format and duration), as `MatroskaDecoder.Open(stream, trackNumber)` does for the tags of the decoder it returns. Matroska carries no
`OpusTags` packet for Opus (its private data is the `OpusHead` alone): remuxers turn the comments into Matroska tags, which are read as
above.

`tags.ToAudioTags(MatroskaPictures.Read(file))` gives the same fields as the common `AudioTags` model, with the normal cover as the
front cover. The decoder `MatroskaDecoder.Open` returns carries them too (`IAudioTagSource`): the tags aimed at the track it plays or at
the whole file, with the pictures, and gaps filled from the codec's own tags (the Vorbis comments of a FLAC track's private data). Damaged
tags are left out rather than failing the open.

## Chapters

```csharp
using FileStream file = File.OpenRead("audiobook.mka");
foreach (MatroskaChapter c in MatroskaChapters.Read(file))
    Console.WriteLine($"{new string(' ', 2 * c.Depth)}{c.Start:h\\:mm\\:ss}  {c.Title}");
```

`MatroskaChapters.Read` returns the chapters of the default edition (the first one flagged as default, else the first), in order, each
followed by the chapters nested in it (`Depth`). `Start` and `End` are on the Segment's timeline; `End` is null when the file gives none.
`Title` and `Language` come from the chapter's first display. Hidden chapters are left out.

When the default edition is **ordered** (RFC 9559 section 20.1.3), `MatroskaDecoder.Open` plays it as a timeline of its own: its
lowest-level chapters one after the other, each from its start to its end (parent chapters' times are ignored, and hidden chapters play too).
`TotalFrames` and `Seek` count frames on that timeline. An edition that plays another Segment (`ChapterSegmentUUID`) or has a chapter
without an end cannot be played from the file alone, so the track then plays as stored. To play the stored audio of an ordered file, pass
`orderedEdition: false`:

```csharp
using IAudioDecoder stored = MatroskaDecoder.Open(File.OpenRead("concert.mka"), 0, null, orderedEdition: false);
```

## Writing tags and artwork

```csharp
File.Copy("song.mka", "song.tagged.mka", overwrite: true);
using FileStream file = new("song.tagged.mka", FileMode.Open, FileAccess.ReadWrite);
if (MatroskaTagWriter.Restriction(file) is string reason) throw new NotSupportedException(reason);
file.Position = 0;
MatroskaTagWriter.Write(file, new MatroskaTagEdit(Title: "New title", Year: 2026,
    Artwork: new MatroskaArtworkEdit(null, File.ReadAllBytes("cover.jpg"))));
```

| `MatroskaArtworkEdit` | Effect |
| --- | --- |
| `(null, bytes)` | adds a picture (the front cover when there is none) |
| `(index, bytes)` | replaces picture `index` of `MatroskaPictures.Read` |
| `(index, null)` | removes picture `index` |

```mermaid
flowchart TD
    W[MatroskaTagWriter.Write] --> F{New Tags element<br/>fits in the old place<br/>+ following Void?}
    F -- yes --> R[Overwrite in place,<br/>leftover becomes Void]
    F -- no --> A[Old Tags → Void,<br/>new Tags appended,<br/>Segment size + SeekHead updated]
    R --> D[Audio clusters never move]
    A --> D
```

Live files are tagged too: a Segment of unknown size runs to the end of the file, and a Cluster or any other master element of unknown
size ends where the next top-level element starts (RFC 8794 section 6.2), so appended tags end the last one. Data after a Segment of known
size (an ID3v1 tag, say) is kept after it, moved a piece at a time when the tags are appended, however long it is.

> [!WARNING]
> `Write` changes the file in place. Work on a copy, or make sure you can recover the original, as the example does.

## Encrypted WebM files

A track encrypted as the [WebM encryption specification](https://www.webmproject.org/docs/webm-encryption/) describes (`ContentEncAlgo` 5,
AES-128 in counter mode) plays when you pass the key for its `ContentEncKeyID`. The library never obtains keys: they come from whoever is
entitled to the content. Without the key, opening throws `AudioKeyException`, whose `KeyId` names the key (lower-case hexadecimal).

```csharp
AudioDecryptionKeys keys = new AudioDecryptionKeys().Add("0123456789abcdef0123456789abcdef", "00112233445566778899aabbccddeeff");
using IAudioDecoder decoder = MatroskaDecoder.Open(File.OpenRead("protected.webm"), keys);
```

`AudioDecoders.Open(stream, keys)` does the same. WebM key IDs need not be 16 bytes long; `SetDefault` gives a key for any key ID. Before
opening, `GetAudioTracks` says which tracks are encrypted (`IsEncrypted`) and with which key ID (`KeyId`). Encrypted Opus, Vorbis, AAC, FLAC, MP3,
ALAC, PCM and GSM (`A_MS/ACM`) tracks are tested, with clear frames among encrypted ones and partitioned frames (clear and encrypted
sections); the other codecs share the same path. Decrypting allocates nothing while playing.

## Limitations

- zlib, bzlib and LZO1X content compression is refused (header stripping works with every codec). Of encrypted tracks, only WebM
  encryption (AES-CTR) is decrypted, and not together with header stripping.
- A top-level Void or CRC-32 of unknown size, or an element of unknown size inside another of unknown size, cannot be measured: such
  files are not tagged.
- Ordered editions that play other Segments (medium linking) play as stored: linked Segments are not looked for.
- WebM has no attachments, so its pictures cannot be changed (`MatroskaTagWriter.ArtworkRestriction` says so).

## See also

[Ogg](Ogg.md) · [Opus](Opus.md) · [Vorbis](Vorbis.md) · [Home](Home.md)
