using static Aibell.Audio.Midi.Tests.MidiDecoderTests;

namespace Aibell.Audio.Midi.Tests;

/// <summary>Seeking into notes that are still sounding (960 ticks are one second at the default tempo).</summary>
[TestFixture]
public class MidiSeekTests
{
    private const int Rate = 44100;

    private static float[] PlayFrom(byte[] data, double seconds)
    {
        using MidiDecoder decoder = Open(data);
        Assert.That(decoder.Seek((long)(seconds * Rate)), Is.True);
        return ReadAll(decoder);
    }

    [Test]
    public void Seek_IntoAHeldNote_StartsItAgain()
    {
        byte[] data = new MidiBuilder().Track(t => t.Program(0, 0, 19).NoteOn(0, 0, 69, 100).NoteOff(2880, 0, 69)).ToArray();
        float[] rest = PlayFrom(data, 1.0);
        Assert.That(Peak(rest, 0.05, 0.5), Is.GreaterThan(0.02f));
        Assert.That(Frequency(rest, 0.1), Is.EqualTo(440).Within(5));
        // It still ends where the file ends it.
        Assert.That(Peak(rest, 2.5, 2.9), Is.LessThan(Peak(rest, 0.05, 0.5) / 20));
    }

    [Test]
    public void Seek_IntoANoteHeldByTheSustainPedal_StartsItAndThePedalStillEndsIt()
    {
        byte[] data = new MidiBuilder().Track(t => t
            .Program(0, 0, 19).Controller(0, 0, 64, 127).NoteOn(0, 0, 69, 100).NoteOff(96, 0, 69).Controller(1920, 0, 64, 0).End(3840)).ToArray();
        float[] held = PlayFrom(data, 1.0);
        Assert.That(Peak(held, 0.05, 0.5), Is.GreaterThan(0.02f));
        Assert.That(Peak(held, 1.8, 2.5), Is.LessThan(Peak(held, 0.05, 0.5) / 20));
        // After the pedal is up there is nothing to restart.
        Assert.That(Peak(PlayFrom(data, 2.5), 0, 1), Is.LessThan(1e-4f));
    }

    [Test]
    public void Seek_PastANoteThatWasReleased_KeepsItSilent()
    {
        byte[] data = new MidiBuilder().Track(t => t.NoteOn(0, 0, 69, 100).NoteOff(480, 0, 69).End(2880)).ToArray();
        Assert.That(Peak(PlayFrom(data, 1.0), 0, 1), Is.LessThan(1e-4f));
    }

    [Test]
    public void Seek_PastADrumHit_DoesNotStrikeItAgain()
    {
        byte[] data = new MidiBuilder().Track(t => t.NoteOn(0, 9, 38, 120).NoteOff(2880, 9, 38)).ToArray();
        Assert.That(Peak(PlayFrom(data, 1.0), 0, 1), Is.LessThan(1e-4f));
    }

    [Test]
    public void Seek_AfterAllNotesOff_RestartsNothing()
    {
        byte[] data = new MidiBuilder().Track(t => t.NoteOn(0, 0, 69, 100).NoteOn(0, 0, 72, 100).Controller(480, 0, 123, 0).End(2880)).ToArray();
        Assert.That(Peak(PlayFrom(data, 1.0), 0, 1), Is.LessThan(1e-4f));
    }

    [Test]
    public void Seek_TwiceToTheSamePlace_GivesTheSameSamples()
    {
        byte[] data = new MidiBuilder().Track(t => t.Program(0, 0, 19).NoteOn(0, 0, 69, 100).NoteOn(0, 0, 76, 90).NoteOff(2880, 0, 69).NoteOff(2880, 0, 76)).ToArray();
        using MidiDecoder decoder = Open(data);
        decoder.Seek(Rate);
        float[] first = ReadAll(decoder);
        decoder.Seek(Rate / 2);
        ReadAll(decoder);
        decoder.Seek(Rate);
        Assert.That(ReadAll(decoder), Is.EqualTo(first));
    }
}
