using System;
using System.Collections.ObjectModel;
using System.Linq;
using JingleBox2.Audio.Interfaces;
using JingleBox2.Audio.Records;
using JingleBox2.Shortcuts.Enums;
using JingleBox2.Shortcuts.Interfaces;
using JingleBox2.SoundDevices.SoundMachines;
using JingleBox2.Tracker.Interfaces;
using JingleBox2.Tracker.Records;
using JingleBox2.ViewModels;
using Xunit;

namespace JingleBox2.Tests;

/// <summary>Audio tracks on the sequencer's page, over a real tracker and its own undo.</summary>
public class SequencerAudioTests
{
    /// <summary>A recording of two seconds, sixteen lines at 120 to the minute.</summary>
    private readonly Recording _take = new() { Id = "1", FilePath = "/takes/voice.wav", Name = "Voice", DurationMs = 2000 };

    /// <summary>The tracker underneath.</summary>
    private readonly TrackerViewModel _tracker;

    /// <summary>The page, in front, with one audio track at the end.</summary>
    private readonly SequencerViewModel _page;

    /// <summary>Which track that is.</summary>
    private readonly int _audio;

    /// <summary>Puts the page in front and adds the track.</summary>
    public SequencerAudioTests()
    {
        _tracker = new TrackerViewModel(new QuietAudio(), new SoundMachineRack(),
            new ObservableCollection<Recording> { _take }, new SoundMachineProjects()) { Bpm = 120, LinesPerBeat = 4 };
        _page = new SequencerViewModel(_tracker) { IsShown = true };
        _page.AddAudioTrackCommand.Execute(null);
        _audio = _tracker.TrackCount - 1;
    }

    /// <summary>The blocks on the audio track.</summary>
    private LaneBlockAt[] Blocks => _page.Blocks.Where(one => one.Block.Track == _audio)
        .Select(one => new LaneBlockAt(one.Block.Start, one.Block.Length, one.Audio!.Name)).ToArray();

    /// <summary>One block, as it is compared here.</summary>
    private sealed record LaneBlockAt(int Start, int Length, string Name);

    /// <summary>A track is added, gone to and said to be one, and undo takes it away again.</summary>
    [Fact]
    public void Adding_an_audio_track()
    {
        Assert.Equal(_audio, _page.Track);
        Assert.True(_page.IsAudio);
        Assert.False(_page.IsSilent);
        Assert.Equal("Audio", _tracker.Strips[_audio].InstrumentName);
        Assert.False(_tracker.TrackEffect.HasMidi);

        ((IShortcutContext)_tracker).Do(ShortcutAction.Undo);
        Assert.Equal(_audio, _tracker.TrackCount);
    }

    /// <summary>A recording is as long as it lasts, has its shelf name, and comes out with one undo.</summary>
    [Fact]
    public void Putting_a_recording_down()
    {
        _page.PutRecording(_audio, _take, 16);

        Assert.Equal(new[] { new LaneBlockAt(16, 16, "Voice") }, Blocks);
        Assert.Equal("Voice", _page.ClipName);
        Assert.True(_tracker.NeedsSaving);

        ((IShortcutContext)_tracker).Do(ShortcutAction.Undo);
        _page.IsShown = false;
        _page.IsShown = true;
        Assert.Empty(Blocks);
    }

    /// <summary>On a track for notes it is refused and says where it does go.</summary>
    [Fact]
    public void Not_on_a_track_for_notes()
    {
        _page.PutRecording(0, _take, 0);

        Assert.DoesNotContain(_page.Blocks, one => one.Audio is not null);
        Assert.Contains("+ Audio", _tracker.Status);
    }

