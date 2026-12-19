# Architecture

libaibell has one idea at its centre: **every format becomes an [`IAudioDecoder`](xref:Aibell.Audio.IAudioDecoder)**. Containers, codecs and
synthesizers differ wildly underneath, but your code sees the same five members.

## The decoder contract

```mermaid
classDiagram
    class IAudioDecoder {
        <<interface>>
        +int SampleRate
        +int Channels
        +int ChannelMask
        +long TotalFrames
        +int Read(Span~float~ destination, int frames)
        +bool Seek(long frame)
        +Dispose()
    }
    class FlacDecoder
    class Mp3Decoder
    class VorbisDecoder
    class Mp4AacDecoder
    class PacketTrackDecoder
    class DsdDecoder {
        <<abstract>>
    }
    IAudioDecoder <|.. FlacDecoder
    IAudioDecoder <|.. Mp3Decoder
    IAudioDecoder <|.. VorbisDecoder
    IAudioDecoder <|.. Mp4AacDecoder
    IAudioDecoder <|.. PacketTrackDecoder
    IAudioDecoder <|.. DsdDecoder
    DsdDecoder <|-- DsfDecoder
    DsdDecoder <|-- DffDecoder
```

| Member | Guarantee |
| --- | --- |
| `SampleRate` | Output rate in Hz. The decoder never resamples: it is the stream's own rate (or a fixed rate for synthesized formats). |
| `Channels` | Interleaved channels per frame. Fixed for the life of the decoder. |
| `ChannelMask` | WAVE speaker mask of the channels, or 0 for the canonical layout of the channel count. |
| `TotalFrames` | Length in frames, or −1 when the stream does not say (a forward-only stream without a length). |
| `Read` | Interleaved `float` samples in −1…+1. Returns fewer frames only at the end; 0 means the end. |
| `Seek` | Moves to a frame; `false` when the source cannot seek there. |

### Channel order

Whatever the container stores, output uses the **WAVE order**:

| Index | 1 ch | 2 ch | 3 ch | 4 ch | 5 ch | 6 ch (5.1) | 8 ch (7.1) |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 0 | M | L | L | L | L | L | L |
| 1 | | R | R | R | R | R | R |
| 2 | | | C | BL | C | C | C |
| 3 | | | | BR | BL | LFE | LFE |
| 4 | | | | | BR | BL | BL |
| 5 | | | | | | BR | BR |
| 6 | | | | | | | SL |
| 7 | | | | | | | SR |

AAC, Vorbis, Opus, DSDIFF and others store channels in their own orders; their decoders reorder them. When a file names its speakers
explicitly (WAVE_FORMAT_EXTENSIBLE, an AAC program config element), `ChannelMask` reports them, and
[`ChannelMixer`](xref:Aibell.Audio.ChannelMixer) uses the mask to fold any layout down to stereo.

## Three decoding models

```mermaid
flowchart TB
    subgraph Stream["Stream decoders"]
        direction LR
        A1[Bytes] --> A2[Find frame<br/>sync / page / chunk] --> A3[Decode frame] --> A4[PCM]
    end
    subgraph Packet["Packet-table decoders"]
        direction LR
        B1[Container index<br/>MP4 sample table, Matroska blocks] --> B2[PacketTrackDecoder] --> B3[IPacketCodec.Decode] --> B4[PCM]
    end
    subgraph Synth["Synthesizers"]
        direction LR
        C1[Score or machine state<br/>MIDI events, SPC700 RAM] --> C2[Render on the timeline] --> C3[PCM]
    end
```

1. **Stream decoders** (WAV, AIFF, Sun audio, FLAC, MP3, Ogg Vorbis/Opus/FLAC, TTA, WMA, DSD) walk the file themselves. Several of them work on
   forward-only streams (pipes, HTTP bodies) and simply refuse to seek there.
2. **Packet-table decoders** play a track whose packets are all known up front. [`PacketTrackDecoder`](xref:Aibell.Audio.PacketTrackDecoder)
   does the bookkeeping (packet lookup, pre-roll, presentation trimming, concealment) and an
   [`IPacketCodec`](xref:Aibell.Audio.IPacketCodec) decodes each packet. MP4 Opus, raw GSM and most Matroska codecs use it. An encrypted
   MP4 track gets an [`IPacketDecryptor`](xref:Aibell.Audio.IPacketDecryptor) that decrypts each packet in place before the codec sees it;
   an encrypted Matroska track is read through a decrypting view of its frames, since WebM encryption changes their length.
3. **Synthesizers** (MIDI, SPC) have no compressed audio at all: they render a timeline. Their length comes from the score or the tag.

## Seeking

Every decoder seeks *exactly*: after `Seek(n)`, the next sample is the one a decode from the start would have produced at frame `n`.

```mermaid
sequenceDiagram
    participant App
    participant Decoder
    participant Index as Seek index
    participant Codec
    App->>Decoder: Seek(frame)
    Decoder->>Index: find packet / page / frame holding frame
    Index-->>Decoder: position (minus codec pre-roll)
    Decoder->>Codec: Reset()
    loop pre-roll packets
        Decoder->>Codec: Decode (output dropped)
    end
    App->>Decoder: Read()
    Decoder->>Codec: Decode target packet
    Decoder-->>App: samples starting exactly at frame
```

| Strategy | Used by |
| --- | --- |
| Frames decode on their own: jump straight there | WAV/AIFF/Sun audio PCM, ALAC, TTA, DSD, CDDA |
| Seek table or frame index, then decode | FLAC (SEEKTABLE or bisection), MP3 (frame index), WMA |
| Bisect Ogg pages by granule position, then pre-roll | Vorbis, Opus (80 ms), Ogg FLAC |
| Decode the previous block to rebuild the overlap | AAC in MP4 |
| Restore a saved decoder state | GSM 06.10 (see [`Gsm610SeekPoints`](xref:Aibell.Audio.Gsm610SeekPoints)), MACE, Yamaha ADPCM, G.721 and G.723 |
| Re-run or restart the emulation/score | SPC, MIDI |

## Gapless playback

Encoders pad the start and end of lossy streams. libaibell trims them so `TotalFrames` is the real length:

| Format | Source of the trim |
| --- | --- |
| MP3 | Xing/Info/LAME tag (encoder delay and padding) |
| AAC in MP4 | Edit list, else the iTunes `iTunSMPB` record, plus the SBR delay for HE-AAC |
| ALAC in MP4 | Edit list |
| Opus | Pre-skip of the identification header, end granule position, MP4 edit list |
| Vorbis | Granule positions at the start and end |
| Matroska | `CodecDelay` and `DiscardPadding` |

## Robustness

Files are untrusted input. Every decoder:

- validates sizes and offsets before using them, and caps how much it reads into memory;
- conceals damaged frames with **silence of the same length**, resynchronizing on the next valid frame;
- throws [`InvalidDataException`](https://learn.microsoft.com/dotnet/api/system.io.invaliddataexception) only when nothing can be saved
  (headers, or long runs of damage — for example 16 bad ALAC or AAC packets in a row).

## Performance and threading

> [!NOTE]
> Decoders are **not thread-safe**. Use one decoder per thread; decoding several files in parallel is fine.

- **No allocation while decoding.** Buffers are created when a file opens; `Read` reuses them.
- **No hidden threads**, with one exception: GSM 06.10 may scan the file on a background task to build seek points ahead of playback.
- **Span-based APIs** let you decode straight into your own buffers, pooled arrays or native memory.
