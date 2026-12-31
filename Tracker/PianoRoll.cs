using System;
using System.Collections.Generic;
using System.Linq;
using JingleBox2.Tracker.Interfaces;
using JingleBox2.Tracker.Records;

namespace JingleBox2.Tracker;

/// <inheritdoc/>
public sealed class PianoRoll : IPianoRoll
{
    /// <inheritdoc/>
    public IReadOnlyList<RollNote> Notes(Pattern? pattern, int track)
    {
        var notes = new List<RollNote>();

        if (pattern is null || track < 0 || track >= pattern.TrackCount) return notes;

        for (int column = 0; column < pattern.ColumnsOn(track); column++) Read(pattern, track, column, notes);

        notes.Sort((a, b) => a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Column.CompareTo(b.Column));

        return notes;
    }

    /// <summary>Reads one note column onto the end of a list.</summary>
    /// <remarks>
    /// The instrument and the volume are carried down the way the sequencer carries them, a cell
    /// with no note in it included, and a note off carries nothing.
    /// </remarks>
    /// <param name="pattern">The pattern.</param>
    /// <param name="track">The track.</param>
    /// <param name="column">The note column.</param>
    /// <param name="notes">Where the notes go.</param>
    private static void Read(Pattern pattern, int track, int column, List<RollNote> notes)
    {
        int instrument = TrackerCell.NoInstrument;
        int volume = TrackerCell.NoVolume;
        RollNote? held = null;

        for (int line = 0; line < pattern.Lines; line++)
        {
            var cell = pattern[line, track, column];

            if (cell.IsEmpty) continue;

            if (held is { } ending && (cell.Note.IsOff || cell.Note.IsPlayable))
            {
                notes.Add(Lasting(pattern, track, ending with { Length = line - ending.Line, EndDelay = cell.Delay }));
                held = null;
            }

            if (cell.Note.IsOff) continue;

            if (cell.Instrument != TrackerCell.NoInstrument) instrument = cell.Instrument;
            if (cell.Volume != TrackerCell.NoVolume) volume = cell.Volume;

            if (cell.Note.IsPlayable) held = new RollNote(line, 1, column, cell, instrument, volume, false);
        }

        if (held is { } last) notes.Add(Lasting(pattern, track, last with { Length = pattern.Lines - last.Line, Open = true }));
    }

    /// <summary>The note with whether its command is on every line it is held.</summary>
    private static RollNote Lasting(Pattern pattern, int track, RollNote note)
    {
        if (!note.Cell.Effect.IsPerLine) return note;

        for (int line = note.Line + 1; line < note.End; line++)
            if (pattern[line, track, note.Column].Effect != note.Cell.Effect) return note;

        return note with { Lasts = true };
    }

    /// <inheritdoc/>
    /// <remarks>Worked out by making the changes to a copy that has every column there can be.</remarks>
    public int ColumnsFor(Pattern pattern, int track, IReadOnlyList<RollChange> changes)
    {
        var copy = pattern.Clone();

        copy.SetColumns(track, Song.MaxNoteColumns);

        return Made(copy, track, changes) is { } put
            ? put.Select(note => note.Column + 1).Append(pattern.ColumnsOn(track)).Max()
            : -1;
    }

    /// <inheritdoc/>
    public IReadOnlyList<RollNote> Change(Pattern pattern, int track, IReadOnlyList<RollChange> changes) =>
        (IReadOnlyList<RollNote>?)Made(pattern, track, changes) ?? Array.Empty<RollNote>();

    /// <summary>Makes the changes, or answers nothing when a note finds no column.</summary>
    private List<RollNote>? Made(Pattern pattern, int track, IReadOnlyList<RollChange> changes)
    {
        var lifted = new List<(RollNote To, TrackerCell[] Under)>();

        foreach (var change in changes)
        {
            var under = Array.Empty<TrackerCell>();

            if (change.Was is { } was)
            {
                if (Find(pattern, track, was.Column, was.Line) is not { } here || here.Note != was.Note) continue;

                under = Lift(pattern, track, was);
            }

            if (change.To is { } to && to.Note.IsPlayable && pattern.Contains(to.Line, track)) lifted.Add((to, under));
        }

        var put = new List<(int Line, int Column)>();

        foreach (var (to, under) in lifted.OrderBy(one => one.To.Line))
        {
            var note = to with { Length = Math.Clamp(to.Length, 1, pattern.Lines - to.Line) };
            int column = ColumnFor(pattern, track, note);

            if (column < 0) return null;

            GiveWay(pattern, track, note);
            Lay(pattern, track, column, note, under);
            put.Add((note.Line, column));
        }

        return Notes(pattern, track).Where(note => put.Contains((note.Line, note.Column))).ToList();
    }

