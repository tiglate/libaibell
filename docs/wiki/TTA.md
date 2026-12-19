# TTA (True Audio)

![Lossless](https://img.shields.io/badge/type-lossless-059669)
![Library](https://img.shields.io/badge/library-Aibell.Audio.Tta-7c3aed)
![Passwords](https://img.shields.io/badge/password--protected-yes-0891b2)

TTA1 lossless audio, simple and password-protected, from the TTA1 specification.

## At a glance

| | |
| --- | --- |
| **Class** | `Aibell.Audio.Tta.TtaDecoder` |
| **Entry point** | `TtaDecoder.Open(Stream, string? password = null)` |
| **Detection** | `AudioContainer.Tta` (after any ID3v2 tag) |
| **Bit depth** | 16–24 bits |
| **Seeking** | exact, no pre-roll — frames (~1.045 s) decode on their own |
| **Integrity** | CRC-32 of header, seek table and every frame |

## Quick start

```csharp
using Aibell.Audio.Tta;

using TtaDecoder tta = TtaDecoder.Open(File.OpenRead("song.tta"));
Console.WriteLine($"{tta.Header.BitsPerSample}-bit, {tta.Header.FrameCount} frames, seekable: {tta.CanSeek}");
```

## Password-protected files

Protected files (format 2) need their password. Without it, or with a wrong one, `Open` throws `AudioPasswordException`:

```csharp
try
{
    using TtaDecoder tta = TtaDecoder.Open(File.OpenRead("secret.tta"), password);
}
catch (AudioPasswordException e)
{
    Console.WriteLine(e.WrongPassword ? "Wrong password." : "Password needed.");
}
```

```mermaid
sequenceDiagram
    participant App
    participant Open as TtaDecoder.Open
    App->>Open: stream, password = null
    Open-->>App: AudioPasswordException (WrongPassword = false)
    App->>App: ask the user
    App->>Open: stream, "secret"
    Open->>Open: try the spec's key, then the raw UTF-8 key
    alt first frame's CRC matches
        Open-->>App: TtaDecoder
    else
        Open-->>App: AudioPasswordException (WrongPassword = true)
    end
```

> [!TIP]
> For passwords with non-ASCII characters both the specification's key normalization and the raw UTF-8 bytes (which FFmpeg uses) are
> tried, so files protected by either tool play.

## Damage handling

| Situation | Behaviour |
| --- | --- |
| A frame's CRC fails | It plays as silence; `DamagedFrames` counts it. |
| The seek table's CRC fails | The file plays from the start, but `CanSeek` is false. |
| The header is damaged | `InvalidDataException`. |

## Lower-level API

`TtaHeader` parses the 22-byte header; `TtaFrameDecoder` decodes single frames (used by Matroska's `A_TTA1`) and reports a
`TtaFrameResult` (`Ok`, `CrcMismatch`, `Truncated`).

## Tags

`Tags` holds the leading ID3v2 tag (clause 4.1), with gaps filled from the tags at the end of the file: an appended ID3v2.4 tag, APEv2, Lyrics3 and ID3v1.

## Limitations

- Only TTA1 is supported (TTA2 never shipped).

## See also

[Matroska](Matroska.md) (A_TTA1) · [Home](Home.md)
