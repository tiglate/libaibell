namespace Aibell.Audio.Midi;

/// <summary>
/// A General MIDI style synthesizer with no sound bank: 16 channels, 64 pitched voices and 24 drum voices, an effects bus (reverb and chorus sends,
/// CC 91 and 93) and a smooth peak limiter. It handles notes, program change, bank select (stored), modulation, volume, expression, pan, sustain pedal,
/// pitch bend with its range (RPN 0), all notes/sound off and reset controllers, and the system messages of <see cref="MidiSysEx"/> (resets, drum
/// parts on any channel, master volume, transpose and tune). Deterministic: noise generators belong to voices and every voice
/// parameter changes only at fixed positions of the timeline, so the same file renders to the same samples however the reads are split. Allocation-free
/// once built.
/// </summary>
internal sealed class MidiSynth
{
    /// <summary>Frames between refreshes of voice parameters.</summary>
    public const int ControlFrames = 64;

    private const int TonePolyphony = 64;
    private const int DrumPolyphony = 24;
    private const int SamplePolyphony = 96;
    private const float VoiceGain = .2f;

    private readonly ToneVoice[] tones = new ToneVoice[TonePolyphony];
    private readonly DrumVoice[] drums = new DrumVoice[DrumPolyphony];
    private readonly SampleVoice[] samples = new SampleVoice[SamplePolyphony];
    private readonly Voice[] all = new Voice[TonePolyphony + DrumPolyphony + SamplePolyphony];
    private readonly SoundFont? bank;
    private readonly ChannelState[] channels = new ChannelState[16];
    private readonly float[] reverbBus = new float[ControlFrames];
    private readonly float[] chorusBus = new float[ControlFrames];
    private readonly Reverb reverb;
    private readonly Chorus chorus;
    private long clock;
    // The notes a replay without sound has left down: velocity (0 when up) and whether only the sustain pedal holds them.
    private readonly byte[] chasedVelocity = new byte[16 * 128];
    private readonly bool[] chasedByPedal = new bool[16 * 128];
    private float masterGain;
    private int masterTranspose;
    private double masterTuneSemitones;

    public MidiSynth(int sampleRate, SoundFont? bank = null)
    {
        SampleRate = sampleRate;
        this.bank = bank;
        Tables = WaveTables.For(sampleRate);
        Runtime = [.. Timbres.Families.Select((t, i) => new TimbreRuntime(i, t, sampleRate))];
        for (int i = 0; i < tones.Length; i++) all[i] = tones[i] = new ToneVoice();
        for (int i = 0; i < drums.Length; i++) all[TonePolyphony + i] = drums[i] = new DrumVoice();
        for (int i = 0; i < samples.Length; i++) all[TonePolyphony + DrumPolyphony + i] = samples[i] = new SampleVoice();
        for (int i = 0; i < channels.Length; i++) channels[i] = new ChannelState();
        reverb = new Reverb(sampleRate);
        chorus = new Chorus(sampleRate);
        Reset();
    }

    public int SampleRate { get; }

    internal float[][][] Tables { get; }

    internal TimbreRuntime[] Runtime { get; }

    public void Reset()
    {
        foreach (Voice v in all) v.Stage = Stage.Off;
        for (int i = 0; i < channels.Length; i++)
        {
            channels[i].Reset();
            channels[i].IsRhythm = i == 9;
        }
        Array.Clear(chasedVelocity);
        Array.Clear(chasedByPedal);
        masterGain = 1;
        masterTranspose = 0;
        masterTuneSemitones = 0;
        reverb.Clear();
        chorus.Clear();
        clock = 0;
    }

    /// <summary>
    /// Starts the notes that a replay with <c>sound</c> false left down, as after a seek into the middle of them: every note of a melodic part
    /// still held by its key or by the sustain pedal starts again from its attack with its velocity. Drum notes are not struck again, since a
    /// drum hit at the seek target was not played there.
    /// </summary>
    public void RestartChasedNotes()
    {
        for (int ch = 0; ch < channels.Length; ch++)
        {
            ChannelState channel = channels[ch];
            for (int note = 0; note < 128; note++)
            {
                int index = ch * 128 + note;
                byte velocity = chasedVelocity[index];
                if (velocity == 0 || channel.IsRhythm) continue;
                NoteOn(ch, note, velocity);
                if (!chasedByPedal[index]) continue;
                foreach (Voice v in all)
                {
                    if (v.Stage != Stage.Off && v.Channel == ch && v.Note == note) v.Held = true;
                }
            }
        }
        Array.Clear(chasedVelocity);
        Array.Clear(chasedByPedal);
    }

    private void ChaseOff(int ch, int note)
    {
        int index = ch * 128 + note;
        if (chasedVelocity[index] == 0) return;
        if (channels[ch].Sustain) chasedByPedal[index] = true;
        else chasedVelocity[index] = 0;
    }

