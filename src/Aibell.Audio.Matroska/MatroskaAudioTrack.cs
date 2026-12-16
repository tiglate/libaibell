namespace Aibell.Audio.Matroska;

/// <summary>
/// An audio track of a Matroska or WebM file as its TrackEntry element describes it (RFC 9559), from
/// <see cref="MatroskaDecoder.GetAudioTracks"/>. Pass <see cref="Number"/> to <see cref="MatroskaDecoder.Open(Stream, long)"/> to play it.
/// </summary>
/// <param name="Number">The TrackNumber that blocks of the track carry; what <see cref="MatroskaDecoder.Open(Stream, long)"/> takes.</param>
/// <param name="CodecId">The Matroska codec ID, such as <c>A_OPUS</c>, <c>A_AAC</c> or <c>A_FLAC</c>.</param>
/// <param name="IsSupported">True when this library decodes the track: a supported codec, and no encryption or content compression it cannot
/// undo. An encrypted track it can decrypt counts as supported; playing it needs its key (see <see cref="IsEncrypted"/>).</param>
/// <param name="Name">The track's name, null when it has none.</param>
/// <param name="Language">The language: the BCP 47 tag when the file gives one, else the ISO 639-2 code; <c>eng</c> when absent, as RFC 9559 says.</param>
/// <param name="IsDefault">The FlagDefault: true when a player should pick this track without being asked (the default when absent).</param>
/// <param name="IsEnabled">The FlagEnabled: false for a track the muxer marked as not for playback.</param>
/// <param name="Channels">The channel count the track header gives (1 when absent); the decoder's count can differ for codecs that carry their own.</param>
/// <param name="SampleRate">The sampling frequency the track header gives (8000 Hz when absent).</param>
/// <param name="BitDepth">The bits per sample the track header gives, 0 when absent.</param>
public sealed record MatroskaAudioTrack(long Number, string CodecId, bool IsSupported, string? Name, string Language, bool IsDefault, bool IsEnabled, int Channels,
    double SampleRate, int BitDepth)
{
    /// <summary>True when the track's frames are encrypted (WebM encryption); <see cref="MatroskaDecoder"/> then needs the key of <see cref="KeyId"/>.</summary>
    public bool IsEncrypted { get; init; }

    /// <summary>The ContentEncKeyID of an encrypted track in lower-case hexadecimal; empty for a clear track or one that names no key ID.</summary>
    public string KeyId { get; init; } = "";
}
