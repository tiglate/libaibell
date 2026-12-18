using System.Buffers.Binary;
using System.Diagnostics;

namespace Aibell.Audio.Qcelp.Tests;

public class QcelpDecoderTests
{
    private const int Frame = QcelpFrameDecoder.FrameSamples;

    private static string FixturePath(string name) => Path.Combine(TestContext.CurrentContext.TestDirectory, "fixtures", "qcelp", name);

    private static IAudioDecoder Open(string name)
    {
        MemoryStream stream = new(File.ReadAllBytes(FixturePath(name)));
        return name.EndsWith(".3g2", StringComparison.Ordinal) ? QcelpDecoder.OpenMp4(stream) : QcelpDecoder.Open(stream);
    }

    private static IAudioDecoder Open(byte[] data) => QcelpDecoder.Open(new MemoryStream(data));

    private static float[] DecodeAll(IAudioDecoder decoder)
    {
        List<float> all = [];
        float[] buffer = new float[1000];
        while (decoder.Read(buffer, 1000) is int frames and > 0) all.AddRange(buffer.AsSpan(0, frames));
        return [.. all];
    }

    private static float[] DecodeFile(string name)
    {
        using IAudioDecoder decoder = Open(name);
        return DecodeAll(decoder);
    }

    [Test]
    public void Sniff_RecognizesQcpFiles()
    {
        byte[] head = File.ReadAllBytes(FixturePath("mixed.qcp"))[..16];
        Assert.That(QcelpDecoder.Sniff(head), Is.True);
        Assert.That(AudioSniffer.Detect(head), Is.EqualTo(AudioContainer.Qcp));
        Assert.That(QcelpDecoder.Sniff("RIFF\0\0\0\0WAVEfmt "u8), Is.False);
        Assert.That(QcelpDecoder.Sniff("RIFF"u8), Is.False);
    }

    [Test]
    public void Open_ReadsAVariableRateFile()
    {
        using IAudioDecoder decoder = Open("mixed.qcp");
        Assert.That(decoder.SampleRate, Is.EqualTo(8000));
        Assert.That(decoder.Channels, Is.EqualTo(1));
        Assert.That(decoder.TotalFrames, Is.EqualTo(250 * Frame));
        float[] samples = DecodeAll(decoder);
        Assert.That(samples, Has.Length.EqualTo(250 * Frame));
        Assert.That(samples, Has.All.InRange(-1f, 1f));
        Assert.That(Rms(samples), Is.GreaterThan(0.001));
    }

    [Test]
    public void Open_ReadsAFixedRateFile()
    {
        using IAudioDecoder decoder = Open("fixed.qcp");
        Assert.That(decoder.TotalFrames, Is.EqualTo(100 * Frame));
        float[] samples = DecodeAll(decoder);
        Assert.That(samples, Has.Length.EqualTo(100 * Frame));
        Assert.That(Rms(samples), Is.GreaterThan(0.001));
    }

    [TestCase("sqcp.3g2")]
    [TestCase("mp4a.3g2")]
    public void OpenMp4_DecodesTheSameFramesAsTheQcpFile(string name)
    {
        float[] expected = DecodeFile("mixed.qcp");
        using IAudioDecoder decoder = QcelpDecoder.OpenMp4(new MemoryStream(File.ReadAllBytes(FixturePath(name))));
        Assert.That(decoder.SampleRate, Is.EqualTo(8000));
        Assert.That(decoder.TotalFrames, Is.EqualTo(expected.Length));
        Assert.That(DecodeAll(decoder), Is.EqualTo(expected));
    }

    [Test]
    public void OpenMp4_RefusesOtherAudio()
    {
        // A .qcp file is no MP4 at all.
        Assert.That(() => QcelpDecoder.OpenMp4(new MemoryStream(File.ReadAllBytes(FixturePath("mixed.qcp")))),
            Throws.InstanceOf<NotSupportedException>().Or.InstanceOf<InvalidDataException>());
    }

    [Test]
    public void Open_DecodesBadFramesAsErasuresAndStopsAtAnUnknownRate()
    {
        using IAudioDecoder decoder = Open("special.qcp");
        // special.qcp has 50 frames before the rate octet 7, which has no frame size; the five frames after it cannot be found.
        Assert.That(decoder.TotalFrames, Is.EqualTo(50 * Frame));
        float[] samples = DecodeAll(decoder);
        Assert.That(samples, Has.Length.EqualTo(50 * Frame));
        Assert.That(samples, Has.All.InRange(-1f, 1f));
    }

    [Test]
    public void Open_StopsAtATruncatedFrame()
    {
        byte[] data = File.ReadAllBytes(FixturePath("mixed.qcp"));
        float[] full = DecodeFile("mixed.qcp");
        using IAudioDecoder decoder = Open(data[..^10]);
        float[] samples = DecodeAll(decoder);
        Assert.That(samples.Length % Frame, Is.Zero);
        Assert.That(samples.Length, Is.LessThan(full.Length).And.GreaterThan(full.Length - 5 * Frame));
        Assert.That(samples, Is.EqualTo(full[..samples.Length]));
    }

