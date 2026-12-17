namespace Aibell.Audio.Midi;

/// <summary>
/// Plays a Standard MIDI File as stereo audio: the file is laid out on the sample timeline (tempo map applied) and rendered by the built-in
/// <see cref="MidiSynth"/>, which needs no sound bank. The length is known up front (end of the last track plus a short release tail).
/// Seeking restores the controller state (program, volume, pan, bend, ...) at the target and starts again, from their attack, the notes of
/// melodic parts still held there by a key or the sustain pedal; drum hits before the target are not struck again.
/// </summary>
/// <example>
/// <code language="csharp">
/// SoundFont bank = SoundFont.Load("GeneralUser.sf2"); // optional: omit it for the built-in synthesizer
/// using FileStream file = File.OpenRead("song.mid");
/// using MidiDecoder decoder = MidiDecoder.Open(file, sampleRate: 48000, soundFont: bank);
/// </code>
/// </example>
public sealed class MidiDecoder : IAudioDecoder, IAudioTagSource
{
    /// <summary>The sample rate <see cref="Open"/> renders at when none is given, 44,100 Hz.</summary>
    public const int DefaultSampleRate = 44100;

    private const double TailSeconds = 3.0;

    private readonly MidiSequence sequence;
    private readonly MidiSynth synth;
    private long position;
    private int next;
    private bool disposed;

    private MidiDecoder(MidiFile file, int sampleRate, SoundFont? bank)
    {
        File = file;
        SampleRate = sampleRate;
        sequence = MidiSequence.Build(file, sampleRate);
        synth = new MidiSynth(sampleRate, bank);
        TotalFrames = sequence.Events.Length == 0 ? 0 : sequence.EndFrame + (long)(TailSeconds * sampleRate);
    }

    /// <summary>The parsed MIDI file.</summary>
    public MidiFile File { get; }

    /// <summary>The file's tags (<see cref="MidiFile.Tags"/>): the sequence name, copyright notice and text events, and an RMID file's <c>LIST/INFO</c> chunk.</summary>
    public AudioTags Tags => File.Tags;

    /// <inheritdoc />
    public int SampleRate { get; }

    /// <inheritdoc />
    public int Channels => 2;

    /// <inheritdoc />
    public long TotalFrames { get; }

    /// <summary>True when the bytes start a Standard MIDI File or an RMID file.</summary>
    /// <param name="head">The first bytes of the file; a few dozen are enough.</param>
    /// <returns>True when the bytes match; false says nothing about other formats.</returns>
    public static bool Sniff(ReadOnlySpan<byte> head) => MidiFile.Sniff(head);

    /// <summary>Reads the whole file. Throws <see cref="InvalidDataException"/> for anything that is not a MIDI file.</summary>
    /// <param name="stream">The MIDI file. It is read to the end and not disposed: the caller keeps it.</param>
    /// <param name="sampleRate">The output sample rate, 8,000 to 192,000 Hz.</param>
    /// <param name="soundFont">A SoundFont bank to play the instruments with, or null for the built-in wave-table synthesizer.</param>
    /// <returns>A stereo decoder positioned at the start of the song.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sampleRate"/> is outside 8,000 to 192,000.</exception>
    public static MidiDecoder Open(Stream stream, int sampleRate = DefaultSampleRate, SoundFont? soundFont = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, 8000);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(sampleRate, 192000);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = stream.Read(chunk)) > 0)
        {
            if (buffer.Length + read > MidiFile.MaxFileBytes) throw new InvalidDataException("The MIDI file is too large.");
            buffer.Write(chunk, 0, read);
        }
        return new MidiDecoder(MidiFile.Parse(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)), sampleRate, soundFont);
    }

    /// <inheritdoc />
    public int Read(Span<float> destination, int frames)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (frames <= 0) return 0;
        int wanted = (int)Math.Min(frames, TotalFrames - position);
        if (wanted <= 0) return 0;
        TimedEvent[] events = sequence.Events;
        int done = 0;
        while (done < wanted)
        {
            while (next < events.Length && events[next].Frame <= position) synth.Handle(events[next++]);
            long until = next < events.Length ? events[next].Frame : long.MaxValue;
            int count = (int)Math.Min(wanted - done, until - position);
            synth.Render(destination.Slice(done * 2, count * 2), count);
            position += count;
            done += count;
        }
        return wanted;
    }

    /// <inheritdoc />
    public bool Seek(long frame)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (frame < 0 || frame > TotalFrames) return false;
        synth.Reset();
        TimedEvent[] events = sequence.Events;
        next = 0;
        while (next < events.Length && events[next].Frame < frame) synth.Handle(events[next++], sound: false);
        synth.RestartChasedNotes();
        position = frame;
        return true;
    }

    /// <summary>Marks the decoder disposed; it holds no stream (the file was read when it was made).</summary>
    public void Dispose() => disposed = true;
}
