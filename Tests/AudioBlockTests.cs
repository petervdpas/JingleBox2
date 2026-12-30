using System;
using System.IO;
using System.Linq;
using JingleBox2.Audio;
using JingleBox2.Files;
using JingleBox2.Tracker;
using JingleBox2.Tracker.Interfaces;
using JingleBox2.Tracker.Records;
using Xunit;

namespace JingleBox2.Tests;

/// <summary>Recordings as blocks on an audio track: what an edit leaves of them, and what a song file holds.</summary>
public class AudioBlockTests
{
    /// <summary>What is being asked.</summary>
    private readonly IBlockEdit _blocks = new BlockEdit();

    /// <summary>The recording every block here plays.</summary>
    private const string Take = "/takes/one.wav";

    /// <summary>Two tracks for notes and two for audio, the last two, at an eighth of a second a line.</summary>
    private static Song Made(int slots = 2, int lines = 64)
    {
        var song = new Song { TrackCount = 2, Bpm = 120, LinesPerBeat = 4 };
        for (int slot = 0; slot < slots; slot++) song.InsertSlot(slot, song.AddPattern(lines));
        song.Normalize();
        song.AddAudioTrack();
        song.AddAudioTrack();
        return song;
    }

    /// <summary>What is on a track, as start, length and where in the recording it begins.</summary>
    private (int, int, double)[] On(Song song, int track = 2) =>
        _blocks.Audio(song, track).Select(one => (one.Block.Start, one.Block.Length, one.Clip.At(0, song.Timing.SecondsPerLine))).ToArray();

    /// <summary>A block over the end of a pattern is one block, and one of the two patterns it is in says where it goes on.</summary>
    [Fact]
    public void Over_the_end_of_a_pattern_it_is_one_block()
    {
        var song = Made();
        _blocks.Lay(song, new SongBlock(2, 48, 40), new AudioClip(Take));

        Assert.Equal(new[] { (48, 40, 0.0) }, On(song));
        Assert.Equal(16, song.PatternAt(1)!.AudioAt(2, 0)!.Value.Audio!.Lead);
        Assert.Null(song.PatternAt(1)!.AudioAt(2, 24));
    }

    /// <summary>Past the end of the song there are patterns for it.</summary>
    [Fact]
    public void The_song_grows_for_it()
    {
        var song = Made(1);
        _blocks.Lay(song, new SongBlock(2, 60, 200), new AudioClip(Take));

        Assert.Equal(new[] { (60, 200, 0.0) }, On(song));
    }

    /// <summary>What is left after a cut plays what it played before.</summary>
    [Fact]
    public void What_is_left_goes_on_from_where_it_was()
    {
        var song = Made();
        _blocks.Lay(song, new SongBlock(2, 32, 64), new AudioClip(Take, FadeIn: 1));
        _blocks.Remove(song, new SongBlock(2, 40, 8));

        Assert.Equal(new[] { (32, 8, 0.0), (48, 48, 2.0) }, On(song));
        Assert.Equal(0, _blocks.Audio(song, 2)[1].Clip.FadeIn);
    }

    /// <summary>A split changes nothing that is heard, over the end of a pattern as well.</summary>
    [Theory]
    [InlineData(40)]
    [InlineData(64)]
    [InlineData(70)]
    public void Splitting(int at)
    {
        var song = Made();
        _blocks.Lay(song, new SongBlock(2, 32, 64), new AudioClip(Take));

        Assert.True(_blocks.Split(song, new SongBlock(2, 32, 64), at));
        Assert.Equal(new[] { (32, at - 32, 0.0), (at, 96 - at, (at - 32) * 0.125) }, On(song));
    }

    /// <summary>The left end trims into the recording and back out, no further than its beginning.</summary>
    [Fact]
    public void Trimming_the_start()
    {
        var song = Made();
        _blocks.Lay(song, new SongBlock(2, 32, 16), new AudioClip(Take));

        var now = _blocks.Trim(song, new SongBlock(2, 32, 16), 40);
        Assert.Equal(new[] { (40, 8, 1.0) }, On(song));

        Assert.Equal(new SongBlock(2, 32, 16), _blocks.Trim(song, now, 0));
        Assert.Equal(new[] { (32, 16, 0.0) }, On(song));
    }

    /// <summary>An octave up reads the recording twice as fast, so a trim goes twice as far into it.</summary>
    [Fact]
    public void Trimming_a_block_that_is_higher()
    {
        var song = Made();
        _blocks.Lay(song, new SongBlock(2, 0, 16), new AudioClip(Take, Semitones: 12));
        _blocks.Trim(song, new SongBlock(2, 0, 16), 8);

        Assert.Equal(new[] { (8, 8, 2.0) }, On(song));
    }