    /// <summary>No way of writing a note reaches an audio track.</summary>
    [Fact]
    public void No_notes_on_it()
    {
        _tracker.IsRecording = true;
        _tracker.PickTrack(_audio);

        _tracker.EnterNote(new Note(50), 100);
        _tracker.EnterNoteOff();
        _tracker.EnterHexDigit('4');
        _tracker.EnterTrackNote(_audio, new Note(52), 100, play: false);
        Assert.False(_page.Draw(0, 4, new Note(50)));
        _page.Make(new SongBlock(_audio, 0, 16));

        var pattern = _tracker.CurrentPattern!;
        Assert.All(Enumerable.Range(0, pattern.Lines), line => Assert.True(pattern[line, _audio].IsEmpty));
        Assert.Empty(pattern.Blocks);
    }

    /// <summary>The settings under the tracks are the block's, and a turn of a wheel is one step back.</summary>
    [Fact]
    public void Its_settings()
    {
        _page.PutRecording(_audio, _take, 0);

        for (int turn = 1; turn <= 6; turn++) _page.ClipLevel = -turn;
        _page.ClipPitch = 5;
        _page.ClipFadeIn = 0.5;
        _page.ClipFadeOut = 0.25;

        var clip = _tracker.CurrentPattern!.AudioAt(_audio, 0)!.Value.Audio!;
        Assert.Equal(-6, _page.ClipLevel, 6);
        Assert.Equal((5, 0.5, 0.25), (clip.Semitones, clip.FadeIn, clip.FadeOut));

        IShortcutContext keys = _tracker;
        for (int step = 0; step < 4; step++) keys.Do(ShortcutAction.Undo);

        Assert.Equal(1, _tracker.CurrentPattern!.AudioAt(_audio, 0)!.Value.Audio!.Gain);
    }

    /// <summary>Moved, split, trimmed, repeated and taken out through the page.</summary>
    [Fact]
    public void Handling_it()
    {
        _page.PutRecording(_audio, _take, 0);
        _page.RepeatBlocks();
        Assert.Equal(new[] { 0, 16 }, Blocks.Select(one => one.Start));

        _page.Place(24);
        _page.SplitBlocks();
        Assert.Equal(new[] { (0, 16), (16, 8), (24, 8) }, Blocks.Select(one => (one.Start, one.Length)));

        _page.TrimBlock(new SongBlock(_audio, 24, 8), 28);
        _page.MoveBlocks(4, -1, copy: false);
        Assert.Equal(new[] { (0, 16), (16, 8), (32, 4) }, Blocks.Select(one => (one.Start, one.Length)));

        _page.DeleteBlocks();
        Assert.Equal(new[] { (0, 16), (16, 8) }, Blocks.Select(one => (one.Start, one.Length)));
    }

    /// <summary>A paste on the wrong kind of track puts nothing down and says why; on the right kind it does.</summary>
    [Fact]
    public void Pasting()
    {
        _page.PutRecording(_audio, _take, 0);
        _page.CopyBlocks();
        _page.Place(32);

        _tracker.PickTrack(0);
        _page.PasteBlocks();
        Assert.Single(Blocks);
        Assert.Contains("same kind", _tracker.Status);

        _tracker.PickTrack(_audio);
        _page.PasteBlocks();
        Assert.Equal(new[] { 0, 32 }, Blocks.Select(one => one.Start));
    }

    /// <summary>Clearing the track on the tracker's page takes its blocks, and undo gives them back.</summary>
    [Fact]
    public void Clearing_the_track_and_undoing_it()
    {
        _page.PutRecording(_audio, _take, 0);
        _tracker.ClearTrackCommand.Execute(null);
        Assert.Empty(_tracker.CurrentPattern!.Blocks);

        ((IShortcutContext)_tracker).Do(ShortcutAction.Undo);
        Assert.NotNull(_tracker.CurrentPattern!.AudioAt(_audio, 0));
    }

    /// <summary>A recording renamed on RECORD is followed in the open song.</summary>
    [Fact]
    public void Renaming_the_recording()
    {
        _page.PutRecording(_audio, _take, 0);
        _tracker.RenameSample(_take.FilePath, "/takes/speech.wav");

        Assert.Equal("/takes/speech.wav", _tracker.CurrentPattern!.AudioAt(_audio, 0)!.Value.Audio!.File);
    }

