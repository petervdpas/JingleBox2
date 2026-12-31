using System;
using System.Collections.Generic;
using System.Linq;
using JingleBox2.Midi;
using JingleBox2.Midi.Enums;
using JingleBox2.Tracker.Interfaces;
using JingleBox2.Tracker.Records;

namespace JingleBox2.Tracker;

/// <inheritdoc/>
public sealed class TempoPoints : ITempoPoints
{
    /// <summary>What a tempo lane is about, on the strip the whole song goes through.</summary>
    internal static AutomationLane Made() => AutomationLane.For(new ControlMapping
    {
        Kind = ControlKind.Mix,
        Mix = MixControl.Tempo,
        Scope = ControlScope.Fixed,
        Track = TrackerPlayer.MasterStrip
    }, TrackerPlayer.MasterStrip)!;

    /// <summary>A tempo as its share of the range a song allows, which is how a lane holds it.</summary>
    internal static double Share(double bpm) =>
        (Math.Clamp(bpm, TrackerTiming.MinBpm, TrackerTiming.MaxBpm) - TrackerTiming.MinBpm)
        / (TrackerTiming.MaxBpm - TrackerTiming.MinBpm);

    /// <summary>And back, to the hundredth, which is finer than a file keeps it.</summary>
    private static double Bpm(double share) =>
        Math.Round(TrackerTiming.MinBpm + share * (TrackerTiming.MaxBpm - TrackerTiming.MinBpm), 2);

    /// <summary>The line a point of the lane is on.</summary>
    private static int LineOf(AutomationPoint point) => (int)Math.Round(point.Time);

    /// <inheritdoc/>
    public IReadOnlyList<TempoPoint> Of(Song song) =>
        song.Tempo?.Points.Select(point => new TempoPoint(LineOf(point), Bpm(point.Value))).ToArray()
        ?? Array.Empty<TempoPoint>();

    /// <inheritdoc/>
    public double At(Song song, int line) =>
        song.Tempo?.ValueAt(line) is { } share ? Bpm(share) : song.Timing.ClampedBpm;

    /// <inheritdoc/>
    public bool Add(Song song, int line)
    {
        if (line < 0 || line >= song.TotalLines || Has(song, line)) return false;

        double bpm = At(song, line);
        var lane = song.Tempo ?? song.Lane(Made());

        if (lane.IsEmpty) lane.Put(0, Share(bpm));

        lane.Put(line, Share(bpm));

        return true;
    }

    /// <inheritdoc/>
    public int Move(Song song, int from, int to, double bpm)
    {
        if (song.Tempo is not { } lane || double.IsNaN(bpm) || !Has(song, from)) return -1;

        to = Math.Clamp(to, 0, Math.Max(0, song.TotalLines - 1));
        if (to != from && Has(song, to)) to = from;

        Drop(lane, from);
        lane.Put(to, Share(bpm));

        return to;
    }

    /// <inheritdoc/>
    public bool Remove(Song song, int line)
    {
        if (song.Tempo is not { } lane || !Has(song, line)) return false;

        Drop(lane, line);

        if (lane.IsEmpty) song.RemoveLane(lane);

        return true;
    }

    /// <summary>Whether a line has a point.</summary>
    private static bool Has(Song song, int line) => song.Tempo?.Points.Any(point => LineOf(point) == line) == true;

    /// <summary>Takes out whatever is on a line.</summary>
    private static void Drop(AutomationLane lane, int line)
    {
        foreach (var point in lane.Points.Where(point => LineOf(point) == line).ToArray()) lane.Remove(point.Time);
    }
}
