namespace Aibell.Audio;

/// <summary>
/// Plays another decoder at a different sample rate: SPC's 32 kHz at a device's 44.1 or 48 kHz, or a mix of files at one rate. It is bandlimited
/// interpolation (J. O. Smith and P. Gossett, "A flexible sampling-rate conversion method", Proc. IEEE ICASSP 1984): each output sample is the
/// input convolved with a windowed sinc centred on its exact position, read from a table with linear interpolation between entries. The window
/// is Kaiser's (J. F. Kaiser, "Nonrecursive digital filter design using the I0-sinh window function", Proc. IEEE ISCAS 1974), with
/// β = 9 (about 90 dB of stopband rejection) over 64 zero crossings each side.
/// </summary>
/// <remarks>
/// <para>
/// The rate ratio is reduced to lowest terms and stepped with integers, so the output never drifts from the input: output frame n is input time
/// n × <c>inputRate</c> / <see cref="SampleRate"/> exactly, and the filter is centred on it, so the output is not delayed. When the rate goes
/// down, the cutoff goes down with it (to 95 % of the output Nyquist frequency) so that nothing above the new Nyquist frequency folds back;
/// when it goes up, the cutoff is 95 % of the input Nyquist frequency. Before the first input sample and after the last, the input counts as
/// silence.
/// </para>
/// <para>
/// <see cref="Seek"/> is sample-exact when the source's is: the output after a seek is the output a continuous read gives at that frame.
/// <see cref="Read"/> allocates nothing. Equal rates pass the source's samples through untouched. The source's channel mask passes through, and
/// its tags too when it has them. The resampler owns the source and disposes it with itself.
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp">
/// using IAudioDecoder decoder = new AudioResampler(SpcDecoder.Open(File.OpenRead("castle.spc")), 48000);
/// float[] buffer = new float[4096 * decoder.Channels];
/// int frames;
/// while ((frames = decoder.Read(buffer, 4096)) &gt; 0) device.Write(buffer.AsSpan(0, frames * decoder.Channels));
/// </code>
/// </example>
public sealed class AudioResampler : IAudioDecoder, IAudioTagSource
{
    /// <summary>The largest ratio between the two rates, either way.</summary>
    public const int MaxRatio = 16;

    private const int ZeroCrossings = 64;
    private const int TableSteps = 128;
    private const double Beta = 9.0;
    private const double Rolloff = 0.95;
    private const int ChunkFrames = 2048;

    // The windowed sinc from 0 to ZeroCrossings zero crossings, TableSteps entries per crossing (one more for the interpolation at the end).
    private static readonly float[] Table = BuildTable();

    private readonly IAudioDecoder source;
    private readonly int channels;
    private readonly long up, down; // output frames per `down` input frames: SampleRate / source rate = up / down in lowest terms
    private readonly double cutoff; // the cutoff relative to the input Nyquist frequency
    private readonly int reach;     // input frames each side of an output sample's position that its filter can touch
    private readonly float[] history; // interleaved input frames from historyStart on
    private readonly float[] weights;
    private long historyStart;
    private int historyFrames;
    private bool sourceEnded;
    private long sourceEnd = -1; // the input frame count once the source has ended
    private long inputFrame;    // the integer part of the next output frame's input position
    private long phase;         // its fractional part, in units of 1 / up
    private long outputFrame;
    private bool disposed;

