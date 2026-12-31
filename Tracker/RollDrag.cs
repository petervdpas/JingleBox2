using System;
using System.Collections.Generic;
using System.Linq;
using JingleBox2.Tracker.Interfaces;
using JingleBox2.Tracker.Records;

namespace JingleBox2.Tracker;

/// <inheritdoc/>
public sealed class RollDrag : IRollDrag
{
    /// <inheritdoc/>
    public (int Line, int Length) Drawn(double from, double to, int grid, int lines)
    {
        int step = Math.Max(1, grid);
        int line = Start(from, step, lines);
        int end = (int)(Math.Floor(to / step) + 1) * step;

        return Held(line, Math.Max(step, end - line), lines);
    }

    /// <inheritdoc/>
    public (int Line, int Length) Clicked(double at, int length, int grid, int lines) =>
        Held(Start(at, Math.Max(1, grid), lines), length, lines);

    /// <inheritdoc/>
    public (int Line, int Length) Moved(int line, int length, bool open, double by, int grid, int lines)
    {
        int to = line + Steps(by, grid);

        if (!open) return Held(Math.Clamp(to, 0, Math.Max(0, lines - length)), length, lines);

        int held = Math.Clamp(to, 0, Math.Max(0, lines - 1));

        return (held, Math.Max(1, lines - held));
    }

    /// <inheritdoc/>
    public (int Line, int Length) Stretched(int line, int length, double by, int grid, int lines)
    {
        int step = Math.Max(1, grid);

        if (Steps(by, step) == 0) return (line, length);

        int end = (int)Math.Round((line + length + by) / step, MidpointRounding.AwayFromZero) * step;

        return Held(line, end - line, lines);
    }

    /// <inheritdoc/>
    public (int Line, int Length) Trimmed(int line, int length, double by, int grid)
    {
        int step = Math.Max(1, grid);

        if (Steps(by, step) == 0) return (line, length);

        int start = (int)Math.Round((line + by) / step, MidpointRounding.AwayFromZero) * step;

        start = Math.Clamp(start, 0, line + length - 1);

        return (start, line + length - start);
    }

    /// <inheritdoc/>
    public IReadOnlyList<RollNote> Shifted(IReadOnlyList<RollNote> notes, int by, int keys, int lines)
    {
        if (notes.Count == 0) return notes;

        int back = -notes.Min(note => note.Line);
        int on = Math.Max(back, notes.Min(note => lines - (note.Open ? note.Line + 1 : note.End)));
        int along = Math.Clamp(by, back, on);
        int up = Math.Clamp(keys, Note.MinSemitone - notes.Min(note => note.Note.Semitone),
                                  Note.MaxSemitone - notes.Max(note => note.Note.Semitone));

        return notes.Select(note => note with
        {
            Line = note.Line + along,
            Length = note.Open ? lines - note.Line - along : note.Length,
            Cell = note.Cell with { Note = new Note(note.Note.Semitone + up) }
        }).ToList();
    }

    /// <inheritdoc/>
    public IReadOnlyList<RollNote> Carried(IReadOnlyList<RollNote> notes, double by, int keys, int lines)
    {
        if (notes.Count == 0) return notes;

        double back = -notes.Min(note => note.Begins);
        double on = Math.Max(back, notes.Min(note => note.Open ? lines - 1 - note.Begins : lines - note.Stops));
        double along = Math.Clamp(by, back, on);

        return Shifted(notes, 0, keys, lines)
            .Select(note => Timed(note, note.Begins + along, note.Stops + along, note.Open, lines)).ToList();
    }

    /// <inheritdoc/>
    public RollNote Ended(RollNote note, double by, int lines) =>
        Timed(note, note.Begins, note.Stops + by, false, lines);

    /// <inheritdoc/>
    public RollNote Started(RollNote note, double by, int lines) =>
        Timed(note, Math.Min(note.Begins + by, note.End - 1), note.Stops, note.Open, lines);

    /// <summary>A note from one moment to another, written as lines and the delays on them.</summary>
    private static RollNote Timed(RollNote note, double begins, double stops, bool open, int lines)
    {
        const int Steps = TrackerCell.DelaySteps;
        int last = Math.Max(1, lines) * Steps;
        int from = Math.Clamp((int)Math.Round(begins * Steps), 0, last - 1);
        int to = open ? last : Math.Clamp((int)Math.Round(stops * Steps), 0, last);
        int line = from / Steps;

        if (to / Steps <= line) to = (line + 1) * Steps;

        return note with
        {
            Line = line, Length = to / Steps - line, EndDelay = to % Steps,
            Cell = note.Cell with { Delay = from % Steps }
        };
    }

    /// <summary>The step a position is in, held inside the pattern.</summary>
    private static int Start(double at, int step, int lines) =>
        Math.Clamp((int)Math.Floor(at / step) * step, 0, Math.Max(0, lines - 1));

    /// <summary>A distance as a whole number of steps, in lines.</summary>
    private static int Steps(double by, int grid)
    {
        int step = Math.Max(1, grid);

        return (int)Math.Round(by / step, MidpointRounding.AwayFromZero) * step;
    }

    /// <summary>A length held to what is left of the pattern, and to one line at the least.</summary>
    private static (int Line, int Length) Held(int line, int length, int lines) =>
        (line, Math.Clamp(length, 1, Math.Max(1, lines - line)));
}
