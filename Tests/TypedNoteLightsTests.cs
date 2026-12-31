using System.Linq;
using Avalonia.Input;
using JingleBox2.Views;
using System.Collections.ObjectModel;
using JingleBox2.Audio.Records;
using JingleBox2.Midi;
using JingleBox2.SoundDevices.SoundMachines;
using JingleBox2.Tracker.Records;
using JingleBox2.ViewModels;
using Xunit;

namespace JingleBox2.Tests;

/// <summary>
/// A note played by hand into the pattern lights the drawn keyboards beside it.
/// </summary>
/// <remarks>
/// It never used to. Typing a part sounded each note and said so to nothing, so a machine's
/// window open beside the pattern sat dark while somebody wrote into it, and the hardware was the
/// only keyboard that lit anything. That is the shape the one road exists to end: a letter, a
/// mouse on a drawn key and a key on a keyboard are one gesture, and anything that hears one and
/// not the others is a picture that is wrong depending on which you used.
///
/// No window. <see cref="TrackerViewModel"/> takes an engine that makes no sound, which is what
/// the transport tests already hand it.
/// </remarks>
public class TypedNoteLightsTests
{
    /// <summary>A note typed into the pattern is a key down, as far as anything drawing is concerned.</summary>
    [Fact]
    public void A_note_played_by_hand_lights_the_keyboards()
    {
        var tracker = Bench();

        tracker.Plays.Press(MidiRouter.TheHand, new Note(48), 100);

        Assert.True(tracker.MidiKeys!.Holds(48));
    }

    /// <summary>And letting go puts it out, which is the half that leaves a light stuck.</summary>
    [Fact]
    public void And_letting_go_puts_it_out()
    {
        var tracker = Bench();

        tracker.Plays.Press(MidiRouter.TheHand, new Note(48), 100);
        tracker.Plays.Let(MidiRouter.TheHand, new Note(48));

        Assert.False(tracker.MidiKeys!.Holds(48));
    }

    /// <summary>
    /// A tracker with no monitor behind it still plays, rather than refusing.
    /// </summary>
    /// <remarks>
    /// Which is what it has for the moment between being built and being wired, and what it has
    /// for ever in a test that only wants to hear a note. The road is the same road; it simply
    /// has one fewer thing on the end of it.
    /// </remarks>
    [Fact]
    public void A_tracker_with_nobody_watching_still_plays()
    {
        var tracker = new TrackerViewModel(
            new QuietAudio(), new SoundMachineRack(),
            new ObservableCollection<Recording>(), new SoundMachineProjects());

        tracker.Plays.Press(MidiRouter.TheHand, new Note(48), 100);
        tracker.Plays.Let(MidiRouter.TheHand, new Note(48));
    }

    /// <summary>A letter let go of ends the note it started, though the octave moved in between.</summary>
    [Fact]
    public void A_letter_lets_go_of_the_note_it_started()
    {
        var tracker = Bench();
        var typed = new TypedNotes();
        tracker.Octave = 4;

        Assert.True(typed.Press(Key.Z, tracker, repeats: false));
        Assert.True(tracker.MidiKeys!.Holds(48));

        tracker.StepOctave(1);

        Assert.True(typed.Let(Key.Z, tracker));
        Assert.False(tracker.MidiKeys.Holds(48));
        Assert.False(typed.Let(Key.Z, tracker));
    }

    /// <summary>Letting go of everything ends every letter that was down.</summary>
    [Fact]
    public void Letting_all_go_leaves_nothing_held()
    {
        var tracker = Bench();
        var typed = new TypedNotes();
        tracker.Octave = 4;

        typed.Press(Key.Z, tracker, repeats: false);
        typed.Press(Key.C, tracker, repeats: false);
        typed.LetAll(tracker);

        Assert.False(tracker.MidiKeys!.Holds(48));
        Assert.False(tracker.MidiKeys.Holds(52));
    }

    /// <summary>A held letter writes once where repeats do not count, and a line each where they do.</summary>
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 3)]
    public void A_held_letter_writes_as_often_as_it_is_asked_to(bool repeats, int written)
    {
        var tracker = Bench();
        var typed = new TypedNotes();
        tracker.IsRecording = true;

        for (int press = 0; press < 3; press++) typed.Press(Key.Z, tracker, repeats);

        var pattern = tracker.CurrentPattern!;

        Assert.Equal(written, Enumerable.Range(0, pattern.Lines).Count(line => pattern[line, 0].Note.IsPlayable));
    }

    /// <summary>A key that is no note is somebody else's, and one out of range is still the keyboard's.</summary>
    [Fact]
    public void Only_the_keyboards_own_keys_are_taken()
    {
        var tracker = Bench();
        var typed = new TypedNotes();
        tracker.Octave = 9;

        Assert.False(typed.Press(Key.Delete, tracker, repeats: false));
        Assert.True(typed.Press(Key.P, tracker, repeats: false));
        Assert.False(typed.Let(Key.P, tracker));
    }

    /// <summary>A tracker with a monitor on it, which is how the application wires one.</summary>
    private static TrackerViewModel Bench()
    {
        var tracker = new TrackerViewModel(
            new QuietAudio(), new SoundMachineRack(),
            new ObservableCollection<Recording>(), new SoundMachineProjects());

        tracker.MidiKeys = new MidiMonitor();

        return tracker;
    }
}
