using System.Collections.Generic;
using System.Linq;
using JingleBox2.Tracker;
using JingleBox2.Tracker.Commands;
using JingleBox2.Tracker.Enums;
using JingleBox2.Tracker.Records;
using Xunit;

namespace JingleBox2.Tests;

/// <summary>
/// The delay column: how far into its line a cell happens, from the cell through the clock's
/// ticks, the file, the grid, quantizing and the piano roll.
/// </summary>
public class DelayColumnTests
{
    private static readonly PatternEdit Edits = new();
    private static readonly PianoRoll Roll = new();

    private static TrackerCell Cell(int key, int delay = 0, char command = TrackerCommand.NoCommand, int amount = 0) =>
        new(new Note(key), 0, 0x40, new TrackerCommand(command, amount), delay);

    private static TrackerCell Off(int delay = 0) => TrackerCell.Empty with { Note = Note.Off, Delay = delay };

    /// <summary>The moments a line's events happen at, in twelfths of a line.</summary>
    private static List<(double At, TrackerEventKind Kind)> Played(LineCommands commands, params TrackerCell[] cells)
    {
        var song = Song.CreateDefault();
        song.SetColumns(0, cells.Length);
        for (int column = 0; column < cells.Length; column++) song.Patterns[0][0, 0, column] = cells[column];

        return commands.Ticks(new TrackerSequencer(song.TrackCount).EventsFor(song, TrackerPosition.Start))
            .Select(one => (one.Moment, one.Event.Kind)).ToList();
    }

    /// <summary>A delay moves the note by that many 256ths of a line, and never into the next one.</summary>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(0x01, 12 / 256.0)]
    [InlineData(0x80, 6)]
    [InlineData(0xFF, 12 * 255 / 256.0)]
    public void A_delay_moves_the_note(int delay, double moment) =>
        Assert.Equal((moment, TrackerEventKind.Trigger), Assert.Single(Played(new LineCommands(), Cell(60, delay))));

    /// <summary>A note off is late the same way, and so is a cell that only moves the volume.</summary>
    [Fact]
    public void A_note_off_and_a_volume_are_late_too()
    {
        Assert.Equal((3, TrackerEventKind.Stop), Assert.Single(Played(new LineCommands(), Off(0x40))));
        Assert.Equal((3, TrackerEventKind.Adjust),
            Assert.Single(Played(new LineCommands(), TrackerCell.Empty with { Volume = 0x20, Delay = 0x40 })));
    }

    /// <summary>A delay with nothing beside it does nothing, and is still kept in the pattern.</summary>
    [Fact]
    public void A_delay_on_its_own_does_nothing()
    {
        var cell = TrackerCell.Empty with { Delay = 0x40 };

        Assert.Empty(Played(new LineCommands(), cell));
        Assert.False(cell.IsEmpty);
    }

    /// <summary>The voices of one chord each have their own, and are played in the order they fall.</summary>
    [Fact]
    public void A_chord_can_be_strummed() =>
        Assert.Equal(new[] { 0.0, 3, 6 },
            Played(new LineCommands(), Cell(67, 0x80), Cell(60), Cell(64, 0x40)).Select(one => one.At));

    /// <summary>A command is counted from where its cell happens and nothing of it leaves the line.</summary>
    [Theory]
    [InlineData('R', 0x04)]
    [InlineData('A', 0x47)]
    [InlineData('Q', 0x0B)]
    [InlineData('Q', 0xFF)]
    [InlineData('C', 0x08)]
    [InlineData('G', 0x00)]
    [InlineData('G', 0x30)]
    public void A_command_starts_with_its_note_and_stays_in_the_line(char letter, int amount)
    {
        foreach (int delay in new[] { 1, 0x80, 0xFF })
        {
            var commands = new LineCommands();
            Played(commands, Cell(48));

            var played = Played(commands, Cell(60, delay, letter, amount));

            Assert.NotEmpty(played);
            Assert.All(played, one => Assert.InRange(one.At, delay * 12 / 256.0, 11.9999));
        }
    }

    /// <summary>A retrigger half a line late keeps its spacing and loses the hits that no longer fit.</summary>
    [Fact]
    public void A_late_retrigger_keeps_its_spacing() =>
        Assert.Equal(new[] { 6.0, 10 }, Played(new LineCommands(), Cell(60, 0x80, 'R', 0x04)).Select(one => one.At));

