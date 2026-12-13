# libaibell

libaibell reads audio formats and containers in C# and returns interleaved floating-point PCM samples. It targets .NET 10 and includes all libaibell assemblies, including the automatic decoder dispatcher.

```csharp
using Aibell.Audio;

using IAudioDecoder decoder = AudioDecoders.Open("song.flac");
float[] buffer = new float[4096 * decoder.Channels];
int framesRead = decoder.Read(buffer, 4096);
```

See the [getting started guide](https://github.com/tiglate/libaibell/blob/main/docs/articles/getting-started.md) for supported formats, seeking, and playback.
