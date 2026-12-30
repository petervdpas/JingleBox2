using System;
using System.Linq;
using JingleBox2.Tracker;
using JingleBox2.Tracker.Interfaces;
using JingleBox2.Tracker.Records;
using Xunit;

namespace JingleBox2.Tests;

/// <summary>
/// A track read as notes with lengths, and written back as cells the sequencer plays the same way.
/// </summary>
public class PianoRollTests
{
    /// <summary>What is being asked.</summary>
    private readonly IPianoRoll _roll = new PianoRoll();

    /// <summary>A note to put down, on instrument nought at full.</summary>
    private static RollNote Want(int line, int length, int semitone) =>
        new(line, length, 0, TrackerCell.Empty with { Note = new Note(semitone) }, 0, TrackerCell.MaxVolume, false);

    /// <summary>A cell with a note in it and nothing leaned on.</summary>
    private static TrackerCell Cell(int semitone, int instrument = 0, int volume = TrackerCell.NoVolume) =>
        new(new Note(semitone), instrument, volume, TrackerCommand.None);

    /// <summary>Makes changes the way the page does, widening the track when it has to.</summary>
    private System.Collections.Generic.IReadOnlyList<RollNote> Change(Pattern pattern, params RollChange[] changes)
    {
        int columns = _roll.ColumnsFor(pattern, 0, changes);

        if (columns < 0) return Array.Empty<RollNote>();

        pattern.SetColumns(0, columns);

        return _roll.Change(pattern, 0, changes);
    }

    /// <summary>Puts one note down, or moves it there.</summary>
    private RollNote? Put(Pattern pattern, RollNote note, RollNote? was = null)
    {
        var put = Change(pattern, new RollChange(was, note));

        return put.Count == 0 ? null : put[0];
    }

    /// <summary>Takes one note out.</summary>
    private void Remove(Pattern pattern, RollNote note) => Change(pattern, new RollChange(note, null));

    /// <summary>What is on the roll, said shortly enough to compare: line, length and key.</summary>
    private (int Line, int Length, int Key)[] Shown(Pattern pattern) =>
        _roll.Notes(pattern, 0).Select(n => (n.Line, n.Length, n.Note.Semitone)).ToArray();

    /// <summary>A note is as long as the way to whatever comes next in its column.</summary>
    [Fact]
    public void A_length_is_read_off_what_follows()
    {
        var pattern = new Pattern(16, 1);
        pattern[0, 0] = Cell(48);
        pattern[4, 0] = Cell(50);
        pattern[6, 0] = TrackerCell.Empty with { Note = Note.Off };
        pattern[8, 0] = Cell(52);

        Assert.Equal(new[] { (0, 4, 48), (4, 2, 50), (8, 8, 52) }, Shown(pattern));
        Assert.Equal(new[] { false, false, true }, _roll.Notes(pattern, 0).Select(n => n.Open));
    }

    /// <summary>No pattern, or a track it has not got, is no notes rather than a fault.</summary>
    [Fact]
    public void Nothing_to_read_is_nothing()
    {
        Assert.Empty(_roll.Notes(null, 0));
        Assert.Empty(_roll.Notes(new Pattern(16, 1), 7));
        Assert.Empty(_roll.Notes(new Pattern(16, 1), -1));
    }

    /// <summary>A note put down is a note and a note off, and reads back as it was drawn.</summary>
    [Fact]
    public void A_drawn_note_is_a_note_and_a_note_off()
    {
        var pattern = new Pattern(16, 1);

        Put(pattern, Want(4, 4, 48));

        Assert.Equal(new Note(48), pattern[4, 0].Note);
        Assert.True(pattern[8, 0].Note.IsOff);
        Assert.Equal(new[] { (4, 4, 48) }, Shown(pattern));
    }

    /// <summary>Notes one after the other share a column, whichever was drawn first.</summary>
    [Fact]
    public void A_melody_stays_in_one_column()
    {
        var pattern = new Pattern(16, 1);

        Put(pattern, Want(4, 4, 50));
        Put(pattern, Want(0, 4, 48));
        Put(pattern, Want(8, 4, 52));

        Assert.Equal(1, pattern.ColumnsOn(0));
        Assert.Equal(new[] { (0, 4, 48), (4, 4, 50), (8, 4, 52) }, Shown(pattern));
    }

    /// <summary>Notes that lie over each other each get a column and none of them is cut.</summary>
    [Fact]
    public void A_chord_widens_the_track()
    {
        var pattern = new Pattern(16, 1);

        Put(pattern, Want(0, 8, 48));
        Put(pattern, Want(2, 8, 52));
        Put(pattern, Want(4, 2, 55));

        Assert.Equal(3, pattern.ColumnsOn(0));
        Assert.Equal(new[] { (0, 8, 48), (2, 8, 52), (4, 2, 55) }, Shown(pattern));
    }

