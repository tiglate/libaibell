using System.Buffers.Binary;
using System.Diagnostics;

namespace Aibell.Audio.Aiff.Tests;

/// <summary>Runs FFmpeg on a file (linked into the CAF tests too).</summary>
internal static class FFmpegPcm
{
    // FFmpeg's decode as interleaved 16-bit samples, or null when ffmpeg is missing.
    public static short[]? Decode(byte[] file, string extension)
    {
        string path = Path.Combine(Path.GetTempPath(), $"aibell-{Guid.NewGuid():N}{extension}");
        File.WriteAllBytes(path, file);
        try
        {
            ProcessStartInfo start = new("ffmpeg", ["-v", "error", "-nostdin", "-i", path, "-f", "s16le", "-"])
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
                Task<string> errors = process.StandardError.ReadToEndAsync();
                process.StandardOutput.BaseStream.CopyTo(output);
                process.WaitForExit();
                Assert.That(process.ExitCode, Is.Zero, errors.Result);
                byte[] bytes = output.ToArray();
                short[] samples = new short[bytes.Length / 2];
                for (int i = 0; i < samples.Length; i++) samples[i] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(i * 2));
                return samples;
            }
        }
        finally
        {
            File.Delete(path);
        }
    }
}
