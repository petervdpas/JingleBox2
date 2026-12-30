using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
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
/// The sequencer's page over a real tracker: it edits the tracker's own song, and undo is the
/// tracker's own undo.
/// </summary>
public class SequencerPageTests
{
    /// <summary>The tracker underneath, over an engine that sounds nothing.</summary>
    private readonly TrackerViewModel _tracker = new(
        new QuietAudio(), new SoundMachineRack(), new ObservableCollection<Recording>(), new SoundMachineProjects());

    /// <summary>The page, in front.</summary>
    private readonly SequencerViewModel _page;

    /// <summary>Puts the page in front of a fresh song.</summary>
    public SequencerPageTests() => _page = new SequencerViewModel(_tracker) { IsShown = true };

    /// <summary>What the roll shows once the song has been read again.</summary>
    private (int Line, int Length, int Key)[] Shown()
    {
        _page.IsShown = false;
        _page.IsShown = true;

        return _page.Notes.Select(n => (n.Line, n.Length, n.Note.Semitone)).ToArray();
    }

    /// <summary>A note drawn here is a cell in the tracker's pattern, on the track the cursor is in.</summary>
    [Fact]
    public void A_drawn_note_is_in_the_trackers_pattern()
    {
        _tracker.PickTrack(2);

        Assert.True(_page.Draw(8, 4, new Note(50)));

        Assert.Equal(new Note(50), _tracker.CurrentPattern![8, 2].Note);
        Assert.True(_tracker.CurrentPattern[12, 2].Note.IsOff);
        Assert.True(_tracker.NeedsSaving);
        Assert.Equal(8, Assert.Single(_page.Selected).Line);
    }

    /// <summary>And a note typed on the tracker's page is on the roll.</summary>
    [Fact]
    public void A_typed_note_is_on_the_roll()
    {
        _tracker.CurrentPattern![4, 0] = TrackerCell.Empty with { Note = new Note(52) };

        Assert.Equal(new[] { (4, _tracker.PatternLines - 4, 52) }, Shown());
    }

    /// <summary>One gesture is one step back, through the same undo the tracker's page has.</summary>
    [Fact]
    public void Each_gesture_undoes_on_its_own()
    {
        IShortcutContext keys = _tracker;

        _page.Draw(0, 4, new Note(48));
        _page.Change(_page.Selected, new[] { _page.Selected[0] with { Line = 8, Cell = _page.Selected[0].Cell with { Note = new Note(55) } } });
        _page.Delete(_page.Selected);
        Assert.Empty(Shown());

        keys.Do(ShortcutAction.Undo);
        Assert.Equal(new[] { (8, 4, 55) }, Shown());

        keys.Do(ShortcutAction.Undo);
        Assert.Equal(new[] { (0, 4, 48) }, Shown());

        keys.Do(ShortcutAction.Undo);
        Assert.Empty(Shown());

        keys.Do(ShortcutAction.Redo);
        Assert.Equal(new[] { (0, 4, 48) }, Shown());
    }

    /// <summary>
    /// A chord widens the track in the song and in every pattern of it, and stays so through undo.
    /// </summary>
    [Fact]
    public void A_chord_leaves_the_song_and_its_patterns_agreeing()
    {
        IShortcutContext keys = _tracker;
        _tracker.AddPatternCommand.Execute(null);

        _page.Draw(0, 4, new Note(48));
        _page.Draw(0, 4, new Note(52));

        void Agree() => Assert.All(_tracker.Song.Patterns,
            pattern => Assert.Equal(_tracker.Song.ColumnsOn(0), pattern.ColumnsOn(0)));

        Agree();
        Assert.Equal(2, _tracker.Song.ColumnsOn(0));

        keys.Do(ShortcutAction.Undo);

        Agree();
        Assert.Equal(new[] { (0, 4, 48) }, Shown());
    }

    /// <summary>A turn of the wheel over the volume is one step of undo however many notches it was.</summary>
    [Fact]
    public void A_turn_of_the_volume_is_one_step()
    {
        IShortcutContext keys = _tracker;
        _page.Draw(0, 4, new Note(48));

        for (int volume = 120; volume > 100; volume--) _page.SelectedVolume = volume;

        Assert.Equal(101, _tracker.CurrentPattern![0, 0].Volume);

        keys.Do(ShortcutAction.Undo);

        Assert.Equal(TrackerCell.MaxVolume, _tracker.CurrentPattern![0, 0].Volume);
    }

    /// <summary>Another note's volume is another step, however soon it comes.</summary>
    [Fact]
    public void Two_notes_volumes_are_two_steps()
    {
        IShortcutContext keys = _tracker;
        _page.Draw(0, 4, new Note(48));
        var first = _page.Selected;
        _page.Draw(8, 4, new Note(50));

        _page.SelectedVolume = 10;
        _page.Selected = first;
        _page.SelectedVolume = 20;

        keys.Do(ShortcutAction.Undo);

        Assert.Equal((128, 10), (_tracker.CurrentPattern![0, 0].Volume, _tracker.CurrentPattern[8, 0].Volume));
    }

