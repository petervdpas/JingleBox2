using System.IO;
using System.Linq;
using JingleBox2.Tracker;
using JingleBox2.Tracker.Records;
using Xunit;

namespace JingleBox2.Tests;

/// <summary>A recording on an audio track is an instrument of the song, one however many blocks play it.</summary>
public sealed class BlockInstrumentsTests
{
    /// <summary>One recording.</summary>
    private const string Whip = "/takes/Fast Whip.wav";

    /// <summary>Another.</summary>
    private const string Voice = "/takes/Voice.wav";

    /// <summary>The rule.</summary>
    private readonly BlockInstruments _rule = new();

    /// <summary>What lays the blocks.</summary>
    private readonly BlockEdit _blocks = new();

    /// <summary>Two patterns of 64 lines, two tracks for notes and an audio track, 2, after them.</summary>
    private static Song Made()
    {
        var song = new Song { TrackCount = 2, Bpm = 120, LinesPerBeat = 4 };
        song.InsertSlot(0, song.AddPattern(64));
        song.InsertSlot(1, song.AddPattern(64));
        song.Normalize();
        song.AddAudioTrack();
        return song;
    }

    /// <summary>What the block at a line of the first pattern plays.</summary>
    private static AudioClip At(Song song, int line) => song.PatternAt(0)!.AudioAt(2, line)!.Value.Audio!;

    /// <summary>Two blocks of one recording and one of another are two instruments, and asked again nothing changes.</summary>
    [Fact]
    public void One_instrument_to_a_recording()
    {
        var song = Made();
        song.Instruments.Add(TrackerInstrument.CreateSynth("Lead"));
        _blocks.Lay(song, new SongBlock(2, 0, 8), new AudioClip(Whip));
        _blocks.Lay(song, new SongBlock(2, 16, 8), new AudioClip(Voice));
        _blocks.Lay(song, new SongBlock(2, 60, 8), new AudioClip(Whip, 0.5, Gain: 0.5));

        Assert.True(_rule.Agree(song, file => file == Voice ? "The voice" : null));

        Assert.Equal(new[] { "Lead", "Fast Whip", "The voice" }, song.Instruments.Select(one => one.Name));
        Assert.Equal(1, _rule.Of(song, At(song, 0)));
        Assert.Equal(2, _rule.Of(song, At(song, 16)));
        Assert.Equal(At(song, 0).Instrument, At(song, 60).Instrument);
        Assert.Equal(new[] { -1, 2, 2 }, Enumerable.Range(0, 3).Select(one => _rule.TrackOf(song, one)));
        Assert.Equal(3, _blocks.Audio(song, 2).Count);
        Assert.Equal((0.5, 0.5), (At(song, 60).Skip, At(song, 60).Gain));
        Assert.False(_rule.Agree(song));
    }

    /// <summary>An instrument somebody already has on that recording is the one, and it keeps its settings.</summary>
    [Fact]
    public void One_that_is_there_is_used()
    {
        var song = Made();
        song.Instruments.Add(TrackerInstrument.CreateSample("My whip", Whip, Note.C4));
        song.SetTrackInstrument(1, 0);
        _blocks.Lay(song, new SongBlock(2, 0, 8), new AudioClip(Whip));

        _rule.Agree(song);

        Assert.Equal(0, _rule.Of(song, At(song, 0)));
        Assert.Single(song.Instruments);
        Assert.Equal(1, _rule.TrackOf(song, 0));
    }

    /// <summary>Another recording in the instrument is another recording in its blocks, and in no others.</summary>
    [Fact]
    public void Blocks_follow_their_instrument()
    {
        var song = Made();
        _blocks.Lay(song, new SongBlock(2, 0, 8), new AudioClip(Whip));
        _blocks.Lay(song, new SongBlock(2, 16, 8), new AudioClip(Voice, FadeIn: 1));
        _rule.Agree(song);

        song.Instruments[0].FilePath = "/takes/Slow whip.wav";
        _rule.Agree(song);

        Assert.Equal("/takes/Slow whip.wav", At(song, 0).File);
        Assert.Equal(Voice, At(song, 16).File);
        Assert.Equal(2, song.Instruments.Count);
    }

    /// <summary>An instrument with its recording taken out leaves the block playing what it did.</summary>
    [Fact]
    public void An_emptied_instrument_takes_no_block_with_it()
    {
        var song = Made();
        _blocks.Lay(song, new SongBlock(2, 0, 8), new AudioClip(Whip));
        _rule.Agree(song);

        song.Instruments[0].FilePath = "";
        _rule.Agree(song);

        Assert.Equal(Whip, At(song, 0).File);
        Assert.Equal(1, _rule.Of(song, At(song, 0)));
    }

