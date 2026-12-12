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
| **Seeking** | restores controller state (program, volume, pan, bend…) at the target |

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
| Pitch bend with its range (RPN 0) | ✅ |
| Reverb (CC 91) and chorus (CC 93) sends | ✅ |
| All notes off, all sound off, reset controllers | ✅ |
| General MIDI System On SysEx | ✅ |
| GS / XG SysEx, NRPN, fine/coarse tuning RPNs | ❌ |
| Sostenuto, soft pedal, portamento | ❌ |

## SoundFont support

- SoundFont 2.00–2.04, 16- and 24-bit samples (`sm24`).
- SoundFont 3 (FluidSynth's format note): mono Ogg Vorbis samples, decoded when the bank loads.
- Generators and modulators with preset / instrument / global-zone precedence; resonant low-pass filter, volume and modulation
  envelopes, vibrato and modulation LFOs, 4-point interpolation with loops.
- Every index, offset and size is validated: banks are untrusted input.

## Limitations

- ROM samples, and compressed SoundFont 3 samples in other codecs or with more than one channel, are skipped with their zones.
- DLS banks and XMF/RMI-embedded banks are not read.
- Notes already sounding at a seek target are not restarted.

## See also

[Vorbis](Vorbis.md) · [SPC](SPC.md) · [Home](Home.md)
