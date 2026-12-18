# Ogg

![Container](https://img.shields.io/badge/type-container-0891b2)
![Library](https://img.shields.io/badge/library-Aibell.Audio.Ogg-7c3aed)
![RFC 3533](https://img.shields.io/badge/RFC-3533-64748b)

The Ogg layer under [Vorbis](Vorbis.md), [Opus](Opus.md) and Ogg [FLAC](FLAC.md). You only need it directly to build your own Ogg
codec or tool — the decoders use it for you.

## At a glance

| Type | Role |
| --- | --- |
| `OggPageReader` | reads pages: header, segment table, body; CRC-checked; resynchronises after damage |
| `OggPageHeader` | the fields of a page: flags, granule, serial, sequence, sizes, offset |
| `OggPacketReader` | joins pages of one logical stream into packets, skipping other streams, and follows chained links |
| `OggPacket` | a packet: `Data`, `PageGranule`, `BeginOfStream`, `EndOfStream`, `LostBefore`, `PageOffset` |
| `OggSeeker` | bisection helpers to find the page at or before a granule, the last page, and the links of a chained stream |

## Layering

```mermaid
flowchart LR
    S[(Stream)] --> P[OggPageReader<br/>pages + CRC]
    P --> K[OggPacketReader<br/>one serial,<br/>packets]
    K --> V[VorbisDecoder]
    K --> O[OggOpusDecoder]
    K --> F[OggFlacDecoder]
    P -. bisection .-> Z[OggSeeker]
```

## Reading packets

The reader locks onto the first stream whose first packet the predicate accepts:

```csharp
using Aibell.Audio.Ogg;

OggPacketReader reader = new(stream, packet => packet.StartsWith("\u0080theora"u8));
while (reader.ReadPacket(out OggPacket packet))
{
    if (packet.LostBefore) { /* pages were missing: reset the codec */ }
    ReadOnlySpan<byte> data = packet.Data;   // valid until the next ReadPacket
    long granule = packet.PageGranule;
}
```

> [!IMPORTANT]
> `OggPacket` is a `ref struct`: its `Data` points into the reader's buffer and is only valid until the next call. Copy what you keep.

## Reading pages

```csharp
OggPageReader pages = new(stream);
while (pages.ReadPage())
{
    OggPageHeader page = pages.Header;
    Console.WriteLine($"serial {page.Serial:X8} seq {page.Sequence} granule {page.Granule} {(page.IsLast ? "EOS" : "")}");
}
```

| `OggPageHeader` member | Meaning |
| --- | --- |
| `Flags` / `IsContinued`, `IsFirst`, `IsLast` | continued packet, beginning and end of stream |
| `Granule` | codec-defined position at the end of the page (−1: no packet ends here) |
| `Serial`, `Sequence` | logical stream and page number (gaps mean loss) |
| `Offset`, `HeaderLength`, `BodyLength`, `PageLength` | where the page is and how big |

## See also

[Vorbis](Vorbis.md) · [Opus](Opus.md) · [FLAC](FLAC.md) · [Matroska](Matroska.md) · [Home](Home.md)