    /// <summary>Taking one out takes its blocks, and the numbers of the rest move under blocks and chords alike.</summary>
    [Fact]
    public void Taking_one_out()
    {
        var song = Made();
        _blocks.Lay(song, new SongBlock(2, 0, 8), new AudioClip(Whip));
        _blocks.Lay(song, new SongBlock(2, 16, 8), new AudioClip(Voice));
        _rule.Agree(song);
        song.Instruments.Add(TrackerInstrument.CreateSynth("Lead"));
        song.SetColumns(0, 2);
        var pattern = song.PatternAt(0)!;
        pattern[0, 0, 0] = pattern[0, 0, 0] with { Note = Note.C4, Instrument = 2 };
        pattern[0, 0, 1] = pattern[0, 0, 1] with { Note = Note.C4, Instrument = 2 };

        Assert.True(song.RemoveInstrumentAt(0));

        Assert.Null(pattern.AudioAt(2, 0));
        Assert.Equal(0, _rule.Of(song, At(song, 16)));
        Assert.Equal((1, 1), (pattern[0, 0, 0].Instrument, pattern[0, 0, 1].Instrument));
        Assert.False(_rule.Agree(song));
    }

    /// <summary>Pointing a track's notes at its instrument reaches every note of a chord.</summary>
    [Fact]
    public void Pointing_notes_reaches_a_whole_chord()
    {
        var song = Made();
        song.Instruments.Add(TrackerInstrument.CreateSynth("One"));
        song.Instruments.Add(TrackerInstrument.CreateSynth("Two"));
        song.SetColumns(0, 2);
        var pattern = song.PatternAt(0)!;
        pattern[0, 0, 0] = pattern[0, 0, 0] with { Note = Note.C4, Instrument = 0 };
        pattern[0, 0, 1] = pattern[0, 0, 1] with { Note = Note.C4, Instrument = 0 };

        Assert.Equal(2, song.NotesAddressedElsewhere(0, 1));
        Assert.Equal(2, song.PointNotesAtTrackInstrument(0, 1));
        Assert.Equal((1, 1), (pattern[0, 0, 0].Instrument, pattern[0, 0, 1].Instrument));
    }

    /// <summary>What an audio track is at: the block the line is in or passed, the next one, one elsewhere, or nothing.</summary>
    [Fact]
    public void What_a_track_is_at()
    {
        var song = Made();
        _blocks.Lay(song, new SongBlock(2, 8, 4), new AudioClip(Whip));
        _blocks.Lay(song, new SongBlock(2, 32, 4), new AudioClip(Voice));

        string? On(int slot, int track, int line) => _rule.At(song, song.PatternAt(slot), track, line)?.Audio?.File;

        Assert.Equal(new[] { Whip, Whip, Whip, Voice, Voice }, new[] { 0, 9, 20, 32, 63 }.Select(line => On(0, 2, line)));
        Assert.Equal(Whip, On(1, 2, 0));
        Assert.Null(On(0, 0, 9));
        Assert.Null(On(0, 99, 9));
        Assert.Null(_rule.At(Made(), null, 2, 0));
        Assert.Equal(TrackerCell.NoInstrument, _rule.Of(song, null));
        Assert.Equal(TrackerCell.NoInstrument, _rule.Of(song, new AudioClip(Whip, Instrument: "gone")));
    }

    /// <summary>
    /// A song written without instruments for its blocks gets them as it opens, keeps them when it
    /// is written again, and its blocks still name their file.
    /// </summary>
    [Fact]
    public void A_song_from_before_gets_them_as_it_opens()
    {
        string folder = Directory.CreateTempSubdirectory("block-instruments").FullName;

        try
        {
            var store = new SongStore(folder);
            string path = Path.Combine(store.SongsDirectory, "a.jibx");
            var song = Made();
            _blocks.Lay(song, new SongBlock(2, 0, 8), new AudioClip(Whip, 0.25, 0, 0.5, 3, 0.1, 0.2));
            store.Save(song, path);

            var opened = store.Load(path)!;
            var only = Assert.Single(opened.Instruments);
            Assert.Equal("Fast Whip", only.Name);
            Assert.Equal(new AudioClip(Whip, 0.25, 0, 0.5, 3, 0.1, 0.2, Instrument: only.Id), At(opened, 0));

            store.Save(opened, path);
            var again = store.Load(path)!;
            Assert.Equal(only.Id, Assert.Single(again.Instruments).Id);
            Assert.Equal(At(opened, 0), At(again, 0));
            Assert.Equal(new[] { "Fast Whip in 'a'" }, store.InstrumentsUsing(Whip));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