    /// <summary>A picture that is there at once: a loop of two bars at 100 to the minute.</summary>
    private sealed class Pictures(bool there = true) : IWavePictures
    {
        /// <inheritdoc/>
        public event Action? Ready { add { } remove { } }

        /// <inheritdoc/>
        public WavePicture? Of(string filePath) => there ? new WavePicture(new float[100], 4.8) : null;

        /// <inheritdoc/>
        public void Forget(string filePath) { }
    }

    /// <summary>Finds what it is told to.</summary>
    private sealed class Finds(double tempo) : ITempoFinder
    {
        /// <inheritdoc/>
        public double Find(ReadOnlySpan<float> peaks, double seconds, double near) => tempo;
    }

    /// <summary>A page whose recordings are that loop, with one of them at the start of the audio track.</summary>
    private SequencerViewModel Looping(double tempo, bool there = true)
    {
        var page = new SequencerViewModel(_tracker, pictures: new Pictures(there), tempos: new Finds(tempo)) { IsShown = true };

        _tracker.PickTrack(_audio);
        page.PutRecording(_audio, new Recording { Id = "2", FilePath = "/takes/loop.wav", Name = "Loop", DurationMs = 4800 }, 0);

        return page;
    }

    /// <summary>Fitted, a loop of two bars is two bars of the song; its tempo can be corrected; and it can have its own speed back.</summary>
    [Fact]
    public void Fitting_to_the_tempo()
    {
        var page = Looping(100);
        Assert.Equal(39, page.Clip!.Block.Length);

        page.ClipFits = true;
        Assert.Equal((32, 100), (page.Clip!.Block.Length, Math.Round(page.ClipTempo, 6)));
        Assert.Contains("100 BPM", _tracker.Status);

        page.ClipPitch = 7;
        Assert.Equal(32, page.Clip!.Block.Length);
        page.ClipPitch = 0;

        page.ClipTempo = 50;
        Assert.Equal(16, page.Clip!.Block.Length);

        page.ClipTempo = 100;
        page.ClipFits = false;
        Assert.Equal((39, false), (page.Clip!.Block.Length, page.ClipFits));
    }

    /// <summary>One press of undo takes it back, length and all.</summary>
    [Fact]
    public void Undoing_a_fit()
    {
        var page = Looping(100);
        page.ClipFits = true;

        ((IShortcutContext)_tracker).Do(ShortcutAction.Undo);

        var block = Assert.Single(_tracker.CurrentPattern!.Blocks);
        Assert.Equal((39, false), (block.Length, block.Audio!.Fits));
    }

    /// <summary>One that gets longer stops at the block after it instead of eating it.</summary>
    [Fact]
    public void A_block_after_it_is_left_alone()
    {
        var page = Looping(200);
        page.PutRecording(_audio, new Recording { Id = "3", FilePath = "/takes/after.wav", Name = "After", DurationMs = 500 }, 48);
        page.Pick(new SongBlock(_audio, 0, 39), also: false);
        page.ClipFits = true;

        Assert.Equal(new[] { (0, 48), (48, 4) }, page.Blocks.Where(one => one.Block.Track == _audio).Select(one => (one.Block.Start, one.Block.Length)));
    }

    /// <summary>With no beat in it, it takes the song's tempo and says so; not read yet, it stays as it is and says so.</summary>
    [Fact]
    public void Nothing_to_fit_by()
    {
        var page = Looping(0);
        page.ClipFits = true;
        Assert.Equal((true, 120), (page.ClipFits, Math.Round(page.ClipTempo, 6)));
        Assert.Contains("No steady beat", _tracker.Status);

        page = Looping(100, there: false);
        page.ClipFits = true;
        Assert.False(page.ClipFits);
        Assert.Contains("not been read", _tracker.Status);
    }
}