    /// <summary>The right end can be drawn out and in again, and back over the end of a pattern.</summary>
    [Fact]
    public void Stretching_the_end()
    {
        var song = Made();
        _blocks.Lay(song, new SongBlock(2, 48, 8), new AudioClip(Take, 0.5));

        _blocks.Resize(song, new SongBlock(2, 48, 8), 32);
        Assert.Equal(new[] { (48, 32, 0.5) }, On(song));

        _blocks.Resize(song, new SongBlock(2, 48, 32), 4);
        Assert.Equal(new[] { (48, 4, 0.5) }, On(song));
    }

    /// <summary>A block moves and copies between audio tracks and keeps its settings.</summary>
    [Fact]
    public void Moving_to_another_audio_track()
    {
        var song = Made();
        var clip = new AudioClip(Take, 0.25, 0, 0.5, 3, 0.1, 0.2);
        _blocks.Lay(song, new SongBlock(2, 56, 16), clip);

        _blocks.Move(song, new[] { new SongBlock(2, 56, 16) }, 8, 1, copy: true);

        Assert.Equal(clip, Assert.Single(_blocks.Audio(song, 2)).Clip);
        Assert.Equal(new AudioBlock(new SongBlock(3, 64, 16), clip), Assert.Single(_blocks.Audio(song, 3)));
    }

    /// <summary>Audio never lands on a track for notes, nor notes on an audio track.</summary>
    [Fact]
    public void The_two_kinds_stay_apart()
    {
        var song = Made();
        song.PatternAt(0)![0, 1] = TrackerCell.Empty with { Note = new Note(40) };
        _blocks.Make(song, new SongBlock(1, 0, 16));
        _blocks.Lay(song, new SongBlock(2, 0, 16), new AudioClip(Take));

        Assert.Equal(new SongBlock(2, 16, 16), Assert.Single(_blocks.Move(song, new[] { new SongBlock(2, 0, 16) }, 16, -1, copy: false)));
        Assert.Equal(new SongBlock(1, 0, 16), Assert.Single(_blocks.Move(song, new[] { new SongBlock(1, 0, 16) }, 0, 1, copy: false)));

        _blocks.Lay(song, new SongBlock(1, 32, 16), new AudioClip(Take));
        _blocks.Make(song, new SongBlock(3, 0, 16));
        _blocks.Put(song, _blocks.Take(song, new SongBlock(1, 0, 16)), 2, 48);

        Assert.Empty(_blocks.Audio(song, 1));
        Assert.Empty(song.PatternAt(0)!.BlocksOn(3));
        Assert.Equal(new[] { (16, 16, 0.0) }, On(song));
        Assert.True(song.PatternAt(0)![0, 2].IsEmpty);
    }

    /// <summary>A pattern in the song twice changes only in the place that was worked in.</summary>
    [Fact]
    public void A_pattern_played_twice_changes_in_one_place()
    {
        var song = Made(1);
        song.InsertSlot(1, song.Order[0]);

        _blocks.Lay(song, new SongBlock(2, 64, 16), new AudioClip(Take));

        Assert.Equal(new[] { (64, 16, 0.0) }, On(song));
    }

    /// <summary>A track taken elsewhere is still an audio track there, blocks and all.</summary>
    [Fact]
    public void Moving_the_track()
    {
        var song = Made();
        _blocks.Lay(song, new SongBlock(2, 8, 8), new AudioClip(Take));
        song.MoveTrack(2, 0);

        Assert.True(song.IsAudio(0));
        Assert.False(song.IsAudio(2));
        Assert.Equal(new[] { (8, 8, 0.0) }, On(song, 0));
    }

    /// <summary>One track more after an audio track was taken out is a track for notes.</summary>
    [Fact]
    public void A_track_that_is_gone_leaves_no_kind_behind()
    {
        var song = Made();
        song.SetTrackCount(2);
        song.SetTrackCount(3);

        Assert.False(song.IsAudio(2));
    }

    /// <summary>A file holds all of it, and a recording in the application's folder is named so it is found elsewhere.</summary>
    [Fact]
    public void A_song_file_holds_it()
    {
        var song = Made();
        string mine = Path.Combine(new AppFolder().Path(), "recordings", "mine.wav");
        var clip = new AudioClip(mine, 0.25, 0, 0.5, -3, 0.1, 0.2);
        _blocks.Lay(song, new SongBlock(2, 56, 16), clip);

        string said = SongStore.Copy(song);
        var back = SongStore.Uncopy(said)!;

        Assert.Contains("{app}/recordings/mine.wav", said);
        Assert.True(back.IsAudio(2));
        Assert.False(back.IsAudio(1));
        Assert.Equal(new AudioBlock(new SongBlock(2, 56, 16), clip), Assert.Single(_blocks.Audio(back, 2)));
    }

