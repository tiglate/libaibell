# MIDI

![Synthesis](https://img.shields.io/badge/type-synthesis-d97706)
![Library](https://img.shields.io/badge/library-Aibell.Audio.Midi-7c3aed)
![SoundFont](https://img.shields.io/badge/SoundFont-2.04%20%7C%203-0891b2)

Renders Standard MIDI Files to stereo audio, with a built-in General MIDI synthesizer that needs no sound bank, or with any SoundFont 2 or
SoundFont 3 bank.

## At a glance

| | |
| --- | --- |
| **Classes** | `MidiDecoder`, `MidiFile`, `SoundFont` |
| **Entry point** | `MidiDecoder.Open(Stream, int sampleRate = 44100, SoundFont? soundFont = null)` |
| **Detection** | `AudioContainer.Midi` (plain SMF or RIFF RMID) |
| **File formats** | SMF types 0, 1 and 2, running status, SMPTE and PPQ timing, tempo map |
| **Output** | stereo float at any rate from 8 to 192 kHz |
| **Length** | known up front: the last event plus a 3 s release tail |
| **Seeking** | restores controller state (program, volume, pan, bend…) at the target and restarts held notes |

## Two ways to play

| | Built-in synthesizer | SoundFont bank |
| --- | --- | --- |
| **Setup** | nothing | `SoundFont.Load("bank.sf2")` |
| **Sound** | General MIDI style wave-table timbres | whatever the bank holds |
| **Voices** | 64 pitched + 24 drum | per bank zones |
| **Effects** | reverb and chorus sends (CC 91/93), peak limiter | same bus |
| **Size** | a few KB of tables | the bank (up to 1.5 GB of samples) |

## Quick start

```csharp
using Aibell.Audio.Midi;

using FileStream file = File.OpenRead("song.mid");
using MidiDecoder builtIn = MidiDecoder.Open(file);
Console.WriteLine($"format {builtIn.File.Format}, {builtIn.File.TrackCount} tracks, \"{builtIn.File.Title}\"");

SoundFont bank = SoundFont.Load("GeneralUser.sf2");
Console.WriteLine($"{bank.Name}: {bank.PresetCount} presets");
file.Position = 0;
using MidiDecoder sampled = MidiDecoder.Open(file, sampleRate: 48000, soundFont: bank);
```

> [!NOTE]
> `MidiDecoder.Open` reads the whole file into memory and does **not** take ownership of the stream. A `SoundFont` can be shared by
> several decoders.

## Rendering pipeline

```mermaid
flowchart LR
    F[MidiFile<br/>tracks, ticks] --> S[MidiSequence<br/>tempo map → sample timeline]
    S --> Y[MidiSynth<br/>16 channels]
    B[(SoundFont<br/>optional)] -.-> Y
    Y --> V[Voices:<br/>wave tables or<br/>SoundFont zones]
    V --> FX[Reverb + chorus bus]
    FX --> L[Peak limiter]
    L --> O[stereo float]
```

Rendering is **deterministic**: the same file gives the same samples however you split your `Read` calls.

## What the synthesizer understands

| Message | Supported |
| --- | :-: |
| Note on / off, velocity | ✅ |
| Program change, bank select (MSB/LSB) | ✅ (bank select is used by SoundFont presets) |
| Modulation, volume, expression, pan, sustain pedal | ✅ |
| Sostenuto (CC 66): holds the notes whose keys are down when it goes down | ✅ |
| Portamento on/off, time and control (CC 65, 5 and 84) | ✅ |
| Pitch bend with its range (RPN 0), channel fine and coarse tuning (RPN 1 and 2) | ✅ |
| Reverb (CC 91) and chorus (CC 93) sends | ✅ |
| All notes off, all sound off, reset controllers | ✅ |
| GM System On / Off, GM2 System On, Master Volume (universal SysEx) | ✅ |
| GS Reset, GS Use For Rhythm Part (any channel as a drum part) | ✅ |
| XG System On, XG Master Volume, Transpose and Tune, XG Part Mode (drum parts) | ✅ |
| GS master volume, key shift, pan and tune; other GS / XG parameters | ❌ |
| NRPN (ignored; data entry after an NRPN changes nothing), soft pedal | ❌ |

GS messages need a correct Roland checksum: one that fails is ignored, as a Roland module ignores it. A drum part plays the synthesizer's
drums, or bank 128 of a SoundFont; Master Transpose moves pitched parts and leaves drum parts alone. A GS, XG or GM reset puts every part
and master setting back to its power-on value.

Portamento glides in a straight line in pitch. Its time follows CC 5 through the glide times John Novak measured on GS and XG modules, as
quoted in a comment of FluidSynth's `fluid_chan.c`, with straight lines between them; FluidSynth's own curve fit and its scaling by the
interval are not used. Reset All Controllers lifts the pedals and turns portamento off (MMA RP-015). After a seek, the notes that are still
held at the target, by their keys, the sustain pedal or the sostenuto pedal, start again at their own pitch; drum hits are not struck
again.

## SoundFont support

- SoundFont 2.00–2.04, 16- and 24-bit samples (`sm24`).
- SoundFont 3 (FluidSynth's format note): mono Ogg Vorbis samples, decoded when the bank loads.
- Generators and modulators with preset / instrument / global-zone precedence; resonant low-pass filter, volume and modulation
  envelopes, vibrato and modulation LFOs, 4-point interpolation with loops.
- Every index, offset and size is validated: banks are untrusted input.

## Tags

`MidiDecoder` is an `IAudioTagSource`: the title is the sequence name (the first track's name meta event), the copyright the first
copyright notice, and the comment the first track's text events, one per line. An RMID file's `LIST/INFO` chunk fills the gaps (`INAM`,
`IART`, `IPRD`, `IGNR`, `ICMT`, `ICOP`, `ICRD`). Lyric events are timed syllables and are not read.

## Limitations

- ROM samples, and compressed SoundFont 3 samples in other codecs or with more than one channel, are skipped with their zones.
- DLS banks and XMF/RMI-embedded banks are not read.
- After a seek, notes held at the target start again from their attack rather than from where they were. Drum hits before the target are
  not struck again.
- GS master volume, key shift, pan and tune are not read: no published GS parameter table was available to write them from.

## See also

[Vorbis](Vorbis.md) · [SPC](SPC.md) · [Home](Home.md)