    /// <summary>A ninth note at one moment has no column to go in and changes nothing.</summary>
    [Fact]
    public void A_full_track_refuses()
    {
        var pattern = new Pattern(16, 1);

        for (int at = 0; at < Song.MaxNoteColumns; at++) Assert.NotNull(Put(pattern, Want(0, 4, 40 + at)));

        var before = pattern.Cells();

        Assert.Null(Put(pattern, Want(0, 4, 60)));
        Assert.Equal(before, pattern.Cells());
    }

    /// <summary>Taking a note out leaves the one it ended exactly as long as it was.</summary>
    [Fact]
    public void Removing_a_note_does_not_lengthen_the_one_before()
    {
        var pattern = new Pattern(16, 1);
        pattern[0, 0] = Cell(48);
        pattern[4, 0] = Cell(50);

        Remove(pattern, _roll.Notes(pattern, 0)[1]);

        Assert.Equal(new[] { (0, 4, 48) }, Shown(pattern));
    }

    /// <summary>The last note taken out leaves an empty track behind, note off included.</summary>
    [Fact]
    public void Removing_the_only_note_leaves_nothing()
    {
        var pattern = new Pattern(16, 1);
        var put = Put(pattern, Want(4, 4, 48));

        Remove(pattern, put!.Value);

        Assert.All(pattern.Cells(), cell => Assert.True(cell.IsEmpty));
    }

    /// <summary>A note that is not there any more is passed over.</summary>
    [Fact]
    public void Removing_a_note_that_has_gone_does_nothing()
    {
        var pattern = new Pattern(16, 1);
        var put = Put(pattern, Want(4, 4, 48))!.Value;
        pattern[4, 0] = Cell(60);
        var before = pattern.Cells();

        Remove(pattern, put);

        Assert.Equal(before, pattern.Cells());
        Assert.Null(Put(pattern, put with { Line = 8 }, put));
        Assert.Equal(before, pattern.Cells());
    }

    /// <summary>
    /// A note leaning on another for its instrument and volume keeps both when that one goes.
    /// </summary>
    [Fact]
    public void A_blank_field_is_written_out_before_what_it_leaned_on_goes()
    {
        var pattern = new Pattern(16, 1);
        pattern[0, 0] = Cell(48, 3, 0x20);
        pattern[4, 0] = Cell(50, TrackerCell.NoInstrument);
        pattern[8, 0] = Cell(52, TrackerCell.NoInstrument);

        Remove(pattern, _roll.Notes(pattern, 0)[0]);

        Assert.All(_roll.Notes(pattern, 0), note => Assert.Equal((3, 0x20), (note.Instrument, note.Volume)));
        Assert.Equal((3, 0x20), (pattern[4, 0].Instrument, pattern[4, 0].Volume));
    }

    /// <summary>Making one note quieter does not make the next one quieter.</summary>
    [Fact]
    public void Level_moves_one_note()
    {
        var pattern = new Pattern(16, 1);
        pattern[0, 0] = Cell(48, 0, 0x40);
        pattern[4, 0] = Cell(50);

        var first = _roll.Notes(pattern, 0)[0];
        Put(pattern, first with { Volume = 0x10 }, first);

        Assert.Equal(new[] { 0x10, 0x40 }, _roll.Notes(pattern, 0).Select(n => n.Volume));
    }

    /// <summary>A moved note takes its command and the fade written under it along.</summary>
    [Fact]
    public void A_moved_note_takes_what_is_written_under_it()
    {
        var pattern = new Pattern(16, 1);
        var delay = new TrackerCommand(TrackerCommand.Delay, 6);
        pattern[0, 0] = Cell(48, 0, 0x80) with { Effect = delay };
        pattern[2, 0] = TrackerCell.Empty with { Volume = 0x20 };
        pattern[4, 0] = TrackerCell.Empty with { Note = Note.Off };

        var was = _roll.Notes(pattern, 0)[0];
        Put(pattern, was with { Line = 8, Cell = was.Cell with { Note = new Note(60) } }, was);

        Assert.Equal(new[] { (8, 4, 60) }, Shown(pattern));
        Assert.Equal(delay, pattern[8, 0].Effect);
        Assert.Equal(0x20, pattern[10, 0].Volume);
        Assert.True(pattern[2, 0].IsEmpty && pattern[4, 0].IsEmpty);
    }

    /// <summary>A note stretched over the next one goes beside it rather than through it.</summary>
    [Fact]
    public void Stretching_over_a_neighbour_leaves_the_neighbour()
    {
        var pattern = new Pattern(16, 1);
        pattern[0, 0] = Cell(48);
        pattern[4, 0] = Cell(50);

        var was = _roll.Notes(pattern, 0)[0];
        Put(pattern, was with { Length = 6 }, was);

        Assert.Equal(new[] { (0, 6, 48), (4, 12, 50) }, Shown(pattern));
        Assert.Equal(2, pattern.ColumnsOn(0));
    }

