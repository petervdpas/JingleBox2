using System;
using System.IO;
using JingleBox2.Audio;
using JingleBox2.Tracker;
using JingleBox2.Tracker.Enums;
using Xunit;

namespace JingleBox2.Tests;

/// <summary>
/// Which decoded recordings stay in memory when another song is opened.
/// </summary>
/// <remarks>
/// Asked by whether the same object comes back, since a recording that was let go of and read
/// again is a different one holding the same audio.
/// </remarks>
public class SampleStoreTests : IDisposable
{
    /// <summary>A folder of its own, since every one of these reads a file.</summary>
    private readonly string _home = Directory.CreateTempSubdirectory("jb-samples-").FullName;

    /// <summary>What is being asked.</summary>
    private readonly SampleStore _store = new();

    /// <inheritdoc/>
    public void Dispose()
    {
        try { Directory.Delete(_home, recursive: true); } catch (Exception) { }
        GC.SuppressFinalize(this);
    }

    /// <summary>A short recording on disc, and where it is.</summary>
    /// <param name="name">What the file is called.</param>
    private string Take(string name)
    {
        string path = Path.Combine(_home, name);

        new WavFile().Write(path, new short[] { 1, 2, 3, 4 }, 44100, 1);

        return path;
    }

    /// <summary>An instrument that plays one recording.</summary>
    /// <param name="path">The recording.</param>
    private static TrackerInstrument Playing(string path) =>
        new() { Kind = TrackerInstrumentKind.Sample, FilePath = path };

    /// <summary>What the next song plays stays, and what only the last one played goes.</summary>
    [Fact]
    public void Only_what_is_still_played_is_kept()
    {
        string shared = Take("shared.wav"), old = Take("old.wav");

        var kept = _store.Load(shared);
        var gone = _store.Load(old);

        _store.KeepOnly(new[] { Playing(shared) });

        Assert.Same(kept, _store.Load(shared));
        Assert.NotSame(gone, _store.Load(old));
    }

    /// <summary>A kit names its recordings through its pads, and they count.</summary>
    [Fact]
    public void What_a_kits_pads_play_is_kept()
    {
        string kick = Take("kick.wav");
        var kept = _store.Load(kick);

        var kit = new DrumKit();
        kit.Lay(new[] { (kick, "Kick") });

        _store.KeepOnly(new[] { new TrackerInstrument { Kit = kit } });

        Assert.Same(kept, _store.Load(kick));
    }

    /// <summary>A song that plays nothing, or an instrument with no recording yet, is no trouble.</summary>
    [Fact]
    public void Nothing_to_keep_keeps_nothing()
    {
        string old = Take("old.wav");
        var gone = _store.Load(old);

        _store.KeepOnly(new[] { Playing("") });

        Assert.NotSame(gone, _store.Load(old));
    }

    /// <summary>A recording that was missing is looked for again under the next song.</summary>
    [Fact]
    public void A_recording_put_back_is_found()
    {
        string late = Path.Combine(_home, "late.wav");

        Assert.Null(_store.Load(late));

        Take("late.wav");
        _store.KeepOnly(Array.Empty<TrackerInstrument>());

        Assert.NotNull(_store.Load(late));
    }
}
