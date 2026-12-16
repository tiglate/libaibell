namespace Aibell.Audio;

/// <summary>Decrypts the packets of an encrypted track in place, before they reach the codec (<see cref="PacketTrackDecoder.Decryptor"/>).</summary>
public interface IPacketDecryptor
{
    /// <summary>Decrypts packet <paramref name="packet"/> of the track in place. Allocates nothing.</summary>
    /// <param name="packet">The index of the packet in the track.</param>
    /// <param name="data">The packet's bytes as stored in the file; they are replaced by the clear bytes.</param>
    /// <returns>False when the packet's encryption data is missing or damaged (the packet is then damaged); true otherwise.</returns>
    bool TryDecrypt(int packet, Span<byte> data);
}
