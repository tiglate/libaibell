using static Aibell.Audio.Midi.Tests.MidiDecoderTests;

namespace Aibell.Audio.Midi.Tests;

[TestFixture]
public class MidiSysExTests
{
    // F0, the length, the body and F7.
    private static byte[] SysEx(params byte[] body) => [0xF0, (byte)(body.Length + 1), .. body, 0xF7];

    // A Roland GS data set 1 message with its checksum.
    private static byte[] Gs(int a1, int a2, int a3, int value)
    {
        int checksum = (128 - (a1 + a2 + a3 + value) % 128) % 128;
        return SysEx(0x41, 0x10, 0x42, 0x12, (byte)a1, (byte)a2, (byte)a3, (byte)value, (byte)checksum);
    }

    private static byte[] Xg(int a1, int a2, int a3, params byte[] data) => SysEx([0x43, 0x10, 0x4C, (byte)a1, (byte)a2, (byte)a3, .. data]);

    // One second of note 69 on a channel after the messages.
    private static float[] Render(int channel, params byte[][] messages)
    {
        byte[] data = new MidiBuilder().Track(t =>
        {
            foreach (byte[] message in messages) t.At(0).Raw(message);
            t.NoteOn(10, channel, 69, 100).NoteOff(970, channel, 69);
        }).ToArray();
        using MidiDecoder decoder = Open(data);
        return ReadAll(decoder);
    }

    private static bool SoundsLikeA440(float[] pcm) => Math.Abs(Frequency(pcm, 0.1) - 440) < 5;

    [Test]
    public void Gs_UseForRhythmPart_MakesAChannelADrumPart()
    {
        Assert.That(SoundsLikeA440(Render(0)), Is.True);
        // Block 1 is part 1, channel 1; value 1 is drum map 1.
        Assert.That(SoundsLikeA440(Render(0, Gs(0x40, 0x11, 0x15, 1))), Is.False);
        // Block 0 is part 10: turned into a normal part, channel 10 plays the pitched note.
        Assert.That(SoundsLikeA440(Render(9)), Is.False);
        Assert.That(SoundsLikeA440(Render(9, Gs(0x40, 0x10, 0x15, 0))), Is.True);
        // Block A is part 11, channel 11.
        Assert.That(SoundsLikeA440(Render(10, Gs(0x40, 0x1A, 0x15, 2))), Is.False);
    }

    [Test]
    public void Gs_MessageWithAWrongChecksum_IsIgnored()
    {
        byte[] message = Gs(0x40, 0x11, 0x15, 1);
        message[^2] ^= 1;
        Assert.That(SoundsLikeA440(Render(0, message)), Is.True);
    }

    [Test]
    public void Gs_Reset_ReturnsDrumPartsToChannel10()
    {
        Assert.That(SoundsLikeA440(Render(0, Gs(0x40, 0x11, 0x15, 1), Gs(0x40, 0x00, 0x7F, 0))), Is.True);
        Assert.That(SoundsLikeA440(Render(9, Gs(0x40, 0x10, 0x15, 0), Gs(0x40, 0x00, 0x7F, 0))), Is.False);
    }

    [Test]
    public void Xg_PartMode_MakesAChannelADrumPart_AndXgSystemOnUndoesIt()
    {
        Assert.That(SoundsLikeA440(Render(3, Xg(0x08, 0x03, 0x07, 1))), Is.False);
        Assert.That(SoundsLikeA440(Render(9, Xg(0x08, 0x09, 0x07, 0))), Is.True);
        Assert.That(SoundsLikeA440(Render(3, Xg(0x08, 0x03, 0x07, 1), Xg(0x00, 0x00, 0x7E, 0))), Is.True);
    }

    [Test]
    public void Xg_MasterTranspose_ShiftsPitchedNotes()
    {
        // 64 + 12: an octave up.
        Assert.That(Frequency(Render(0, Xg(0x00, 0x00, 0x06, 76)), 0.1), Is.EqualTo(880).Within(8));
        Assert.That(Frequency(Render(0, Xg(0x00, 0x00, 0x06, 52)), 0.1), Is.EqualTo(220).Within(4));
    }

    [Test]
    public void Xg_MasterTune_DetunesInTenthsOfACent()
    {
        // 24 (nibbles 0 0 1 8) is 1024 - 1000: 100 cents, a semitone down (415.3 Hz), far from the ends of the range.
        float[] pcm = Render(0, Xg(0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x08));
        Assert.That(Frequency(pcm, 0.1), Is.EqualTo(415.3).Within(4));
        // 2047 (0 7 F F) is the top of the range: +102.3 cents.
        Assert.That(Frequency(Render(0, Xg(0x00, 0x00, 0x00, 0x00, 0x07, 0x0F, 0x0F)), 0.1), Is.EqualTo(466.8).Within(4));
    }

    [Test]
    public void MasterVolume_UniversalAndXg_ScaleTheOutput()
    {
        float full = Peak(Render(0), 0.1, 0.9);
        // Universal real-time Master Volume at half (LSB 0, MSB 64) and XG Master Volume at half: the squared curve gives a quarter.
        float universal = Peak(Render(0, SysEx(0x7F, 0x7F, 0x04, 0x01, 0x00, 0x40)), 0.1, 0.9);
        float xg = Peak(Render(0, Xg(0x00, 0x00, 0x04, 64)), 0.1, 0.9);
        Assert.That(universal / full, Is.EqualTo(0.25).Within(0.02));
        Assert.That(xg / full, Is.EqualTo(universal / full).Within(0.02));
        Assert.That(Peak(Render(0, SysEx(0x7F, 0x7F, 0x04, 0x01, 0x00, 0x00)), 0.1, 0.9), Is.Zero);
        // XG's 127, the default, is full volume.
        Assert.That(Peak(Render(0, Xg(0x00, 0x00, 0x04, 127)), 0.1, 0.9), Is.EqualTo(full));
    }

    [Test]
    public void Gm2SystemOn_ResetsMasterSettings()
    {
        float pcmFull = Peak(Render(0), 0.1, 0.9);
        float afterReset = Peak(Render(0, Xg(0x00, 0x00, 0x04, 0), SysEx(0x7E, 0x7F, 0x09, 0x03)), 0.1, 0.9);
        Assert.That(afterReset, Is.EqualTo(pcmFull).Within(1e-6));
    }

    [Test]
    public void UnknownAndTruncatedMessages_AreIgnored()
    {
        float[] plain = Render(0);
        float[] noisy = Render(0, SysEx(0x41), SysEx(0x43, 0x10, 0x4C), SysEx(0x7D, 1, 2, 3, 4), Gs(0x40, 0x00, 0x04, 0), Xg(0x02, 0x01, 0x00, 1));
        Assert.That(noisy, Is.EqualTo(plain));
    }
}
