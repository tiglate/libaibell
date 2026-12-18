namespace Aibell.Audio.Dsd;

/// <summary>What a DSDIFF marker marks (DSDIFF 1.5, 3.7.2, markType).</summary>
public enum DffMarkerType
{
    /// <summary>The start of a track (0).</summary>
    TrackStart = 0,

    /// <summary>The end of a track (1); the last track's is the end of the program.</summary>
    TrackStop = 1,

    /// <summary>The start of the 2-channel or multichannel area (2): the sound data before it is not part of the area.</summary>
    ProgramStart = 2,

    /// <summary>An index within a track (4).</summary>
    Index = 4,
}

/// <summary>A marker of a DSDIFF file's edited master information (DSDIFF 1.5, 3.7.2, the 'MARK' chunk).</summary>
/// <param name="Type">What the marker marks; values the specification reserves are kept as they are.</param>
/// <param name="DsdSample">The position in DSD samples from the start of the sound data: the marker's absolute time plus its offset, less
/// the absolute start time of the sound data ('ABSS'; midnight without one). Times are on a 24-hour axis: a marker earlier than the start is
/// taken to be past midnight when that puts it within the sound data, and is negative otherwise.</param>
/// <param name="Frame">The position in the decoder's PCM frames (<paramref name="DsdSample"/> divided by <see cref="DsdDecoder.Ratio"/>,
/// rounded down).</param>
/// <param name="Channel">The channel it belongs to, from 1, in the decoder's (WAVE) channel order; 0 for all channels.</param>
/// <param name="TrackFlags">The track flags of a track start for all channels (bits 0 to 3: the TMF4, TMF1, TMF2 and TMF3 mutes; bits 8 to
/// 10: Extra_Use), which refer to the channels in the order the file stores them.</param>
/// <param name="Text">The marker's description, or null.</param>
public sealed record DffMarker(DffMarkerType Type, long DsdSample, long Frame, int Channel, int TrackFlags, string? Text);
