using System.Collections.ObjectModel;
using JingleBox2.Audio.Records;
using JingleBox2.Shortcuts.Enums;
using JingleBox2.Shortcuts.Interfaces;
using JingleBox2.SoundDevices.SoundMachines;
using JingleBox2.Tracker;
using JingleBox2.Tracker.Enums;
using JingleBox2.Tracker.Records;
using JingleBox2.ViewModels;
using Xunit;

namespace JingleBox2.Tests;

/// <summary>
/// The song's tempo as points in beats a minute: put, moved and taken out, on the page over a real
/// tracker, and read out of a song that still has tempos in its cells.
/// </summary>
public class TempoPointsTests
{
    private static readonly TempoPoints Tempo = new();

    /// <summary>A song of two patterns of 64 lines at 120.</summary>
    private static Song Two()
    {
        var song = Song.CreateDefault();
        song.Bpm = 120;
        song.Patterns.Add(new Pattern(64, song.TrackCount));
        song.Order.Add(1);
        song.Normalize();

        return song;
    }

    private static TempoPoint At(int line, double bpm) => new(line, bpm);

    /// <summary>A new point changes nothing that is heard until it is moved.</summary>
    [Fact]
    public void A_new_point_has_the_tempo_already_there()
    {
        var song = Two();

        Assert.True(Tempo.Add(song, 32));
        Assert.Equal(new[] { At(0, 120), At(32, 120) }, Tempo.Of(song));

        Tempo.Move(song, 32, 32, 160);

        Assert.True(Tempo.Add(song, 16));
        Assert.Equal(At(16, 140), Tempo.Of(song)[1]);
    }

    /// <summary>A point goes where it is put, held to the song and to the tempos a song allows.</summary>
    [Fact]
    public void A_point_is_held_inside_the_song()
    {
        var song = Two();
        Tempo.Add(song, 32);

        Assert.Equal(127, Tempo.Move(song, 32, 9999, 9999));
        Assert.Equal(At(127, 400), Tempo.Of(song)[1]);
        Assert.Equal(1, Tempo.Move(song, 127, 1, -5));
        Assert.Equal(At(1, 20), Tempo.Of(song)[1]);
    }

    /// <summary>A point dragged onto another leaves that one standing.</summary>
    [Fact]
    public void A_point_does_not_swallow_another()
    {
        var song = Two();
        Tempo.Add(song, 32);

        Assert.Equal(32, Tempo.Move(song, 32, 0, 90));
        Assert.Equal(new[] { At(0, 120), At(32, 90) }, Tempo.Of(song));
    }

    /// <summary>What is not there is not moved, not taken out, and not put past the end.</summary>
    [Fact]
    public void Nothing_comes_of_a_point_that_is_not_there()
    {
        var song = Two();

        Assert.Equal(-1, Tempo.Move(song, 4, 8, 100));
        Assert.False(Tempo.Remove(song, 4));
        Assert.False(Tempo.Add(song, 128));
        Assert.False(Tempo.Add(song, -1));
        Assert.Null(song.Tempo);

        Tempo.Add(song, 4);
        Assert.False(Tempo.Add(song, 4));
        Assert.Equal(-1, Tempo.Move(song, 4, 8, double.NaN));
    }

    /// <summary>With its last point gone a song plays at its own tempo again.</summary>
    [Fact]
    public void The_last_point_takes_the_lane_with_it()
    {
        var song = Two();
        Tempo.Add(song, 4);
        Tempo.Remove(song, 4);
        Assert.NotNull(song.Tempo);

        Tempo.Remove(song, 0);

        Assert.Null(song.Tempo);
        Assert.Equal(120, Tempo.At(song, 4));
    }

    /// <summary>Tempos in the cells of an older song play again, wherever their pattern does.</summary>
    [Fact]
    public void Tempos_in_cells_go_into_the_lane()
    {
        var song = Two();
        song.Order.Add(1);
        song.Patterns[1][0, 0] = new TrackerCell(new Note(48), 0, 0x78, new TrackerCommand('T', 0x50));
        song.Patterns[1][20, 0] = new TrackerCell(new Note(48), 0, 0x78, new TrackerCommand('T', 0x78));

        var back = SongStore.Uncopy(SongStore.Copy(song))!;
        back.Normalize();

        Assert.Equal(
            new[] { At(0, 120), At(63, 120), At(64, 80), At(83, 80), At(84, 120), At(127, 120), At(128, 80), At(147, 80), At(148, 120) },
            Tempo.Of(back));
        Assert.True(back.Patterns[1][0, 0].Effect.IsNone);
        Assert.Equal(new Note(48), back.Patterns[1][0, 0].Note);
    }