    [Test]
    public void Open_RefusesEvrc()
    {
        byte[] data = File.ReadAllBytes(FixturePath("mixed.qcp"));
        // EVRC's GUID, {E689D48D-9076-46B5-91EF-736A5100CEB4}, as stored.
        byte[] evrc = [0x8D, 0xD4, 0x89, 0xE6, 0x76, 0x90, 0xB5, 0x46, 0x91, 0xEF, 0x73, 0x6A, 0x51, 0x00, 0xCE, 0xB4];
        evrc.CopyTo(data, FormatBody(data) + 2);
        Assert.That(() => Open(data), Throws.InstanceOf<NotSupportedException>());
    }

    [Test]
    public void Open_RefusesARateMapThatIsNotQcelp()
    {
        byte[] data = File.ReadAllBytes(FixturePath("mixed.qcp"));
        data[FormatBody(data) + 114] = 22; // Rate 1 is 34 bytes.
        Assert.That(() => Open(data), Throws.InstanceOf<InvalidDataException>());
    }

    [Test]
    public void Open_RefusesOtherFiles()
    {
        Assert.That(() => Open(new byte[64]), Throws.InstanceOf<InvalidDataException>());
        byte[] data = File.ReadAllBytes(FixturePath("mixed.qcp"));
        Assert.That(() => Open(data[..40]), Throws.InstanceOf<InvalidDataException>());
        Assert.That(() => QcelpDecoder.Open(null!), Throws.ArgumentNullException);
    }

    [TestCase(0)]
    [TestCase(1234)]
    [TestCase(12_000)]
    [TestCase(30_000)]
    public void Seek_LandsOnTheSampleAndConverges(int target)
    {
        float[] full = DecodeFile("mixed.qcp");
        using IAudioDecoder decoder = Open("mixed.qcp");
        DecodeAll(decoder);
        Assert.That(decoder.Seek(target), Is.True);
        float[] tail = DecodeAll(decoder);
        Assert.That(tail, Has.Length.EqualTo(full.Length - target));
        // The pre-roll rebuilds the filter memories; what is left of the difference is far below the signal.
        double error = 0, signal = 0;
        for (int i = 0; i < tail.Length; i++)
        {
            double d = tail[i] - full[target + i];
            error += d * d;
            signal += (double)full[target + i] * full[target + i];
        }
        Assert.That(error, Is.LessThan(signal * 1e-4));
    }

    [Test]
    public void Seek_RefusesPositionsOutsideTheAudio()
    {
        using IAudioDecoder decoder = Open("mixed.qcp");
        Assert.That(decoder.Seek(-1), Is.False);
        Assert.That(decoder.Seek(250 * Frame + 1), Is.False);
    }

