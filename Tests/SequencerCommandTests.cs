using System.Collections.ObjectModel;
using System.Linq;
using JingleBox2.Audio.Records;
using JingleBox2.Shortcuts.Enums;
using JingleBox2.Shortcuts.Interfaces;
using JingleBox2.SoundDevices.SoundMachines;
using JingleBox2.Tracker;
using JingleBox2.Tracker.Records;
using JingleBox2.ViewModels;
using Xunit;

namespace JingleBox2.Tests;

/// <summary>
/// What TRACKER does to cells done to notes, blocks and patterns on SEQUENCER, over a real tracker.
/// </summary>
public class SequencerCommandTests
{
    private static readonly TrackerCommand Roll = new(TrackerCommand.Retrigger, 0x04);
    private static readonly TrackerCommand Pan = new(TrackerCommand.SetPan, 0x20);

    private readonly TrackerViewModel _tracker = new(
        new QuietAudio(), new SoundMachineRack(), new ObservableCollection<Recording>(), new SoundMachineProjects());

    private readonly SequencerViewModel _page;

    /// <summary>Puts the page in front of a fresh song.</summary>
    public SequencerCommandTests() => _page = new SequencerViewModel(_tracker) { IsShown = true };

    private Pattern Pattern => _tracker.Song.PatternAt(_page.Slot)!;

    /// <summary>The lines of the first track that hold a command.</summary>
    private int[] LinesWith(TrackerCommand command) =>
        Enumerable.Range(0, Pattern.Lines).Where(line => Pattern[line, 0].Effect == command).ToArray();

    /// <summary>A roll lasts as long as its note, and goes along when the note is stretched, moved or shortened.</summary>
    [Fact]
    public void A_roll_lasts_as_long_as_its_note()
    {
        _page.Draw(8, 4, new Note(48));
        _page.SetCommand(Roll);

        Assert.Equal(new[] { 8, 9, 10, 11 }, LinesWith(Roll));
        Assert.True(Assert.Single(_page.Selected).Lasts);

        _page.Lengthen(2);
        Assert.Equal(new[] { 8, 9, 10, 11, 12, 13 }, LinesWith(Roll));

        _page.Nudge(4, 0);
        Assert.Equal(new[] { 12, 13, 14, 15, 16, 17 }, LinesWith(Roll));

        _page.Lengthen(-4);
        Assert.Equal(new[] { 12, 13 }, LinesWith(Roll));
    }

    /// <summary>A copy rolls as long as the note it came from, and both halves of a split do.</summary>
    [Fact]
    public void A_copy_and_a_split_keep_the_roll()
    {
        _page.Draw(0, 4, new Note(48));
        _page.SetCommand(Roll);
        _page.RepeatNotes();
        Assert.Equal(Enumerable.Range(0, 8), LinesWith(Roll));

        _page.Place(_page.InSong(6));
        _page.SplitNotes();
        Assert.Equal(3, _page.Notes.Count);
        Assert.Equal(Enumerable.Range(0, 8), LinesWith(Roll));
    }

    /// <summary>Another command takes the place of the roll on every line, and taking it off leaves none.</summary>
    [Fact]
    public void Changing_and_taking_off_leave_nothing_behind()
    {
        _page.Draw(0, 4, new Note(48));
        _page.SetCommand(Roll);
        Assert.True(_page.HasCommand);

        _page.SetCommand(Pan);
        Assert.Empty(LinesWith(Roll));
        Assert.Equal(new[] { 0 }, LinesWith(Pan));

        _page.TakeCommandOffCommand.Execute(null);
        Assert.False(_page.HasCommand);
        Assert.Empty(LinesWith(Pan));

        ((IShortcutContext)_tracker).Do(ShortcutAction.Undo);
        Assert.Equal(new[] { 0 }, LinesWith(Pan));
    }

    /// <summary>A roll typed on one line of a longer note on TRACKER stays on that line when the note moves.</summary>
    [Fact]
    public void A_roll_on_one_line_stays_one()
    {
        _page.Draw(0, 4, new Note(48));
        Pattern[0, 0] = Pattern[0, 0] with { Effect = Roll };
        _page.IsShown = false;
        _page.IsShown = true;
        _page.SelectAll();
        Assert.False(_page.Selected[0].Lasts);

        _page.Nudge(4, 0);
        Assert.Equal(new[] { 4 }, LinesWith(Roll));
    }

    /// <summary>A volume is the note's velocity, a tempo goes to the song, and with nothing picked nothing happens.</summary>
    [Fact]
    public void Volume_and_tempo_go_where_they_live()
    {
        _page.SetCommand(Roll);
        Assert.Empty(LinesWith(Roll));

        _page.Draw(8, 4, new Note(48));
        _page.SetCommand(new TrackerCommand(TrackerCommand.SetVolume, 0x30));
        Assert.Equal(0x30, Pattern[8, 0].Volume);
        Assert.True(Pattern[8, 0].Effect.IsNone);

        _page.SetCommand(new TrackerCommand(TrackerCommand.Tempo, 90));
        Assert.True(Pattern[8, 0].Effect.IsNone);
        Assert.Contains(_tracker.TempoPoints, point => point == new TempoPoint(8, 90));
    }

