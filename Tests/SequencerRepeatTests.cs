using System.Collections.ObjectModel;
using System.Linq;
using JingleBox2.Audio.Records;
using JingleBox2.Shortcuts.Enums;
using JingleBox2.Shortcuts.Interfaces;
using JingleBox2.SoundDevices.SoundMachines;
using JingleBox2.Tracker.Records;
using JingleBox2.ViewModels;
using Xunit;

namespace JingleBox2.Tests;

/// <summary>Repeating a pattern or a few bars from the sequencer, over a real tracker.</summary>
public class SequencerRepeatTests
{
    private readonly TrackerViewModel _tracker = new(
        new QuietAudio(), new SoundMachineRack(), new ObservableCollection<Recording>(), new SoundMachineProjects());

    private readonly SequencerViewModel _page;

    /// <summary>Two patterns of 64 lines, the page on the first.</summary>
    public SequencerRepeatTests()
    {
        _page = new SequencerViewModel(_tracker) { IsShown = true };
        _page.AddSlotCommand.Execute(null);
        _page.ShowSlot(0);
    }

    private LineLoop[] On(int slot) => _tracker.Song.RepeatAt(slot).Lines().ToArray();

    /// <summary>A drag is whole beats either way round, inside the pattern.</summary>
    [Theory]
    [InlineData(17.5, 30.2, 16, 31)]
    [InlineData(30.2, 17.5, 16, 31)]
    [InlineData(-40, 3, 0, 3)]
    [InlineData(50, 900, 48, 63)]
    public void A_drag_picks_whole_beats(double from, double to, int first, int last)
    {
        _page.PickLines(from, to);

        Assert.Equal(new LineLoop(first, last, 1), _page.Stretch);
    }

    /// <summary>A drag past the end of the pattern picks nothing, and then nothing is repeated.</summary>
    [Fact]
    public void Past_the_end_there_is_nothing_to_repeat()
    {
        _page.PickLines(80, 90);
        Assert.False(_page.HasStretch);

        _page.PickLinesAt(80);
        Assert.False(_page.HasStretch);

        _page.RepeatLinesCommand.Execute(4);
        _page.StopRepeatingLinesCommand.Execute(null);

        Assert.Empty(On(0));
    }

    /// <summary>The bars go round on the slot in front only, on both pages, and undo takes it off.</summary>
    [Fact]
    public void The_picked_bars_go_round()
    {
        _page.ShowSlot(1);
        _page.PickLines(16, 32);
        _page.RepeatLinesCommand.Execute(3);

        Assert.Equal(new[] { new LineLoop(16, 31, 3) }, On(1));
        Assert.Empty(On(0));
        Assert.Equal(On(1), _page.Stretches);
        Assert.Equal(On(1), _page.Slots[1].Repeat.Lines());
        Assert.True(_page.IsRepeated);

        _page.RepeatLinesCommand.Execute(4);
        Assert.Equal(new[] { new LineLoop(16, 31, 4) }, On(1));

        _page.StopRepeatingLinesCommand.Execute(null);
        Assert.Empty(On(1));
        Assert.False(_page.IsRepeated);

        ((IShortcutContext)_tracker).Do(ShortcutAction.Undo);
        Assert.Equal(new[] { new LineLoop(16, 31, 4) }, On(1));
    }

    /// <summary>Lines shared with another repeat are refused, and it says why.</summary>
    [Fact]
    public void Sharing_lines_is_refused()
    {
        _page.PickLines(16, 32);
        _page.RepeatLinesCommand.Execute(2);
        _page.PickLines(24, 48);
        _page.RepeatLinesCommand.Execute(4);

        Assert.Equal(new[] { new LineLoop(16, 31, 2) }, On(0));
        Assert.Contains("share", _tracker.Status);
    }

    /// <summary>A menu is about the band under it, or the picked lines, or the bar.</summary>
    [Fact]
    public void A_menu_is_about_what_is_under_it()
    {
        _page.PickLines(16, 24);
        _page.RepeatLinesCommand.Execute(2);

        _page.PickLinesAt(40.5);
        Assert.Equal(new LineLoop(32, 47, 1), _page.Stretch);

        _page.PickLinesAt(17);
        Assert.Equal(new LineLoop(16, 23, 2), _page.Stretch);

        _page.PickLines(32, 40);
        _page.PickLinesAt(33);
        Assert.Equal(new LineLoop(32, 39, 1), _page.Stretch);

        _page.PickSlotAt(0, 20);
        Assert.True(_page.IsRepeated);

        _page.PickSlotAt(1, 20);
        Assert.Equal(1, _page.Slot);
        Assert.False(_page.HasStretch);
    }

    /// <summary>A whole pattern repeats in its own place, and clearing takes every repeat off it.</summary>
    [Fact]
    public void A_whole_pattern_repeats()
    {
        _page.ShowSlot(1);
        _page.RepeatPatternCommand.Execute(4);
        _page.PickLines(0, 16);
        _page.RepeatLinesCommand.Execute(2);

        Assert.Equal(4, _tracker.Song.RepeatAt(1).Times);
        Assert.Equal(1, _tracker.Song.RepeatAt(0).Times);
        Assert.Equal(4, _page.Slots[1].Repeat.Times);
        Assert.Equal(128, _page.SongLines);

        _page.ClearRepeatsCommand.Execute(null);
        Assert.Equal(SlotRepeat.None, _tracker.Song.RepeatAt(1));
    }

    /// <summary>Lines picked in one pattern are not picked in the next one opened.</summary>
    [Fact]
    public void Another_pattern_has_nothing_picked()
    {
        _page.PickLines(0, 16);
        _page.ShowSlot(1);

        Assert.False(_page.HasStretch);
    }
}
