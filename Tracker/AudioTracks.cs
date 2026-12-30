using System;
using JingleBox2.Tracker.Interfaces;
using JingleBox2.Tracker.Records;
using JingleBox2.Tracker.Synth;

namespace JingleBox2.Tracker;

/// <inheritdoc/>
/// <param name="samples">The recordings.</param>
/// <param name="start">Starts a voice in the mix.</param>
/// <param name="level">A track's strip over a block's own gain: how loud and where.</param>
/// <param name="rate">The rate of the mix.</param>
public sealed class AudioTracks(ISampleStore samples, Action<AudioVoice> start,
    Func<Song, int, float, (float Gain, float Pan)> level, Func<int> rate) : IAudioTracks
{
    /// <summary>How far a block may be from where it was heading and still be the same sound, in seconds.</summary>
    private const double Near = 0.001;

    /// <summary>What a track is sounding.</summary>
    /// <param name="Clip">What it plays.</param>
    /// <param name="Block">Where that part of it stands.</param>
    /// <param name="At">The line it was last asked about.</param>
    /// <param name="Next">Where in the recording the line after that is, in seconds.</param>
    /// <param name="Voice">The voice, or nothing where the recording was over already.</param>
    private sealed record Going(AudioClip Clip, TrackBlock Block, TrackerPosition At, double Next, AudioVoice? Voice);

    /// <summary>What each track is sounding.</summary>
    private readonly Going?[] _going = new Going?[Song.MaxTrackCount];

    /// <inheritdoc/>
    public void Forget() => Array.Clear(_going);

    /// <inheritdoc/>
    public void Line(Song song, TrackerPosition at, double secondsPerLine, bool wholeSong)
    {
        var pattern = song.PatternAt(at.OrderIndex);

        for (int track = 0; track < _going.Length; track++)
        {
            var was = _going[track];

            if (!song.IsAudio(track) || pattern?.AudioAt(track, at.Line) is not { Audio: { } clip } block)
            {
                was?.Voice?.Cut();
                _going[track] = null;
                continue;
            }

            int into = at.Line - block.Line;
            double where = clip.At(into, secondsPerLine);
            double next = where + clip.PerLine(secondsPerLine);
            var voice = was?.Voice;

            if (was is null || !GoesOn(was, clip, block, at, where))
            {
                voice?.Cut();

                if (samples.Ready(clip.File) is not { } sample)
                {
                    _going[track] = null;
                    continue;
                }

                voice = where < sample.Seconds
                    ? new AudioVoice(sample, track, where, clip.Speed, (clip.Lead + into) * secondsPerLine, rate(), clip.Fits)
                    : null;
                was = null;
            }

            _going[track] = new Going(clip, block, at, next, voice);

            if (voice is null || voice.IsFinished) continue;

            (voice.Gain, voice.Pan) = level(song, track, (float)clip.Gain);
            voice.Shape(Left(song, at, block, clip, wholeSong) * secondsPerLine, clip.FadeIn, clip.FadeOut,
                        where, clip.PerLine(secondsPerLine) / secondsPerLine);

            if (was is null) start(voice);
        }
    }

    /// <summary>Whether what is sounding is what ought to sound on this line.</summary>
    /// <remarks>
    /// The block it was in, a line further or over the end of a pattern, whatever the tempo has
    /// done to where that is; or anything that has it at the same place in the same recording,
    /// which is what a block that was just split or trimmed is.
    /// </remarks>
    private static bool GoesOn(Going was, AudioClip clip, TrackBlock block, TrackerPosition at, double where)
    {
        if (was.Clip.File != clip.File || was.Clip.Semitones != clip.Semitones || was.Clip.Line != clip.Line) return false;
        if (Math.Abs(was.Next - where) < Near) return true;
        if (was.Clip.Skip != clip.Skip) return false;

        return at.OrderIndex == was.At.OrderIndex
            ? at.Line == was.At.Line + 1 && block.Line - clip.Lead == was.Block.Line - was.Clip.Lead
            : at.Line == 0 && was.At.Line == was.Block.End - 1 && clip.Lead == was.Clip.Lead + was.Block.Length;
    }

    /// <summary>How many lines a block goes on from a line, over the ends of patterns where the song does.</summary>
    private static int Left(Song song, TrackerPosition at, TrackBlock block, AudioClip clip, bool wholeSong)
    {
        int lines = block.End - at.Line;

        if (!wholeSong) return lines;

        for (int slot = at.OrderIndex; song.PatternAt(slot) is { } pattern && block.End == pattern.Lines; )
        {
            if (song.PatternAt(++slot)?.AudioAt(block.Track, 0) is not { Audio: { } more } after) break;
            if (!more.Continues(clip, block.Length)) break;

            lines += after.Length;
            (block, clip) = (after, more);
        }

        return lines;
    }
}