    /// <summary>Numbers nobody could have made are brought back to what can be, and an entry with no recording is left out.</summary>
    [Fact]
    public void A_file_that_was_written_in_by_hand()
    {
        var song = Made();
        _blocks.Lay(song, new SongBlock(2, 0, 16), new AudioClip(Take, 0.5));
        string said = SongStore.Copy(song);

        var loud = SongStore.Uncopy(said.Replace("\"Gain\": 1", "\"Gain\": 900").Replace("\"Skip\": 0.5", "\"Skip\": -4"))!;
        var clip = Assert.Single(_blocks.Audio(loud, 2)).Clip;

        Assert.Equal(AudioClip.MaxGain, clip.Gain);
        Assert.Equal(0, clip.Skip);
        Assert.Empty(_blocks.Audio(SongStore.Uncopy(said.Replace(Take, ""))!, 2));
    }

    /// <summary>A recording renamed is followed, and nothing else is.</summary>
    [Fact]
    public void Renaming()
    {
        var song = Made();
        _blocks.Lay(song, new SongBlock(2, 0, 16), new AudioClip(Take));
        _blocks.Lay(song, new SongBlock(2, 32, 16), new AudioClip("/takes/two.wav"));

        Assert.True(song.RepointAudio(path => path == Take, "/takes/new.wav"));
        Assert.False(song.RepointAudio(path => path == Take, "/takes/new.wav"));
        Assert.Equal(new[] { "/takes/new.wav", "/takes/two.wav" }, song.AudioFiles());
    }

    /// <summary>
    /// A packed song carries what its audio blocks play, the shelf hears that a song uses it, and a
    /// rename reaches the song on disc.
    /// </summary>
    [Fact]
    public void Everything_that_asks_what_a_song_plays_is_told()
    {
        string folder = Directory.CreateTempSubdirectory("audio-song").FullName;

        try
        {
            string take = Path.Combine(folder, "voice.wav");
            new WavFile().Write(take, new short[100], 44100, 1);

            var song = Made();
            _blocks.Lay(song, new SongBlock(2, 0, 16), new AudioClip(take));

            Assert.Equal(new[] { take }, new SongSamples().Wanted(song));

            var store = new SongStore(folder);
            store.Save(song, Path.Combine(store.SongsDirectory, "a.jibx"));

            Assert.Equal(new[] { "TR-03 in 'a'" }, store.InstrumentsUsing(take));

            string now = Path.Combine(folder, "speech.wav");
            Assert.Equal(1, store.Repoint(take, now));
            Assert.Equal(new[] { now }, store.Load(Path.Combine(store.SongsDirectory, "a.jibx"))!.AudioFiles());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// Fitted to the tempo, a block is where it was in the recording whatever the song's tempo is:
    /// split, trimmed and over the end of a pattern, and no further back than its beginning.
    /// </summary>
    [Fact]
    public void Fitted_to_the_tempo()
    {
        var song = Made();
        _blocks.Lay(song, new SongBlock(2, 56, 16), new AudioClip(Take, 0.5, Line: 0.1));
        song.Bpm = 90;

        var now = _blocks.Trim(song, new SongBlock(2, 56, 16), 60);
        _blocks.Split(song, now, 66);

        Assert.Equal(new[] { (60, 6, 0.9), (66, 6, 1.5) }, On(song).Select(one => (one.Item1, one.Item2, Math.Round(one.Item3, 6))));
        Assert.Equal(new SongBlock(2, 51, 15), _blocks.Trim(song, new SongBlock(2, 60, 6), 0));
    }

    /// <summary>The file keeps it, one written before it could be fitted is at its own speed, and nonsense is brought back.</summary>
    [Fact]
    public void A_fitted_block_in_a_file()
    {
        var song = Made();
        _blocks.Lay(song, new SongBlock(2, 0, 16), new AudioClip(Take, Line: 0.25));
        string said = SongStore.Copy(song);

        double Line(string file) => Assert.Single(_blocks.Audio(SongStore.Uncopy(file)!, 2)).Clip.Line;

        Assert.Equal(0.25, Line(said));
        Assert.Equal(0, Line(System.Text.RegularExpressions.Regex.Replace(said, ",\\s*\"Line\": 0.25", "")));
        Assert.Equal(0, Line(said.Replace("\"Line\": 0.25", "\"Line\": -3")));
        Assert.Equal(AudioClip.MaxLine, Line(said.Replace("\"Line\": 0.25", "\"Line\": 1e9")));
    }
}