    /// <summary>Wraps <paramref name="source"/> so that it plays at <paramref name="sampleRate"/>.</summary>
    /// <param name="source">The decoder to resample, positioned anywhere; the resampler starts at its frame 0 when it can seek there, else where it is.</param>
    /// <param name="sampleRate">The output rate in hertz.</param>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="sampleRate"/> is not positive, or it is more than <see cref="MaxRatio"/> times the source's rate either way.
    /// </exception>
    public AudioResampler(IAudioDecoder source, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        int inputRate = source.SampleRate;
        if (inputRate <= 0 || sampleRate > (long)inputRate * MaxRatio || inputRate > (long)sampleRate * MaxRatio)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, $"The rates may differ by a factor of {MaxRatio} at most.");
        }
        this.source = source;
        channels = source.Channels;
        SampleRate = sampleRate;
        long divisor = Gcd(sampleRate, inputRate);
        up = sampleRate / divisor;
        down = inputRate / divisor;
        cutoff = Rolloff * Math.Min(1.0, (double)up / down);
        reach = (int)Math.Ceiling(ZeroCrossings / cutoff) + 1;
        if (up == down)
        {
            history = weights = [];
            return;
        }
        history = new float[(2 * reach + ChunkFrames) * channels];
        weights = new float[2 * reach + 1];
        source.Seek(0);
        Start(0, 0);
    }

    /// <inheritdoc />
    public int SampleRate { get; }

    /// <inheritdoc />
    public int Channels => channels;

    /// <inheritdoc />
    public int ChannelMask => source.ChannelMask;

    /// <summary>
    /// The source's length at the output rate, rounded up so that every input frame has an output frame at or after its time; -1 when the source
    /// does not say.
    /// </summary>
    public long TotalFrames => source.TotalFrames < 0 ? -1 : up == down ? source.TotalFrames : OutputLength(source.TotalFrames);

    /// <summary>The source's tags, when it has any; <see cref="AudioTags.Empty"/> otherwise.</summary>
    public AudioTags Tags => source is IAudioTagSource tagged ? tagged.Tags : AudioTags.Empty;

    /// <summary>The decoder being resampled.</summary>
    public IAudioDecoder Source => source;

    private long OutputLength(long inputFrames) => (long)(((Int128)inputFrames * up + down - 1) / down);

    /// <inheritdoc />
    public int Read(Span<float> destination, int frames)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (up == down) return source.Read(destination, frames);
        ArgumentOutOfRangeException.ThrowIfNegative(frames);
        if (destination.Length < (long)frames * channels) throw new ArgumentException("The destination is too small.", nameof(destination));
        int written = 0;
        while (written < frames)
        {
            // Read until the history holds every input frame this output sample's filter touches, or the source is done.
            long needed = inputFrame + reach + 1;
            while (!sourceEnded && historyStart + historyFrames < needed) Fill();
            // Output frame n exists while its input position is before the end: inputFrame + phase / up < sourceEnd, with phase < up.
            if (sourceEnded && inputFrame >= sourceEnd) break;
            Produce(destination.Slice(written * channels, channels));
            written++;
            outputFrame++;
            phase += down;
            inputFrame += phase / up;
            phase %= up;
        }
        return written;
    }

    // One output frame: the input frames within reach of position inputFrame + phase / up, weighted by the scaled windowed sinc.
    private void Produce(Span<float> frame)
    {
        double fraction = (double)phase / up;
        long first = inputFrame - reach + 1;
        int count = 2 * reach;
        for (int i = 0; i < count; i++)
        {
            double distance = Math.Abs(inputFrame + fraction - (first + i)) * cutoff;
            weights[i] = (float)(cutoff * Kernel(distance));
        }
        frame.Clear();
        for (int i = 0; i < count; i++)
        {
            long index = first + i - historyStart;
            if (index < 0 || index >= historyFrames) continue; // before the start or after the end: silence
            float w = weights[i];
            if (w == 0) continue;
            ReadOnlySpan<float> input = history.AsSpan((int)index * channels, channels);
            for (int c = 0; c < channels; c++) frame[c] += w * input[c];
        }
    }

    private static double Kernel(double crossings)
    {
        double position = crossings * TableSteps;
        if (position >= ZeroCrossings * TableSteps) return 0;
        int index = (int)position;
        double t = position - index;
        return Table[index] + t * (Table[index + 1] - Table[index]);
    }

    // Appends source frames to the history, dropping frames no filter can reach any more.
    private void Fill()
    {
        long keepFrom = inputFrame - reach;
        int drop = (int)Math.Clamp(keepFrom - historyStart, 0, historyFrames);
        if (drop > 0)
        {
            history.AsSpan(drop * channels, (historyFrames - drop) * channels).CopyTo(history);
            historyStart += drop;
            historyFrames -= drop;
        }
        // There is always room: the history holds 2 × reach + ChunkFrames frames and a filter needs 2 × reach + 2 of them.
        int room = history.Length / channels - historyFrames;
        int got = source.Read(history.AsSpan(historyFrames * channels, room * channels), room);
        if (got <= 0)
        {
            sourceEnded = true;
            sourceEnd = historyStart + historyFrames;
            return;
        }
        historyFrames += got;
    }

    // Positions at output frame `output`, whose input position starts at input frame `input` (the source is there or will be).
    private void Start(long output, long input)
    {
        outputFrame = output;
        Int128 position = (Int128)output * down;
        inputFrame = (long)(position / up);
        phase = (long)(position % up);
        historyStart = input;
        historyFrames = 0;
        sourceEnded = false;
        sourceEnd = -1;
    }

    /// <inheritdoc />
    public bool Seek(long frame)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (up == down) return source.Seek(frame);
        if (frame < 0) return false;
        long total = TotalFrames;
        if (total >= 0 && frame > total) return false;
        long position = (long)((Int128)frame * down / up);
        // The input frames before the start count as silence, so the history may begin at 0.
        long from = Math.Max(0, position - reach);
        if (!source.Seek(from)) return false;
        Start(frame, from);
        return true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        source.Dispose();
    }

    private static long Gcd(long a, long b)
    {
        while (b != 0) (a, b) = (b, a % b);
        return a;
    }

    private static float[] BuildTable()
    {
        int length = ZeroCrossings * TableSteps;
        float[] table = new float[length + 2];
        double scale = 1 / BesselI0(Beta);
        for (int i = 0; i <= length; i++)
        {
            double x = (double)i / TableSteps;
            double sinc = i == 0 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x);
            double r = (double)i / length;
            table[i] = (float)(sinc * BesselI0(Beta * Math.Sqrt(Math.Max(0, 1 - r * r))) * scale);
        }
        return table;
    }

    // The zeroth-order modified Bessel function of the first kind, by its power series.
    private static double BesselI0(double x)
    {
        double sum = 1, term = 1, half = x / 2;
        for (int k = 1; k < 64; k++)
        {
            term *= half / k * (half / k);
            sum += term;
            if (term < sum * 1e-17) break;
        }
        return sum;
    }
}