    /// <summary>A glide longer than its line goes on in the next line from the line itself.</summary>
    [Fact]
    public void A_long_glide_carries_on_from_the_next_line()
    {
        var commands = new LineCommands();
        Played(commands, Cell(48));
        Played(commands, Cell(60, 0x80, 'G', 0x18));

        Assert.Equal(0, Played(commands, TrackerCell.Empty)[0].At);
    }

    /// <summary>Digits are typed in like every two digit column, and Delete clears only the delay.</summary>
    [Fact]
    public void It_is_typed_and_cleared()
    {
        var pattern = new Pattern(16, 1);
        var at = new PatternCursor(2, 0, CellColumn.Delay);
        pattern[2, 0] = Cell(60);

        Assert.True(Edits.EnterHexDigit(pattern, at, '8'));
        Assert.True(Edits.EnterHexDigit(pattern, at, 'F'));
        Assert.Equal(0x8F, pattern[2, 0].Delay);
        Assert.Equal("8F", pattern[2, 0].DelayText);

        Edits.ClearAtCursor(pattern, at);
        Assert.Equal(Cell(60), pattern[2, 0]);
    }

    /// <summary>Only a track that shows it is wider, and only there does the cursor stop on it.</summary>
    [Fact]
    public void Only_a_track_that_shows_it_has_the_stop()
    {
        var columns = new NoteColumns(new[] { 1, 2 }, new[] { false, true });
        var metrics = new PatternMetrics(10, 18, 2, 0, 0, columns);

        Assert.Equal(metrics.NoteColumnWidth(0) + 30, metrics.NoteColumnWidth(1));
        Assert.Equal(CellColumn.Delay, metrics.ColumnAt(metrics.ColumnX(1, CellColumn.Delay, 1) + 5, 1));
        Assert.Equal(1, metrics.NoteColumnAt(metrics.ColumnX(1, CellColumn.Delay, 1) + 5, 1));
        Assert.Equal(CellColumn.Effect, metrics.ColumnAt(metrics.ColumnX(0, CellColumn.Effect) + 5, 0));

        var start = new PatternCursor(0, 0, CellColumn.Volume);
        Assert.Equal(CellColumn.Effect, start.MoveColumn(1, 2, columns).Column);
        Assert.Equal(start, start.MoveColumn(1, 2, columns).MoveColumn(-1, 2, columns));
        Assert.Equal(CellColumn.Delay, (start with { Track = 1 }).MoveColumn(1, 2, columns).Column);
        Assert.Equal(CellColumn.Effect, (start with { Column = CellColumn.Delay }).Clamp(16, 2, columns).Column);
    }

    /// <summary>
    /// A song keeps its delays and which tracks show them, and the notes are written apart start
    /// them as they always were.
    /// </summary>
    [Fact]
    public void It_is_saved_beside_the_notes()
    {
        var song = Song.CreateDefault();
        song.SetTrackCount(4);
        song.SetColumns(1, 2);
        song.Mix[1].ShowsDelay = true;
        song.Patterns[0][4, 1, 0] = Cell(60, 0x2A);
        song.Patterns[0][4, 1, 1] = TrackerCell.Empty with { Delay = 0xFF };

        string text = SongStore.Copy(song);
        var back = SongStore.Uncopy(text)!;

        Assert.Equal(song.Patterns[0][4, 1, 0], back.Patterns[0][4, 1, 0]);
        Assert.Equal(song.Patterns[0][4, 1, 1], back.Patterns[0][4, 1, 1]);
        Assert.True(back.ShowsDelay(1));
        Assert.False(back.ShowsDelay(0));

        Assert.Contains("4:1:" + new TrackerCellText().Write(Cell(60)), text);
        Assert.DoesNotContain("Delays", SongStore.Copy(Song.CreateDefault()));
        Assert.DoesNotContain("ShowsDelay", SongStore.Copy(Song.CreateDefault()));
    }

