using System;
using System.Collections.Generic;
using System.Linq;
using JingleBox2.Tracker.Interfaces;
using JingleBox2.Tracker.Records;

namespace JingleBox2.Tracker;

/// <inheritdoc/>
public sealed class BlockEdit : IBlockEdit
{
    /// <summary>A part of a block that lies in one slot, in that pattern's own lines.</summary>
    private readonly record struct Piece(int Slot, int Line, int Length, int At);

    /// <summary>What a note column was doing before a line: whether a note is held, and what a blank field means.</summary>
    private readonly record struct Before(bool Held, int Instrument, int Volume);

    /// <inheritdoc/>
    public IReadOnlyList<TrackBlock> InPattern(Pattern pattern, int track, IReadOnlyList<RollNote> notes, int bar)
    {
        var blocks = pattern.BlocksOn(track).ToList();
        int step = Math.Max(1, bar);

        foreach (var note in notes)
        {
            if (blocks.Any(block => note.Line >= block.Line && note.Line < block.End)) continue;

            int from = note.Line / step * step;
            int to = Math.Min(pattern.Lines, (note.End + step - 1) / step * step);

            foreach (var block in blocks)
            {
                if (block.End <= note.Line) from = Math.Max(from, block.End);
                else to = Math.Min(to, block.Line);
            }

            int before = blocks.FindIndex(block => block.End == from && !pattern.BlocksOn(track).Contains(block));

            if (before >= 0) blocks[before] = blocks[before] with { Length = to - blocks[before].Line };
            else blocks.Add(new TrackBlock(track, from, to - from));
        }

        return blocks.OrderBy(block => block.Line).ToList();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The first note of each column is given the instrument and the volume it was leaning on,
    /// since what it leaned on does not come along.
    /// </remarks>
    public BlockClip Take(Song song, SongBlock block)
    {
        if (song.IsAudio(block.Track))
            return new BlockClip(block, Array.Empty<TrackerCell[]>(), TrackerCell.NoInstrument, Playing(song, block.Track, block.Start));

        var columns = new List<TrackerCell[]>();
        var pieces = Pieces(song, block);

        for (int column = 0; column < song.ColumnsOn(block.Track); column++)
        {
            var cells = Enumerable.Repeat(TrackerCell.Empty, block.Length).ToArray();

            foreach (var piece in pieces)
                for (int line = 0; line < piece.Length; line++)
                    cells[piece.At + line] = song.PatternAt(piece.Slot)![piece.Line + line, block.Track, column];

            int first = Array.FindIndex(cells, cell => cell.Note.IsPlayable);

            if (first >= 0)
            {
                var leaned = Carried(song, block.Track, column, block.Start + first);
                cells[first] = Written(cells[first], leaned);
            }

            columns.Add(cells);
        }

        while (columns.Count > 1 && columns[^1].All(cell => cell.IsEmpty)) columns.RemoveAt(columns.Count - 1);

        return new BlockClip(block, columns, song.GetTrackInstrument(block.Track));
    }

    /// <inheritdoc/>
    public void Remove(Song song, SongBlock block)
    {
        if (song.IsAudio(block.Track))
        {
            RemoveAudio(song, block);
            return;
        }

        foreach (var piece in Pieces(song, block))
        {
            var pattern = Alone(song, piece.Slot)!;
            int from = block.Start + piece.At;

            for (int column = 0; column < song.ColumnsOn(block.Track); column++)
                Empty(song, pattern, block.Track, column, piece.Line, piece.Line + piece.Length, from);

            pattern.CutBlocks(block.Track, piece.Line, piece.Line + piece.Length);
        }
    }

    /// <summary>Empties a stretch of one note column, leaving what is around it sounding as it did.</summary>
    /// <param name="song">The song.</param>
    /// <param name="pattern">The pattern, which only this slot plays.</param>
    /// <param name="track">The track.</param>
    /// <param name="column">The note column.</param>
    /// <param name="line">The first line to empty.</param>
    /// <param name="end">The first line after.</param>
    /// <param name="from">The first line to empty, counted along the song.</param>
    private static void Empty(Song song, Pattern pattern, int track, int column, int line, int end, int from)
    {
        var before = Carried(song, track, column, from);
        var after = Carried(song, track, column, from + end - line);

        for (int next = end; next < pattern.Lines; next++)
        {
            if (!pattern[next, track, column].Note.IsPlayable) continue;

            pattern[next, track, column] = Written(pattern[next, track, column], after);
            break;
        }

        int stopped = -1;
        bool holding = false;

        for (int at = line; at < end; at++)
        {
            var note = pattern[at, track, column].Note;

            if (note.IsPlayable || note.IsOff)
            {
                if (stopped < 0) stopped = at;
                holding = note.IsPlayable;
            }

            pattern[at, track, column] = TrackerCell.Empty;
        }

        if (before.Held && stopped >= 0) pattern[stopped, track, column] = Off;
        if (holding && end < pattern.Lines && pattern[end, track, column].Note.IsOff)
            pattern[end, track, column] = TrackerCell.Empty;
    }

    /// <inheritdoc/>
    public void Put(Song song, BlockClip clip, int track, int start)
    {
        if (track < 0 || track >= song.TrackCount || start < 0 || song.IsAudio(track) != clip.Audio is not null) return;

        var block = new SongBlock(track, start, clip.Block.Length);

        if (clip.Audio is { } audio)
        {
            Lay(song, block, audio);
            return;
        }

        Grow(song, block.End);
        Remove(song, block);

        if (clip.Columns.Count > song.ColumnsOn(track)) song.SetColumns(track, clip.Columns.Count);

        int plays = song.GetTrackInstrument(track);
        var pieces = Pieces(song, block);

        for (int column = 0; column < song.ColumnsOn(track); column++)
        {
            var cells = column < clip.Columns.Count ? clip.Columns[column] : null;
            var first = cells is null ? TrackerCell.Empty : cells[0];

            if (!first.Note.IsPlayable && Carried(song, track, column, start).Held) first = Off;

            foreach (var piece in pieces)
            {
                var pattern = song.PatternAt(piece.Slot)!;

                for (int line = 0; line < piece.Length; line++)
                {
                    var cell = piece.At + line == 0 ? first : cells?[piece.At + line] ?? TrackerCell.Empty;

                    if (track != clip.Block.Track && cell.Instrument == clip.Instrument && cell.Note.IsPlayable)
                        cell = cell with { Instrument = plays };

                    pattern[piece.Line + line, track, column] = cell;
                }
            }

            End(song, track, column, block.End);
        }

        Store(song, block);
    }

    /// <summary>Ends a note still held at a line, where nothing starts there that ends it already.</summary>
    /// <remarks>
    /// The end of the song is followed by its first line, which is where it goes round to. A
    /// pattern other slots play as well is made this slot's own first, as for every other edit.
    /// </remarks>
    private static void End(Song song, int track, int column, int line)
    {
        if (!Carried(song, track, column, line).Held) return;

        int at = line >= song.TotalLines ? 0 : line;

        if (Pieces(song, new SongBlock(track, at, 1)) is not [var piece]) return;
        if (Stops(song.PatternAt(piece.Slot)!, track, column, piece.Line)) return;

        Alone(song, piece.Slot)![piece.Line, track, column] = Off;
    }

    /// <summary>Whether a line ends whatever its column was holding.</summary>
    private static bool Stops(Pattern pattern, int track, int column, int line)
    {
        var note = pattern[line, track, column].Note;

        return note.IsPlayable || note.IsOff;
    }

    /// <summary>The slot the song goes to after one, the first after the last.</summary>
    private static int After(Song song, int slot) => slot + 1 < song.Order.Count ? slot + 1 : 0;

    /// <inheritdoc/>
    public bool Ends(Song song, int slot, int track, int column) =>
        song.PatternAt(After(song, slot)) is { } next && Stops(next, track, column, 0);

    /// <inheritdoc/>
    public void Close(Song song, int slot, int track, int column)
    {
        int after = After(song, slot);

        if (song.PatternAt(after) is not { } next || Ends(song, slot, track, column)) return;
        if (song.Order[after] != song.Order[slot] && song.Order.Count(one => one == song.Order[after]) > 1) return;

        next[0, track, column] = Off;
    }

    /// <inheritdoc/>
    public IReadOnlyList<SongBlock> Move(Song song, IReadOnlyList<SongBlock> blocks, int lines, int tracks, bool copy)
    {
        if (blocks.Count == 0) return blocks;

        lines = Math.Max(lines, -blocks.Min(block => block.Start));
        tracks = Math.Clamp(tracks, -blocks.Min(block => block.Track), song.TrackCount - 1 - blocks.Max(block => block.Track));

        if (blocks.Any(block => song.IsAudio(block.Track) != song.IsAudio(block.Track + tracks))) tracks = 0;

        var clips = blocks.Select(block => Take(song, block)).ToList();

        if (!copy)
            foreach (var block in blocks) Remove(song, block);

        var put = new List<SongBlock>();

        foreach (var clip in clips.OrderBy(clip => clip.Block.Start))
        {
            var to = clip.Block with { Track = clip.Block.Track + tracks, Start = clip.Block.Start + lines };

            Put(song, clip, to.Track, to.Start);
            put.Add(to);
        }

        return put;
    }

    /// <inheritdoc/>
    public void Make(Song song, SongBlock block)
    {
        if (block.Track < 0 || block.Track >= song.TrackCount || block.Start < 0 || block.Length < 1) return;
        if (song.IsAudio(block.Track)) return;

        Grow(song, block.End);
        Store(song, block);
    }

    /// <inheritdoc/>
    public SongBlock Resize(Song song, SongBlock block, int length)
    {
        var now = block with { Length = Math.Max(1, length) };

        if (song.IsAudio(block.Track))
        {
            if (Playing(song, block.Track, block.Start) is not { } clip) return block;

            RemoveAudio(song, block);
            Lay(song, now, clip);

            return now;
        }

        Grow(song, now.End);

        if (now.Length < block.Length)
        {
            Remove(song, new SongBlock(block.Track, now.End, block.Length - now.Length));

            for (int column = 0; column < song.ColumnsOn(block.Track); column++)
                End(song, block.Track, column, now.End);
        }

        Store(song, now);

        return now;
    }

    /// <inheritdoc/>
    public bool Split(Song song, SongBlock block, int line)
    {
        if (line <= block.Start || line >= block.End) return false;

        if (song.IsAudio(block.Track))
        {
            if (Playing(song, block.Track, block.Start) is not { } clip) return false;

            double seconds = song.Timing.SecondsPerLine;

            Lay(song, block with { Length = line - block.Start }, clip with { FadeOut = 0 });
            Lay(song, block with { Start = line, Length = block.End - line }, clip.From(line - block.Start, seconds));

            return true;
        }

        Store(song, block with { Length = line - block.Start });
        Store(song, block with { Start = line, Length = block.End - line });

        return true;
    }

    /// <inheritdoc/>
    public IReadOnlyList<AudioBlock> Audio(Song song, int track)
    {
        var found = new List<AudioBlock>();
        AudioClip? last = null;
        int lastLength = 0, start = 0;

        for (int slot = 0; slot < song.Order.Count; slot++)
        {
            if (song.PatternAt(slot) is not { } pattern) continue;

            foreach (var block in pattern.BlocksOn(track))
            {
                if (block.Audio is not { } clip) continue;

                bool goesOn = last is not null && found[^1].Block.End == start + block.Line && clip.Continues(last, lastLength);

                if (goesOn) found[^1] = found[^1] with { Block = found[^1].Block with { Length = found[^1].Block.Length + block.Length } };
                else found.Add(new AudioBlock(new SongBlock(track, start + block.Line, block.Length), clip));

                (last, lastLength) = (clip, block.Length);
            }

            start += pattern.Lines;
        }

        return found;
    }

    /// <summary>What an audio track plays from a line of the song on, as a block that starts there; nothing where it is empty.</summary>
    private AudioClip? Playing(Song song, int track, int line) =>
        Audio(song, track).FirstOrDefault(one => line >= one.Block.Start && line < one.Block.End) is { } there
            ? there.Clip.From(line - there.Block.Start, song.Timing.SecondsPerLine)
            : null;

    /// <summary>Takes a stretch out of an audio track; what a block had after it goes on as a block of its own.</summary>
    private void RemoveAudio(Song song, SongBlock block)
    {
        var over = Audio(song, block.Track).FirstOrDefault(one => one.Block.Start < block.End && one.Block.End > block.End);
        var after = over is null ? null : Playing(song, block.Track, block.End);

        foreach (var piece in Pieces(song, block))
            if (song.PatternAt(piece.Slot)!.BlocksOn(block.Track).Any(one => one.Line < piece.Line + piece.Length && one.End > piece.Line))
                Alone(song, piece.Slot)!.CutBlocks(block.Track, piece.Line, piece.Line + piece.Length);

        if (after is not null) Write(song, new SongBlock(block.Track, block.End, over!.Block.End - block.End), after);
    }

    /// <inheritdoc/>
    public void Lay(Song song, SongBlock block, AudioClip clip)
    {
        if (!song.IsAudio(block.Track) || block.Start < 0 || block.Length < 1) return;

        Grow(song, block.End);
        RemoveAudio(song, block);
        Write(song, block, clip.Clamped());
    }

    /// <summary>Writes an audio block into each pattern it lies in.</summary>
    private static void Write(Song song, SongBlock block, AudioClip clip)
    {
        foreach (var piece in Pieces(song, block))
            Alone(song, piece.Slot)!.PutBlock(new TrackBlock(block.Track, piece.Line, piece.Length, clip with { Lead = clip.Lead + piece.At }));
    }

    /// <inheritdoc/>
    public SongBlock Trim(Song song, SongBlock block, int start)
    {
        if (Playing(song, block.Track, block.Start) is not { } clip) return block;

        double line = clip.PerLine(song.Timing.SecondsPerLine);
        int back = (int)Math.Floor(clip.Skip / line + 1e-6);
        int from = Math.Clamp(start, Math.Max(0, block.Start - back), block.End - 1);
        var now = block with { Start = from, Length = block.End - from };

        if (from == block.Start) return block;

        RemoveAudio(song, block);
        Lay(song, now, clip with { Skip = Math.Max(0, clip.Skip + (from - block.Start) * line) });

        return now;
    }

    /// <summary>Writes down that a stretch is a block, in each pattern it lies in.</summary>
    private static void Store(Song song, SongBlock block)
    {
        foreach (var piece in Pieces(song, block))
            Alone(song, piece.Slot)!.PutBlock(new TrackBlock(block.Track, piece.Line, piece.Length));
    }

    /// <summary>Gives the order empty patterns until the song reaches a line.</summary>
    /// <remarks>Each as long as the last one, so a song of four bar patterns goes on being one.</remarks>
    private static void Grow(Song song, int line)
    {
        int length = song.PatternAt(song.Order.Count - 1)?.Lines ?? Pattern.DefaultLines;

        while (song.TotalLines < line) song.InsertSlot(song.Order.Count, song.AddPattern(length));
    }

    /// <inheritdoc/>
    public void Transpose(Song song, SongBlock block, int semitones)
    {
        if (song.IsAudio(block.Track)) return;

        var edits = new PatternEdit();

        foreach (var piece in Pieces(song, block))
            if (Alone(song, piece.Slot) is { } pattern)
                edits.TransposeRegion(pattern, new PatternSelection(piece.Line, block.Track,
                    piece.Line + piece.Length - 1, block.Track), semitones);
    }

    /// <summary>The slots a block lies in, and which of its lines each one has.</summary>
    private static List<Piece> Pieces(Song song, SongBlock block)
    {
        var pieces = new List<Piece>();
        int start = 0;

        if (block.Track < 0 || block.Track >= song.TrackCount) return pieces;

        for (int slot = 0; slot < song.Order.Count && start < block.End; slot++)
        {
            int lines = song.PatternAt(slot)?.Lines ?? 0;
            int from = Math.Max(block.Start, start), to = Math.Min(block.End, start + lines);

            if (to > from) pieces.Add(new Piece(slot, from - start, to - from, from - block.Start));

            start += lines;
        }

        return pieces;
    }

    /// <summary>What a note column was doing when the song reached a line, read backwards along the order.</summary>
    private static Before Carried(Song song, int track, int column, int line)
    {
        bool? held = null;
        int instrument = TrackerCell.NoInstrument, volume = TrackerCell.NoVolume;

        int start = song.TotalLines;

        for (int slot = song.Order.Count - 1; slot >= 0; slot--)
        {
            if (song.PatternAt(slot) is not { } pattern) continue;

            start -= pattern.Lines;

            for (int at = Math.Min(pattern.Lines, line - start) - 1; at >= 0; at--)
            {
                var cell = pattern[at, track, column];

                if (cell.Note.IsOff) held ??= false;
                if (cell.IsEmpty || cell.Note.IsOff) continue;
                if (cell.Note.IsPlayable) held ??= true;
                if (instrument == TrackerCell.NoInstrument) instrument = cell.Instrument;
                if (volume == TrackerCell.NoVolume) volume = cell.Volume;

                if (held is { } known && instrument != TrackerCell.NoInstrument && volume != TrackerCell.NoVolume)
                    return new Before(known, instrument, volume);
            }
        }

        return new Before(held ?? false, instrument, volume);
    }

    /// <summary>A cell with its blank fields written out.</summary>
    private static TrackerCell Written(TrackerCell cell, Before leaned) => cell with
    {
        Instrument = cell.Instrument == TrackerCell.NoInstrument ? leaned.Instrument : cell.Instrument,
        Volume = cell.Volume == TrackerCell.NoVolume ? leaned.Volume : cell.Volume
    };

    /// <summary>The pattern a slot plays, made into a copy first where another slot plays it too.</summary>
    private static Pattern? Alone(Song song, int slot)
    {
        if (song.PatternAt(slot) is not { } pattern) return null;
        if (song.Order.Count(one => one == song.Order[slot]) < 2) return pattern;

        song.Order[slot] = song.ClonePattern(song.Order[slot]);

        return song.PatternAt(slot);
    }

    /// <summary>A cell that ends a note and says nothing else.</summary>
    private static readonly TrackerCell Off = TrackerCell.Empty with { Note = Note.Off };
}
