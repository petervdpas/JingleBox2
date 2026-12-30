using System;
using System.Collections.Generic;
using System.Linq;
using JingleBox2.Tracker;
using JingleBox2.Tracker.Interfaces;
using JingleBox2.Tracker.Records;
using JingleBox2.Tracker.Enums;
using JingleBox2.Tracker.Synth;
using Xunit;

namespace JingleBox2.Tests;

/// <summary>Audio blocks as they are heard, rendered sample by sample beside what the recording holds.</summary>
public class AudioTracksTests
{
    /// <summary>The rate of the mix and of the recording.</summary>
    private const int Rate = 8000;

    /// <summary>A line at 120 to the minute and four to the beat, in frames.</summary>
    private const int Line = Rate / 8;

    /// <summary>The recording: four seconds that climb, so any sample says where in it it is.</summary>
    private readonly SampleData _climb = new(Enumerable.Range(0, 4 * Rate).Select(at => (short)at).ToArray(), 1, Rate);

    /// <summary>What has been started.</summary>
    private readonly List<AudioVoice> _started = new();

    /// <summary>The shelf the blocks are read from.</summary>
    private readonly Shelf _shelf = new();

    /// <summary>What is being asked.</summary>
    private readonly IAudioTracks _tracks;

    /// <summary>A shelf with the climb on it.</summary>
    public AudioTracksTests()
    {
        _shelf.There["climb"] = _climb;
        _tracks = new AudioTracks(_shelf, _started.Add, (_, _, gain) => (gain, 0f), () => Rate);
    }

    /// <summary>Recordings held by name.</summary>
    private sealed class Shelf : ISampleStore
    {
        /// <summary>What is in memory.</summary>
        public Dictionary<string, SampleData> There { get; } = new();

        /// <inheritdoc/>
        public IReadOnlyCollection<string> FailedPaths => Array.Empty<string>();

        /// <inheritdoc/>
        public void Preload(IEnumerable<TrackerInstrument> instruments, IEnumerable<string>? audio = null) { }

        /// <inheritdoc/>
        public SampleData? Load(string filePath) => Ready(filePath);

        /// <inheritdoc/>
        public SampleData? Ready(string filePath) => There.GetValueOrDefault(filePath);

        /// <inheritdoc/>
        public void Invalidate(string filePath) { }

        /// <inheritdoc/>
        public void KeepOnly(IEnumerable<TrackerInstrument> instruments, IEnumerable<string>? audio = null) { }

        /// <inheritdoc/>
        public void Clear() { }
    }

    /// <summary>Two patterns of sixteen lines with one audio track, track 1.</summary>
    private static Song Made(SongBlock block, AudioClip clip)
    {
        var song = new Song { TrackCount = 1, Bpm = 120, LinesPerBeat = 4 };
        for (int slot = 0; slot < 2; slot++) song.InsertSlot(slot, song.AddPattern(16));
        song.Normalize();
        song.AddAudioTrack();
        new BlockEdit().Lay(song, block, clip);
        return song;
    }

    /// <summary>Plays lines of the song and gives the left side, one line's worth of frames for each.</summary>
    private float[] Play(Song song, IEnumerable<int> lines, Func<int, double>? secondsPerLine = null, bool wholeSong = true)
    {
        var heard = new List<float>();

        foreach (int line in lines)
        {
            double seconds = secondsPerLine?.Invoke(line) ?? 0.125;
            _tracks.Line(song, new TrackerPosition(line / 16, line % 16), seconds, wholeSong);

            int frames = (int)Math.Round(seconds * Rate);
            var buffer = new float[2 * frames];

            foreach (var voice in _started.Where(one => !one.IsFinished)) voice.Render(buffer, frames);
            heard.AddRange(Enumerable.Range(0, frames).Select(at => buffer[2 * at]));
        }

        return heard.ToArray();
    }

    /// <summary>The recording's own sample at a frame.</summary>
    private static float At(int frame) => frame / 32768f;

    /// <summary>A block plays its recording sample for sample, unbroken over the end of a pattern, and stops where it ends.</summary>
    [Fact]
    public void It_is_the_recording_untouched()
    {
        var heard = Play(Made(new SongBlock(1, 8, 16), new AudioClip("climb")), Enumerable.Range(0, 32));

        Assert.All(heard.Take(8 * Line), sample => Assert.Equal(0, sample));
        for (int at = 0; at < 16 * Line; at++) Assert.Equal(At(at), heard[8 * Line + at], 6);
        Assert.All(heard.Skip(24 * Line + 40), sample => Assert.Equal(0, sample));
        Assert.Single(_started);
    }