    /// <summary>A delay that will not read, or is about a cell that is not there, costs only itself.</summary>
    [Theory]
    [InlineData("4:1:0:ZZ")]
    [InlineData("4:1:0:100")]
    [InlineData("4:1:0:-1")]
    [InlineData("4:1:0")]
    [InlineData("999:1:0:2A")]
    [InlineData("4:99:0:2A")]
    [InlineData("")]
    public void A_damaged_delay_costs_only_itself(string entry)
    {
        var song = Song.CreateDefault();
        song.Patterns[0][4, 1] = Cell(60, 0x2A);

        var back = SongStore.Uncopy(SongStore.Copy(song).Replace("4:1:0:2A", entry))!;

        Assert.Equal(Cell(60), back.Patterns[0][4, 1]);
    }

    /// <summary>Moving a track takes whether it shows its delay with it.</summary>
    [Fact]
    public void Showing_it_moves_with_the_track()
    {
        var song = Song.CreateDefault();
        song.SetTrackCount(4);
        song.Mix[0].ShowsDelay = true;
        song.MoveTrack(0, 2);

        Assert.Equal(new[] { false, false, true }, Enumerable.Range(0, 3).Select(song.ShowsDelay));
    }

    /// <summary>Quantizing to one line takes a note to the line it was nearest and takes the delay off.</summary>
    [Fact]
    public void Quantizing_to_a_line_takes_the_delays_off()
    {
        var pattern = new Pattern(16, 1);
        pattern[2, 0] = Cell(60, 0x20);
        pattern[4, 0] = Cell(62, 0xF0);
        pattern[15, 0] = Cell(64, 0xF0);

        Assert.Equal(3, Edits.Quantize(pattern, 0, 1));
        Assert.Equal(Cell(60), pattern[2, 0]);
        Assert.Equal(Cell(62), pattern[5, 0]);
        Assert.Equal(Cell(64), pattern[15, 0]);
        Assert.Equal(0, Edits.Quantize(pattern, 0, 1));
    }

    /// <summary>A note off quantized onto its own note ends it a line later instead of standing before it.</summary>
    [Fact]
    public void A_note_off_stays_after_its_note()
    {
        var pattern = new Pattern(16, 1);
        pattern[4, 0] = Cell(60, 0xF0);
        pattern[5, 0] = Off(0x10);
        pattern[6, 0] = Cell(62);

        Edits.Quantize(pattern, 0, 1);

        Assert.Equal(Cell(60), pattern[5, 0]);
        Assert.Equal(Cell(62), pattern[6, 0]);
        Assert.True(pattern[4, 0].IsEmpty);
    }

    /// <summary>The roll reads where a note really starts and stops, and moving it keeps both.</summary>
    [Fact]
    public void The_roll_moves_a_late_note_whole()
    {
        var pattern = new Pattern(16, 1);
        pattern[2, 0] = Cell(60, 0x40);
        pattern[4, 0] = Off(0x80);
        pattern[14, 0] = Cell(62, 0x10);

        var note = Roll.Notes(pattern, 0)[0];

        Assert.Equal((2.25, 4.5), (note.Begins, note.Stops));

        var put = Assert.Single(Roll.Change(pattern, 0, new[] { new RollChange(note, note with { Line = 10 }) }));

        Assert.Equal((10.25, 12.5), (put.Begins, put.Stops));
        Assert.Equal(Cell(62, 0x10), pattern[14, 0]);
        Assert.True(pattern[4, 0].IsEmpty);
    }

    /// <summary>Taking out a late note leaves the one before it as long as it was heard.</summary>
    [Fact]
    public void Taking_a_late_note_out_leaves_the_one_before_as_long()
    {
        var pattern = new Pattern(16, 1);
        pattern[0, 0] = Cell(60);
        pattern[4, 0] = Cell(62, 0x40);

        Roll.Change(pattern, 0, new[] { new RollChange(Roll.Notes(pattern, 0)[1], null) });

        Assert.Equal(4.25, Assert.Single(Roll.Notes(pattern, 0)).Stops);
    }

    /// <summary>The roll's own quantize puts a late note on the grid and keeps how long it was.</summary>
    [Fact]
    public void The_roll_quantizes_a_late_note()
    {
        var note = new RollNote(3, 2, 0, Cell(60, 0xC0), 0, 0x40, false, 0xC0);

        var to = Assert.Single(new NoteEdit().Quantized(new[] { note }, 4, 16)).To!.Value;

        Assert.Equal((4.0, 6.0), (to.Begins, to.Stops));
    }
}
