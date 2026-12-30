using System;
using System.Collections.Generic;
using System.Linq;
using JingleBox2.Tracker;
using JingleBox2.Tracker.Interfaces;
using JingleBox2.Tracker.Records;
using Xunit;

namespace JingleBox2.Tests;

/// <summary>Blocks moved, copied, stretched and cut, and everything outside them left as it was.</summary>
public class BlockEditTests
{
    /// <summary>What is being asked.</summary>
    private readonly IBlockEdit _blocks = new BlockEdit();

    /// <summary>How a pattern is read as notes.</summary>
    private readonly IPianoRoll _roll = new PianoRoll();

    /// <summary>A song of four tracks with so many patterns of its own, 64 lines each.</summary>
    private static Song Made(int slots = 1, int lines = 64)
    {
        var song = new Song { TrackCount = 4 };
        for (int slot = 0; slot < slots; slot++) song.InsertSlot(slot, song.AddPattern(lines));
        song.Normalize();
        return song;
    }

    /// <summary>Writes a note on a track of a slot.</summary>
    private void Write(Song song, int slot, int track, int line, int length, int key, int instrument = 0, int volume = 100)
    {
        var note = new RollNote(line, length, 0, TrackerCell.Empty with { Note = new Note(key) }, instrument, volume, false);
        var change = new[] { new RollChange(null, note) };

        song.SetColumns(track, _roll.ColumnsFor(song.PatternAt(slot)!, track, change));
        _roll.Change(song.PatternAt(slot)!, track, change);
    }

    /// <summary>What a track plays, by line of the song: line, length and key.</summary>
    private (int Line, int Length, int Key)[] On(Song song, int track) =>
        Enumerable.Range(0, song.Order.Count)
            .SelectMany(slot => _roll.Notes(song.PatternAt(slot), track)
                .Select(note => (song.LineOf(slot, note.Line), note.Length, note.Note.Semitone))).ToArray();

    /// <summary>The blocks on a track of a slot, as line and length.</summary>
    private (int, int)[] Blocks(Song song, int track, int slot = 0) =>
        _blocks.InPattern(song.PatternAt(slot)!, track, _roll.Notes(song.PatternAt(slot), track), 16)
            .Select(block => (block.Line, block.Length)).ToArray();

    /// <summary>Notes written on the tracker's page are blocks of whole bars.</summary>
    [Fact]
    public void What_was_typed_has_blocks()
    {
        var song = Made();
        Write(song, 0, 0, 2, 4, 40);
        Write(song, 0, 0, 20, 4, 40);
        Write(song, 0, 0, 50, 4, 40);

        Assert.Equal(new[] { (0, 32), (48, 16) }, Blocks(song, 0));
        Assert.Empty(Blocks(song, 1));
    }

    /// <summary>A block somebody made keeps its own edges, and what lies beside it gets one of its own.</summary>
    [Fact]
    public void A_made_block_keeps_its_edges()
    {
        var song = Made();
        _blocks.Make(song, new SongBlock(0, 8, 8));
        Write(song, 0, 0, 2, 2, 40);
        Write(song, 0, 0, 10, 2, 40);
        Write(song, 0, 0, 18, 2, 40);

        Assert.Equal(new[] { (0, 8), (8, 8), (16, 16) }, Blocks(song, 0));
    }

    /// <summary>A bar moved to another bar takes its notes and nothing else.</summary>
    [Fact]
    public void Moving_a_bar()
    {
        var song = Made();
        Write(song, 0, 0, 0, 4, 40);
        Write(song, 0, 0, 16, 16, 45);
        Write(song, 0, 1, 16, 4, 50);

        var now = _blocks.Move(song, new[] { new SongBlock(0, 16, 16) }, 16, 0, copy: false);

        Assert.Equal(new[] { (0, 4, 40), (32, 16, 45) }, On(song, 0));
        Assert.Equal(new[] { (16, 4, 50) }, On(song, 1));
        Assert.Equal(new SongBlock(0, 32, 16), Assert.Single(now));
        Assert.Contains((32, 16), Blocks(song, 0));
    }

    /// <summary>Copied, the one it came from stays, and a second copy after it goes on past the end.</summary>
    [Fact]
    public void Copying_past_the_end_makes_the_song_longer()
    {
        var song = Made();
        Write(song, 0, 0, 48, 4, 40);

        _blocks.Move(song, new[] { new SongBlock(0, 48, 16) }, 16, 0, copy: true);

        Assert.Equal(new[] { (48, 4, 40), (64, 4, 40) }, On(song, 0));
        Assert.Equal(2, song.Order.Count);
        Assert.Equal(128, song.TotalLines);
    }