    /// <summary>Started in the middle it plays the middle, in the second of its patterns too.</summary>
    [Theory]
    [InlineData(12, 4)]
    [InlineData(20, 12)]
    public void Starting_halfway(int line, int into)
    {
        var heard = Play(Made(new SongBlock(1, 8, 16), new AudioClip("climb", 0.5)), new[] { line });

        Assert.Equal(0, heard[0]);
        Assert.Equal(At(Rate / 2 + into * Line + 500), heard[500], 6);
    }

    /// <summary>A tempo that moves while it plays leaves it playing: it has its own speed.</summary>
    [Fact]
    public void A_change_of_tempo_does_not_break_it()
    {
        var heard = Play(Made(new SongBlock(1, 0, 32), new AudioClip("climb")), Enumerable.Range(0, 20), line => line < 6 ? 0.125 : 0.1);

        Assert.Single(_started);
        for (int at = 0; at < heard.Length; at++) Assert.Equal(At(at), heard[at], 6);
    }

    /// <summary>A jump elsewhere in the same block plays from there.</summary>
    [Fact]
    public void Jumping_inside_a_block()
    {
        var heard = Play(Made(new SongBlock(1, 0, 32), new AudioClip("climb")), new[] { 0, 1, 10, 11 });

        Assert.Equal(2, _started.Count);
        Assert.Equal(At(10 * Line + 900), heard[2 * Line + 900], 5);
    }

    /// <summary>One pattern going round starts its block again each time.</summary>
    [Fact]
    public void A_pattern_that_goes_round_starts_again()
    {
        var lines = Enumerable.Range(0, 16).Concat(Enumerable.Range(0, 2));
        var heard = Play(Made(new SongBlock(1, 0, 32), new AudioClip("climb")), lines, wholeSong: false);

        Assert.Equal(2, _started.Count);
        Assert.Equal(At(Line + 100), heard[17 * Line + 100], 5);
    }

    /// <summary>A split made while it plays is not heard.</summary>
    [Fact]
    public void A_split_is_not_heard()
    {
        var song = Made(new SongBlock(1, 0, 16), new AudioClip("climb"));
        new BlockEdit().Split(song, new SongBlock(1, 0, 16), 5);

        var heard = Play(song, Enumerable.Range(0, 16));

        Assert.Single(_started);
        for (int at = 0; at < heard.Length; at++) Assert.Equal(At(at), heard[at], 5);
    }

    /// <summary>A gap between blocks is silent, and a change of recording is a new sound.</summary>
    [Fact]
    public void One_block_after_another()
    {
        var song = Made(new SongBlock(1, 0, 4), new AudioClip("climb", 1));
        new BlockEdit().Lay(song, new SongBlock(1, 6, 4), new AudioClip("climb"));

        var heard = Play(song, Enumerable.Range(0, 12));

        Assert.Equal(2, _started.Count);
        Assert.All(heard.Skip(4 * Line + 40).Take(2 * Line - 40), sample => Assert.Equal(0, sample));
        Assert.Equal(At(700), heard[6 * Line + 700], 6);
    }

    /// <summary>A recording that is read a moment late is heard from where it ought to be by then.</summary>
    [Fact]
    public void A_recording_that_comes_late()
    {
        var song = Made(new SongBlock(1, 0, 16), new AudioClip("climb"));
        _shelf.There.Clear();

        Assert.All(Play(song, new[] { 0, 1 }), sample => Assert.Equal(0, sample));

        _shelf.There["climb"] = _climb;
        Assert.Equal(At(2 * Line + 500), Play(song, new[] { 2 })[500], 6);
    }

    /// <summary>A block longer than its recording is silent after it and starts nothing over and over.</summary>
    [Fact]
    public void A_block_longer_than_its_recording()
    {
        var heard = Play(Made(new SongBlock(1, 0, 32), new AudioClip("climb", 3.5)), Enumerable.Range(0, 32));

        Assert.Single(_started);
        Assert.All(heard.Skip(Rate / 2 + 1), sample => Assert.Equal(0, sample));
    }

    /// <summary>An octave up is read twice as fast.</summary>
    [Fact]
    public void An_octave_up()
    {
        var heard = Play(Made(new SongBlock(1, 0, 8), new AudioClip("climb", Semitones: 12)), Enumerable.Range(0, 8));

        Assert.Equal(At(2 * 3000), heard[3000], 5);
    }

    /// <summary>It is made quieter by its gain, and both fades run to nothing at its ends, over the end of a pattern too.</summary>
    [Fact]
    public void Gain_and_fades()
    {
        _shelf.There["flat"] = new SampleData(Enumerable.Repeat((short)16384, 4 * Rate).ToArray(), 1, Rate);

        var heard = Play(Made(new SongBlock(1, 8, 16), new AudioClip("flat", Gain: 0.5, FadeIn: 0.5, FadeOut: 1)), Enumerable.Range(0, 32));
        int start = 8 * Line, end = 24 * Line;

        Assert.Equal(0, heard[start], 3);
        Assert.Equal(0.125f, heard[start + Rate / 4], 3);
        Assert.Equal(0.25f, heard[start + Rate * 3 / 4], 3);
        Assert.Equal(0.125f, heard[end - Rate / 2], 3);
        Assert.Equal(0, heard[end - 1], 3);
    }

