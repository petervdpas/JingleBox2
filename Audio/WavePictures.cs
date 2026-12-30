using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using JingleBox2.Audio.Interfaces;
using JingleBox2.Audio.Records;
using JingleBox2.Diagnostics;
using JingleBox2.Diagnostics.Enums;

namespace JingleBox2.Audio;

/// <inheritdoc/>
/// <param name="waveforms">What reads the peaks, or nothing for the ordinary way.</param>
public sealed class WavePictures(IWaveformService? waveforms = null) : IWavePictures
{
    /// <summary>What reads the peaks.</summary>
    private readonly IWaveformService _waveforms = waveforms ?? new WaveformService();

    /// <summary>What has been read, with nothing for one that cannot be and one that is on its way.</summary>
    private readonly ConcurrentDictionary<string, WavePicture?> _read = new(StringComparer.Ordinal);

    /// <inheritdoc/>
    public event Action? Ready;

    /// <inheritdoc/>
    public WavePicture? Of(string filePath)
    {
        if (_read.TryGetValue(filePath, out var there)) return there;
        if (_read.TryAdd(filePath, null)) Task.Run(() => Read(filePath));

        return null;
    }

    /// <inheritdoc/>
    public void Forget(string filePath) => _read.TryRemove(filePath, out _);

    /// <summary>Reads one and says it is there. One that cannot be read is said to the log and has no picture.</summary>
    private void Read(string path)
    {
        try
        {
            var read = _waveforms.AnalyzeFile(path);

            _read[path] = new WavePicture(read.PeakData, read.TotalSamples / (double)Math.Max(1, read.SampleRate));
        }
        catch (Exception ex)
        {
            Log.Write(LogArea.Audio, () => "no picture of '" + path + "': " + ex.Message);

            return;
        }

        Ready?.Invoke();
    }
}
