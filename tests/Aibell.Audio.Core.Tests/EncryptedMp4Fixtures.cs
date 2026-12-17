namespace Aibell.Audio.Tests;

/// <summary>
/// The encrypted MP4 fixtures (tests/fixtures/generate-mp4-encrypted.sh): every encrypted file decrypts to the packets of a clear file beside it,
/// so its decode must equal the clear file's sample for sample. Shared by linking this file into the test projects that use them.
/// </summary>
internal static class EncryptedMp4Fixtures
{
    public const string Key = "00112233445566778899aabbccddeeff";
    public const string KeyId = "0123456789abcdef0123456789abcdef";

    /// <summary>The second key of the key rotation fixtures, for the samples of their encryption group.</summary>
    public const string RotatedKey = "ffeeddccbbaa99887766554433221100";

    /// <summary>The key ID of <see cref="RotatedKey"/>.</summary>
    public const string RotatedKeyId = "fedcba9876543210fedcba9876543210";

    public static AudioDecryptionKeys Keys() => new AudioDecryptionKeys().Add(KeyId, Key);

    /// <summary>Both keys of the fixtures: enough for every file, the key rotation files included.</summary>
    public static AudioDecryptionKeys RotationKeys() => Keys().Add(RotatedKeyId, RotatedKey);

    public static string Path(string name) => System.IO.Path.Combine(AppContext.BaseDirectory, "fixtures", "mp4-encrypted", name);

    public static MemoryStream Open(string name) => new(File.ReadAllBytes(Path(name)));

    /// <summary>Every frame the decoder gives, read in blocks of <paramref name="block"/> frames.</summary>
    public static float[] ReadAll(IAudioDecoder decoder, int block = 1000)
    {
        List<float> all = [];
        float[] buffer = new float[block * decoder.Channels];
        while (decoder.Read(buffer, block) is int frames and > 0) all.AddRange(buffer.AsSpan(0, frames * decoder.Channels));
        return [.. all];
    }

    /// <summary><paramref name="frames"/> frames from frame <paramref name="at"/>, after a seek.</summary>
    public static float[] ReadAfterSeek(IAudioDecoder decoder, long at, int frames)
    {
        Assert.That(decoder.Seek(at), Is.True);
        float[] buffer = new float[frames * decoder.Channels];
        int read = decoder.Read(buffer, frames);
        return buffer[..(read * decoder.Channels)];
    }

    /// <summary>The fewest bytes reading the rest of the decoder allocates, in blocks, after a seek back to the start (runtime noise aside).</summary>
    public static long ReadAllocations(IAudioDecoder decoder)
    {
        float[] buffer = new float[512 * decoder.Channels];
        long least = long.MaxValue;
        for (int attempt = 0; attempt < 3 && least > 0; attempt++)
        {
            decoder.Seek(0);
            long before = GC.GetAllocatedBytesForCurrentThread();
            while (decoder.Read(buffer, 512) > 0)
            {
            }
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        return least;
    }
}
