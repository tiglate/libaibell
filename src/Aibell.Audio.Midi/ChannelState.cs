namespace Aibell.Audio.Midi;

/// <summary>The controller state of one MIDI channel.</summary>
internal sealed class ChannelState
{
    public int Program, BankMsb, BankLsb, Volume, Expression, Pan, Modulation, ReverbSend, ChorusSend, RpnMsb, RpnLsb;
    public float Bend, BendRange;
    public bool Sustain, Sostenuto, Portamento;

    /// <summary>Portamento time (CC 5), the next note's glide source from Portamento Control (CC 84, -1 when none) and the last note started.</summary>
    public int PortamentoTime, PortamentoSource = -1, LastNote = -1;

    /// <summary>Channel fine tuning (RPN 1) in cents and coarse tuning (RPN 2) in semitones.</summary>
    public float FineTuneCents;

    /// <summary>Channel coarse tuning (RPN 2) in semitones.</summary>
    public int CoarseTune;

    /// <summary>True for a drum part: channel 10 after a reset, or any channel a GS or XG message made one.</summary>
    public bool IsRhythm;

    /// <summary>The last value of every MIDI controller (read by SoundFont modulators).</summary>
    public readonly byte[] Controllers = new byte[128];

    public ChannelState() => Reset();

    public void Reset()
    {
        Program = 0;
        BankMsb = BankLsb = 0;
        Volume = 100;
        Pan = 64;
        ReverbSend = 40;
        ChorusSend = 0;
        Array.Clear(Controllers);
        Controllers[7] = 100;
        Controllers[10] = 64;
        Controllers[11] = 127;
        Controllers[91] = 40;
        PortamentoTime = 0;
        LastNote = -1;
        FineTuneCents = 0;
        CoarseTune = 0;
        ResetControllers();
    }

    /// <summary>
    /// "Reset all controllers" (CC 121): what a performer moves, not how the channel is mixed. The pedals (CC 64 to 66) go up and a pending
    /// Portamento Control note (CC 84) is dropped, as MMA RP-015 has it in FluidSynth's reading (fluid_channel_init_ctrl).
    /// </summary>
    public void ResetControllers()
    {
        Expression = Controllers[11] = 127;
        Modulation = Controllers[1] = 0;
        Bend = 0;
        BendRange = 2;
        Sustain = Sostenuto = Portamento = false;
        PortamentoSource = -1;
        RpnMsb = RpnLsb = 127;
    }
}
