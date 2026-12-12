# API reference

Every public type and member of libaibell, generated from the XML documentation comments in the source.

## Namespaces

| Namespace | Assembly | Start with |
| --- | --- | --- |
| <xref:Aibell.Audio> | `Aibell.Audio.Core` | <xref:Aibell.Audio.IAudioDecoder>, <xref:Aibell.Audio.AudioSniffer>, <xref:Aibell.Audio.ChannelMixer> |
| <xref:Aibell.Audio.Wav> | `Aibell.Audio.Wav` | <xref:Aibell.Audio.Wav.WavDecoder> |
| <xref:Aibell.Audio.Aiff> | `Aibell.Audio.Aiff` | <xref:Aibell.Audio.Aiff.AiffDecoder> |
| <xref:Aibell.Audio.Flac> | `Aibell.Audio.Flac` | <xref:Aibell.Audio.Flac.FlacDecoder>, <xref:Aibell.Audio.Flac.OggFlacDecoder> |
| <xref:Aibell.Audio.Alac> | `Aibell.Audio.Alac` | <xref:Aibell.Audio.Alac.AlacDecoder> |
| <xref:Aibell.Audio.Tta> | `Aibell.Audio.Tta` | <xref:Aibell.Audio.Tta.TtaDecoder> |
| <xref:Aibell.Audio.Mp3> | `Aibell.Audio.Mp3` | <xref:Aibell.Audio.Mp3.Mp3Decoder> |
| <xref:Aibell.Audio.Aac> | `Aibell.Audio.Aac` | <xref:Aibell.Audio.Aac.Mp4AacDecoder>, <xref:Aibell.Audio.Aac.AacDecoder>, <xref:Aibell.Audio.Aac.AacStreamInspector> |
| <xref:Aibell.Audio.Opus> | `Aibell.Audio.Opus` | <xref:Aibell.Audio.Opus.OggOpusDecoder>, <xref:Aibell.Audio.Opus.Mp4OpusDecoder> |
| <xref:Aibell.Audio.Vorbis> | `Aibell.Audio.Vorbis` | <xref:Aibell.Audio.Vorbis.VorbisDecoder> |
| <xref:Aibell.Audio.Wma> | `Aibell.Audio.Wma` | <xref:Aibell.Audio.Wma.WmaDecoder> |
| <xref:Aibell.Audio.Dsd> | `Aibell.Audio.Dsd` | <xref:Aibell.Audio.Dsd.DsfDecoder>, <xref:Aibell.Audio.Dsd.DffDecoder> |
| <xref:Aibell.Audio.Matroska> | `Aibell.Audio.Matroska` | <xref:Aibell.Audio.Matroska.MatroskaDecoder>, <xref:Aibell.Audio.Matroska.MatroskaTags>, <xref:Aibell.Audio.Matroska.MatroskaTagWriter> |
| <xref:Aibell.Audio.Ogg> | `Aibell.Audio.Ogg` | <xref:Aibell.Audio.Ogg.OggPacketReader>, <xref:Aibell.Audio.Ogg.OggPageReader> |
| <xref:Aibell.Audio.Midi> | `Aibell.Audio.Midi` | <xref:Aibell.Audio.Midi.MidiDecoder>, <xref:Aibell.Audio.Midi.SoundFont> |
| <xref:Aibell.Audio.Spc> | `Aibell.Audio.Spc` | <xref:Aibell.Audio.Spc.SpcDecoder>, <xref:Aibell.Audio.Spc.SpcFile>, <xref:Aibell.Audio.Spc.RsnArchive> |
| <xref:Aibell.Audio.Cdda> | `Aibell.Audio.Cdda` | <xref:Aibell.Audio.Cdda.CddaDecoder>, <xref:Aibell.Audio.Cdda.CdAudioReader> |
| <xref:Aibell.Archive.Rar> | `Aibell.Archive.Rar` | <xref:Aibell.Archive.Rar.RarArchive> |

> [!TIP]
> Most applications only need `IAudioDecoder` and the `Open` method of each format's decoder. See [Getting started](../articles/getting-started.md).