    /// <summary>The same key cannot be held twice, so the new note takes over from the old one.</summary>
    [Fact]
    public void A_note_on_a_held_key_shortens_it()
    {
        var pattern = new Pattern(16, 1);
        pattern[0, 0] = Cell(48);

        Put(pattern, Want(8, 4, 48));

        Assert.Equal(new[] { (0, 8, 48), (8, 4, 48) }, Shown(pattern));

        Put(pattern, Want(6, 4, 48));

        Assert.Equal(new[] { (0, 6, 48), (6, 4, 48) }, Shown(pattern));
    }

    /// <summary>A note reaching the last line has nowhere for its note off and says it is open.</summary>
    [Fact]
    public void A_note_to_the_end_is_open()
    {
        var pattern = new Pattern(16, 1);

        var put = Put(pattern, Want(12, 40, 48));

        Assert.Equal((4, true), (put!.Value.Length, put.Value.Open));
    }

    /// <summary>Notes that swap places in one edit do not run each other over.</summary>
    [Fact]
    public void Notes_moved_together_keep_out_of_each_others_way()
    {
        var pattern = new Pattern(16, 1);
        var low = Put(pattern, Want(0, 4, 48))!.Value;
        var next = Put(pattern, Want(4, 4, 48))!.Value;
        var top = Put(pattern, Want(0, 4, 52))!.Value;

        Change(pattern, new RollChange(low, low with { Line = 4 }), new RollChange(next, next with { Line = 8 }),
                        new RollChange(top, top with { Line = 4 }));

        Assert.Equal(new[] { (4, 4, 48), (4, 4, 52), (8, 4, 48) }, Shown(pattern).OrderBy(one => one).ToArray());
    }

    /// <summary>Asking how much room it takes writes nothing.</summary>
    [Fact]
    public void Asking_for_room_changes_nothing()
    {
        var pattern = new Pattern(16, 1);
        Put(pattern, Want(0, 4, 48));
        var before = pattern.Cells();

        Assert.Equal(2, _roll.ColumnsFor(pattern, 0, new[] { new RollChange(null, Want(0, 4, 50)) }));
        Assert.Equal(before, pattern.Cells());
        Assert.Equal(1, pattern.ColumnsOn(0));
    }

    /// <summary>
    /// Hundreds of edits at random leave every note nobody touched as it was.
    /// </summary>
    /// <remarks>
    /// The whole of the promise, asked of shapes nobody would think to write down: what the roll
    /// shows after an edit is what it showed before with that one note changed, apart from the
    /// notes on the same key it was laid over. The seed is fixed, so a failure is the same failure twice.
    /// </remarks>
    [Fact]
    public void An_edit_touches_nothing_else()
    {
        var random = new Random(7);

        for (int round = 0; round < 300; round++)
        {
            var pattern = new Pattern(32, 1);

            for (int step = 0; step < 25; step++)
            {
                var before = _roll.Notes(pattern, 0);
                RollNote? was = before.Count > 0 && random.Next(3) > 0 ? before[random.Next(before.Count)] : null;
                var others = before.Where(n => was is not { } w || !n.SamePlace(w)).ToList();

                if (was is { } gone && random.Next(4) == 0)
                {
                    Remove(pattern, gone);
                    Same(others, _roll.Notes(pattern, 0));
                    continue;
                }

                int line = random.Next(32);
                var want = Want(line, random.Next(1, 33 - line), 40 + random.Next(12)) with
                {
                    Volume = random.Next(TrackerCell.MaxVolume + 1)
                };

                if (Put(pattern, want, was) is not { } put) { Same(before, _roll.Notes(pattern, 0)); continue; }

                Assert.Equal((want.Line, want.Length, want.Note, want.Volume),
                             (put.Line, put.Length, put.Note, put.Volume));

                Same(others.Where(n => n.Note != want.Note || !n.Overlaps(want.Line, want.Length)),
                     _roll.Notes(pattern, 0).Where(n => !n.SamePlace(put)
                         && !(n.Note == want.Note && n.End == want.Line
                              && others.Any(o => o.SamePlace(n) && o.Length > n.Length))));
            }
        }
    }

    /// <summary>Two lists hold the same notes: place, length, key, instrument and loudness.</summary>
    private static void Same(System.Collections.Generic.IEnumerable<RollNote> wanted,
                             System.Collections.Generic.IEnumerable<RollNote> found)
    {
        static (int, int, int, int, int)[] Said(System.Collections.Generic.IEnumerable<RollNote> notes) =>
            notes.Select(n => (n.Line, n.Length, n.Note.Semitone, n.Instrument, n.Volume)).OrderBy(n => n).ToArray();

        Assert.Equal(Said(wanted), Said(found));
    }
}