    /// <summary>A track with every column taken says so and leaves no step behind.</summary>
    [Fact]
    public void No_room_is_said_and_changes_nothing()
    {
        for (int at = 0; at < Song.MaxNoteColumns; at++) _page.Draw(0, 4, new Note(40 + at));
        string last = _tracker.History.NextUndo;

        Assert.False(_page.Draw(0, 4, new Note(60)));

        Assert.StartsWith("No room", _tracker.Status);
        Assert.Equal(last, _tracker.History.NextUndo);
        Assert.Equal(Song.MaxNoteColumns, Shown().Length);
    }

    /// <summary>The ruler is the order, and a pattern played twice has its blocks twice.</summary>
    [Fact]
    public void The_lanes_are_the_order()
    {
        _page.Draw(0, 4, new Note(48));
        _tracker.RepeatPatternCommand.Execute(1);
        Shown();

        Assert.Equal(new[] { 0, _tracker.PatternLines }, _page.Slots.Select(slot => slot.Start));
        Assert.Equal(new[] { 0, _tracker.PatternLines }, _page.Blocks.Select(one => one.Block.Start));
        Assert.All(_page.Blocks, one => Assert.Equal(48, Assert.Single(one.Notes).Note.Semitone));
        Assert.Equal(_tracker.PatternLines * 2, _page.SongLines);
    }

    /// <summary>Picking a block opens its pattern and its track on the roll.</summary>
    [Fact]
    public void A_picked_block_is_open_on_the_roll()
    {
        _tracker.AddPatternCommand.Execute(null);
        var block = new SongBlock(3, _tracker.PatternLines + 16, 16);

        _page.Make(block);
        _page.Pick(null);
        _page.Show(0, 0);
        _page.Pick(block);

        Assert.Equal((1, 3), (_page.Slot, _page.Track));
        Assert.Equal((1, 3), (_tracker.OrderIndex, _tracker.Cursor.Track));
        Assert.Equal(new TrackBlock(3, 16, 16), _page.Open);
    }

    /// <summary>
    /// Copied along by a drag and repeated twice, a bar is four bars, each of them one step back.
    /// </summary>
    [Fact]
    public void Repeating_a_block_is_one_press_and_one_step()
    {
        IShortcutContext keys = _tracker;
        _page.Draw(0, 4, new Note(48));
        _page.Pick(_page.Blocks[0].Block);

        _page.MoveBlocks(16, 0, copy: true);
        _page.RepeatBlocks();
        _page.RepeatBlocks();

        Assert.Equal(new[] { 0, 16, 32, 48 }, _page.Blocks.Select(one => one.Block.Start));
        Assert.Equal(new SongBlock(0, 48, 16), Assert.Single(_page.Picked));

        keys.Do(ShortcutAction.Undo);
        Shown();

        Assert.Equal(new[] { 0, 16, 32 }, _page.Blocks.Select(one => one.Block.Start));
    }

    /// <summary>Copied blocks land at the marker on the track you are on, and again after themselves.</summary>
    [Fact]
    public void Pasting_carries_on_from_itself()
    {
        _page.Draw(0, 4, new Note(48));
        _page.Pick(_page.Blocks[0].Block);
        _page.CopyBlocks();

        _tracker.PickTrack(2);
        _page.Mark(32);
        _page.PasteBlocks();
        _page.PasteBlocks();

        Assert.Equal(new[] { new SongBlock(0, 0, 16), new SongBlock(2, 32, 16), new SongBlock(2, 48, 16) },
            _page.Blocks.Select(one => one.Block).OrderBy(block => block.Start));
    }

    /// <summary>Cut out, the block is gone and its copy is still there to paste.</summary>
    [Fact]
    public void Cutting_a_block()
    {
        _page.Draw(0, 4, new Note(48));
        _page.Pick(_page.Blocks[0].Block);

        _page.CutBlocks();
        Assert.Empty(_page.Blocks);

        _page.PasteBlocks();
        Assert.Single(_page.Blocks);
    }

    /// <summary>With nothing picked and nothing copied, none of it does anything or leaves a step.</summary>
    [Fact]
    public void Nothing_picked_is_nothing_done()
    {
        string last = _tracker.History.NextUndo;

        _page.RepeatBlocks();
        _page.MoveBlocks(16, 1, copy: true);
        _page.DeleteBlocks();
        _page.CutBlocks();
        _page.PasteBlocks();
        _page.SplitBlocks();
        _page.PasteNotes();
        _page.RepeatNotes();
        _page.Nudge(1, 1);

        Assert.Equal(last, _tracker.History.NextUndo);
        Assert.Empty(_page.Blocks);
    }

