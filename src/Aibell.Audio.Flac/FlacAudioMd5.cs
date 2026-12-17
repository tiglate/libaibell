using System.Security.Cryptography;

namespace Aibell.Audio.Flac;

/// <summary>
/// The MD5 of the decoded audio that STREAMINFO signs (RFC 9639 section 8.2): every sample in interleaved order, little-endian, in the fewest whole
/// bytes that hold the bit depth. Only the samples STREAMINFO counts are hashed, when it counts them.
/// </summary>
internal sealed class FlacAudioMd5 : IDisposable
{
    private readonly FlacStreamInfo info;
    private readonly int bytesPerSample;
    // MD5 is what RFC 9639 specifies for this signature; it is an integrity check here, not a security measure.
#pragma warning disable CA5351
    private readonly IncrementalHash md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
#pragma warning restore CA5351
    private long remaining;
    private byte[] scratch = [];

    public FlacAudioMd5(FlacStreamInfo info)
    {
        this.info = info;
        bytesPerSample = (info.BitsPerSample + 7) / 8;
        remaining = info.TotalSamples > 0 ? info.TotalSamples : long.MaxValue;
    }

    /// <summary>True when the stream carries a signature (an encoder that did not compute one leaves it all zero).</summary>
    public static bool IsPresent(FlacStreamInfo info) => info.Md5.AsSpan().ContainsAnyExcept((byte)0);

    /// <summary>True once every sample STREAMINFO counts has been hashed.</summary>
    public bool Complete => remaining <= 0;

    /// <summary>Hashes the first <paramref name="frames"/> frames held by <paramref name="decoder"/>.</summary>
    public void Append(FlacFrameDecoder decoder, int frames)
    {
        int count = (int)Math.Min(frames, remaining);
        if (count <= 0) return;
        int bytes = count * info.Channels * bytesPerSample;
        if (scratch.Length < bytes) scratch = new byte[bytes];
        decoder.WriteLittleEndian(scratch, bytesPerSample, count);
        md5.AppendData(scratch, 0, bytes);
        remaining -= count;
    }

    /// <summary>True when what was hashed matches the signature.</summary>
    public bool Matches() => md5.GetHashAndReset().AsSpan().SequenceEqual(info.Md5);

    public void Dispose() => md5.Dispose();
}
