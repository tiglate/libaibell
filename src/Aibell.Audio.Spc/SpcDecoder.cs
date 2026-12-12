namespace Aibell.Audio.Spc;

/// <summary>
/// Plays an SPC file by running its saved SNES sound unit (SPC700 CPU and S-DSP) and returning the DSP's 32 kHz stereo output. The
/// emulation never ends by itself, so the length comes from the file's tag: the play time followed by the fade-out (a default is used
/// when the tag has none). Seeking forward keeps running the emulator; seeking back restarts it from the saved state.
/// </summary>
/// <example>
/// <code language="csharp">
/// SpcFile spc = SpcFile.Open(File.OpenRead("castle.spc"));
/// Console.WriteLine($"{spc.Tags.Game}: {spc.Tags.Title}");
/// using SpcDecoder decoder = SpcDecoder.Open(spc, TimeSpan.FromMinutes(2)); // or null for the tag's length
/// </code>
/// </example>
public sealed class SpcDecoder : IAudioDecoder, IAudioTagSource
{
    /// <summary>The S-DSP's output rate, 32,000 Hz; the decoder does not resample.</summary>
    public const int NativeSampleRate = SpcDsp.SampleRate;

    private const float Scale = 1f / 32768f;

    private readonly SpcFile file;
    private readonly Spc700 machine = new();
    private readonly long playFrames;
    private readonly long fadeFrames;
    private long position;
    private bool disposed;

    private SpcDecoder(SpcFile file, TimeSpan? length)
    {
        this.file = file;
        (TimeSpan play, TimeSpan fade) = length is { } forced ? (forced, TimeSpan.Zero) : file.ResolveLengths();
        playFrames = (long)(play.TotalSeconds * NativeSampleRate);
        fadeFrames = (long)(fade.TotalSeconds * NativeSampleRate);
        TotalFrames = playFrames + fadeFrames;
        machine.Load(file);
        MutedVoices = file.MutedVoices;
    }

    /// <summary>
    /// The voices left out of the output, one bit per voice (bit 0 = voice 0). It starts as the xid6 muted-voices field
    /// (<see cref="SpcFile.MutedVoices"/>) and can be changed at any time, for example to solo one voice; muted voices keep running, so
    /// unmuting one brings it back in time.
    /// </summary>
    public byte MutedVoices
    {
        get => (byte)machine.Dsp.MutedVoices;
        set => machine.Dsp.MutedVoices = value;
    }

    /// <summary>The file being played.</summary>
    public SpcFile File => file;

    /// <summary>
    /// The ID666 and xid6 fields as library-wide tags: the song title, the artist, the game (or the official soundtrack title) as the album,
    /// the comments, year, disc and track. <see cref="SpcFile.Tags"/> has every field, the dumper and publisher included.
    /// </summary>
    public AudioTags Tags => tags ??= TagsOf(file.Tags);

    private AudioTags? tags;

    private static AudioTags TagsOf(SpcTags spc)
    {
        AudioTags tags = new()
        {
            Title = spc.Title,
            Artists = spc.Artist is null ? [] : [spc.Artist],
            Album = spc.OstTitle ?? spc.Game,
            Comment = spc.Comments,
            Year = spc.Year,
            Date = spc.Year > 0 ? spc.Year.ToString(System.Globalization.CultureInfo.InvariantCulture) : null,
            DiscNumber = spc.DiscNumber,
            TrackNumber = spc.TrackNumber,
        };
        return tags.IsEmpty ? AudioTags.Empty : tags;
    }

    /// <inheritdoc />
    public int SampleRate => NativeSampleRate;

    /// <inheritdoc />
    public int Channels => 2;

    /// <inheritdoc />
    public long TotalFrames { get; }

    /// <summary>True when the bytes start an SPC file.</summary>
    /// <param name="head">The first bytes of the file; a few dozen are enough.</param>
    /// <returns>True when the bytes match; false says nothing about other formats.</returns>
    public static bool Sniff(ReadOnlySpan<byte> head) => SpcFile.Sniff(head);

    /// <summary>Reads the whole file. Throws <see cref="InvalidDataException"/> for anything that is not an SPC file.</summary>
    /// <param name="stream">The SPC file. It is read to the end and not disposed: the caller keeps it.</param>
    /// <returns>A decoder that plays the tag's length (or the defaults) with its fade-out.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is null.</exception>
    /// <exception cref="InvalidDataException">The data is not an SPC file.</exception>
    public static SpcDecoder Open(Stream stream) => new(SpcFile.Open(stream), null);

    /// <summary>Plays a parsed SPC file, for the tag's length or for one of the caller's.</summary>
    /// <param name="file">The file to play.</param>
    /// <param name="length">The play length without a fade-out, or null for the tag's play and fade lengths (<see cref="SpcFile.ResolveLengths"/>).</param>
    /// <returns>A decoder positioned at the start.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="file"/> is null.</exception>
    public static SpcDecoder Open(SpcFile file, TimeSpan? length = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        return new SpcDecoder(file, length);
    }

    /// <inheritdoc />
    public int Read(Span<float> destination, int frames)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        int wanted = (int)Math.Min(frames, TotalFrames - position);
        if (wanted <= 0) return 0;
        for (int i = 0; i < wanted; i++)
        {
            machine.RunFrame(out int left, out int right);
            float gain = 1f;
            long intoFade = position + i - playFrames;
            if (intoFade >= 0) gain = fadeFrames == 0 ? 0f : 1f - (float)intoFade / fadeFrames;
            destination[i * 2] = left * Scale * gain;
            destination[i * 2 + 1] = right * Scale * gain;
        }
        position += wanted;
        return wanted;
    }

    /// <inheritdoc />
    public bool Seek(long frame)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (frame < 0 || frame > TotalFrames) return false;
        if (frame < position)
        {
            machine.Load(file);
            position = 0;
        }
        while (position < frame)
        {
            machine.RunFrame(out _, out _);
            position++;
        }
        return true;
    }

    /// <summary>Marks the decoder disposed; it holds no stream (the file was read when it was made).</summary>
    public void Dispose() => disposed = true;
}
