using System;
using System.Collections.ObjectModel;
using System.Linq;
using JingleBox2.Audio.Records;
using JingleBox2.Shortcuts.Enums;
using JingleBox2.Shortcuts.Interfaces;
using JingleBox2.SoundDevices.SoundMachines;
using JingleBox2.Tracker;
using JingleBox2.ViewModels;
using Xunit;

namespace JingleBox2.Tests;

/// <summary>
/// Undoing what a hand did on the mixer puts it back in the song and on the strips, and redoing
/// does it again.
/// </summary>
public class UndoMixTests
{
    private readonly TrackerViewModel _tracker = new(
        new QuietAudio(), new SoundMachineRack(), new ObservableCollection<Recording>(), new SoundMachineProjects());

    private void Undo() => ((IShortcutContext)_tracker).Do(ShortcutAction.Undo);

    private void Redo() => ((IShortcutContext)_tracker).Do(ShortcutAction.Redo);

    /// <summary>Everything on a strip that can be set, by name, and a way to set it to something else.</summary>
    /// <param name="what">Which control.</param>
    private static (Func<TrackStripViewModel, object> Read, Action<TrackStripViewModel> Move) Control(string what) => what switch
    {
        "level" => (strip => strip.Volume, strip => strip.Volume = 0.25),
        "pan" => (strip => strip.Pan, strip => strip.Pan = -0.5),
        "mute" => (strip => strip.Mute, strip => strip.Mute = true),
        "solo" => (strip => strip.Solo, strip => strip.Solo = true),
        "duck" => (strip => strip.Duck, strip => strip.Duck = 0.5),
        "release" => (strip => strip.DuckReleaseMs, strip => strip.DuckReleaseMs = 400),
        _ => (strip => strip.DuckKey.Track, strip => strip.DuckKey = strip.DuckKeys[^1])
    };

    /// <summary>Every control of a track comes back, and goes again.</summary>
    /// <param name="what">Which control.</param>
    [Theory]
    [InlineData("level")]
    [InlineData("pan")]
    [InlineData("mute")]
    [InlineData("solo")]
    [InlineData("duck")]
    [InlineData("release")]
    [InlineData("duck from")]
    public void A_control_comes_back(string what)
    {
        var (read, move) = Control(what);
        object was = read(_tracker.Strips[1]);

        move(_tracker.Strips[1]);
        object now = read(_tracker.Strips[1]);
        Assert.NotEqual(was, now);

        Undo();
        Assert.Equal(was, read(_tracker.Strips[1]));

        Redo();
        Assert.Equal(now, read(_tracker.Strips[1]));
    }

    /// <summary>The song's own strip comes back as well.</summary>
    [Fact]
    public void The_songs_own_fader_comes_back()
    {
        _tracker.MasterStrip!.Volume = 0.25;
        Undo();

        Assert.Equal(TrackMix.DefaultVolume, _tracker.Song.Master.Volume);
        Assert.Equal(TrackMix.DefaultVolume, _tracker.MasterStrip!.Volume);
    }

    /// <summary>A drag across a fader is one step, and a strip still works on the song after the undo.</summary>
    [Fact]
    public void A_drag_is_one_step_and_the_strip_goes_on_working()
    {
        for (int at = 1; at < 20; at++) _tracker.Strips[0].Volume = 1 - at * 0.04;

        Undo();
        Assert.Equal(1, _tracker.Strips[0].Volume);
        Assert.False(_tracker.History.CanUndo);

        _tracker.Strips[0].Mute = true;
        Assert.True(_tracker.Song.Mix[0].Mute);
    }

    /// <summary>A lane playing a fader leaves nothing to undo, and a control set to what it is neither.</summary>
    [Fact]
    public void A_lane_and_no_change_leave_no_step()
    {
        var strip = _tracker.Strips[0];

        strip.Played(() => strip.Volume = 0.5);
        strip.Played(() => strip.Mute = true);
        strip.Pan = strip.Pan;
        strip.Solo = strip.Solo;

        Assert.False(_tracker.History.CanUndo);
    }

    /// <summary>Taking back a change of how many tracks there are gives the mixer as many strips.</summary>
    [Fact]
    public void The_mixer_has_as_many_strips_as_the_song_has_tracks()
    {
        int was = _tracker.Song.TrackCount;

        _tracker.TrackCount = was + 2;
        Undo();
        Assert.Equal(was, _tracker.Strips.Count);

        Redo();
        Assert.Equal(was + 2, _tracker.Strips.Count);
        Assert.Equal(Enumerable.Range(0, was + 2), _tracker.Strips.Select(strip => strip.Track));
    }
}
