using System;
using System.Linq;
using JingleBox2.Tracker;
using JingleBox2.Tracker.Interfaces;
using JingleBox2.Tracker.Records;
using Xunit;

namespace JingleBox2.Tests;

/// <summary>What the commands on picked notes come to, with no pattern and no window.</summary>
public class NoteEditTests
{
    /// <summary>The rule under test.</summary>
    private readonly INoteEdit _edit = new NoteEdit();

    /// <summary>A note.</summary>
    private static RollNote N(int line, int length, int key = 48, int volume = 64, bool open = false) =>
        new(line, length, 0, TrackerCell.Empty with { Note = new Note(key), Volume = volume }, 0, volume, open);

    /// <summary>A start goes to the nearest step, half way counting forwards, and never off the end.</summary>
    [Theory]
    [InlineData(5, 4, 4, 4)]
    [InlineData(6, 4, 8, 4)]
    [InlineData(63, 1, 60, 1)]
    [InlineData(59, 5, 60, 4)]
    public void Quantizing(int line, int length, int to, int held)
    {
        var note = Assert.Single(_edit.Quantized(new[] { N(line, length) }, 4, 64)).To!.Value;

        Assert.Equal((to, held), (note.Line, note.Length));
    }

    /// <summary>A note already there is no change, and a step of nought is a step of one.</summary>
    [Fact]
    public void Quantizing_what_is_on_the_grid()
    {
        Assert.Empty(_edit.Quantized(new[] { N(8, 3) }, 4, 64));
        Assert.Empty(_edit.Quantized(new[] { N(7, 3) }, 0, 64));
        Assert.Empty(_edit.Quantized(Array.Empty<RollNote>(), 4, 64));
    }

    /// <summary>Longer stops at the end of the pattern and shorter at one line.</summary>
    [Theory]
    [InlineData(4, 6)]
    [InlineData(-9, 1)]
    [InlineData(99, 14)]
    public void Lengthening(int by, int length) =>
        Assert.Equal(length, Assert.Single(_edit.Longer(new[] { N(50, 2) }, by, 64)).To!.Value.Length);

    /// <summary>A chord reaches the next start together, and the last note is left.</summary>
    [Fact]
    public void Legato()
    {
        var changes = _edit.Legato(new[] { N(0, 1), N(0, 9, 52), N(4, 2) });

        Assert.Equal(new[] { 4, 4 }, changes.Select(change => change.To!.Value.Length));
    }

    /// <summary>A split keeps the whole length and how loud it was, and an edge is not a crossing.</summary>
    [Fact]
    public void Splitting()
    {
        var changes = _edit.Split(new[] { N(0, 8, open: true), N(4, 4, 50) }, 4);

        Assert.Equal(new[] { (0, 4, false), (4, 4, true) },
            changes.Select(change => (change.To!.Value.Line, change.To.Value.Length, change.To.Value.Open)));
        Assert.All(changes, change => Assert.Equal(64, change.To!.Value.Volume));
        Assert.Empty(_edit.Split(new[] { N(0, 8) }, -1));
    }

    /// <summary>Joining is per key, over the gap between them, and one note alone is nothing to join.</summary>
    [Fact]
    public void Joining()
    {
        var changes = _edit.Joined(new[] { N(8, 4), N(0, 2), N(3, 1, 50) });

        Assert.Equal(2, changes.Count);
        Assert.Equal((0, 12), (changes.Single(change => change.To is not null).To!.Value.Line,
                               changes.Single(change => change.To is not null).To!.Value.Length));
        Assert.Empty(_edit.Joined(new[] { N(0, 2) }));
    }

    /// <summary>Louder keeps the differences until an end is reached, and a blank level counts as full.</summary>
    [Fact]
    public void Louder()
    {
        var changes = _edit.Louder(new[] { N(0, 1, volume: 20), N(1, 1, volume: 60), N(2, 1, volume: TrackerCell.NoVolume) }, -30);

        Assert.Equal(new[] { 0, 30, TrackerCell.MaxVolume - 30 }, changes.Select(change => change.To!.Value.Volume));
    }
}
