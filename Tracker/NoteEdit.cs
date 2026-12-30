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
            int line = (int)Math.Round(note.Line / (double)step, MidpointRounding.AwayFromZero) * step;

            if (line >= lines) line = (lines - 1) / step * step;

            return note with { Line = line, Length = note.Open ? lines - line : Math.Clamp(note.Length, 1, lines - line) };
        });
    }

    /// <inheritdoc/>
    public IReadOnlyList<RollChange> Longer(IReadOnlyList<RollNote> notes, int by, int lines) => Changed(notes, note =>
        note with { Length = Math.Clamp(note.Length + by, 1, Math.Max(1, lines - note.Line)) });

    /// <inheritdoc/>
    public IReadOnlyList<RollChange> Legato(IReadOnlyList<RollNote> notes) => Changed(notes, note =>
    {
        var later = notes.Where(other => other.Line > note.Line).ToList();

        return later.Count == 0 ? note : note with { Length = later.Min(other => other.Line) - note.Line, Open = false };
    });

    /// <inheritdoc/>
    public IReadOnlyList<RollChange> Split(IReadOnlyList<RollNote> notes, int line) => notes
        .Where(note => line > note.Line && line < note.End)
        .SelectMany(note => new[]
        {
            new RollChange(note, note with { Length = line - note.Line, Open = false }),
            new RollChange(null, note with
            {
                Line = line,
                Length = note.End - line,
                Cell = TrackerCell.Empty with { Note = note.Note }
            })
        }).ToList();

    /// <inheritdoc/>
    public IReadOnlyList<RollChange> Joined(IReadOnlyList<RollNote> notes) => notes
        .GroupBy(note => note.Note).Where(key => key.Count() > 1)
        .SelectMany(key =>
        {
            var first = key.MinBy(note => note.Line);
            var last = key.MaxBy(note => note.End);

            return key.Select(note => new RollChange(note, note.SamePlace(first)
                ? first with { Length = last.End - first.Line, Open = last.Open }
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