    private void ForgetChased(int ch, bool keepPedal)
    {
        for (int note = 0; note < 128; note++)
        {
            int index = ch * 128 + note;
            if (keepPedal && channels[ch].Sustain && chasedVelocity[index] != 0) chasedByPedal[index] = true;
            else chasedVelocity[index] = 0;
        }
    }

    /// <summary>The shift in semitones the master transpose and tune give a voice of <paramref name="channel"/> (drum parts are tuned, not transposed).</summary>
    internal double MasterPitch(ChannelState channel) => masterTuneSemitones + (channel.IsRhythm ? 0 : masterTranspose);

    /// <summary>Applies one message. With <paramref name="sound"/> false, note messages are ignored (used to restore controller state after a seek).</summary>
    public void Handle(in TimedEvent e, bool sound = true)
    {
        if (e.Status > 0xF0)
        {
            System(e, sound);
            return;
        }
        int ch = e.Status & 0x0F;
        ChannelState channel = channels[ch];
        switch (e.Status & 0xF0)
        {
            case 0x80:
                if (sound) NoteOff(ch, e.Data1);
                else ChaseOff(ch, e.Data1);
                break;
            case 0x90:
                if (!sound)
                {
                    if (e.Data2 == 0) ChaseOff(ch, e.Data1);
                    else
                    {
                        chasedVelocity[ch * 128 + e.Data1] = e.Data2;
                        chasedByPedal[ch * 128 + e.Data1] = false;
                    }
                }
                else if (e.Data2 == 0) NoteOff(ch, e.Data1);
                else NoteOn(ch, e.Data1, e.Data2);
                break;
            case 0xB0:
                Controller(ch, channel, e.Data1, e.Data2, sound);
                break;
            case 0xC0:
                channel.Program = e.Data1;
                break;
            case 0xE0:
                channel.Bend = ((e.Data2 << 7 | e.Data1) - 8192) / 8192f;
                break;
        }
    }

    /// <summary>Renders <paramref name="frames"/> stereo frames (overwriting the buffer).</summary>
    public void Render(Span<float> destination, int frames)
    {
        int offset = 0;
        while (offset < frames)
        {
            int phase = (int)(clock % ControlFrames);
            if (phase == 0) ControlTick();
            int count = Math.Min(frames - offset, ControlFrames - phase);
            Span<float> output = destination.Slice(offset * 2, count * 2);
            output.Clear();
            reverbBus.AsSpan(0, count).Clear();
            chorusBus.AsSpan(0, count).Clear();
            foreach (Voice v in all)
            {
                if (v.Stage != Stage.Off) v.Render(output, reverbBus, chorusBus, count);
            }
            chorus.Process(chorusBus, output, count);
            reverb.Process(reverbBus, output, count);
            for (int i = 0; i < output.Length; i++) output[i] = Limit(output[i] * masterGain);
            offset += count;
            clock += count;
        }
    }

    internal float Coefficient(float tau) => MathF.Exp(-1f / (MathF.Max(tau, 1e-4f) * SampleRate));

    /// <summary>Left and right amplitude (constant-power pan; volume and expression follow a squared curve like GM synths do) and the reverb and chorus send amplitudes.</summary>
    internal static (float Left, float Right, float Reverb, float Chorus) Mix(Voice v, ChannelState channel)
    {
        float volume = channel.Volume / 127f * (channel.Expression / 127f);
        float amplitude = VoiceGain * v.Velocity * v.Velocity * volume * volume;
        float angle = (Math.Clamp(channel.Pan, 1, 127) - 1) / 126f * (MathF.PI / 2);
        return (amplitude * MathF.Cos(angle), amplitude * MathF.Sin(angle), amplitude * channel.ReverbSend / 127f, amplitude * channel.ChorusSend / 127f);
    }

    // The messages of MidiSysEx.
    private void System(in TimedEvent e, bool sound)
    {
        switch (e.Status)
        {
            case MidiSysEx.Reset:
                Reset();
                break;
            case MidiSysEx.PartMode when e.Data1 < channels.Length:
                // A part changing mode starts over as that kind of part: its notes stop, its controllers reset and it plays program 1.
                ChannelState channel = channels[e.Data1];
                if (sound) foreach (Voice v in all) if (v.Channel == e.Data1) v.Stage = Stage.Off;
                ForgetChased(e.Data1, keepPedal: false);
                channel.ResetControllers();
                channel.Program = 0;
                channel.IsRhythm = e.Data2 != 0;
                break;
            case MidiSysEx.MasterVolume:
                // The same squared curve as channel volume.
                float volume = (e.Data2 << 7 | e.Data1) / 16383f;
                masterGain = volume * volume;
                break;
            case MidiSysEx.MasterTranspose:
                masterTranspose = e.Data2 - 64;
                break;
            case MidiSysEx.MasterTune:
                masterTuneSemitones = ((e.Data2 << 7 | e.Data1) - 1024) / 1000.0;
                break;
        }
    }

    private void ControlTick()
    {
        foreach (Voice v in all)
        {
            if (v.Stage != Stage.Off) v.Control(this, channels[v.Channel]);
        }
    }