    /// <summary>A little later is a delay, which TRACKER then shows, and earlier than the start is the start.</summary>
    [Fact]
    public void A_note_goes_off_the_grid()
    {
        _page.Draw(8, 4, new Note(48));
        _page.Drift(0.5);

        Assert.Equal(128, Pattern[8, 0].Delay);
        Assert.Equal(128, Pattern[12, 0].Delay);
        Assert.True(_tracker.Song.ShowsDelay(0));
        Assert.Equal((8.5, 12.5), (_page.Selected[0].Begins, _page.Selected[0].Stops));

        _page.Drift(-0.75);
        Assert.Equal((7, 192), (_page.Selected[0].Line, _page.Selected[0].Cell.Delay));

        _page.Drift(-90);
        Assert.Equal((0, 0), (_page.Selected[0].Line, _page.Selected[0].Cell.Delay));
    }

    /// <summary>An end or a start goes off the grid on its own, and a note never ends on the line it starts on.</summary>
    [Fact]
    public void Ends_go_off_the_grid()
    {
        var drag = new RollDrag();
        var note = new RollNote(8, 4, 0, TrackerCell.Empty with { Note = new Note(48) }, 0, 0, false);

        Assert.Equal((8, 12.25), (drag.Ended(note, 0.25, 64).Begins, drag.Ended(note, 0.25, 64).Stops));
        Assert.Equal(9, drag.Ended(note, -30, 64).Stops);
        Assert.Equal(64, drag.Ended(note, 300, 64).Stops);
        Assert.Equal((8.25, 12), (drag.Started(note, 0.25, 64).Begins, drag.Started(note, 0.25, 64).Stops));
        Assert.Equal(11, drag.Started(note, 30, 64).Begins);
        Assert.Equal(0, drag.Started(note, -30, 64).Begins);
        Assert.Empty(drag.Carried(System.Array.Empty<RollNote>(), 1, 1, 64));
    }

    /// <summary>Notes carried off the grid stop together at the end.</summary>
    [Fact]
    public void Carried_notes_stop_together()
    {
        var one = new RollNote(8, 4, 0, TrackerCell.Empty with { Note = new Note(48) }, 0, 0, false);
        var held = new RollNote(16, 48, 1, TrackerCell.Empty with { Note = new Note(50) }, 0, 0, true);
        var moved = new RollDrag().Carried(new[] { one, held }, 99.5, 0, 64);

        Assert.Equal((55, 63), (moved[0].Line, moved[1].Line));
        Assert.Equal(64, moved[1].Stops);
    }

    /// <summary>Picked blocks are transposed in their own place, and a pattern playing elsewhere keeps its notes.</summary>
    [Fact]
    public void Blocks_are_transposed_in_their_own_place()
    {
        _page.Draw(0, 4, new Note(48));
        _page.PlayAgainCommand.Execute(1);
        Assert.Equal(2, _tracker.Song.Order.Count);

        int second = _tracker.Song.LineOf(1, 0);
        _page.Pick(_page.Blocks.First(one => one.Block.Start == second).Block);
        _page.TransposeBlocks(12);

        Assert.Equal(new Note(48), _tracker.Song.PatternAt(0)![0, 0].Note);
        Assert.Equal(new Note(60), _tracker.Song.PatternAt(1)![0, 0].Note);
        Assert.Single(_page.Picked);

        ((IShortcutContext)_tracker).Do(ShortcutAction.Undo);
        Assert.Equal(new Note(48), _tracker.Song.PatternAt(1)![0, 0].Note);
    }

    /// <summary>A place in the song is given another pattern, stops early and plays on, on its own.</summary>
    [Fact]
    public void A_place_in_the_song_has_its_own_settings()
    {
        _page.AddSlotCommand.Execute(null);
        _page.ShowSlot(0);
        _page.PickLines(16, 32);
        _page.EndAfterLinesCommand.Execute(null);

        Assert.Equal(31, _tracker.Song.RepeatAt(0).Last);
        Assert.Equal(31, _page.LastLine);
        Assert.True(_page.EndsEarly);
        Assert.Equal(-1, _tracker.Song.RepeatAt(1).Last);

        _page.PlayToTheEndCommand.Execute(null);
        Assert.False(_page.EndsEarly);

        _page.PlayPatternCommand.Execute(1);
        Assert.Equal(new[] { 1, 1 }, _tracker.Song.Order);
    }

    /// <summary>Emptying is about the pattern open here.</summary>
    [Fact]
    public void Emptying_is_about_the_open_pattern()
    {
        _page.Draw(0, 4, new Note(48));
        _page.AddSlotCommand.Execute(null);
        _page.Draw(0, 4, new Note(50));
        _page.EmptyPatternCommand.Execute(null);

        Assert.True(_tracker.Song.PatternAt(1)![0, 0].IsEmpty);
        Assert.Equal(new Note(48), _tracker.Song.PatternAt(0)![0, 0].Note);
    }
}