    /// <summary>Put over the end of a pattern, it is written into both.</summary>
    [Fact]
    public void Over_the_end_of_a_pattern()
    {
        var song = Made(2);
        Write(song, 0, 0, 0, 4, 40);
        Write(song, 0, 0, 12, 4, 41);

        _blocks.Move(song, new[] { new SongBlock(0, 0, 16) }, 56, 0, copy: false);

        Assert.Equal(new[] { (56, 4, 40), (68, 4, 41) }, On(song, 0));
        Assert.Equal((56, 8), Assert.Single(Blocks(song, 0)));
        Assert.Equal((0, 8), Assert.Single(Blocks(song, 0, 1)));
    }

    /// <summary>A pattern playing in two slots is changed only where the block was.</summary>
    [Fact]
    public void A_shared_pattern_is_changed_in_one_place()
    {
        var song = Made();
        Write(song, 0, 0, 0, 4, 40);
        song.InsertSlot(1, song.Order[0]);

        _blocks.Remove(song, new SongBlock(0, 64, 16));

        Assert.Equal(new[] { (0, 4, 40) }, On(song, 0));
        Assert.NotEqual(song.Order[0], song.Order[1]);
    }

    /// <summary>On another track it plays that track's instrument, with the columns a chord needs.</summary>
    [Fact]
    public void Another_track_plays_it_with_its_own_instrument()
    {
        var song = Made();
        song.Instruments.Add(TrackerInstrument.CreateSynth("one"));
        song.Instruments.Add(TrackerInstrument.CreateSynth("two"));
        song.SetTrackInstrument(0, 0);
        song.SetTrackInstrument(1, 1);
        Write(song, 0, 0, 0, 4, 40);
        Write(song, 0, 0, 0, 4, 44);

        _blocks.Move(song, new[] { new SongBlock(0, 0, 16) }, 0, 1, copy: true);

        Assert.Equal(new[] { (0, 4, 40), (0, 4, 44) }, On(song, 1));
        Assert.All(_roll.Notes(song.PatternAt(0), 1), note => Assert.Equal(1, note.Instrument));
        Assert.Equal(2, On(song, 0).Length);
    }

    /// <summary>Several go together and stop together at the edges of the song.</summary>
    [Fact]
    public void Several_blocks_keep_their_places_to_each_other()
    {
        var song = Made();
        Write(song, 0, 0, 16, 4, 40);
        Write(song, 0, 1, 32, 4, 50);

        var now = _blocks.Move(song, new[] { new SongBlock(0, 16, 16), new SongBlock(1, 32, 16) }, -99, 99, copy: false);

        Assert.Equal(new[] { new SongBlock(2, 0, 16), new SongBlock(3, 16, 16) }, now);
        Assert.Equal((0, 4, 40), Assert.Single(On(song, 2)));
        Assert.Equal((16, 4, 50), Assert.Single(On(song, 3)));
    }

    /// <summary>Two blocks side by side both moved one place on do not eat each other.</summary>
    [Fact]
    public void Neighbours_move_along_together()
    {
        var song = Made();
        Write(song, 0, 0, 0, 16, 40);
        Write(song, 0, 0, 16, 16, 41);

        _blocks.Move(song, new[] { new SongBlock(0, 0, 16), new SongBlock(0, 16, 16) }, 16, 0, copy: false);

        Assert.Equal(new[] { (16, 16, 40), (32, 16, 41) }, On(song, 0));
    }

    /// <summary>Shorter loses what is past the end and stops what is held over it; longer is room.</summary>
    [Fact]
    public void Resizing()
    {
        var song = Made();
        Write(song, 0, 0, 4, 10, 40);
        Write(song, 0, 0, 14, 2, 41);

        var shorter = _blocks.Resize(song, new SongBlock(0, 0, 16), 8);

        Assert.Equal((4, 4, 40), Assert.Single(On(song, 0)));
        Assert.Equal(new[] { (0, 8) }, Blocks(song, 0));

        _blocks.Resize(song, shorter, 32);

        Assert.Equal((4, 4, 40), Assert.Single(On(song, 0)));
        Assert.Equal(new[] { (0, 32) }, Blocks(song, 0));
    }

    /// <summary>Cut in two, it plays the same.</summary>
    [Fact]
    public void Splitting()
    {
        var song = Made();
        Write(song, 0, 0, 4, 10, 40);

        Assert.True(_blocks.Split(song, new SongBlock(0, 0, 16), 8));
        Assert.False(_blocks.Split(song, new SongBlock(0, 0, 8), 0));
        Assert.False(_blocks.Split(song, new SongBlock(0, 0, 8), 8));

        Assert.Equal(new[] { (4, 10, 40) }, On(song, 0));
        Assert.Equal(new[] { (0, 8), (8, 8) }, Blocks(song, 0));
    }