    /// <summary>A song with a tempo lane keeps it as it is, and half a tempo typed is no tempo.</summary>
    [Fact]
    public void A_lane_that_is_there_is_left_alone()
    {
        var song = Two();
        song.Patterns[1][0, 0] = TrackerCell.Empty with { Effect = new TrackerCommand('T', 0x07) };
        song.Normalize();
        Assert.Null(song.Tempo);

        Tempo.Add(song, 4);
        song.Patterns[1][0, 0] = TrackerCell.Empty with { Effect = new TrackerCommand('T', 0x50) };
        song.Normalize();

        Assert.Equal(2, Tempo.Of(song).Count);
    }

    private static TrackerViewModel Tracker() => new(
        new QuietAudio(), new SoundMachineRack(), new ObservableCollection<Recording>(), new SoundMachineProjects());

    /// <summary>Both pages follow an edit, a drag is one step of undo, and undo is shown on both.</summary>
    [Fact]
    public void The_pages_follow_and_a_drag_undoes_as_one()
    {
        var tracker = Tracker();

        Assert.Empty(tracker.TempoPoints);
        Assert.Null(tracker.TempoHere);

        tracker.AddTempo(8);
        Assert.Equal(8, tracker.MoveTempo(8, 8, 130, begins: true));
        Assert.Equal(12, tracker.MoveTempo(8, 12, 140, begins: false));
        Assert.Equal(12, tracker.MoveTempo(12, 12, 150, begins: false));

        Assert.Equal(At(12, 150), tracker.TempoPoints[1]);
        Assert.Equal(At(12, 150), tracker.TempoHere![1]);
        Assert.True(tracker.NeedsSaving);

        ((IShortcutContext)tracker).Do(ShortcutAction.Undo);
        Assert.Equal(At(8, 120).Line, tracker.TempoPoints[1].Line);
        Assert.Equal(tracker.Song.Timing.ClampedBpm, tracker.TempoPoints[1].Bpm);

        ((IShortcutContext)tracker).Do(ShortcutAction.Undo);
        Assert.Empty(tracker.TempoPoints);
        Assert.Null(tracker.TempoHere);

        tracker.Finished();
    }

    /// <summary>A line taken hold of and dragged is a point put there and moved, and one step of undo.</summary>
    [Fact]
    public void Dragging_the_line_undoes_as_one()
    {
        var tracker = Tracker();

        tracker.AddTempo(8);
        tracker.MoveTempo(8, 8, 130, begins: false);
        tracker.MoveTempo(8, 9, 140, begins: false);
        Assert.Equal(At(9, 140), tracker.TempoPoints[1]);

        ((IShortcutContext)tracker).Do(ShortcutAction.Undo);
        Assert.Empty(tracker.TempoPoints);

        tracker.Finished();
    }

    /// <summary>The pattern shows its own part of the song's tempo, on its own lines.</summary>
    [Fact]
    public void A_pattern_shows_its_own_part()
    {
        var tracker = Tracker();
        tracker.AddPatternCommand.Execute(null);
        int start = tracker.Song.LineOf(1, 0);

        tracker.AddTempo(start + 4);

        tracker.OrderIndex = 1;
        Assert.Equal(4, Assert.Single(tracker.TempoHere!).Line);

        tracker.OrderIndex = 0;
        Assert.Equal(0, Assert.Single(tracker.TempoHere!).Line);

        tracker.Finished();
    }

    /// <summary>The room for the tempo moves every track along by as much.</summary>
    [Fact]
    public void The_tempo_has_room_beside_the_line_numbers()
    {
        var plain = new PatternMetrics(10, 18, 2);
        var wide = plain with { ShowsTempo = true };

        Assert.Equal(plain.ColumnX(1, CellColumn.Note) + 40, wide.ColumnX(1, CellColumn.Note));
        Assert.Equal(1, wide.TrackAt(wide.ColumnX(1, CellColumn.Note)));
    }
}