    [Test]
    public void Read_AllocatesNothingOnceOpen()
    {
        using IAudioDecoder decoder = Open("mixed.qcp");
        float[] buffer = new float[4096];
        decoder.Read(buffer, 4096);

        long before = GC.GetAllocatedBytesForCurrentThread();
        while (decoder.Read(buffer, 4096) > 0) { }
        decoder.Seek(20_000);
        decoder.Read(buffer, 4096);

        Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1024));
    }

    [Test]
    public void FrameDecoder_SizesEveryRate()
    {
        Assert.That(QcelpFrameDecoder.FrameBytes(4), Is.EqualTo(34));
        Assert.That(QcelpFrameDecoder.FrameBytes(3), Is.EqualTo(16));
        Assert.That(QcelpFrameDecoder.FrameBytes(2), Is.EqualTo(7));
        Assert.That(QcelpFrameDecoder.FrameBytes(1), Is.EqualTo(3));
        Assert.That(QcelpFrameDecoder.FrameBytes(0), Is.Zero);
        Assert.That(QcelpFrameDecoder.FrameBytes(14), Is.Zero);
        Assert.That(QcelpFrameDecoder.FrameBytes(5), Is.EqualTo(7));
        Assert.That(QcelpFrameDecoder.FrameBytes(6), Is.EqualTo(-1));
        Assert.That(QcelpPacketCodec.FrameSize(4), Is.EqualTo(35));
        Assert.That(QcelpPacketCodec.FrameSize(9), Is.EqualTo(-1));
    }

    [Test]
    public void FrameDecoder_DecodesAShortPacketAsAnErasure()
    {
        QcelpFrameDecoder decoder = new();
        float[] output = new float[Frame];
        decoder.Decode(QcelpRate.Full, new byte[10], output);
        Assert.That(output, Has.All.InRange(-1f, 1f));
        Assert.That(() => decoder.Decode(QcelpRate.Full, new byte[34], new float[10]), Throws.ArgumentException);
    }

    [Test]
    public void FrameDecoder_ResetRepeatsTheOutput()
    {
        byte[] data = File.ReadAllBytes(FixturePath("fixed.qcp"));
        int first = DataStart(data);
        QcelpFrameDecoder decoder = new();
        float[] a = new float[Frame], b = new float[Frame];
        decoder.Decode(QcelpRate.Full, data.AsSpan(first + 1, 34), a);
        decoder.Decode(QcelpRate.Full, data.AsSpan(first + 36, 34), b);
        decoder.Reset();
        float[] again = new float[Frame];
        decoder.Decode(QcelpRate.Full, data.AsSpan(first + 1, 34), again);
        Assert.That(again, Is.EqualTo(a));
    }

    // FFmpeg's qcelp decoder, run as an external process, is a second reading of the standard. It departs from the printed equations in its
    // postfilter and its Rate 1/4 and 1/8 rounding (see QcelpFrameDecoder), so the outputs are compared frame by frame for shape and level
    // rather than sample for sample. FFmpeg skips blank frames and does not clip. The 3G2 files are left out: FFmpeg decodes only the first
    // frame of a sample, and OpenMp4_DecodesTheSameFramesAsTheQcpFile covers them.
    [TestCase("mixed.qcp")]
    [TestCase("fixed.qcp")]
    public void Decode_AgreesWithFfmpeg(string name)
    {
        float[]? reference = RunFfmpeg(FixturePath(name));
        if (reference is null)
        {
            Assert.Ignore("ffmpeg is not installed.");
            return;
        }
        float[] ours = DecodeFile(name);
        List<int> blanks = BlankFrames(File.ReadAllBytes(FixturePath(name)));
        List<float> kept = [];
        for (int f = 0; f < ours.Length / Frame; f++)
        {
            if (!blanks.Contains(f)) kept.AddRange(ours.AsSpan(f * Frame, Frame));
        }
        Assert.That(reference, Has.Length.EqualTo(kept.Count));

        List<double> correlations = [], snrs = [];
        for (int f = 0; f < kept.Count / Frame; f++)
        {
            double xy = 0, xx = 0, yy = 0, ee = 0;
            for (int i = f * Frame; i < (f + 1) * Frame; i++)
            {
                double x = kept[i], y = Math.Clamp(reference[i], -1f, 1f);
                xy += x * y;
                xx += x * x;
                yy += y * y;
                ee += (y - x) * (y - x);
            }
            if (yy < 1e-12) continue;
            correlations.Add(xy / Math.Sqrt(xx * yy + 1e-30));
            snrs.Add(10 * Math.Log10(yy / (ee + 1e-30)));
        }
        correlations.Sort();
        snrs.Sort();
        Assert.That(correlations[correlations.Count / 2], Is.GreaterThan(0.95), "median correlation per frame");
        Assert.That(snrs[snrs.Count / 2], Is.GreaterThan(9), "median SNR per frame, in dB");
    }

    private static float[]? RunFfmpeg(string path)
    {
        ProcessStartInfo start = new("ffmpeg", ["-v", "error", "-i", path, "-f", "f32le", "-c:a", "pcm_f32le", "-"])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        Process process;
        try
        {
            process = Process.Start(start)!;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
        using (process)
        {
            using MemoryStream output = new();
            Task error = process.StandardError.ReadToEndAsync();
            process.StandardOutput.BaseStream.CopyTo(output);
            process.WaitForExit();
            error.Wait();
            if (process.ExitCode != 0) return null;
            byte[] bytes = output.ToArray();
            float[] samples = new float[bytes.Length / 4];
            for (int i = 0; i < samples.Length; i++) samples[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(4 * i));
            return samples;
        }
    }

    // The indices of the blank frames in a variable-rate .qcp file.
    private static List<int> BlankFrames(byte[] qcp)
    {
        List<int> blanks = [];
        int position = DataStart(qcp), end = position + BinaryPrimitives.ReadInt32LittleEndian(qcp.AsSpan(position - 4));
        if (BinaryPrimitives.ReadInt32LittleEndian(qcp.AsSpan(VratBody(qcp))) == 0) return blanks;
        for (int f = 0; position < end; f++)
        {
            int size = QcelpPacketCodec.FrameSize(qcp[position]);
            if (size < 0) break;
            if (qcp[position] == 0) blanks.Add(f);
            position += size;
        }
        return blanks;
    }

    private static int FormatBody(byte[] qcp) => Chunk(qcp, "fmt "u8);

    private static int VratBody(byte[] qcp) => Chunk(qcp, "vrat"u8);

    private static int DataStart(byte[] qcp) => Chunk(qcp, "data"u8);

    private static int Chunk(byte[] qcp, ReadOnlySpan<byte> name)
    {
        int position = 12;
        while (position + 8 <= qcp.Length)
        {
            int size = BinaryPrimitives.ReadInt32LittleEndian(qcp.AsSpan(position + 4));
            if (qcp.AsSpan(position, 4).SequenceEqual(name)) return position + 8;
            position += 8 + size + (size & 1);
        }
        throw new InvalidDataException("no such chunk");
    }

    private static double Rms(float[] samples)
    {
        double sum = 0;
        foreach (float s in samples) sum += s * s;
        return Math.Sqrt(sum / samples.Length);
    }
}
