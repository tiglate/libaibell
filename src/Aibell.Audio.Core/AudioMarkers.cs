namespace Aibell.Audio;

/// <summary>A named position in the audio, such as a WAVE cue point or an AIFF marker.</summary>
/// <param name="Id">The identifier the file gives the point (loops refer to points by it).</param>
/// <param name="Frame">The position in sample frames from the start of the audio.</param>
/// <param name="Label">The point's name, or null.</param>
public sealed record AudioCuePoint(int Id, long Frame, string? Label)
{
    /// <summary>A comment on the point (a WAVE <c>LIST/adtl</c> <c>note</c>), or null.</summary>
    public string? Note { get; init; }
}

/// <summary>How a sampler plays a loop.</summary>
public enum AudioLoopMode
{
    /// <summary>From start to end, again and again.</summary>
    Forward,

    /// <summary>Forward then backward, alternately.</summary>
    Alternating,

    /// <summary>From end to start, again and again.</summary>
    Backward,
}

/// <summary>A sampler loop: the frames from <paramref name="Start"/> up to but not including <paramref name="End"/>.</summary>
/// <param name="Start">The first frame of the loop.</param>
/// <param name="End">The frame after the last frame of the loop.</param>
/// <param name="Mode">How the loop plays.</param>
/// <param name="PlayCount">How many times it plays; 0 means endlessly.</param>
public sealed record AudioLoop(long Start, long End, AudioLoopMode Mode, int PlayCount);
