using JingleBox2.Audio;
using JingleBox2.Tracker.Synth;
using JingleBox2.Tracker.Synth.Interfaces;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using JingleBox2.Tracker.Interfaces;
using JingleBox2.Audio.Interfaces;

namespace JingleBox2.Tracker;

/// <inheritdoc/>
/// <remarks>
/// A dictionary by path, with one lock over both it and the list of what failed, so the clock
/// thread and the drawing thread can ask at once. The decoding itself is done off the lock:
/// reading a file is the slow part and holding the lock across it would queue every other
/// track's first note behind whichever one asked first.
/// </remarks>
public sealed class SampleStore : ISampleStore
{
    /// <summary>Reading and writing WAV files. Holds nothing, so one serves the whole object.</summary>
    private readonly IWavFile _wav = new WavFile();

    /// <summary>What finds the attacks in a recording that is played as audio.</summary>
    private readonly IAttackFinder _attacks = new AttackFinder();

    /// <summary>Roughly fifty megabytes of stereo audio. Past this it is not an instrument.</summary>
    public const int MaxSeconds = 300;

    /// <summary>What has been decoded, by the path it was asked for under.</summary>
    private readonly Dictionary<string, SampleData> _samples = new(StringComparer.Ordinal);

    /// <summary>
    /// What could not be decoded, so the same missing file is not reopened on every note.
    /// </summary>
    private readonly HashSet<string> _failed = new(StringComparer.Ordinal);

    /// <summary>What an audio block has asked for already, so it is read once.</summary>
    private readonly HashSet<string> _fetched = new(StringComparer.Ordinal);

    /// <summary>The longest recording an audio block plays: half an hour, some three hundred megabytes in stereo.</summary>
    public const int MaxAudioSeconds = 1800;

    /// <summary>One lock over both, since a path moves between them.</summary>
    private readonly object _lock = new();

    /// <inheritdoc/>
    public IReadOnlyCollection<string> FailedPaths
    {
        get { lock (_lock) return _failed.ToArray(); }
    }

    /// <inheritdoc/>
    public void Preload(IEnumerable<TrackerInstrument> instruments, IEnumerable<string>? audio = null)
    {
        foreach (string path in Named(instruments)) Load(path);
        foreach (string path in audio ?? Array.Empty<string>()) LoadAudio(path);
    }

    /// <inheritdoc/>
    public SampleData? Ready(string filePath)
    {
        lock (_lock)
        {
            if (_samples.TryGetValue(filePath, out var held) && held.Attacks is not null) return held;
            if (!_fetched.Add(filePath)) return null;
        }

        System.Threading.Tasks.Task.Run(() => LoadAudio(filePath));

        return null;
    }

    /// <summary>
    /// Reads what an audio block plays, one an instrument was refused for its length included.
    /// </summary>
    private void LoadAudio(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;

        SampleData? data;

        lock (_lock)
        {
            _fetched.Add(filePath);
            if (_samples.TryGetValue(filePath, out data) && data.Attacks is not null) return;
        }

        data ??= Read(filePath, MaxAudioSeconds);
        if (data is not null) data.Attacks = _attacks.Find(data);

        lock (_lock)
        {
            if (data is null) _failed.Add(filePath);
            else _samples[filePath] = data;
        }
    }

    /// <summary>Every recording these instruments name, whichever machine each one is on.</summary>
    /// <param name="instruments">The instruments to ask.</param>
    private static IEnumerable<string> Named(IEnumerable<TrackerInstrument> instruments)
    {
        foreach (var instrument in instruments)
        {
            if (instrument.Kit != null)
            {
                foreach (string path in instrument.Kit.Files) yield return path;
                continue;
            }

            if (instrument.Zones != null)
            {
                foreach (string path in instrument.Zones.Files) yield return path;
                continue;
            }

            if (!instrument.IsSynth) yield return instrument.FilePath;
        }
    }

    /// <inheritdoc/>
    public void KeepOnly(IEnumerable<TrackerInstrument> instruments, IEnumerable<string>? audio = null)
    {
        var wanted = new HashSet<string>(
            Named(instruments).Concat(audio ?? Array.Empty<string>()).Where(path => !string.IsNullOrWhiteSpace(path)), StringComparer.Ordinal);

        lock (_lock)
        {
            foreach (string path in _samples.Keys.Where(path => !wanted.Contains(path)).ToList())
                _samples.Remove(path);

            _failed.Clear();
            _fetched.Clear();
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The lock is taken twice and not held across the read, so two threads asking for the same
    /// file at once both decode it and the second's copy replaces the first's. That costs one
    /// read and nothing else: the data is never written into, and a voice holds a position
    /// rather than the array.
    /// </remarks>
    public SampleData? Load(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return null;

        lock (_lock)
        {
            if (_samples.TryGetValue(filePath, out var cached)) return cached;
            if (_failed.Contains(filePath)) return null;
        }

        var data = Read(filePath);

        lock (_lock)
        {
            if (data == null)
            {
                _failed.Add(filePath);
                return null;
            }

            _samples[filePath] = data;
            return data;
        }
    }

    /// <inheritdoc/>
    public void Invalidate(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;

        lock (_lock)
        {
            _samples.Remove(filePath);
            _failed.Remove(filePath);
            _fetched.Remove(filePath);
        }
    }

    /// <inheritdoc/>
    public void Clear()
    {
        lock (_lock)
        {
            _samples.Clear();
            _failed.Clear();
            _fetched.Clear();
        }
    }

    /// <summary>
    /// Decodes one file, or answers null for every reason a file can be no good.
    /// </summary>
    /// <remarks>
    /// Not a WAV, half written, longer than <see cref="MaxSeconds"/>, or gone since the
    /// instrument was made: all the same answer, which the caller reports as an instrument that
    /// will not sound. The length is checked off the header before the audio is read, so a file
    /// too long to use is never held in memory even briefly.
    /// </remarks>
    private SampleData? Read(string filePath, int longest = MaxSeconds)
    {
        try
        {
            if (!File.Exists(filePath)) return null;

            var info = _wav.ReadInfo(filePath);
            if (info.SampleRate <= 0 || info.FrameCount <= 0) return null;
            if (info.FrameCount / (double)info.SampleRate > longest) return null;

            var (samples, read) = _wav.Read(filePath);
            return new SampleData(samples, read.Channels, read.SampleRate);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
