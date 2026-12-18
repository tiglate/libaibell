namespace Aibell.Audio.Opus;

/// <summary>
/// The layout of an ambisonic Opus stream (RFC 8486, channel mapping families 2 and 3). Its channels are ambisonic components in ACN order with
/// SN3D normalization, not speakers, followed by a left and right channel of non-diegetic stereo when <see cref="NonDiegeticStereo"/> is true.
/// </summary>
/// <param name="Order">The ambisonic order, 0 to 14: the stream has (1 + order)² ambisonic channels.</param>
/// <param name="NonDiegeticStereo">True when two non-diegetic stereo channels follow the ambisonic ones.</param>
public sealed record OpusAmbisonics(int Order, bool NonDiegeticStereo);