    /// <summary>Every step between two samples is small, where it starts in the middle and where it is cut.</summary>
    [Fact]
    public void No_clicks()
    {
        _shelf.There["flat"] = new SampleData(Enumerable.Repeat((short)16384, 4 * Rate).ToArray(), 1, Rate);

        var heard = Play(Made(new SongBlock(1, 0, 8), new AudioClip("flat")), Enumerable.Range(4, 8));

        for (int at = 1; at < heard.Length; at++) Assert.InRange(Math.Abs(heard[at] - heard[at - 1]), 0, 0.03);
    }

    /// <summary>A full mix takes a note away before it takes a recording, which is always the oldest.</summary>
    [Fact]
    public void A_full_mix_keeps_the_recording()
    {
        var mixer = new TrackMixer(Rate);
        var voice = new AudioVoice(_climb, 1, 0, 1, 0, Rate);
        mixer.Start(voice);

        for (int count = 0; count < 100; count++) mixer.NoteOn(0, 0, new SynthPatch(), new Note(30 + count % 60), 1f, 0f, ending: VoiceEnding.Sustain);

        Assert.False(voice.IsFinished);
    }

    /// <summary>Through the real player: heard with no instrument in the song at all, and silent under a mute.</summary>
    [Fact]
    public void Through_the_player()
    {
        string folder = System.IO.Directory.CreateTempSubdirectory("audio-play").FullName;

        try
        {
            string take = System.IO.Path.Combine(folder, "flat.wav");
            new JingleBox2.Audio.WavFile().Write(take, Enumerable.Repeat((short)16384, 44100).ToArray(), 44100, 1);

            var song = Made(new SongBlock(1, 0, 16), new AudioClip(take));
            var bench = new MixerBench();
            using var player = new TrackerPlayer(new QuietAudio(), output: bench);

            player.Play(song, TrackerPosition.Start);
            Assert.True(System.Threading.SpinWait.SpinUntil(() => bench.Mixer.VoiceCount == 1, 3000));

            Assert.InRange(Peak(bench), 0.4f, 0.6f);

            song.Mix[1].Mute = true;
            player.ApplyMix();
            Peak(bench);

            Assert.Equal(0, Peak(bench));

            player.Stop();
        }
        finally
        {
            System.IO.Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>The loudest sample of the next block out of the mix.</summary>
    private static float Peak(MixerBench bench)
    {
        var buffer = new float[1024];
        bench.Mixer.Render(buffer, 512);
        return buffer.Max(Math.Abs);
    }

    /// <summary>
    /// Fitted, a line of the recording goes in every line of the song: played from any line at any
    /// tempo it is at the same place, and a change of tempo does not start it again.
    /// </summary>
    [Fact]
    public void Fitted_to_the_tempo()
    {
        var song = Made(new SongBlock(1, 0, 32), new AudioClip("climb", Line: 0.1));
        var heard = Play(song, Enumerable.Range(0, 32), line => line < 10 ? 0.125 : line < 20 ? 0.08 : 0.1);

        Assert.Single(_started);

        int at = 0;

        for (int line = 0; line < 32; line++)
        {
            Assert.InRange(Math.Abs(heard[at + 50] - At((int)(line * 0.1 * Rate) + 50)) * 32768 / Rate, 0, 0.03);
            at += (int)Math.Round((line < 10 ? 0.125 : line < 20 ? 0.08 : 0.1) * Rate);
        }
    }

    /// <summary>Fitted at the tempo it was recorded at, it is the recording untouched.</summary>
    [Fact]
    public void Fitted_at_its_own_tempo()
    {
        var heard = Play(Made(new SongBlock(1, 8, 16), new AudioClip("climb", Line: 0.125)), Enumerable.Range(0, 24));

        for (int at = 0; at < 16 * Line; at++) Assert.Equal(At(at), heard[8 * Line + at], 5);
    }

    /// <summary>One that is somewhere else than the song by more than a moment is put right.</summary>
    [Fact]
    public void One_that_has_drifted()
    {
        var voice = new AudioVoice(_climb, 1, 0, 1, 0, Rate, fits: true);
        var buffer = new float[2 * Rate];

        voice.Shape(10, 0, 0, 2, 1);
        voice.Render(buffer, Rate / 2);

        Assert.InRange(buffer[2 * (Rate / 4)] * 32768 / Rate, 2.2, 2.3);
    }
}
