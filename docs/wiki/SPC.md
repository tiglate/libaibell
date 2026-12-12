# SPC (SNES music)

![Emulation](https://img.shields.io/badge/type-emulation-d97706)
![Library](https://img.shields.io/badge/library-Aibell.Audio.Spc-7c3aed)
![RSN](https://img.shields.io/badge/.rsn%20sets-yes-0891b2)

Plays Super Nintendo music by running the console's sound unit — the SPC700 CPU and the S-DSP — from a saved state.

## At a glance

| | |
| --- | --- |
| **Classes** | `SpcDecoder`, `SpcFile`, `SpcTags`, `RsnArchive` |
| **Entry points** | `SpcDecoder.Open(Stream)`, `SpcDecoder.Open(SpcFile, TimeSpan? length = null)` |
| **Detection** | `AudioContainer.Spc` |
| **Output** | 32 kHz stereo — the S-DSP's native rate |
| **Length** | from the ID666 / xid6 tag (play + fade), else 3 min + 10 s fade |
| **Seeking** | forward runs the emulator on; backward restarts from the saved state |

## Quick start

```csharp
using Aibell.Audio.Spc;

SpcFile spc = SpcFile.Open(File.OpenRead("castle.spc"));
Console.WriteLine($"{spc.Tags.Game} – {spc.Tags.Title} by {spc.Tags.Artist}");
(TimeSpan play, TimeSpan fade) = spc.ResolveLengths();

using SpcDecoder decoder = SpcDecoder.Open(spc);                         // the tag's length
using SpcDecoder loop = SpcDecoder.Open(spc, TimeSpan.FromMinutes(10));  // your own length, no fade
```

## Tags

| `SpcTags` field | Source |
| --- | --- |
| `Title`, `Game`, `Artist`, `Dumper`, `Comments` | ID666 (text or binary layout) |
| `Publisher`, `OstTitle`, `Year`, `DiscNumber`, `TrackNumber` | xid6 extended chunk |

## RSN archives

`.rsn` files are RAR archives holding a game's SPC files. `RsnArchive` lists and extracts them, and builds track URIs such as
`file:///music/game.rsn?entry=song_01.spc`:

```csharp
using FileStream rsn = File.OpenRead("game.rsn");
foreach (string track in RsnArchive.ListTracks(rsn)) Console.WriteLine(track);

rsn.Position = 0;
byte[] bytes = RsnArchive.ReadTrack(rsn, "song_01.spc");
using SpcDecoder fromRsn = SpcDecoder.Open(SpcFile.Parse(bytes));

Uri location = RsnArchive.CreateLocation("/music/game.rsn", "song_01.spc");
RsnArchive.TryParseLocation(location, out string archivePath, out string entry);
```

## The emulated hardware

```mermaid
flowchart LR
    S[SpcFile:<br/>CPU registers,<br/>64 KB RAM,<br/>DSP registers] --> CPU[SPC700 CPU<br/>runs the driver]
    CPU <-->|registers $F2/$F3| DSP[S-DSP]
    DSP --> V[8 BRR voices<br/>Gaussian interpolation<br/>ADSR / GAIN envelopes<br/>pitch modulation, noise]
    V --> E[Echo unit<br/>8-tap FIR]
    E --> O[32 kHz stereo]
    O --> F[fade-out per tag]
```

## Limitations

- No resampling: output is always 32 kHz (resample in your audio pipeline if needed).
- The xid6 timing fields (intro, loop, loop count, end, fade) set the length; muted-voice and mixing-level fields are not applied.
- Seeking backwards replays from the start, so it takes time proportional to the target.

## See also

[RAR](RAR.md) · [MIDI](MIDI.md) · [Home](Home.md)
