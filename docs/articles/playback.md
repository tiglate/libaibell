# Playing audio

libaibell **decodes**: it turns a file into float samples. To hear them you hand those samples to the operating system's sound API. This
page gives complete, copy-ready players for **Linux** and **Windows**, from a dependency-free pipe to a native device with pause and seek.

> [!TIP]
> Every example below compiles as is. The ALSA player was run against the test fixtures (mono, stereo and 8-channel files) and the
> `aplay` / `pw-play` command lines were checked with raw float input; the Windows backends (waveOut, NAudio) compile but have not yet been
> run on Windows. They use `AudioDecoders.Open` (see
> [Getting started](getting-started.md#5-open-any-format)), which detects the format and returns the right decoder.

## Choose a backend

| Backend | OS | Extra dependency | Code | Model | Pause / seek |
| --- | --- | --- | --- | --- | :-: |
| [Pipe to `aplay` / `pw-play` / `paplay`](#linux-pipe-to-a-player) | 🐧 Linux | a command-line player (installed almost everywhere) | ~30 lines | push | ✅ |
| [ALSA (`libasound`)](#linux-alsa) | 🐧 Linux | none (`libasound.so.2` ships with every desktop) | ~60 lines | push | ✅ |
| [waveOut (`winmm.dll`)](#windows-waveout) | 🪟 Windows | none | ~110 lines | push | ✅ |
| [NAudio](#windows-naudio) | 🪟 Windows | [NAudio](https://www.nuget.org/packages/NAudio) NuGet package | ~50 lines | pull | ✅ |

```mermaid
flowchart LR
    F[(song.flac)] --> A[AudioDecoders.Open]
    A --> D[IAudioDecoder<br/>float, any channels]
    D --> S[StereoSource<br/>ChannelMixer → stereo]
    S --> P[Player loop<br/>keys: pause / seek]
    P --> K{IPcmSink}
    K --> L1[AlsaSink 🐧]
    K --> L2[PipeSink 🐧]
    K --> W1[WaveOutSink 🪟]
    S -. pulled by .-> W2[NAudio WaveOutEvent 🪟]
```

**Push** backends block in `Write` while the device buffer is full, so a plain loop paces itself. **Pull** backends (NAudio, WASAPI,
most game audio libraries) call *you* from their own thread when they need samples.

## The shared pieces

### StereoSource: any layout to stereo

Decoders return their native channel count. Most sound devices are happiest with stereo, so this adapter mixes mono and surround down with
[`ChannelMixer`](xref:Aibell.Audio.ChannelMixer) and leaves stereo untouched:

```csharp
using Aibell.Audio;

/// Reads a decoder as interleaved stereo float, mixing mono and surround down with ChannelMixer.
public sealed class StereoSource(IAudioDecoder decoder)
{
    private readonly ChannelMixer? mixer = decoder.Channels == 2 ? null : new ChannelMixer(decoder.Channels, decoder.ChannelMask);
    private float[] scratch = [];

    public int SampleRate => decoder.SampleRate;

    /// Fills stereo with up to frames frames; returns the frames written, 0 at the end.
    public int Read(Span<float> stereo, int frames)
    {
        if (mixer is null) return decoder.Read(stereo, frames);
        if (scratch.Length < frames * decoder.Channels) scratch = new float[frames * decoder.Channels];
        int read = decoder.Read(scratch, frames);
        mixer.ToStereo(scratch, stereo, read);
        return read;
    }
}
```

> [!NOTE]
> To keep 5.1 or 7.1 discrete, open the device with `decoder.Channels` channels instead. The decoders output **WAVE channel order**
> (FL FR FC LFE BL BR SL SR), which is what Windows expects; ALSA's default order is FL FR RL RR FC LFE, so reorder for it — see
> [Architecture](architecture.md).

### IPcmSink and the player loop

A sink is anything that takes interleaved stereo float and blocks while it is full. The player reads 2048-frame chunks, feeds the sink,
and polls the keyboard between chunks: **Space** pauses, **←/→** seek five seconds with
[`IAudioDecoder.Seek`](xref:Aibell.Audio.IAudioDecoder.Seek(System.Int64)), **Q** quits.

```csharp
/// A sound device that takes interleaved stereo float frames and blocks while its buffer is full.
public interface IPcmSink : IDisposable
{
    void Write(ReadOnlySpan<float> stereo);
    void Drain();
}
```

```csharp
using Aibell.Audio;

/// Plays a decoder into a sink, with keys: Space pauses, ←/→ seek 5 s, Q quits.
public static class Player
{
    public static void Run(IAudioDecoder decoder, IPcmSink sink)
    {
        const int Chunk = 2048;
        StereoSource source = new(decoder);
        float[] buffer = new float[Chunk * 2];
        long position = 0;
        bool paused = false;

        while (true)
        {
            while (!Console.IsInputRedirected && Console.KeyAvailable)
            {
                switch (Console.ReadKey(intercept: true).Key)
                {
                    case ConsoleKey.Spacebar: paused = !paused; break;
                    case ConsoleKey.LeftArrow: position = SeekBy(decoder, position, -5); break;
                    case ConsoleKey.RightArrow: position = SeekBy(decoder, position, +5); break;
                    case ConsoleKey.Q or ConsoleKey.Escape: return;
                }
            }
            if (paused) { Thread.Sleep(50); continue; }

            int frames = source.Read(buffer, Chunk);
            if (frames == 0) break;
            sink.Write(buffer.AsSpan(0, frames * 2));
            position += frames;
            Console.Write($"\r{Time(position, decoder.SampleRate)} / {Time(decoder.TotalFrames, decoder.SampleRate)}   ");
        }
        sink.Drain();
        Console.WriteLine();
    }

    private static long SeekBy(IAudioDecoder decoder, long position, int seconds)
    {
        long target = Math.Max(0, position + (long)seconds * decoder.SampleRate);
        if (decoder.TotalFrames >= 0) target = Math.Min(target, decoder.TotalFrames);
        return decoder.Seek(target) ? target : position;
    }

    private static string Time(long frames, int rate) =>
        frames < 0 ? "--:--" : TimeSpan.FromSeconds((double)frames / rate).ToString(@"m\:ss");
}
```

```mermaid
sequenceDiagram
    participant U as Keyboard
    participant P as Player
    participant D as Decoder
    participant S as Sink (device)
    loop until Read returns 0
        U-->>P: key? (Space / ← → / Q)
        P->>D: Read(buffer, 2048)
        D-->>P: frames
        P->>S: Write(frames) — blocks while full
    end
    P->>S: Drain() — wait for the tail to play
```

## Linux: pipe to a player

No native code at all: start `aplay` (ALSA), `pw-play` (PipeWire) or `paplay` (PulseAudio) and write raw 32-bit float PCM into its
standard input. The pipe blocks when the player's buffer is full, which paces the loop.

```csharp
using System.Diagnostics;
using System.Runtime.InteropServices;

/// Linux without native code: streams raw float PCM into aplay, pw-play or paplay.
public sealed class PipeSink : IPcmSink
{
    private readonly Process process;
    private readonly Stream input;

    public PipeSink(int sampleRate, string player = "aplay")
    {
        string arguments = player switch
        {
            "aplay" => $"-q -t raw -f FLOAT_LE -c 2 -r {sampleRate} -",
            "pw-play" => $"--format f32 --channels 2 --rate {sampleRate} -",
            "paplay" => $"--raw --format=float32le --channels=2 --rate={sampleRate}",
            _ => throw new ArgumentException($"Unknown player {player}.", nameof(player)),
        };
        process = Process.Start(new ProcessStartInfo(player, arguments) { RedirectStandardInput = true, UseShellExecute = false })
            ?? throw new IOException($"Could not start {player}.");
        input = process.StandardInput.BaseStream;
    }

    public void Write(ReadOnlySpan<float> stereo) => input.Write(MemoryMarshal.AsBytes(stereo)); // blocks while the player's buffer is full

    public void Drain()
    {
        input.Close();          // end of stream: the player plays what it has and exits
        process.WaitForExit();
    }

    public void Dispose()
    {
        if (!process.HasExited) process.Kill();
        process.Dispose();
    }
}
```

| Player | Package (Debian/Ubuntu · Fedora · Arch) | Raw float arguments |
| --- | --- | --- |
| `aplay` | `alsa-utils` · `alsa-utils` · `alsa-utils` | `-t raw -f FLOAT_LE -c 2 -r 48000 -` |
| `pw-play` | `pipewire-bin` · `pipewire-utils` · `pipewire` | `--format f32 --channels 2 --rate 48000 -` |
| `paplay` | `pulseaudio-utils` · `pulseaudio-utils` · `libpulse` | `--raw --format=float32le --channels=2 --rate=48000` |

> [!WARNING]
> Seeking and pausing work, but the player keeps up to its own buffer (a fraction of a second) of already-written audio, so the change is
> heard after that delay. Use the ALSA sink for tighter control.

## Linux: ALSA

`libasound.so.2` is on every Linux desktop, and on PipeWire or PulseAudio systems its `default` device is routed to them. Five calls are
enough: open, `snd_pcm_set_params` (format, channels, rate, latency), `snd_pcm_writei` in a loop, `snd_pcm_drain`, close.
`snd_pcm_recover` handles the underrun that a pause causes.

```csharp
using System.Runtime.InteropServices;

/// Linux: plays through ALSA's libasound (also routed to PipeWire or PulseAudio by their ALSA plugins).
public sealed partial class AlsaSink : IPcmSink
{
    private const int PlaybackStream = 0, FloatLittleEndian = 14, InterleavedAccess = 3;
    private nint pcm;

    public AlsaSink(int sampleRate, string device = "default")
    {
        Check(snd_pcm_open(out pcm, device, PlaybackStream, 0), "open");
        Check(snd_pcm_set_params(pcm, FloatLittleEndian, InterleavedAccess, 2, (uint)sampleRate, 1, 100_000), "configure");
    }

    public unsafe void Write(ReadOnlySpan<float> stereo)
    {
        fixed (float* data = stereo)
        {
            long frames = stereo.Length / 2, done = 0;
            while (done < frames)
            {
                nint written = snd_pcm_writei(pcm, data + done * 2, (nint)(frames - done));
                if (written < 0) Check(snd_pcm_recover(pcm, (int)written, 1), "write"); // underrun after a pause: recover and retry
                else done += written;
            }
        }
    }

    public void Drain() => snd_pcm_drain(pcm);

    public void Dispose()
    {
        if (pcm != 0) snd_pcm_close(pcm);
        pcm = 0;
    }

    private static void Check(int error, string what)
    {
        if (error < 0) throw new IOException($"ALSA could not {what}: {Marshal.PtrToStringUTF8(snd_strerror(error))}");
    }

    [LibraryImport("libasound.so.2", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int snd_pcm_open(out nint pcm, string name, int stream, int mode);
    [LibraryImport("libasound.so.2")]
    private static partial int snd_pcm_set_params(nint pcm, int format, int access, uint channels, uint rate, int softResample, uint latencyUs);
    [LibraryImport("libasound.so.2")]
    private static unsafe partial nint snd_pcm_writei(nint pcm, void* buffer, nint frames);
    [LibraryImport("libasound.so.2")]
    private static partial int snd_pcm_recover(nint pcm, int error, int silent);
    [LibraryImport("libasound.so.2")]
    private static partial int snd_pcm_drain(nint pcm);
    [LibraryImport("libasound.so.2")]
    private static partial int snd_pcm_close(nint pcm);
    [LibraryImport("libasound.so.2")]
    private static partial nint snd_strerror(int error);
}
```

> [!IMPORTANT]
> The sink uses `unsafe` code and `LibraryImport`; add `<AllowUnsafeBlocks>true</AllowUnsafeBlocks>` to your project. Pass a device such
> as `"hw:0,0"`, `"plughw:1"` or `"null"` (silent, handy in tests) instead of `"default"` to choose an output.

## Windows: waveOut

The classic `winmm.dll` API is on every Windows version, needs no package and resamples for you. Four buffers of 4096 frames circulate:
fill one, `waveOutWrite` it, and wait on an event when all four are still playing. The headers and sample memory are allocated with
`NativeMemory` because the driver keeps pointers to them.

> [!IMPORTANT]
> Like the ALSA sink, this one uses `unsafe` code and `LibraryImport`: add `<AllowUnsafeBlocks>true</AllowUnsafeBlocks>` to your project.

```csharp
using System.Runtime.InteropServices;

/// Windows without packages: plays through the waveOut API of winmm.dll, with four ~90 ms buffers in flight.
public sealed unsafe partial class WaveOutSink : IPcmSink
{
    private const int BufferCount = 4, FramesPerBuffer = 4096;
    private const uint WaveMapper = uint.MaxValue, CallbackEvent = 0x0005_0000, Done = 0x1, Prepared = 0x2;

    private readonly AutoResetEvent bufferDone = new(false);
    private readonly WaveHeader* headers;
    private readonly float* samples;
    private nint device;
    private int next, filled;

    public WaveOutSink(int sampleRate)
    {
        WaveFormat format = new()
        {
            FormatTag = 3, Channels = 2, SamplesPerSec = (uint)sampleRate, BitsPerSample = 32, BlockAlign = 8,
            AvgBytesPerSec = (uint)sampleRate * 8,
        };
        Check(waveOutOpen(out device, WaveMapper, &format, bufferDone.SafeWaitHandle.DangerousGetHandle(), 0, CallbackEvent), "open");
        headers = (WaveHeader*)NativeMemory.AllocZeroed(BufferCount, (nuint)sizeof(WaveHeader));   // the driver keeps these pointers:
        samples = (float*)NativeMemory.AllocZeroed(BufferCount * FramesPerBuffer * 2, sizeof(float)); // they must never move
        for (int i = 0; i < BufferCount; i++)
        {
            headers[i].Data = (nint)(samples + i * FramesPerBuffer * 2);
            headers[i].Flags = Done; // free to fill
        }
    }

    public void Write(ReadOnlySpan<float> stereo)
    {
        while (!stereo.IsEmpty)
        {
            WaveHeader* header = &headers[next];
            while ((Volatile.Read(ref header->Flags) & Done) == 0) bufferDone.WaitOne(); // the device still plays it
            if ((header->Flags & Prepared) != 0) waveOutUnprepareHeader(device, header, (uint)sizeof(WaveHeader));

            int count = Math.Min(stereo.Length, FramesPerBuffer * 2 - filled);
            stereo[..count].CopyTo(new Span<float>((float*)header->Data + filled, count));
            stereo = stereo[count..];
            filled += count;
            if (filled == FramesPerBuffer * 2) Submit();
        }
    }

    public void Drain()
    {
        if (filled > 0) Submit();
        for (int i = 0; i < BufferCount; i++)
            while ((Volatile.Read(ref headers[i].Flags) & Done) == 0) bufferDone.WaitOne();
    }

    private void Submit()
    {
        WaveHeader* header = &headers[next];
        header->BufferLength = (uint)(filled * sizeof(float));
        header->Flags = 0;
        Check(waveOutPrepareHeader(device, header, (uint)sizeof(WaveHeader)), "prepare");
        Check(waveOutWrite(device, header, (uint)sizeof(WaveHeader)), "write");
        filled = 0;
        next = (next + 1) % BufferCount;
    }

    public void Dispose()
    {
        if (device == 0) return;
        waveOutReset(device);
        for (int i = 0; i < BufferCount; i++)
            if ((headers[i].Flags & Prepared) != 0) waveOutUnprepareHeader(device, &headers[i], (uint)sizeof(WaveHeader));
        waveOutClose(device);
        device = 0;
        NativeMemory.Free(headers);
        NativeMemory.Free(samples);
        bufferDone.Dispose();
    }

    private static void Check(int result, string what)
    {
        if (result != 0) throw new IOException($"waveOut could not {what} (MMRESULT {result}).");
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort FormatTag, Channels;
        public uint SamplesPerSec, AvgBytesPerSec;
        public ushort BlockAlign, BitsPerSample, Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        public nint Data;
        public uint BufferLength, BytesRecorded;
        public nint User;
        public uint Flags, Loops;
        public nint Next, Reserved;
    }

    [LibraryImport("winmm.dll")] private static partial int waveOutOpen(out nint device, uint id, WaveFormat* format, nint callback, nint instance, uint flags);
    [LibraryImport("winmm.dll")] private static partial int waveOutPrepareHeader(nint device, WaveHeader* header, uint size);
    [LibraryImport("winmm.dll")] private static partial int waveOutUnprepareHeader(nint device, WaveHeader* header, uint size);
    [LibraryImport("winmm.dll")] private static partial int waveOutWrite(nint device, WaveHeader* header, uint size);
    [LibraryImport("winmm.dll")] private static partial int waveOutReset(nint device);
    [LibraryImport("winmm.dll")] private static partial int waveOutClose(nint device);
}
```

```mermaid
stateDiagram-v2
    [*] --> Free: allocated (WHDR_DONE)
    Free --> Filling: Write copies samples
    Filling --> Queued: full → prepare + waveOutWrite
    Queued --> Free: device finished (WHDR_DONE, event set)
    Free --> [*]: Dispose → reset, unprepare, close
```

## Windows: NAudio

[NAudio](https://github.com/naudio/NAudio) is the most common .NET audio library on Windows. It **pulls** samples through an
`ISampleProvider` from a background thread, so the adapter takes a lock to make seeking from the UI thread safe.

```bash
dotnet add package NAudio
```

```csharp
using Aibell.Audio;
using NAudio.Wave;

/// Windows with NAudio: the device pulls samples from the decoder on its own thread.
public sealed class DecoderSampleProvider(IAudioDecoder decoder) : ISampleProvider
{
    private readonly StereoSource source = new(decoder);
    private readonly Lock gate = new();

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(decoder.SampleRate, 2);

    public int Read(float[] buffer, int offset, int count)
    {
        lock (gate) return source.Read(buffer.AsSpan(offset, count), count / 2) * 2; // 0 ends playback
    }

    /// Seeks from any thread; the lock keeps it off the decoder while the device is reading.
    public bool Seek(TimeSpan time)
    {
        lock (gate) return decoder.Seek((long)(time.TotalSeconds * decoder.SampleRate));
    }
}

public static class NAudioPlayer
{
    public static void Play(string path)
    {
        using IAudioDecoder decoder = AudioDecoders.Open(path);
        DecoderSampleProvider provider = new(decoder);
        using WaveOutEvent output = new() { DesiredLatency = 200 };
        output.Init(provider);
        output.Play();
        while (output.PlaybackState != PlaybackState.Stopped)
        {
            if (Console.KeyAvailable)
            {
                ConsoleKey key = Console.ReadKey(intercept: true).Key;
                if (key == ConsoleKey.Spacebar)
                {
                    if (output.PlaybackState == PlaybackState.Playing) output.Pause(); else output.Play();
                }
                else if (key == ConsoleKey.Home) provider.Seek(TimeSpan.Zero);
                else if (key is ConsoleKey.Q or ConsoleKey.Escape) output.Stop();
            }
            Thread.Sleep(50);
        }
    }
}
```

> [!TIP]
> Swap `WaveOutEvent` for `WasapiOut` for lower latency or exclusive mode, and give `CreateIeeeFloatWaveFormat` `decoder.Channels`
> (dropping `StereoSource`) for discrete surround output.

## Putting it together

A console player that picks the native backend for the OS, or the one named on the command line:

```csharp
using Aibell.Audio;

// play <file> [alsa|aplay|pw-play|paplay|waveout|naudio] [device]
string path = args[0];
string backend = args.Length > 1 ? args[1] : OperatingSystem.IsWindows() ? "waveout" : "alsa";
if (backend == "naudio") { NAudioPlayer.Play(path); return; }

using IAudioDecoder decoder = AudioDecoders.Open(path);
Console.WriteLine($"{Path.GetFileName(path)}: {decoder.SampleRate} Hz, {decoder.Channels} ch  [Space] pause  [←/→] seek  [Q] quit");
using IPcmSink sink = backend switch
{
    "alsa" => new AlsaSink(decoder.SampleRate, args.Length > 2 ? args[2] : "default"),
    "waveout" => new WaveOutSink(decoder.SampleRate),
    _ => new PipeSink(decoder.SampleRate, backend),
};
Player.Run(decoder, sink);
```

```bash
dotnet run -- song.flac            # ALSA on Linux, waveOut on Windows
```

```bash
dotnet run -- song.opus pw-play    # through PipeWire's command-line player
```

```bash
dotnet run -- song.mid naudio      # Windows, through NAudio
```

## Other options

| Library | Platforms | Notes |
| --- | --- | --- |
| [Silk.NET OpenAL](https://github.com/dotnet/Silk.NET) / OpenAL Soft | Windows, Linux, macOS | queue float buffers on a source; cross-platform |
| [PortAudio](https://www.portaudio.com/) bindings | Windows, Linux, macOS | blocking or callback streams |
| [SDL3](https://www.libsdl.org/) audio streams | Windows, Linux, macOS | `SDL_PutAudioStreamData` with float samples |
| [ManagedBass](https://github.com/ManagedBass/ManagedBass) | Windows, Linux, macOS | bindings to the BASS library (its own licence) |

All of them take the same thing the sinks above take: interleaved float frames at `decoder.SampleRate`.

## Streams whose format changes

A chained Ogg Vorbis file can change sample rate or channel count from one link to the next, and a LOAS/LATM broadcast can change its AAC
configuration (stereo to 5.1 when a film starts). By default the decoder converts every part to the first one's format, so the loops above
need nothing more. A player that would rather reopen its device at each change asks for
the links in their own format before it starts reading, and treats a `Read` that returns 0 with a new `FormatVersion` as a change rather
than the end:

```csharp
using IAudioDecoder decoder = AudioDecoders.Open(File.OpenRead(path));
bool follows = decoder.FollowFormatChanges(); // false for every format whose output cannot change
while (true)
{
    float[] buffer = new float[2048 * decoder.Channels];
    int version = decoder.FormatVersion;
    // Open the device at decoder.SampleRate and decoder.Channels here.
    int frames;
    while ((frames = decoder.Read(buffer, 2048)) > 0)
    {
        // Play buffer[..(frames * decoder.Channels)].
    }
    if (decoder.FormatVersion == version) break; // the end of the stream
}
```

## See also

- [Getting started](getting-started.md) — opening files and the ownership rules
- [Recipes](recipes.md) — WAV export, downmixing, background decoding
- [Architecture](architecture.md) — channel order, seeking, gapless playback
