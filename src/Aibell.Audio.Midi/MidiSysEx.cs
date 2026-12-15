namespace Aibell.Audio.Midi;

/// <summary>
/// The system-exclusive messages the synthesizer acts on, turned into <see cref="RawEvent"/>s with a status of 0xF1 or above (statuses a
/// track never stores as channel messages):
/// <list type="bullet">
/// <item>Universal non-real-time General MIDI System On (<c>7E dev 09 01</c>), GM2 System On (<c>09 03</c>) and GM System Off (<c>09 02</c>),
/// and universal real-time Master Volume (<c>7F dev 04 01 lsb msb</c>), from the MIDI 1.0 Detailed Specification.</item>
/// <item>Roland GS data set 1 (<c>41 dev 42 12 address data checksum</c>): GS Reset and the GS off mode set (address <c>40 00 7F</c>), and
/// Use For Rhythm Part (<c>40 1x 15</c>), which makes a part a drum part. Part block x is part 10 for 0, parts 1–9 for 1–9 and parts 11–16 for
/// A–F, and part n listens on channel n. The checksum makes the low seven bits of the address, the data and itself add up to zero; a message
/// that fails it is ignored. No Roland document was available: these messages, the block mapping and the checksum rule are as FluidSynth's
/// GS handler (fluid_synth.c) reads them, which refers to the Patch Part parameters of the SC-88 Pro owner's manual.</item>
/// <item>Yamaha XG parameter change (<c>43 1n 4C address data</c>; the system and multi-part tables of Yamaha's XG data list): XG System On and
/// All Parameter Reset (<c>00 00 7E</c>, <c>00 00 7F</c>), Master Tune (<c>00 00 00</c>, four nibbles, 0–2047 in tenths of a cent around
/// 1024), Master Volume (<c>00 00 04</c>, 0–127), Master Transpose (<c>00 00 06</c>, 40–88 semitones around 64) and Part Mode
/// (<c>08 nn 07</c>: 0 normal, 1–3 drum).</item>
/// </list>
/// GS master volume, key shift, pan and tune are not read: no published table of them was available to write them from.
/// </summary>
internal static class MidiSysEx
{
    /// <summary>A system reset: every channel and master setting back to its power-on value.</summary>
    public const byte Reset = 0xFF;

    /// <summary>Data1 is the channel, Data2 is 1 for a drum part and 0 for a normal one.</summary>
    public const byte PartMode = 0xF1;

    /// <summary>Data1 and Data2 are the low and high seven bits of a 14-bit volume, 16383 being full volume.</summary>
    public const byte MasterVolume = 0xF2;

    /// <summary>Data2 is the transposition in semitones plus 64.</summary>
    public const byte MasterTranspose = 0xF3;

    /// <summary>Data1 and Data2 are the low and high seven bits of the tuning, 0–2047 tenths of a cent with 1024 for none.</summary>
    public const byte MasterTune = 0xF4;

    private const byte Roland = 0x41, Yamaha = 0x43, NonRealTime = 0x7E, RealTime = 0x7F;

    /// <summary>Adds the events a SysEx message stands for. <paramref name="body"/> is what follows F0, with or without the closing F7.</summary>
    public static void Parse(ReadOnlySpan<byte> body, long tick, List<RawEvent> events)
    {
        if (!body.IsEmpty && body[^1] == 0xF7) body = body[..^1];
        if (body.Length < 4) return;
        switch (body[0])
        {
            case NonRealTime when body[2] == 0x09 && body[3] is 0x01 or 0x02 or 0x03:
                // GM System On, GM System Off (back to the module's own mode: here the same reset) and GM2 System On.
                events.Add(new RawEvent(tick, Reset, 0, 0));
                break;
            case RealTime when body.Length >= 6 && body[2] == 0x04 && body[3] == 0x01:
                events.Add(new RawEvent(tick, MasterVolume, (byte)(body[4] & 0x7F), (byte)(body[5] & 0x7F)));
                break;
            case Roland when body.Length >= 8 && body[2] == 0x42 && body[3] == 0x12:
                ParseGs(body[4..], tick, events);
                break;
            case Yamaha when body.Length >= 7 && (body[1] & 0xF0) == 0x10 && body[2] == 0x4C:
                ParseXg(body[3..], tick, events);
                break;
        }
    }

    // Address (3 bytes), data, checksum.
    private static void ParseGs(ReadOnlySpan<byte> message, long tick, List<RawEvent> events)
    {
        int sum = 0;
        foreach (byte b in message) sum += b;
        if ((sum & 0x7F) != 0) return;
        int address = message[0] << 16 | message[1] << 8 | message[2];
        byte value = message[3];
        if (address == 0x40007F && value is 0x00 or 0x7F) events.Add(new RawEvent(tick, Reset, 0, 0));
        else if ((address & 0xFFF0FF) == 0x401015 && value <= 2)
        {
            int block = (address >> 8) & 0x0F;
            int channel = block == 0 ? 9 : block <= 9 ? block - 1 : block;
            events.Add(new RawEvent(tick, PartMode, (byte)channel, (byte)(value == 0 ? 0 : 1)));
        }
    }

    // Address (3 bytes), then the data.
    private static void ParseXg(ReadOnlySpan<byte> message, long tick, List<RawEvent> events)
    {
        int address = message[0] << 16 | message[1] << 8 | message[2];
        ReadOnlySpan<byte> data = message[3..];
        switch (address)
        {
            case 0x00007E or 0x00007F when data[0] == 0:
                events.Add(new RawEvent(tick, Reset, 0, 0));
                break;
            case 0x000000 when data.Length >= 4:
                int tune = (data[0] & 0x0F) << 12 | (data[1] & 0x0F) << 8 | (data[2] & 0x0F) << 4 | (data[3] & 0x0F);
                tune = Math.Min(tune, 2047);
                events.Add(new RawEvent(tick, MasterTune, (byte)(tune & 0x7F), (byte)(tune >> 7)));
                break;
            case 0x000004:
                // 0–127 spread over the 14-bit range, so that 127 is full volume.
                int volume = (data[0] & 0x7F) * 16383 / 127;
                events.Add(new RawEvent(tick, MasterVolume, (byte)(volume & 0x7F), (byte)(volume >> 7)));
                break;
            case 0x000006:
                events.Add(new RawEvent(tick, MasterTranspose, 0, (byte)Math.Clamp((int)data[0], 40, 88)));
                break;
            default:
                if ((address & 0xFFF0FF) == 0x080007 && data[0] <= 3)
                {
                    events.Add(new RawEvent(tick, PartMode, (byte)((address >> 8) & 0x0F), (byte)(data[0] == 0 ? 0 : 1)));
                }
                break;
        }
    }
}