    private void NoteOn(int ch, int note, int velocity)
    {
        NoteOff(ch, note);
        ChannelState channel = channels[ch];
        if (bank is not null && StartSamples(ch, channel, note, velocity)) return;
        Voice v = channel.IsRhythm ? Allocate(drums) : Allocate(tones);
        v.Channel = ch;
        v.Held = false;
        v.Age = clock;
        v.Start(this, channel, note, velocity / 127f);
    }

    // Plays the note from the SoundFont preset of the channel (bank select and program change; a drum part uses the percussion bank 128).
    // False when the bank has nothing for it, so the built-in instruments take over.
    private bool StartSamples(int ch, ChannelState channel, int note, int velocity)
    {
        bool percussion = channel.IsRhythm;
        SoundFont.Preset? preset = bank!.FindPreset(percussion ? 128 : channel.BankMsb, channel.Program, percussion);
        if (preset is null) return false;
        bool started = false;
        foreach (SoundFont.SampleZone zone in preset.Zones)
        {
            if (note < zone.KeyLo || note > zone.KeyHi || velocity < zone.VelLo || velocity > zone.VelHi) continue;
            if (zone.ExclusiveClass != 0)
            {
                foreach (SampleVoice other in samples)
                {
                    if (other.Stage != Stage.Off && other.Channel == ch && other.ExclusiveClass == zone.ExclusiveClass) other.ForceRelease();
                }
            }
            SampleVoice v = (SampleVoice)Allocate(samples);
            v.Channel = ch;
            v.Held = false;
            v.Age = clock;
            v.Begin(this, bank, zone, channel, note, velocity);
            started = true;
        }
        return started;
    }

    private void NoteOff(int ch, int note)
    {
        foreach (Voice v in samples)
        {
            if (v.Stage == Stage.Off || v.Stage == Stage.Release || v.Channel != ch || v.Note != note) continue;
            if (channels[ch].Sustain) v.Held = true;
            else v.Release();
        }
        foreach (Voice v in tones)
        {
            if (v.Stage == Stage.Off || v.Stage == Stage.Release || v.Channel != ch || v.Note != note) continue;
            if (channels[ch].Sustain) v.Held = true;
            else v.Release();
        }
    }

    private void Controller(int ch, ChannelState channel, int controller, int value, bool sound)
    {
        channel.Controllers[controller] = (byte)value;
        switch (controller)
        {
            case 0: channel.BankMsb = value; break;
            case 32: channel.BankLsb = value; break;
            case 1: channel.Modulation = value; break;
            case 7: channel.Volume = value; break;
            case 10: channel.Pan = value; break;
            case 11: channel.Expression = value; break;
            case 91: channel.ReverbSend = value; break;
            case 93: channel.ChorusSend = value; break;
            case 64:
                channel.Sustain = value >= 64;
                if (!channel.Sustain)
                {
                    ReleaseHeld(ch);
                    for (int note = 0; note < 128; note++)
                    {
                        if (chasedByPedal[ch * 128 + note]) chasedVelocity[ch * 128 + note] = 0;
                        chasedByPedal[ch * 128 + note] = false;
                    }
                }
                break;
            case 98 or 99: channel.RpnMsb = channel.RpnLsb = 127; break;
            case 100: channel.RpnLsb = value; break;
            case 101: channel.RpnMsb = value; break;
            case 6:
                if (channel.RpnMsb == 0 && channel.RpnLsb == 0) channel.BendRange = Math.Max(value, 1);
                break;
            case 120:
                if (sound) foreach (Voice v in all) if (v.Channel == ch) v.Stage = Stage.Off;
                ForgetChased(ch, keepPedal: false);
                break;
            case 121:
                channel.ResetControllers();
                break;
            case 123:
                ForgetChased(ch, keepPedal: true);
                if (!sound) break;
                foreach (Voice v in all)
                {
                    if (v.Stage == Stage.Off || v.Channel != ch || v.IsDrum) continue;
                    if (channel.Sustain) v.Held = true;
                    else v.Release();
                }
                break;
        }
    }

    private void ReleaseHeld(int ch)
    {
        foreach (Voice v in all)
        {
            if (v.Held && v.Channel == ch)
            {
                v.Held = false;
                v.Release();
            }
        }
    }

    // A free voice; otherwise the oldest one already dying; otherwise the oldest.
    private static Voice Allocate(Voice[] pool)
    {
        Voice best = pool[0];
        foreach (Voice v in pool)
        {
            if (v.Stage == Stage.Off) return v;
            if (Rank(v) < Rank(best)) best = v;
        }
        return best;

        static long Rank(Voice v) => (v.Stage == Stage.Release ? 0 : long.MaxValue / 2) + v.Age;
    }

    // Linear up to 0.6, then a smooth tanh shoulder: loud chords never wrap or hard-clip.
    private static float Limit(float x)
    {
        float a = MathF.Abs(x);
        if (a <= .6f) return x;
        float shaped = .6f + .4f * MathF.Tanh((a - .6f) / .4f);
        return x < 0 ? -shaped : shaped;
    }
}
