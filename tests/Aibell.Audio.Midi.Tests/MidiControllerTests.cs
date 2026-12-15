using static Aibell.Audio.Midi.Tests.MidiDecoderTests;

namespace Aibell.Audio.Midi.Tests;

/// <summary>Sostenuto, portamento, channel tuning (RPN 1 and 2) and reset controllers (960 ticks are one second at the default tempo).</summary>
[TestFixture]
public class MidiControllerTests
{
    private const int Rate = 44100;

    private static float[] Play(byte[] data, double fromSeconds = 0)
    {
        using MidiDecoder decoder = Open(data);
        if (fromSeconds > 0) Assert.That(decoder.Seek((long)(fromSeconds * Rate)), Is.True);
        return ReadAll(decoder);
    }

    // An organ note A4 (program 20 sustains), with a sostenuto pedal down after the key and up at 1 s.
    private static MidiBuilder.TrackWriter LatchedNote(MidiBuilder.TrackWriter t) =>
        t.Program(0, 0, 19).NoteOn(0, 0, 69, 100).Controller(48, 0, 66, 127).NoteOff(96, 0, 69);

    [Test]
    public void Sostenuto_HoldsTheNotesItLatched_UntilItIsUp()
    {
        float[] pcm = Play(new MidiBuilder().Track(t => LatchedNote(t).Controller(960, 0, 66, 0).End(1920)).ToArray());
        Assert.That(Peak(pcm, 0.4, 0.9), Is.GreaterThan(0.02f));
        Assert.That(Peak(pcm, 1.6, 1.9), Is.LessThan(Peak(pcm, 0.4, 0.9) / 20));
    }

    [Test]
    public void Sostenuto_DoesNotHoldNotesStartedAfterIt()
    {
        float[] pcm = Play(new MidiBuilder().Track(t => t
            .Program(0, 0, 19).Controller(0, 0, 66, 127).NoteOn(48, 0, 69, 100).NoteOff(96, 0, 69).Controller(960, 0, 66, 0).End(1920)).ToArray());
        Assert.That(Peak(pcm, 0.05, 0.08), Is.GreaterThan(0.02f));
        Assert.That(Peak(pcm, 0.6, 0.9), Is.LessThan(Peak(pcm, 0.05, 0.08) / 20));
    }

    [Test]
    public void Sostenuto_UpWhileTheSustainPedalIsDown_LeavesTheNoteToTheSustainPedal()
    {
        float[] pcm = Play(new MidiBuilder().Track(t => LatchedNote(t).Controller(100, 0, 64, 127).Controller(960, 0, 66, 0)
            .Controller(1440, 0, 64, 0).End(2400)).ToArray());
        Assert.That(Peak(pcm, 1.1, 1.4), Is.GreaterThan(0.02f));
        Assert.That(Peak(pcm, 2.1, 2.4), Is.LessThan(Peak(pcm, 1.1, 1.4) / 20));
    }

    [TestCase(66)]
    [TestCase(64)]
    public void ResetAllControllers_ReleasesTheNotesOnlyAPedalHeld(int pedal)
    {
        float[] pcm = Play(new MidiBuilder().Track(t => t
            .Program(0, 0, 19).NoteOn(0, 0, 69, 100).Controller(48, 0, pedal, 127).NoteOff(96, 0, 69).Controller(480, 0, 121, 0).End(1920)).ToArray());
        Assert.That(Peak(pcm, 0.2, 0.45), Is.GreaterThan(0.02f));
        Assert.That(Peak(pcm, 1.0, 1.9), Is.LessThan(Peak(pcm, 0.2, 0.45) / 20));
    }

    [Test]
    public void Seek_IntoANoteTheSostenutoHolds_StartsItAndThePedalStillEndsIt()
    {
        byte[] data = new MidiBuilder().Track(t => LatchedNote(t).Controller(1920, 0, 66, 0).End(3840)).ToArray();
        float[] held = Play(data, 1.0);
        Assert.That(Peak(held, 0.05, 0.5), Is.GreaterThan(0.02f));
        Assert.That(Peak(held, 1.6, 2.5), Is.LessThan(Peak(held, 0.05, 0.5) / 20));
    }

    // A4 after A3 with portamento time CC 5 = value; the second note starts at 1 s and lasts 9 s.
    private static byte[] Glide(int time, bool portamentoOn = true, bool control = false) => new MidiBuilder().Track(t =>
    {
        t.Program(0, 0, 19).Controller(0, 0, 5, time);
        if (portamentoOn) t.Controller(0, 0, 65, 127);
        t.NoteOn(0, 0, 57, 100).NoteOff(960, 0, 57);
        if (control) t.Controller(960, 0, 84, 45);
        t.NoteOn(960, 0, 69, 100).NoteOff(9600, 0, 69);
    }).ToArray();

