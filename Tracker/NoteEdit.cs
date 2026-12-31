using System;
using System.Collections.Generic;
using System.Linq;
using JingleBox2.Tracker.Interfaces;
using JingleBox2.Tracker.Records;

namespace JingleBox2.Tracker;

/// <inheritdoc/>
public sealed class NoteEdit : INoteEdit
{
    /// <inheritdoc/>
    public IReadOnlyList<RollChange> Quantized(IReadOnlyList<RollNote> notes, int grid, int lines)
    {
        int step = Math.Max(1, grid);

        return Changed(notes, note =>
        {
            int line = (int)Math.Round(note.Begins / step, MidpointRounding.AwayFromZero) * step;

            if (line >= lines) line = (lines - 1) / step * step;

            int length = (int)Math.Round(note.Stops - note.Begins, MidpointRounding.AwayFromZero);

            return note.OnLines with { Line = line, Length = note.Open ? lines - line : Math.Clamp(length, 1, lines - line) };
        });
    }

    /// <inheritdoc/>
    public IReadOnlyList<RollChange> Longer(IReadOnlyList<RollNote> notes, int by, int lines) => Changed(notes, note =>
        note with { Length = Math.Clamp(note.Length + by, 1, Math.Max(1, lines - note.Line)), EndDelay = 0 });

    /// <inheritdoc/>
    public IReadOnlyList<RollChange> Legato(IReadOnlyList<RollNote> notes) => Changed(notes, note =>
    {
        var later = notes.Where(other => other.Line > note.Line).ToList();

        if (later.Count == 0) return note;

        var next = later.MinBy(other => other.Begins);

        return note with { Length = next.Line - note.Line, Open = false, EndDelay = next.Cell.Delay };
    });

    /// <inheritdoc/>
    public IReadOnlyList<RollChange> Split(IReadOnlyList<RollNote> notes, int line) => notes
        .Where(note => line > note.Line && line < note.End)
        .SelectMany(note => new[]
        {
            new RollChange(note, note with { Length = line - note.Line, Open = false, EndDelay = 0 }),
            new RollChange(null, note with
            {
                Line = line,
                Length = note.End - line,
                Cell = TrackerCell.Empty with { Note = note.Note, Effect = note.Lasts ? note.Cell.Effect : TrackerCommand.None }
            })
        }).ToList();

    /// <inheritdoc/>
    public IReadOnlyList<RollChange> Joined(IReadOnlyList<RollNote> notes) => notes
        .GroupBy(note => note.Note).Where(key => key.Count() > 1)
        .SelectMany(key =>
        {
            var first = key.MinBy(note => note.Begins);
            var last = key.MaxBy(note => note.Stops);

            return key.Select(note => new RollChange(note, note.SamePlace(first)
                ? first with { Length = last.End - first.Line, Open = last.Open, EndDelay = last.EndDelay }
                : null));
        }).ToList();

    /// <inheritdoc/>
    public IReadOnlyList<RollChange> Louder(IReadOnlyList<RollNote> notes, int by) => Changed(notes, note => note with
    {
        Volume = Math.Clamp((note.Volume == TrackerCell.NoVolume ? TrackerCell.MaxVolume : note.Volume) + by,
                            0, TrackerCell.MaxVolume)
    });

    /// <summary>The changes that really change something.</summary>
    private static IReadOnlyList<RollChange> Changed(IReadOnlyList<RollNote> notes, Func<RollNote, RollNote> to) =>
        notes.Select(note => new RollChange(note, to(note))).Where(change => change.Was != change.To).ToList();
}
