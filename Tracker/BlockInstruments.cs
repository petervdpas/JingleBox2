using System;
using System.IO;
using System.Linq;
using JingleBox2.Files;
using JingleBox2.Files.Interfaces;
using JingleBox2.Tracker.Enums;
using JingleBox2.Tracker.Interfaces;
using JingleBox2.Tracker.Records;

namespace JingleBox2.Tracker;

/// <inheritdoc/>
/// <param name="paths">When two paths are one file, or the ordinary rule.</param>
public sealed class BlockInstruments(IFilePaths? paths = null) : IBlockInstruments
{
    /// <summary>When two paths are one file.</summary>
    private readonly IFilePaths _paths = paths ?? new FilePaths();

    /// <inheritdoc/>
    public bool Agree(Song song, Func<string, string?>? named = null)
    {
        bool changed = false;

        foreach (var pattern in song.Patterns)
            foreach (var block in pattern.Blocks)
            {
                if (block.Audio is not { File.Length: > 0 } clip) continue;

                var plays = song.Instruments.FirstOrDefault(one => Plays(one) && one.Id.Length > 0 && one.Id == clip.Instrument)
                            ?? song.Instruments.FirstOrDefault(one => Plays(one) && _paths.Same(_paths.Full(one.FilePath), _paths.Full(clip.File)))
                            ?? Added(song, clip.File, named?.Invoke(clip.File));

                plays.EnsureId();

                var wanted = clip with { Instrument = plays.Id, File = plays.FilePath };

                if (wanted == clip) continue;

                pattern.PutBlock(block with { Audio = wanted });
                changed = true;
            }

        return changed;
    }

    /// <summary>Whether an instrument is a recording and has one.</summary>
    private static bool Plays(TrackerInstrument one) => one.Kind == TrackerInstrumentKind.Sample && one.FilePath.Length > 0;

    /// <summary>One more instrument at the end of the song, playing a recording as it was recorded.</summary>
    private static TrackerInstrument Added(Song song, string file, string? name)
    {
        var made = TrackerInstrument.CreateSample(
            string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(file) : name, file, Note.C4);

        made.MachineId = made.Machine.Id;
        song.Instruments.Add(made);

        return made;
    }

    /// <inheritdoc/>
    public int Of(Song song, AudioClip? clip)
    {
        int at = clip is { Instrument.Length: > 0 } ? song.Instruments.FindIndex(one => one.Id == clip.Instrument) : -1;

        return at < 0 ? TrackerCell.NoInstrument : at;
    }

    /// <inheritdoc/>
    public int TrackOf(Song song, int instrument)
    {
        int put = song.GetInstrumentTrack(instrument);

        if (put >= 0 || song.InstrumentAt(instrument) is not { Id.Length: > 0 } one) return put;

        return song.Patterns.SelectMany(pattern => pattern.Blocks)
            .Where(block => block.Audio?.Instrument == one.Id && song.IsAudio(block.Track))
            .Select(block => block.Track).DefaultIfEmpty(-1).Min();
    }

    /// <inheritdoc/>
    public TrackBlock? At(Song song, Pattern? pattern, int track, int line)
    {
        if (!song.IsAudio(track)) return null;

        var here = (pattern?.Blocks ?? Array.Empty<TrackBlock>()).Where(block => block.Track == track && block.Audio is not null)
            .OrderBy(block => block.Line).ToList();

        if (here.Count > 0) return here.FindLastIndex(block => block.Line <= line) is >= 0 and var at ? here[at] : here[0];

        return song.Patterns.SelectMany(one => one.Blocks).Where(block => block.Track == track && block.Audio is not null)
            .Select(block => (TrackBlock?)block).FirstOrDefault();
    }
}
