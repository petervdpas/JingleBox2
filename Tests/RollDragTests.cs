using JingleBox2.Tracker;
using System.Linq;
using JingleBox2.Tracker.Interfaces;
using JingleBox2.Tracker.Records;
using Xunit;

namespace JingleBox2.Tests;

/// <summary>What a drag across a piano roll comes to, in lines.</summary>
public class RollDragTests
{
    /// <summary>What is being asked.</summary>
    private readonly IRollDrag _drag = new RollDrag();

    /// <summary>A new note covers every step the pointer went through.</summary>
    [Theory]
    [InlineData(5.2, 5.9, 4, 4, 4)]
    [InlineData(5.2, 13.0, 4, 4, 12)]
    [InlineData(5.2, 1.0, 4, 4, 4)]
    [InlineData(63.5, 90.0, 4, 60, 4)]
    [InlineData(-3.0, 2.0, 1, 0, 3)]
    [InlineData(5.2, 6.4, 0, 5, 2)]
    public void Drawing(double from, double to, int grid, int line, int length) =>
        Assert.Equal((line, length), _drag.Drawn(from, to, grid, 64));

    /// <summary>A click is a step's start and the usual length, cut off at the end.</summary>
    [Theory]
    [InlineData(5.9, 8, 4, 8)]
    [InlineData(62.0, 8, 60, 4)]
    [InlineData(5.9, 0, 4, 1)]
    public void Clicking(double at, int usual, int line, int length) =>
        Assert.Equal((line, length), _drag.Clicked(at, usual, 4, 64));

    /// <summary>A note is carried by whole steps, keeps its own timing and stays inside.</summary>
    [Theory]
    [InlineData(5, 4, 1.9, 5)]
    [InlineData(5, 4, 2.1, 9)]
    [InlineData(5, 4, -40, 0)]
    [InlineData(5, 4, 400, 60)]
    public void Moving(int line, int length, double by, int to) =>
        Assert.Equal((to, length), _drag.Moved(line, length, false, by, 4, 64));

    /// <summary>A note nothing ends goes on reaching to the last line wherever it is put.</summary>
    [Theory]
    [InlineData(-16, 32, 32)]
    [InlineData(8, 56, 8)]
    [InlineData(400, 63, 1)]
    public void Moving_an_open_note(double by, int line, int length) =>
        Assert.Equal((line, length), _drag.Moved(48, 16, true, by, 4, 64));

    /// <summary>An end taken hold of lands on the grid, and a note is never less than a line.</summary>
    [Theory]
    [InlineData(4, 3, 0.4, 3)]
    [InlineData(4, 3, 4.0, 8)]
    [InlineData(4, 8, -30, 1)]
    [InlineData(4, 8, 300, 60)]
    public void Stretching(int line, int length, double by, int to) =>
        Assert.Equal((line, to), _drag.Stretched(line, length, by, 4, 64));

    /// <summary>A start that is dragged leaves the end where it was, and never passes it.</summary>
    [Theory]
    [InlineData(8, 8, 4.2, 12, 4)]
    [InlineData(8, 8, -3.0, 4, 12)]
    [InlineData(8, 8, 1.0, 8, 8)]
    [InlineData(8, 8, 40.0, 15, 1)]
    [InlineData(2, 4, -40.0, 0, 6)]
    public void Trimming(int line, int length, double by, int to, int held) =>
        Assert.Equal((to, held), _drag.Trimmed(line, length, by, 4));

    /// <summary>Notes carried together stop together, sideways and up and down.</summary>
    [Theory]
    [InlineData(4, 2, 4, 2)]
    [InlineData(-90, -90, -8, -40)]
    [InlineData(90, 90, 44, 69)]
    public void Carrying_a_chord(int by, int keys, int along, int up)
    {
        static RollNote At(int line, int length, int key) =>
            new(line, length, 0, TrackerCell.Empty with { Note = new Note(key) }, 0, 0, false);

        var moved = _drag.Shifted(new[] { At(8, 4, 40), At(16, 4, 50) }, by, keys, 64);

        Assert.Equal(new[] { (8 + along, 40 + up), (16 + along, 50 + up) },
                     moved.Select(note => (note.Line, note.Note.Semitone)));
        Assert.All(moved, note => Assert.Equal(4, note.Length));
    }

    /// <summary>No notes carried anywhere is no notes.</summary>
    [Fact]
    public void Carrying_nothing() => Assert.Empty(_drag.Shifted(new RollNote[0], 4, 4, 64));
}