    /// <summary>The open block stays open while the song plays on past it.</summary>
    [Fact]
    public void The_roll_stays_on_its_block_while_the_song_plays()
    {
        _tracker.AddPatternCommand.Execute(null);
        _page.Show(1, 0);
        _page.Mark(_tracker.PatternLines + 4);

        try
        {
            _tracker.PlayCommand.Execute(null);

            Assert.True(SpinWait.SpinUntil(() => _tracker.Player.Position.OrderIndex == 1 && _tracker.Player.Position.Line >= 5, 5000),
                "the song did not start from the marker");
            Assert.Equal((0, 1), (_page.Slot, _page.Track));
        }
        finally
        {
            _tracker.StopTransport();
        }
    }

    /// <summary>Several notes copied, pasted at the marker and repeated keep their shape.</summary>
    [Fact]
    public void Notes_are_copied_as_a_phrase()
    {
        _page.Draw(0, 2, new Note(48));
        _page.Draw(2, 2, new Note(52));
        _page.SelectAll();
        _page.CopyNotes();
        _page.Place(_page.InSong(16));

        _page.PasteNotes();
        _page.RepeatNotes();

        Assert.Equal(new[] { (0, 2, 48), (2, 2, 52), (16, 2, 48), (18, 2, 52), (20, 2, 48), (22, 2, 52) }, Shown());
    }

    /// <summary>A track taken out takes its notes along, and what follows it moves up.</summary>
    [Fact]
    public void Removing_a_track()
    {
        _tracker.PickTrack(1);
        _page.Draw(0, 4, new Note(48));
        _tracker.PickTrack(2);
        _page.Draw(0, 4, new Note(50));
        int tracks = _tracker.TrackCount;

        _tracker.RemoveTrack(1);
        _tracker.RemoveTrack(99);
        _tracker.PickTrack(1);

        Assert.Equal(tracks - 1, _tracker.TrackCount);
        Assert.Equal(new[] { (0, 4, 50) }, Shown());

        ((IShortcutContext)_tracker).Do(ShortcutAction.Undo);

        Assert.Equal(tracks, _tracker.TrackCount);
        Assert.Equal(new[] { (0, 4, 48) }, Shown());
    }

    /// <summary>The rack left open on the tracker's page does not keep the keyboard from the song.</summary>
    [Fact]
    public void Coming_to_the_front_puts_the_rack_away()
    {
        _page.IsShown = false;
        _tracker.ShowCommand.Execute("Machines");
        Assert.True(_tracker.ShowsMachines);

        _page.IsShown = true;

        Assert.False(_tracker.ShowsMachines);
    }

    /// <summary>Cutting a held note in two and joining it again are a step each and end where it began.</summary>
    [Fact]
    public void Splitting_and_joining()
    {
        IShortcutContext keys = _tracker;

        _page.Draw(0, 8, new Note(48));
        _page.Mark(4);
        _page.SplitNotes();
        Assert.Equal(new[] { (0, 4, 48), (4, 4, 48) }, Shown());
        Assert.Equal(2, _page.Selected.Count);

        _page.JoinNotes();
        Assert.Equal(new[] { (0, 8, 48) }, Shown());

        keys.Do(ShortcutAction.Undo);
        Assert.Equal(2, Shown().Length);
    }

    /// <summary>What was picked stays picked, the notes a command left alone included.</summary>
    [Fact]
    public void Quantizing_keeps_what_was_picked()
    {
        _page.Draw(0, 2, new Note(48));
        _page.Draw(5, 2, new Note(50));
        _page.SelectAll();
        _page.Step = 4;

        _page.QuantizeCommand.Execute(null);

        Assert.Equal(new[] { (0, 2, 48), (4, 2, 50) }, Shown());
        Assert.Equal(2, _page.Selected.Count);
    }

    /// <summary>Reading the song again with nothing changed does not say new notes, which would end a drag.</summary>
    [Fact]
    public void Reading_the_same_notes_again_says_nothing()
    {
        _page.Draw(0, 2, new Note(48));
        int said = 0;
        _page.PropertyChanged += (_, e) => said += e.PropertyName == nameof(SequencerViewModel.Notes) ? 1 : 0;

        _page.Show(0, 0);
        Assert.Equal(0, said);

        _page.Draw(8, 2, new Note(50));
        Assert.True(said > 0);
        Assert.Equal(new[] { (0, 2, 48), (8, 2, 50) }, Shown());
    }

    /// <summary>A command that comes to nothing leaves no step of undo and says why.</summary>
    [Fact]
    public void A_command_with_nothing_to_do()
    {
        _page.Draw(0, 2, new Note(48));
        var step = _tracker.History.NextUndo;

        _page.JoinNotes();
        _page.SplitNotes();
        _page.Louder(_page.Selected, 0);

        Assert.Equal(step, _tracker.History.NextUndo);
        Assert.Contains("marker", _tracker.Status);
    }
}