    [Test]
    public void Portamento_GlidesFromTheLastNote_AndEndsOnTheNewOne()
    {
        // CC 5 = 96 is 8.4 seconds: a straight line from 12 semitones below, half way after 4.2 seconds.
        float[] pcm = Play(Glide(96));
        Assert.That(Frequency(pcm, 0.2), Is.EqualTo(220).Within(4));
        Assert.That(Frequency(pcm, 1.0), Is.EqualTo(221).Within(4));
        Assert.That(Frequency(pcm, 1.0 + 4.2 - 0.093), Is.EqualTo(311).Within(5));
        Assert.That(Frequency(pcm, 9.6), Is.EqualTo(440).Within(4));
        // CC 5 = 32 is half a second.
        Assert.That(Frequency(Play(Glide(32)), 1.7), Is.EqualTo(440).Within(4));
    }

    [Test]
    public void Portamento_Off_StartsOnThePitch()
    {
        Assert.That(Frequency(Play(Glide(96, portamentoOn: false)), 1.0), Is.EqualTo(440).Within(4));
    }

    [Test]
    public void PortamentoControl_GlidesFromTheNoteItNames_EvenWithPortamentoOff()
    {
        // CC 84 = 45 (A2, 110 Hz): two octaves below.
        Assert.That(Frequency(Play(Glide(96, portamentoOn: false, control: true)), 1.0), Is.EqualTo(111).Within(4));
    }

    [Test]
    public void Seek_IntoAGlidingNote_StartsItOnItsPitch()
    {
        Assert.That(Frequency(Play(Glide(96), 3.0), 0.05), Is.EqualTo(440).Within(4));
    }

    [Test]
    public void Seek_RestartingHeldNotes_KeepsTheLastNotePlayedAsTheGlideSource()
    {
        // A4, then A3 (the last played), both held across the seek target; after they end, A5 glides from A3 (220 Hz), not from A4.
        byte[] data = new MidiBuilder().Track(t => t
            .Program(0, 0, 19).Controller(0, 0, 65, 127).Controller(0, 0, 5, 96).NoteOn(0, 0, 69, 100).NoteOn(96, 0, 57, 100)
            .NoteOff(1440, 0, 69).NoteOff(1440, 0, 57).NoteOn(1920, 0, 81, 100).NoteOff(3840, 0, 81)).ToArray();
        float[] through = Play(data);
        float[] seeked = Play(data, 1.0);
        Assert.That(Frequency(through, 2.0), Is.EqualTo(224).Within(8));
        Assert.That(Frequency(seeked, 1.0), Is.EqualTo(224).Within(8));
    }

    [Test]
    public void ResetAllControllers_TurnsPortamentoOff()
    {
        byte[] data = new MidiBuilder().Track(t => t
            .Program(0, 0, 19).Controller(0, 0, 65, 127).Controller(0, 0, 5, 96).NoteOn(0, 0, 57, 100).NoteOff(480, 0, 57)
            .Controller(480, 0, 121, 0).NoteOn(960, 0, 69, 100).NoteOff(2880, 0, 69)).ToArray();
        Assert.That(Frequency(Play(data), 1.0), Is.EqualTo(440).Within(4));
    }

    private static byte[] Tuned(int rpn, int msb, int? lsb = null) => new MidiBuilder().Track(t =>
    {
        t.Program(0, 0, 19).Controller(0, 0, 101, 0).Controller(0, 0, 100, rpn).Controller(0, 0, 6, msb);
        if (lsb is int value) t.Controller(0, 0, 38, value);
        t.NoteOn(0, 0, 69, 100).NoteOff(1920, 0, 69);
    }).ToArray();

    [TestCase(2, 76, null, 880)]
    [TestCase(2, 52, null, 220)]
    [TestCase(1, 96, null, 452.9)]
    [TestCase(1, 32, null, 427.5)]
    [TestCase(1, 64, 0, 440)]
    [TestCase(1, 127, 127, 466.1)]
    public void ChannelTuning_ShiftsThePitch(int rpn, int msb, int? lsb, double hz)
    {
        Assert.That(Frequency(Play(Tuned(rpn, msb, lsb)), 0.3), Is.EqualTo(hz).Within(4));
    }

    [Test]
    public void DataEntry_ForAnNrpn_LeavesTheTuningAlone()
    {
        byte[] data = new MidiBuilder().Track(t => t
            .Program(0, 0, 19).Controller(0, 0, 101, 0).Controller(0, 0, 100, 2).Controller(0, 0, 99, 1).Controller(0, 0, 98, 8)
            .Controller(0, 0, 6, 100).NoteOn(0, 0, 69, 100).NoteOff(1920, 0, 69)).ToArray();
        Assert.That(Frequency(Play(data), 0.3), Is.EqualTo(440).Within(4));
    }
}