    /// <summary>
    /// A note held to the end of a pattern is ended on the next one's first line, on the song's own
    /// first line after the last, and not in a pattern that plays elsewhere too.
    /// </summary>
    [Fact]
    public void A_note_at_the_end_of_a_pattern_stops_there()
    {
        var song = Made(2);
        Write(song, 0, 0, 60, 4, 40);
        Write(song, 1, 1, 60, 4, 40);
        Assert.False(_blocks.Ends(song, 0, 0, 0));

        _blocks.Close(song, 0, 0, 0);
        _blocks.Close(song, 1, 1, 0);

        Assert.True(_blocks.Ends(song, 0, 0, 0));
        Assert.True(song.PatternAt(1)![0, 0].Note.IsOff);
        Assert.True(song.PatternAt(0)![0, 1].Note.IsOff);

        Write(song, 0, 2, 60, 4, 40);
        song.InsertSlot(2, song.Order[1]);
        _blocks.Close(song, 0, 2, 0);

        Assert.False(_blocks.Ends(song, 0, 2, 0));
    }

    /// <summary>Places that are not there are passed over.</summary>
    [Fact]
    public void Nowhere_is_nothing()
    {
        var song = Made();
        var clip = _blocks.Take(song, new SongBlock(0, 0, 16));

        _blocks.Put(song, clip, 9, 0);
        _blocks.Put(song, clip, 0, -4);
        _blocks.Make(song, new SongBlock(-1, 0, 16));
        _blocks.Remove(song, new SongBlock(0, 900, 16));
        Assert.Empty(_blocks.Move(song, Array.Empty<SongBlock>(), 4, 0, copy: true));

        Assert.Single(song.Order);
        Assert.Empty(song.PatternAt(0)!.Blocks);
    }

    /// <summary>Blocks are in the song's file and come back out of it.</summary>
    [Fact]
    public void Blocks_are_saved()
    {
        var song = Made();
        _blocks.Make(song, new SongBlock(1, 8, 24));

        var back = SongStore.Uncopy(SongStore.Copy(song))!;

        Assert.Equal(new TrackBlock(1, 8, 24), Assert.Single(back.Patterns[0].Blocks));

        song.PatternAt(0)!.CutBlocks(1, 0, 64);
        song.TakeFrom(back);

        Assert.Equal(new TrackBlock(1, 8, 24), Assert.Single(song.PatternAt(0)!.Blocks));
    }

    /// <summary>They follow their track, and a shorter pattern cuts them off.</summary>
    [Fact]
    public void Blocks_follow_the_shape_of_the_pattern()
    {
        var song = Made();
        _blocks.Make(song, new SongBlock(1, 8, 24));

        song.MoveTrack(1, 3);
        song.PatternAt(0)!.Resize(16);

        Assert.Equal(new TrackBlock(3, 8, 8), Assert.Single(song.PatternAt(0)!.Blocks));

        song.SetTrackCount(2);

        Assert.Empty(song.PatternAt(0)!.Blocks);
    }

    /// <summary>
    /// Hundreds of moves at random take the notes that start in the block along and leave every
    /// other note alone, apart from one cut off by the block put over it.
    /// </summary>
    [Fact]
    public void Moving_touches_nothing_else()
    {
        var random = new Random(11);

        for (int round = 0; round < 150; round++)
        {
            var song = Made(2, 32);

            for (int note = 0; note < 14; note++)
            {
                int line = random.Next(31);
                Write(song, random.Next(2), 0, line, random.Next(1, Math.Min(10, 32 - line)), 40 + random.Next(6),
                      random.Next(3), random.Next(100));
            }

            var before = Full(song, 0);
            int from = random.Next(8) * 8, to = random.Next(8) * 8;

            _blocks.Move(song, new[] { new SongBlock(0, from, 8) }, to - from, 1, copy: false);

            Assert.Equal(before.Where(note => note.Line < from || note.Line >= from + 8), Full(song, 0));

            var moved = before.Where(note => note.Line >= from && note.Line < from + 8)
                .Select(note => note with { Line = note.Line - from + to, Length = Math.Min(note.Length, from + 8 - note.Line) });

            Assert.Equal(moved.OrderBy(note => note), Full(song, 1));
        }
    }

    /// <summary>
    /// What a track plays, with the loudness, a note lasting until its column ends it however many
    /// patterns on.
    /// </summary>
    private static List<(int Line, int Length, int Key, int Volume)> Full(Song song, int track)
    {
        var found = new List<(int, int, int, int)>();

        for (int column = 0; column < song.ColumnsOn(track); column++)
        {
            (int Line, int Key, int Volume)? held = null;
            int volume = -1, line = 0;

            for (int slot = 0; slot < song.Order.Count; slot++)
            {
                for (int at = 0; at < song.PatternAt(slot)!.Lines; at++, line++)
                {
                    var cell = song.PatternAt(slot)![at, track, column];

                    if (cell.Note.IsPlayable || cell.Note.IsOff)
                    {
                        if (held is { } one) found.Add((one.Line, line - one.Line, one.Key, one.Volume));
                        held = null;
                    }

                    if (cell.Volume != TrackerCell.NoVolume && !cell.Note.IsOff) volume = cell.Volume;
                    if (cell.Note.IsPlayable) held = (line, cell.Note.Semitone, volume);
                }
            }

            if (held is { } last) found.Add((last.Line, line - last.Line, last.Key, last.Volume));
        }

        return found.OrderBy(note => note).ToList();
    }
}
