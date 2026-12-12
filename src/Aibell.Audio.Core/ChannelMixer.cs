namespace Aibell.Audio;

/// <summary>
/// Folds interleaved multi-channel audio (WAVE channel order) down to interleaved stereo. Create one per layout: a channel count, with the WAVE speaker
/// mask of its channels when the decoder gives one (see <see cref="IAudioDecoder.ChannelMask"/>); mixing allocates nothing.
/// </summary>
/// <remarks>
/// Front left and right go to their side at full level, the centre and the surround channels at −3 dB, a back centre to both sides at −6 dB, and
/// the LFE is dropped. With more than two channels the weights are scaled so that no output can exceed the loudest input.
/// </remarks>
/// <example>
/// <code language="csharp">
/// ChannelMixer mixer = new(decoder.Channels, decoder.ChannelMask);
/// float[] pcm = new float[1024 * decoder.Channels];
/// float[] stereo = new float[1024 * 2];
/// int frames = decoder.Read(pcm, 1024);
/// mixer.ToStereo(pcm, stereo, frames);
/// </code>
/// </example>
public sealed class ChannelMixer
{
    private const float Centre = 0.70710678f;

    private readonly int channels;
    private readonly float[] left;
    private readonly float[] right;

    /// <summary>A mixer for the canonical layout of <paramref name="channels"/> channels.</summary>
    /// <param name="channels">The channels of the source, at least 1.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="channels"/> is less than 1.</exception>
    public ChannelMixer(int channels) : this(channels, 0)
    {
    }

    /// <summary>A mixer for <paramref name="channels"/> channels with these WAVE speakers; a mask of another channel count is ignored.</summary>
    /// <param name="channels">The channels of the source, at least 1.</param>
    /// <param name="mask">The WAVE speaker mask of the channels (<see cref="IAudioDecoder.ChannelMask"/>), or 0 for the canonical layout.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="channels"/> is less than 1.</exception>
    public ChannelMixer(int channels, int mask)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        this.channels = channels;
        Mask = mask;
        left = new float[channels];
        right = new float[channels];
        // Roles in WAVE order: L R C (centre) s (side/back left) t (right counterpart) B (back centre) . (dropped, LFE).
        string roles = channels > 2 && mask != 0 && int.PopCount(mask) == channels ? RolesOf(mask) : channels switch
        {
            1 => "M",
            2 => "LR",
            3 => "LRC",
            4 => "LRst",
            5 => "LRCst",
            6 => "LRC.st",
            7 => "LRC.Bst",
            8 => "LRC.stst",
            _ => "LRC.stst" + new string('.', channels - 8)
        };
        for (int c = 0; c < channels; c++)
        {
            switch (roles[c])
            {
                case 'M': left[c] = right[c] = 1f; break;
                case 'L': left[c] = 1f; break;
                case 'R': right[c] = 1f; break;
                case 'C': left[c] = right[c] = Centre; break;
                case 'B': left[c] = right[c] = Centre * Centre; break;
                case 's': left[c] += Centre; break;
                case 't': right[c] += Centre; break;
            }
        }
        if (channels > 2)
        {
            float sumLeft = 0, sumRight = 0;
            foreach (float w in left) sumLeft += w;
            foreach (float w in right) sumRight += w;
            float norm = 1f / Math.Max(1f, Math.Max(sumLeft, sumRight));
            for (int c = 0; c < channels; c++) { left[c] *= norm; right[c] *= norm; }
        }
    }

    /// <summary>The channels of the source the mixer was made for.</summary>
    public int Channels => channels;

    /// <summary>The WAVE speaker mask the mixer was made for (0: the canonical layout of the channel count).</summary>
    public int Mask { get; }

    // dwChannelMask bits from 0: FL FR FC LFE BL BR FLC FRC BC SL SR, then the top speakers TC TFL TFC TFR TBL TBC TBR.
    private const string BitRoles = "LRC.stLRBstBLCRsBt";

    private static string RolesOf(int mask)
    {
        System.Text.StringBuilder roles = new();
        for (int bit = 0; bit < 32; bit++)
        {
            if ((mask & 1 << bit) != 0) roles.Append(bit < BitRoles.Length ? BitRoles[bit] : '.');
        }
        return roles.ToString();
    }

    /// <summary>Mixes <paramref name="frames"/> frames down to stereo. Mono is copied to both sides; stereo is copied as it is.</summary>
    /// <param name="source">Interleaved frames of <see cref="Channels"/> channels.</param>
    /// <param name="stereo">Room for <paramref name="frames"/> interleaved stereo frames; it must not overlap <paramref name="source"/>.</param>
    /// <param name="frames">The frames to mix.</param>
    public void ToStereo(ReadOnlySpan<float> source, Span<float> stereo, int frames)
    {
        if (channels == 1)
        {
            for (int i = 0; i < frames; i++) stereo[2 * i] = stereo[2 * i + 1] = source[i];
            return;
        }
        if (channels == 2)
        {
            source[..(frames * 2)].CopyTo(stereo);
            return;
        }
        for (int i = 0; i < frames; i++)
        {
            float l = 0, r = 0;
            ReadOnlySpan<float> frame = source.Slice(i * channels, channels);
            for (int c = 0; c < frame.Length; c++)
            {
                l += frame[c] * left[c];
                r += frame[c] * right[c];
            }
            stereo[2 * i] = l;
            stereo[2 * i + 1] = r;
        }
    }
}