    /// <summary>
    /// The column a note can go in without touching another key's note, its own where that is free,
    /// or -1.
    /// </summary>
    private int ColumnFor(Pattern pattern, int track, RollNote note)
    {
        var taken = Notes(pattern, track)
            .Where(other => other.Note != note.Note && other.Overlaps(note.Line, note.Length))
            .Select(other => other.Column)
            .ToHashSet();

        if (note.Column < pattern.ColumnsOn(track) && !taken.Contains(note.Column)) return note.Column;

        for (int column = 0; column < pattern.ColumnsOn(track); column++)
            if (!taken.Contains(column)) return column;

        return -1;
    }

    /// <summary>Shortens or takes out what the same key was already playing there.</summary>
    private void GiveWay(Pattern pattern, int track, RollNote note)
    {
        foreach (var other in Notes(pattern, track))
        {
            if (other.Note != note.Note || !other.Overlaps(note.Line, note.Length)) continue;

            var kept = Lift(pattern, track, other);

            if (other.Line < note.Line)
                Lay(pattern, track, other.Column, other with { Length = note.Line - other.Line, EndDelay = note.Cell.Delay }, kept);
        }
    }

    /// <summary>The note that starts on a line of a column, or nothing.</summary>
    private RollNote? Find(Pattern pattern, int track, int column, int line)
    {
        foreach (var note in Notes(pattern, track))
            if (note.Column == column && note.Line == line) return note;

        return null;
    }

    /// <summary>
    /// Takes a note out of the pattern and answers what was written on the lines under it.
    /// </summary>
    /// <remarks>
    /// A note before it that this one ended is given a note off in its place, so it stays as long
    /// as it was, a delay on its end included. The note off that ended this one goes with it, and a
    /// command it did all the time it was held is the note's own and not left on the lines.
    /// </remarks>
    private TrackerCell[] Lift(Pattern pattern, int track, RollNote note)
    {
        if (Find(pattern, track, note.Column, note.Line) is not { } here || here.Note != note.Note)
            return Array.Empty<TrackerCell>();

        WriteOut(pattern, track, here.Column, here.Line);

        bool ending = Notes(pattern, track).Any(one => one.Column == here.Column && one.End == here.Line);
        var under = new TrackerCell[here.Length - 1];

        for (int at = 0; at < under.Length; at++)
        {
            under[at] = pattern[here.Line + 1 + at, track, here.Column];
            pattern[here.Line + 1 + at, track, here.Column] = TrackerCell.Empty;
        }

        if (here.Lasts)
            for (int at = 0; at < under.Length; at++) under[at] = under[at] with { Effect = TrackerCommand.None };

        if (here.End < pattern.Lines && pattern[here.End, track, here.Column].Note.IsOff)
            pattern[here.End, track, here.Column] = TrackerCell.Empty;

        pattern[here.Line, track, here.Column] = ending ? Off with { Delay = here.Cell.Delay } : TrackerCell.Empty;

        return under;
    }

    /// <summary>Writes a note, what goes under it and what ends it into a column that is free there.</summary>
    private void Lay(Pattern pattern, int track, int column, RollNote note, TrackerCell[] under)
    {
        WriteOut(pattern, track, column, note.Line);

        pattern[note.Line, track, column] = note.Cell with { Instrument = note.Instrument, Volume = note.Volume };

        for (int line = note.Line + 1; line < note.End; line++)
        {
            int at = line - note.Line - 1;

            var cell = at < under.Length ? under[at] : TrackerCell.Empty;

            pattern[line, track, column] = note.Lasts && cell.Effect.IsNone ? cell with { Effect = note.Cell.Effect } : cell;
        }

        if (note.End < pattern.Lines && !pattern[note.End, track, column].Note.IsPlayable)
            pattern[note.End, track, column] = Off with { Delay = note.EndDelay };
    }

    /// <summary>
    /// Gives the first note after a line the instrument and the volume it was leaning on.
    /// </summary>
    /// <remarks>
    /// Only the first, since everything after it leans on that one in turn. Done before the cells
    /// it leaned on change.
    /// </remarks>
    private void WriteOut(Pattern pattern, int track, int column, int line)
    {
        foreach (var next in Notes(pattern, track))
        {
            if (next.Column != column || next.Line <= line) continue;

            pattern[next.Line, track, column] = next.Cell with { Instrument = next.Instrument, Volume = next.Volume };

            return;
        }
    }

    /// <summary>A cell that ends a note and says nothing else.</summary>
    private static readonly TrackerCell Off = TrackerCell.Empty with { Note = Note.Off };
}
