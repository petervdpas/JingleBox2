using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JingleBox2.Diagnostics;
using JingleBox2.Audio.Plugins;
using JingleBox2.Audio.Plugins.Bridge;
using JingleBox2.Diagnostics.Enums;
using JingleBox2.Midi;
using JingleBox2.Midi.Interfaces;
using JingleBox2.Tracker.Enums;
using JingleBox2.Audio.Interfaces;
using JingleBox2.Audio.Plugins.Interfaces;
using JingleBox2.Tracker.Interfaces;
using JingleBox2.Tracker.Records;
using JingleBox2.SoundDevices.SoundMachines.Interfaces;
using JingleBox2.Rack.SoundDevices.Timing;

namespace JingleBox2.Tracker;

/// <inheritdoc/>
/// <remarks>
/// Three locks, and they are separate because they guard three unrelated things: the song and
/// its sequencer, the plugins loaded on the tracks, and the store of decoded recordings. The
/// plugin one is never held across a load, since starting a plugin is another process coming up
/// and a patch of a quarter of a megabyte going into it, and holding the lock across that put
/// the cost on whichever thread asked first, which is the clock.
///
/// A generation number is bumped whenever playback is torn down. A clock thread on its way out
/// can still be mid-callback, and its events must not overwrite the state of a newer run; the
/// plugins have a generation of their own for the same reason, since a plugin started for the
/// last song can still be coming up when the next one opens.
/// </remarks>
public sealed class TrackerPlayer : ITrackerPlayer
{
    /// <summary>The one place that knows both plugin standards. Holds nothing, so one is enough.</summary>
    private readonly IPluginHost _plugins = new PluginHost();

    /// <summary>A chain of effects, written down and read back. Holds nothing, so one is enough.</summary>
    private readonly IPluginChainState _chains;

    /// <summary>What the mix adds up to, mute and solo included.</summary>
    /// <remarks>Shared rather than one apiece: it holds nothing of its own.</remarks>
    private static readonly IMixLevels Levels = new MixLevels();

    /// <summary>Below this the thread spins instead of sleeping, since sleep is not that precise.</summary>
    private const double SpinThresholdSeconds = 0.002;

    /// <summary>How long an audition holds before it releases, since no key is let go of.</summary>
    /// <remarks>
    /// For a press that has nothing to let go of it: the TEST cap, a pad or a zone tapped in an
    /// editor. A key that comes up asks for <see cref="HeldNoteSeconds"/> instead.
    /// </remarks>
    public const double PreviewHoldSeconds = 0.4;

    /// <summary>
    /// How long a note played on a key sounds if nothing ever lets go of it.
    /// </summary>
    /// <remarks>
    /// Long, because every keyboard in this application lets go: the hardware sends the other
    /// half of the press, the letter rows have a release of their own, and a drawn key is let go
    /// of when the pointer comes up. So this is a safety net for a release that never arrives
    /// rather than the length of the note, and it wants to be long enough that nobody ever hears
    /// it: a held key sounds for as long as it is held.
    ///
    /// Ten seconds rather than a minute, because the net is only ever reached when something
    /// went wrong, and a note left ringing for a minute after a lost release is worse than one
    /// cut short after ten. Nobody holds a key that long while writing a part.
    /// </remarks>
    public const double HeldNoteSeconds = 10;

    /// <summary>The pads' engine, shared rather than a second one opened for the tracker.</summary>
    private readonly IAudioEngine _audio;

    /// <summary>Every recording the instruments play, decoded once.</summary>
    private readonly ISampleStore _samples = new SampleStore();

    /// <summary>The one stream everything sounds through, and the mixer behind it.</summary>
    private readonly Audio.Interfaces.ITrackerOutput _synth;

    /// <inheritdoc/>
    public int SongStream => _synth.Handle;

    /// <inheritdoc/>
    public Audio.Plugins.Interfaces.IPlayedNotes? PluginNotes =>
        _synth.HasMixer ? _synth.Mixer.PluginNotes : null;

    /// <summary>Guards the song and its sequencer, which are replaced whole when a pass starts.</summary>
    private readonly object _lock = new();

    /// <summary>The clock thread, or null when nothing is running.</summary>
    private Thread? _clock;

    /// <summary>How the clock thread is asked to stop, and what it waits on between steps.</summary>
    private CancellationTokenSource? _cancel;

    /// <summary>
    /// Bumped every time playback is torn down. A clock thread that is on its way out can
    /// still be mid-callback, and its events must not overwrite the state of a newer run.
    /// </summary>
    private int _generation;

    /// <summary>What is being played, or null when nothing has been.</summary>
    private Song? _song;

    /// <summary>Its per-track memory, made fresh for each pass.</summary>
    private ITrackerSequencer? _sequencer;

    /// <summary>
    /// What the note itself asked for, per track, kept so the mixer can be re-applied to a voice
    /// that is already sounding: a fader move has to be heard now, not at the next note.
    /// </summary>
    /// <remarks>
    /// Made when a pass starts and empty before then, which is why <see cref="LevelFor"/> is
    /// deliberately not bounded by it: see the remarks there.
    /// </remarks>
    private float[] _noteGain = Array.Empty<float>();

    /// <summary>Where each column's last note asked to be placed, or null for wherever the strip puts it.</summary>
    private float?[] _notePan = Array.Empty<float?>();

    /// <summary>
    /// The note each column last sent to a plugin or a MIDI out, so a glide made of many small
    /// shifts sends a note only when the pitch it rounds to has really moved.
    /// </summary>
    private int[] _noteSent = Array.Empty<int>();

    /// <summary>
    /// What a track's plugin instrument was last asked for, before the strip had its say, kept so
    /// the mixer can be re-applied to a plugin that is already sounding.
    /// </summary>
    /// <remarks>
    /// **A plugin holds its own voices, so nothing here can turn one of them down.** What a
    /// plugin's track is heard at is one level applied to the bus it fills, and that level is
    /// written when a note is sent; without this, a mute or a solo pressed over a plugin that is
    /// already ringing reached nothing until the next note, which from a chair is a solo that
    /// does not work. Our own voices need no such memory, since each one is reachable by track
    /// and column.
    ///
    /// The widest a song can be rather than the width of the song that is open, so a note played
    /// before a pass has started has somewhere to be written down. Unity to begin with, which is
    /// what the mixer opens every track at.
    /// </remarks>
    private readonly float[] _pluginGain = Filled(Song.MaxTrackCount, 1f);

    /// <summary>Where that plugin was asked to sit, or null for wherever the strip puts it.</summary>
    private readonly float?[] _pluginPan = new float?[Song.MaxTrackCount];

    /// <summary>An array of one value repeated, for a memory that does not start at nought.</summary>
    /// <param name="length">How many.</param>
    /// <param name="value">What each one is.</param>
    private static float[] Filled(int length, float value)
    {
        var made = new float[length];
        Array.Fill(made, value);

        return made;
    }

    /// <summary>How many note columns the memory has room for on each track.</summary>
    /// <remarks>
    /// The widest a track can be rather than the widest it is, the same as the sequencer's
    /// memory and for the same reason: a column added while the transport runs must not mean an
    /// array rebuilt under the clock thread.
    /// </remarks>
    private const int Columns = Song.MaxNoteColumns;

    /// <summary>How many tracks the memory is made for, which is the song's count.</summary>
    private int Tracks => _noteGain.Length / Columns;

    /// <summary>Where one note column's memory sits in the two arrays above.</summary>
    private static int At(int track, int column) => track * Columns + column;

    /// <summary>
    /// Takes the engine the pads are already using, rather than opening a second one.
    /// </summary>
    /// <remarks>
    /// The watch is started here and runs for the life of the player. A second is often enough
    /// to see a plugin come up, go busy or fall over, and slow enough that it costs nothing
    /// worth measuring. Its own timer, never the audio thread and never the drawing thread:
    /// writing a line of the log is a file opened and closed, and neither of those threads can
    /// afford to wait on a disc.
    /// </remarks>
    /// <param name="audio">The engine everything is rendered through and mixed into.</param>
    /// <param name="machines">
    /// Which machines this installation has, so an instrument whose machine is missing can be
    /// refused rather than played on the engine underneath it. Left out, one that has nothing in
    /// it, which answers that every machine is missing: a player built without being told what is
    /// installed is a player that has not been wired up, and silence says so.
    /// </param>
    /// <param name="effects">
    /// What this installation has registered, for turning the id a chain wrote down back into an
    /// engine. Left out, only the effects whose ids the application still recognises come back.
    /// </param>
    /// <param name="output">
    /// Where the mix is made and sent. Left out, the real one, which is what every caller but a
    /// test wants: handed one, what the mixer was told can be read back without a sound card.
    /// </param>
    public TrackerPlayer(IAudioEngine audio, ISoundMachineProjects? machines = null,
                         SoundDevices.SoundEffects.Interfaces.ISoundEffectProjects? effects = null,
                         Audio.Interfaces.ITrackerOutput? output = null)
    {
        _audio = audio;
        _synth = output ?? new Audio.TrackerOutput();
        _machines = machines ?? new SoundDevices.SoundMachines.SoundMachineProjects();
        _chains = new Audio.Plugins.PluginChainState(
            new SoundDevices.SoundEffects.SoundEffectEngines(effects));
        _recordings = new AudioTracks(_samples, voice =>
            {
                _synth.EnsureStarted(_audio);
                _synth.Mixer.Start(voice);
            }, RecordingStands, () => _synth.Mixer.SampleRate);

        _watch = new System.Threading.Timer(_ => Muster(), null, WatchMilliseconds, WatchMilliseconds);

        /* The beat the plugins are told is counted in samples rendered, and a stall in the audio
           leaves it behind the lines this player is sending for good. This is what it is checked
           against. See SongClock.Follow. */
        SongClock.Follow(BeatAt);
    }

    /// <summary>
    /// Where this player's own clock says the song is at a stopwatch moment, in beats since playing
    /// began, or not a number when it is not playing.
    /// </summary>
    /// <remarks>
    /// Read on the audio thread, so it takes no lock and makes nothing: the line last played is
    /// one volatile read, and the beat is that line's plus however far into it the moment is. Held
    /// to the line it is in, since the clock thread that plays the next one can be a moment late
    /// and a beat worked out past the end of a line would be guessing at a line not yet played.
    /// </remarks>
    private double BeatAt(long timestamp)
    {
        var mark = _mark;

        if (mark is null || State != TrackerTransportState.Playing || mark.Length <= 0) return double.NaN;

        double into = Math.Clamp((timestamp - mark.Began) / (double)mark.Length, 0.0, 1.0);

        return mark.Beat + into * mark.BeatsPerLine;
    }

    /// <inheritdoc/>
    public IMidiClockDeck? ClockDeck { get; set; }

    /// <inheritdoc/>
    public ITrackMidiOut? MidiOut { get; set; }

    /// <summary>How a volume column becomes a velocity on the way out.</summary>
    private readonly Music.Interfaces.IMidiNoteInput _wire = new Music.MidiNoteInput();

    /// <summary>How a line and a tick are related, which is arithmetic and holds nothing.</summary>
    private readonly IMidiClockGrid _grid = new MidiClockGrid();

    /// <inheritdoc/>
    public IMidiClockFollow? ClockFollow { get; set; }

    /// <inheritdoc/>
    public Sync.Interfaces.IAbletonLink? AbletonLink { get; set; }

    /// <summary>Where a pass begins on a Link timeline, which is arithmetic and holds nothing.</summary>
    private readonly Sync.Interfaces.IAbletonLinkLines _linkLines = new Sync.AbletonLinkLines();

    /// <summary>The Link session, where the transport is running on one, or null.</summary>
    private Sync.Interfaces.IAbletonLink? OnLink => AbletonLink is { IsOn: true } link ? link : null;

    /// <summary>
    /// How far ahead of a Link timeline the clock thread starts a line, in microseconds: the
    /// output's own latency and the hand adjustment on top of it.
    /// </summary>
    private long LinkLead(Sync.Interfaces.IAbletonLink link) =>
        (_synth.LatencyMilliseconds + (long)link.OffsetMilliseconds) * 1000L;

    /// <summary>A moment on Link's clock, as a reading of this pass's stopwatch.</summary>
    /// <remarks>
    /// Converted at the moment of asking rather than once at the top of a pass, so the two clocks
    /// drifting apart over a long set never accumulates: each line is placed against Link's clock
    /// as it stands when that line is worked out.
    /// </remarks>
    private static double OnStopwatch(Stopwatch clock, Sync.Interfaces.IAbletonLink link, long micros) =>
        clock.Elapsed.TotalSeconds + (micros - link.Now) / 1_000_000.0;

    /// <summary>
    /// How many ticks have gone out since this pass began.
    /// </summary>
    /// <remarks>
    /// The clock thread's alone: reset where the stopwatch it is counted against is started, and
    /// touched nowhere else. A count rather than a moment, so a thread that overslept is told how
    /// many it owes rather than losing them.
    /// </remarks>
    private long _ticksSent;

    /// <summary>
    /// When the tick spacing last changed, in seconds into the pass, and how many ticks had gone out
    /// by then; the ticks since are counted from there.
    /// </summary>
    /// <remarks>
    /// Counting every tick from the start of the pass at whatever the tempo is now would rewrite
    /// the whole count the moment the tempo moves: faster would owe a burst of every tick the new
    /// tempo says should have gone out since the start, and slower would owe nothing until the
    /// clock caught up. A synth following it would rush or stall. Counted from the last tick of
    /// the old spacing, the ticks go on evenly at the new one. The clock thread's alone, like the
    /// count.
    /// </remarks>
    private double _tickAnchorAt;

    /// <summary>How many ticks had gone out at <see cref="_tickAnchorAt"/>.</summary>
    private long _tickAnchorCount;

    /// <summary>The tick spacing the anchor was taken at, nought before the first tick of a pass.</summary>
    private double _tickSpacing;

    /// <summary>Which machines this installation has, asked before anything is allowed to sound.</summary>
    private readonly ISoundMachineProjects _machines;

    /// <summary>How often the plugins are counted and their state written down.</summary>
    private const int WatchMilliseconds = 1000;

    /// <summary>The watch itself, kept so it can be put down with the player.</summary>
    private readonly System.Threading.Timer _watch;

    /// <summary>What was said about each track last time, so a line is written when it changes.</summary>
    private readonly Dictionary<int, string> _mustered = new();

    /// <inheritdoc/>
    public event EventHandler<TrackerPosition>? PositionChanged;

    /// <inheritdoc/>
    public event EventHandler<TrackerTransportState>? StateChanged;

    /// <inheritdoc/>
    public event EventHandler? Stopped;

    /// <inheritdoc/>
    public event EventHandler<(int Track, Note Note, double Seconds)>? NotePlayed;

    /// <inheritdoc/>
    public TrackerTransportState State { get; private set; } = TrackerTransportState.Stopped;

    /// <inheritdoc/>
    public bool IsPlaying => State == TrackerTransportState.Playing;

    /// <inheritdoc/>
    public bool IsPaused => State == TrackerTransportState.Paused;

    /// <inheritdoc/>
    public TrackerPosition Position { get; private set; } = TrackerPosition.Start;

    /// <summary>
    /// A line as the clock thread played it: where, when it began, and how long a line is, in
    /// stopwatch ticks; the beat it began on, counted from where playing began, with how many
    /// beats a line is; and the line played before it, which itself knows of none before.
    /// </summary>
    private sealed record LineMark(TrackerPosition Position, long Began, long Length, double Beat = 0,
                                   double BeatsPerLine = 0, LineMark? Last = null);

    /// <summary>The line last played, swapped whole on the clock thread and read from anywhere.</summary>
    private volatile LineMark? _mark;

    /// <inheritdoc/>
    /// <remarks>
    /// Left for the clock thread as one boxed position and taken there in place of the line it is
    /// about to play, at the moment it plays it, so the timing is untouched and nothing is torn
    /// down or loaded again.
    /// A second move before the first is taken replaces it, since only where the hand ended up
    /// matters.
    /// </remarks>
    public void JumpTo(TrackerPosition to)
    {
        if (State != TrackerTransportState.Playing) return;

        Volatile.Write(ref _jump, to);
    }

    /// <summary>
    /// How many times each slot's pattern and stretch have played in this run, which is what sends
    /// the clock back where a slot says it repeats. Asked only from the clock thread.
    /// </summary>
    private readonly ISlotPasses _passes = new SlotPasses();

    /// <summary>What plays the audio blocks.</summary>
    private readonly IAudioTracks _recordings;

    /// <summary>
    /// The pattern commands that work inside a line: which tick of it each event lands on, and
    /// what delay, cut, retrigger and arpeggio add between.
    /// </summary>
    private readonly Commands.Interfaces.ILineCommands _commands = new Commands.LineCommands();

    /// <summary>A line asked for by <see cref="JumpTo"/> that the clock has not taken yet, or nothing.</summary>
    private object? _jump;

    /// <summary>A position held inside the song: a slot of the order that exists, and a line its pattern has.</summary>
    private static TrackerPosition Held(Song song, TrackerPosition at)
    {
        int order = song.Order.Count > 0 ? Math.Clamp(at.OrderIndex, 0, song.Order.Count - 1) : 0;
        int lines = song.PatternAt(order)?.Lines ?? 1;

        return new TrackerPosition(order, Math.Clamp(at.Line, 0, Math.Max(0, lines - 1)));
    }

    /// <inheritdoc/>
    public TrackerPosition NearestLine(long timestamp)
    {
        var mark = _mark;

        if (mark is null || State != TrackerTransportState.Playing || mark.Length <= 0) return Position;
        if (timestamp - mark.Began < mark.Length / 2) return mark.Position;

        return Following(mark.Position) ?? mark.Position;
    }

    /// <summary>The line that comes after one in the song being played, or nothing at its end.</summary>
    private TrackerPosition? Following(TrackerPosition position)
    {
        Song? song;
        lock (_lock) song = _song;
        if (song is null) return null;

        return Mode == TrackerPlayMode.Pattern
            ? TrackerSequencer.AdvanceWithinPattern(song, position, Loop)
            : TrackerSequencer.Advance(song, position, Loop);
    }

    /// <inheritdoc/>
    public (TrackerPosition Position, int Delay) MomentAt(long timestamp)
    {
        var mark = _mark;

        if (mark is null || State != TrackerTransportState.Playing || mark.Length <= 0) return (Position, 0);

        if (timestamp < mark.Began)
        {
            if (mark.Last is not { Length: > 0 } last || timestamp < last.Began) return (mark.Position, 0);

            mark = last;
        }

        var position = mark.Position;
        long into = timestamp - mark.Began;

        if (into >= mark.Length && ReferenceEquals(mark, _mark) && Following(position) is { } next)
        {
            position = next;
            into -= mark.Length;
        }

        return (position, (int)Math.Clamp(into * TrackerCell.DelaySteps / mark.Length, 0, TrackerCell.MaxDelay));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Volatile, since the clock thread reads it on every line and the drawing thread writes it
    /// whenever the picker moves. See <c>docs/threads.md</c>.
    /// </remarks>
    public TrackerPlayMode Mode
    {
        get => (TrackerPlayMode)Volatile.Read(ref _mode);
        set => Volatile.Write(ref _mode, (int)value);
    }

    /// <summary>Backs <see cref="Mode"/> as an int, which is what can be read atomically.</summary>
    private int _mode = (int)TrackerPlayMode.Song;

    /// <inheritdoc/>
    /// <remarks>
    /// Volatile, and read on every line rather than taken at the start of a pass, so switching
    /// it while something is playing is answered at the end of that pattern. The clock thread
    /// reads it and the drawing thread writes it: see <c>docs/threads.md</c>.
    /// </remarks>
    public bool Loop
    {
        get => Volatile.Read(ref _loop);
        set => Volatile.Write(ref _loop, value);
    }

    /// <summary>Backs <see cref="Loop"/>. On, which is what the transport has always done.</summary>
    private bool _loop = true;

    /// <inheritdoc/>
    public System.Collections.Generic.IReadOnlyCollection<string> FailedInstruments => _samples.FailedPaths;

    /// <inheritdoc/>
    public AutomationPlayer? Automation { get; set; }

    /// <inheritdoc/>
    public Config.Interfaces.IFeatures? Features { get; set; }

    /// <inheritdoc/>
    /// <remarks>
    /// The automation is reset before the first line: the parameters have been moved by hand
    /// since the last pass, so what was written last time is no longer what they hold, and a
    /// lane comparing against it would decline to write the first line.
    ///
    /// The one stream is opened for any song that has an instrument at all, recordings included,
    /// since everything sounds through it now.
    /// </remarks>
    public void Play(Song song, TrackerPosition from, TrackerPlayMode mode = TrackerPlayMode.Song)
    {
        ArgumentNullException.ThrowIfNull(song);

        Teardown();
        _audio.EnsureInitialized();

        MidiOut?.Prepare(song.Mix);

        lock (_lock)
        {
            _song = song;
            _sequencer = new TrackerSequencer(song.TrackCount);
            _noteGain = new float[song.TrackCount * Columns];
            _notePan = new float?[song.TrackCount * Columns];
            _noteSent = new int[song.TrackCount * Columns];
            Mode = mode;
            Position = from;
        }

        Automation?.Reset();

        var recordings = song.AudioFiles();

        _samples.Preload(song.Instruments, recordings);

        if (song.Instruments.Count > 0 || recordings.Count > 0) _synth.EnsureStarted(_audio);

        ApplyMix();

        StartClock();
    }

    /// <inheritdoc/>
    public void Resume()
    {
        if (State != TrackerTransportState.Paused) return;

        Song? song;
        lock (_lock) song = _song;
        if (song == null) return;

        _audio.EnsureInitialized();
        StartClock();
    }

    /// <inheritdoc/>
    public void Pause()
    {
        if (State != TrackerTransportState.Playing) return;

        Teardown();
        SetState(TrackerTransportState.Paused);
        OnLink?.Play(false);
    }

    /// <inheritdoc/>
    public void Stop()
    {
        Teardown();

        bool wasRunning = State != TrackerTransportState.Stopped;
        Position = TrackerPosition.Start;

        SetState(TrackerTransportState.Stopped);
        if (wasRunning) OnLink?.Play(false);
        if (wasRunning) Stopped?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Takes a fresh generation and puts the clock thread on it.
    /// </summary>
    /// <remarks>
    /// Above normal priority, since steps land every few milliseconds and the clock should not
    /// queue behind drawing work. A background thread, so it cannot hold the application open.
    /// </remarks>
    private void StartClock()
    {
        /* Forgotten before the transport says it is playing, since the plugins' beat is checked
           against it from that moment: a mark left from the last run would put the new run's beat
           wherever the last one had got to. */
        _mark = null;
        _jump = null;
        _passes.Reset();
        _commands.Reset();
        _recordings.Forget();
        Volatile.Write(ref _tempo, double.NaN);

        _cancel = new CancellationTokenSource();
        var token = _cancel.Token;
        int generation = Interlocked.Increment(ref _generation);

        SetState(TrackerTransportState.Playing);

        Said(Position);
        OnLink?.Play(true);

        _clock = new Thread(() => RunClock(token, generation))
        {
            IsBackground = true,
            Name = "JingleBox2 tracker clock",
            Priority = ThreadPriority.AboveNormal
        };
        _clock.Start();
    }

    /// <summary>
    /// Tells whatever is following that the transport has begun, and where.
    /// </summary>
    /// <remarks>
    /// Said before the thread is made rather than from inside it, so a slave hears go at the
    /// moment the button was pressed rather than one thread start later. Where matters as much as
    /// that it has: from the top it is a plain start, and from anywhere else it is a position
    /// pointer and a continue, which is what stops the rest of the desk playing from its own bar
    /// one while this plays from line 32. Which of the two is the deck's to choose.
    ///
    /// **Nothing is said while this transport is following somebody else's clock**, and that is
    /// what keeps a machine in the middle of a chain honest. Following, the go that moved this
    /// transport was the master's, and it has already been passed on to the outputs at the moment
    /// it arrived; announcing it again here would put a second start on the wire, worked out from
    /// a line rather than carried, and the two would disagree about where to begin. **The pass
    /// through is the whole of what is sent while following**, which is why the ticks below are
    /// on the other branch of the wait as well.
    /// </remarks>
    /// <param name="at">Where the transport is beginning.</param>
    private void Said(TrackerPosition at)
    {
        var deck = ClockDeck;

        if (deck?.IsDriving != true) return;
        if (ClockFollow?.IsFollowing == true) return;

        Song? song;
        lock (_lock) song = _song;

        deck.Play(at.Line, song?.Timing.ClampedLinesPerBeat ?? TrackerTiming.DefaultLinesPerBeat);
    }

    /// <summary>And that it has stopped, if it was going.</summary>
    /// <remarks>
    /// Every way out of a pass goes through here or through <see cref="Teardown"/>, and saying it
    /// twice is one spare stop byte rather than a device left running: a slave told nothing goes
    /// on playing for ever, which is the worse of the two.
    ///
    /// **But not when nothing was playing.** Starting a pass tears the last one down first, so
    /// without this a plain press of play sent a stop and then a start, and a stop byte where
    /// nothing was running says something untrue to everything listening. The state has not
    /// moved yet when this is called, so it is still the old one and is the right thing to ask.
    ///
    /// **And not while following, for the same reason said the other way round.** There the stop
    /// that reaches the outputs is the master's own, passed on where it arrives; saying one here
    /// as well would send two, and the second lands after this transport has already stopped
    /// because of the first. See <see cref="Said"/>.
    /// </remarks>
    private void Hushed()
    {
        if (State == TrackerTransportState.Stopped) return;
        if (ClockFollow?.IsFollowing == true) return;

        ClockDeck?.Halt();
    }

    /// <summary>Stops the clock and silences the voices without deciding what state follows.</summary>
    /// <remarks>
    /// A plugin holds its own notes and nothing else will let go of them, so stopping the clock
    /// has to stop the sound too, or a chord hangs on until the application closes.
    /// </remarks>
    private void Teardown()
    {
        Hushed();

        Interlocked.Increment(ref _generation);

        var cancel = _cancel;
        var clock = _clock;

        _cancel = null;
        _clock = null;

        cancel?.Cancel();
        if (clock != null && clock != Thread.CurrentThread)
            clock.Join(TimeSpan.FromSeconds(1));

        if (_synth.HasMixer) _synth.Mixer.AllPluginNotesOff();

        MidiOut?.AllOff();

        /* And whatever the plugins had played and nobody had taken yet: those notes belong to a
           moment that has passed. */
        PluginNotes?.Forget();

        cancel?.Dispose();
        StopAllVoices();
    }

    /// <summary>Moves the transport, and says so only when it really moved.</summary>
    /// <remarks>
    /// The plugins are told at the same moment, since to them the transport is one fact and not
    /// an event they subscribed to. Starting sets the beat back to the top; stopping leaves it
    /// where it was, so a plugin asked while the transport sits still gives the answer it had a
    /// moment ago rather than nought.
    /// </remarks>
    private void SetState(TrackerTransportState state)
    {
        if (State == state) return;

        State = state;

        if (state == TrackerTransportState.Playing)
        {
            Song? song;
            lock (_lock) song = _song;

            SongClock.Started(song?.Timing.ClampedBpm ?? TrackerTiming.DefaultBpm);
        }
        else
        {
            SongClock.Stopped();
        }

        StateChanged?.Invoke(this, state);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The plugins are told this song's tempo at once. Without it they would keep whatever the
    /// last song was at, or the default if there has not been one, until somebody happened to
    /// type in the tempo box: a song opened at sixty would play its plugins at a hundred and
    /// twenty and nothing on the screen would say why.
    ///
    /// Recordings only the last song played are let go of here, and only where the song really is
    /// another one: see <see cref="ISampleStore.KeepOnly"/>.
    /// </remarks>
    public void Use(Song song)
    {
        if (song is null) return;

        bool another;

        lock (_lock)
        {
            another = !ReferenceEquals(_song, song);
            _song = song;
        }

        if (another) _samples.KeepOnly(song.Instruments, song.AudioFiles());

        SongClock.Tempo(song.Timing.ClampedBpm);
    }

    /// <summary>
    /// What a parameter named by a machine reaches, so the modulation wheel can turn it.
    /// </summary>
    /// <remarks>
    /// Handed in rather than reached for, and after construction, exactly as
    /// <see cref="Automation"/> is: the one class that can resolve a parameter is built over the
    /// tracker, which is built over this. Null means a wheel moves no machine parameter, which is
    /// what a player built in a test has and is the truthful answer for it.
    /// </remarks>
    public Midi.Interfaces.IControlTargets? Controls { get; set; }

    /// <inheritdoc/>
    /// <remarks>
    /// **Three things can be listening and each is reached differently**, which is the whole of
    /// why this is one method rather than three calls at whatever happened to have them all in
    /// hand. Our own voices are held off their pitch where they stand, by a number of semitones
    /// this works out from the instrument. A plugin is sent the wheel as it arrived, since the
    /// range is a setting on its own face. And a wheel is kept by the mixer, so a note struck
    /// while it is held arrives already leaning.
    ///
    /// A track with no instrument still bends its voices. Nothing is sounding on it, so the
    /// write costs a walk and reaches nothing, and refusing would mean the wheel was remembered
    /// on some tracks and not others.
    /// </remarks>
    public void BendTrack(int track, double lean)
    {
        var instrument = On(track);

        if (_synth.HasMixer)
            _synth.Mixer.SetBend(track, (float)(lean * Bending(instrument)));

        if (instrument?.IsPlugin == true) PlayerOn(track)?.Bend(lean);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The two destinations are the two kinds of instrument and nothing is shared between them.
    /// A plugin is sent the wheel and decides for itself; one of ours turns whichever parameter
    /// its machine declares, through the panel's own values so the picture moves with the sound.
    ///
    /// Nothing at all for a machine that declares none, which is every machine that has not said
    /// so, and no voice is touched either way: modulation is not a pitch and there is nothing
    /// general it could mean to a voice.
    /// </remarks>
    public void ModulateTrack(int track, double amount)
    {
        var instrument = On(track);

        if (instrument?.IsPlugin == true)
        {
            PlayerOn(track)?.Modulate(amount);
            return;
        }

        Controls?.Wheel(track)?.Wheeled(amount);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The loose bus rather than a track, since the rack's keyboard plays an instrument that may
    /// be in no song at all. Otherwise the same as <see cref="BendTrack"/>, the instrument being
    /// handed in rather than looked up because only the rack knows which one is under its hand.
    /// </remarks>
    public void BendPreview(TrackerInstrument? instrument, double lean)
    {
        if (_synth.HasMixer)
            _synth.Mixer.SetBend(Synth.SynthVoice.NoTrack, (float)(lean * Bending(instrument)));

        if (instrument?.IsPlugin == true) PreviewPlayerFor(instrument)?.Bend(lean);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// **The machine the instrument in hand is on**, found by the instrument rather than by where
    /// a cursor is, which is the one difference from <see cref="ModulateTrack"/>: this is a hand
    /// on a panel and that panel is about one instrument. See
    /// <see cref="Midi.Interfaces.IControlTargets.WheelFor"/>.
    /// </remarks>
    public void ModulatePreview(TrackerInstrument? instrument, double amount)
    {
        if (instrument?.IsPlugin == true)
        {
            PreviewPlayerFor(instrument)?.Modulate(amount);
            return;
        }

        Controls?.WheelFor(instrument)?.Wheeled(amount);
    }

    /// <summary>How far this instrument's pitch wheel bends, in semitones either way.</summary>
    /// <remarks>
    /// The instrument's own, and MIDI's two for one that has gone away underneath: a wheel that
    /// stopped bending because a track was pointed somewhere else mid-phrase would read as the
    /// wheel having broken.
    /// </remarks>
    private static double Bending(TrackerInstrument? instrument) =>
        instrument?.BendSemitones ?? TrackerInstrument.DefaultBendSemitones;

    /// <summary>What the open song has on that track, or nothing.</summary>
    private TrackerInstrument? On(int track)
    {
        Song? song;
        lock (_lock) song = _song;

        return song?.InstrumentAt(song.GetTrackInstrument(track));
    }

    /// <inheritdoc/>
    public void CutPreview(TrackerInstrument? instrument)
    {
        if (instrument == null) return;

        _synth.Mixer.CutAuditions(instrument.Id);
    }

    /// <inheritdoc/>
    public void LetPreview(TrackerInstrument? instrument, Note note)
    {
        if (instrument == null || !note.IsPlayable) return;

        if (instrument.IsPlugin)
        {
            int playing = TrackPlaying(instrument.Id);

            if (playing >= 0) _synth.Mixer.LetPluginNote(playing, note.Semitone);
            else _synth.Mixer.LetPreviewNote(note.Semitone);

            return;
        }

        _synth.Mixer.LetAudition(instrument.Id, note.Semitone);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// A plugin is auditioned through the copy already on a track wherever there is one. That is
    /// the copy whose window is open and whose knobs have just been turned; a second copy would
    /// play the sound the song was last saved with and leave you wondering what you changed.
    /// Where the track named has no plugin loaded yet, it is loaded there rather than beside it:
    /// the caller worked this instrument out from that very track, and there is no song to check
    /// against anyway while the transport is stopped.
    ///
    /// An instrument whose machine is not registered here makes no sound at all, and answers
    /// with no length, so nothing lights and nothing waits for it to finish. It is on that
    /// machine, and without it there is nothing here to play.
    ///
    /// A plugin's notes pile up here as every other machine's audition already did, since a
    /// hand plays chords. <see cref="TrackerInstrument.OneVoice"/> is what asks for the other
    /// behaviour, and it is asked here rather than in the mixer because it is a fact about the
    /// instrument and the mixer is handed a track.
    /// </remarks>
    public double Preview(TrackerInstrument instrument, Note note, float gain = 1f, int track = -1,
                          double holdSeconds = PreviewHoldSeconds)
    {
        if (!note.IsPlayable) return 0;

        if (!_machines.Has(instrument.Kind)) return 0;

        _audio.EnsureInitialized();
        _synth.EnsureStarted(_audio);

        Song? song;
        lock (_lock) song = _song;

        var (level, placed) = WithMix(song, track, gain * (float)instrument.Volume, null);
        float pan = placed ?? 0f;

        if (instrument.OneVoice) _synth.Mixer.CutAuditions(instrument.Id);

        if (instrument.IsPlugin)
        {
            int playing = TrackPlaying(instrument.Id);

            if (playing < 0 && track >= 0)
            {
                EnsurePlayerOn(track, instrument);
                playing = TrackPlaying(instrument.Id);
            }

            var ending = instrument.OneVoice ? VoiceEnding.Cut : VoiceEnding.Sustain;

            if (playing >= 0)
            {
                PluginStands(playing, gain * (float)instrument.Volume, null);

                _synth.Mixer.PreviewOnTrack(playing, note, level, holdSeconds, ending, pan);
                return holdSeconds;
            }

            var player = PreviewPlayerFor(instrument);
            if (player == null) return 0;

            _synth.Mixer.PreviewPlugin(note, level, holdSeconds, ending);
            return holdSeconds;
        }

        if (instrument.IsSampler)
        {
            var zone = instrument.Zones?.For(note);
            var zoneSample = zone == null ? null : _samples.Load(zone.FilePath);

            if (zone == null || zoneSample == null) return 0;

            return _synth.Mixer.Preview(
                zone, instrument.Sampler ?? new Synth.SamplerPatch(), zoneSample, note,
                (float)(level * zone.Volume), holdSeconds, instrument.Id, track, pan);
        }

        if (instrument.IsKit)
        {
            var pad = instrument.Kit?.For(note);
            var padSample = pad == null ? null : _samples.Load(pad.FilePath);

            if (pad == null || padSample == null) return 0;

            return _synth.Mixer.Preview(
                pad, instrument.Patch, padSample, note,
                (float)(level * pad.Volume), holdSeconds, instrument.Id, track, pan);
        }

        if (instrument.IsMonoSynth)
        {
            _synth.Mixer.Preview(instrument.MonoSynth ?? new Synth.MonoSynthPatch(),
                note, level, holdSeconds, instrument.Id, track, pan);
            return holdSeconds;
        }

        if (instrument.IsFm)
        {
            _synth.Mixer.Preview(instrument.Fm ?? new Synth.FmPatch(),
                note, level, holdSeconds, instrument.Id, track, pan);
            return holdSeconds;
        }

        if (instrument.IsSegments)
        {
            _synth.Mixer.Preview(instrument.Segments ?? new Synth.SegmentPatch(),
                note, level, holdSeconds, instrument.Id, track, pan);
            return holdSeconds;
        }

        if (instrument.IsSynth)
        {
            _synth.Mixer.Preview(instrument.Patch, note, level, holdSeconds, instrument.Id, track, pan);
            return holdSeconds;
        }

        var sample = _samples.Load(instrument.FilePath);
        if (sample == null) return 0;

        return _synth.Mixer.Preview(instrument, sample, note, level, holdSeconds, instrument.Id, track, pan);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Bounded by <see cref="Song.MaxTrackCount"/> and deliberately not by <c>_noteGain</c>,
    /// which is the volume column's memory and is only made when a pass starts. Asking that
    /// array how many tracks there are answered nought until somebody pressed play, so every
    /// track's meter read nought while the transport was stopped and a note played by hand moved
    /// the master's meter, which goes through the branch above this one, and no track's. It
    /// looked like the tracks were not isolated when what was really happening is that nobody
    /// was asking them.
    ///
    /// No mixer is made here. This is asked several times a second by the meters, and building
    /// one would fix the rate before the device is even open.
    /// </remarks>
    public (float Left, float Right) LevelFor(int track)
    {
        if (!_synth.HasMixer) return (0, 0);

        if (track == MasterStrip) return _synth.Mixer.MasterLevel;

        if (track < 0 || track >= Song.MaxTrackCount) return (0, 0);

        var (left, right) = _synth.Mixer.LevelFor(track);

        return (Math.Max(left, 0f), Math.Max(right, 0f));
    }

    /// <summary>
    /// The largest block a plugin is asked to handle in one go. The audio callback's blocks
    /// are whatever the device asks for; anything longer than this is fed through in pieces.
    /// </summary>
    public const int MaxPluginFrames = 2048;

    /// <inheritdoc/>
    public int SampleRate => _synth.SampleRate;

    /// <inheritdoc/>
    public void UseSampleRate(int rate) => _synth.UseSampleRate(rate);

    /// <inheritdoc/>
    public void UseRenderAhead(int milliseconds) => _synth.UseRenderAhead(milliseconds);

    /// <inheritdoc/>
    public void UseSizes(Audio.Records.AudioSizes sizes) => _synth.UseSizes(sizes);

    /// <inheritdoc/>
    public void RestartOutput() => _synth.Restart(_audio);

    /// <summary>
    /// The strip that is not a track: the whole mix, after all of them.
    /// </summary>
    /// <remarks>
    /// Minus one rather than a number past the last track, so it cannot be reached by counting
    /// and cannot collide with a song that grows another track. Everything that walks the strips
    /// walks the tracks and then this.
    /// </remarks>
    public const int MasterStrip = -1;

    /// <inheritdoc/>
    public PluginChain ChainFor(int track)
    {
        if (InsertOn(track) is PluginChain existing) return existing;

        EnsureEngine();

        var chain = new PluginChain();

        if (track < 0) _synth.Mixer.SetMasterInsert(chain);
        else _synth.Mixer.SetInsert(track, chain);

        return chain;
    }

    /// <summary>What is on a strip, whether that strip is a track or the master.</summary>
    private IAudioInsert? InsertOn(int track) =>
        track < 0
            ? (_synth.HasMixer ? _synth.Mixer.MasterInsert : null)
            : (_synth.HasMixer ? _synth.Mixer.InsertOn(track) : null);

    /// <summary>The settings of one strip, the master included.</summary>
    private static TrackMix? StripOf(Song song, int track) =>
        track < 0 ? song.Master : track < song.Mix.Count ? song.Mix[track] : null;

    /// <summary>Every strip a song has, its tracks and then the master.</summary>
    private static IEnumerable<int> StripsOf(Song song)
    {
        for (int track = 0; track < song.Mix.Count; track++) yield return track;

        yield return MasterStrip;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// A strip with nothing on it is written as null rather than as an empty list, so a song
    /// with no effects is not full of empty chains.
    /// </remarks>
    public void CaptureChains(Song song, bool patches = true)
    {
        if (song == null) return;

        foreach (int track in StripsOf(song))
        {
            if (StripOf(song, track) is not { } strip) continue;

            var chain = InsertOn(track) as PluginChain;
            var captured = _chains.Capture(chain, patches);

            strip.Plugins = captured.IsEmpty ? null : captured;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Nothing loaded and nothing wanted costs nothing, which matters most for the master:
    /// almost no song has an effect on it and none should pay for a chain.
    /// </remarks>
    public IReadOnlyList<string> RestoreChains(Song song)
    {
        var missing = new List<string>();
        if (song == null) return missing;

        foreach (int track in StripsOf(song))
        {
            if (StripOf(song, track) is not { } strip) continue;

            if (strip.Plugins is null or { IsEmpty: true } && InsertOn(track) is null) continue;

            var chain = ChainFor(track);
            missing.AddRange(_chains.Restore(
                chain, strip.Plugins, _synth.SampleRate, MaxPluginFrames));
        }

        return missing;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Compared as the two would be written down, so nothing can be forgotten: an ordering, a
    /// parameter, a plugin swapped for another of the same name. Without the patches, since
    /// nothing here is being saved and a chain is what its description says rather than what its
    /// plugins happen to be holding.
    ///
    /// Nothing loaded and nothing wanted is the ordinary case and costs nothing: no chain is
    /// made for a strip that has never had one.
    /// </remarks>
    public IReadOnlyList<int> MatchChains(Song song)
    {
        var changed = new List<int>();
        if (song == null) return changed;

        foreach (int track in StripsOf(song))
        {
            var wanted = StripOf(song, track)?.Plugins;

            var chain = InsertOn(track) as PluginChain;

            if (chain is null && (wanted is null || wanted.IsEmpty)) continue;

            var loaded = _chains.Capture(chain);

            if (Same(loaded, wanted)) continue;

            _chains.Restore(ChainFor(track), wanted, _synth.SampleRate, MaxPluginFrames);

            changed.Add(track);
        }

        return changed;
    }

    /// <summary>True when two chains describe the same devices with the same settings.</summary>
    /// <remarks>
    /// The plugins' own patches are left out of it. One side is read off what is loaded and the
    /// other comes out of a history step, and a plugin asked for its lump twice is under no
    /// obligation to answer the same bytes, so comparing them would report every chain as
    /// changed and rebuild all of them on every undo.
    ///
    /// Unreadable either way is a reason to rebuild, not a reason to stop.
    /// </remarks>
    private static bool Same(PluginChainConfig? left, PluginChainConfig? right)
    {
        bool nothingLeft = left is null || left.IsEmpty;
        bool nothingRight = right is null || right.IsEmpty;

        if (nothingLeft || nothingRight) return nothingLeft && nothingRight;

        try
        {
            return System.Text.Json.JsonSerializer.Serialize(left!.Described())
                   == System.Text.Json.JsonSerializer.Serialize(right!.Described());
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// The plugin playing each track, and which instrument it is. A track holds on to its
    /// plugin between notes because a plugin has a release to finish.
    /// </summary>
    private readonly Dictionary<int, (string Instrument, IPluginInstrument Plugin)> _players = new();

    /// <summary>Guards the players, the ones coming up, and the auditioned one. Never held across a load.</summary>
    private readonly object _playerLock = new();

    /// <summary>
    /// The plugins being started right now, by track and by which instrument they are.
    /// </summary>
    /// <remarks>
    /// Loading happens outside the lock, so two things can ask a track for its plugin while it
    /// is still coming up: the song opening and starting them all, and the first note arriving
    /// before that has finished. Without this they each start a copy, which for a plugin means
    /// a second process, a second set of wavetables, and one of them thrown away. Whoever asks
    /// second waits on the one already running instead.
    /// </remarks>
    private readonly Dictionary<int, (string Instrument, Task<IPluginInstrument?> Loading)> _loading = new();

    /// <summary>
    /// Which set of players is the current one. Bumped whenever they are all put down.
    /// </summary>
    /// <remarks>
    /// Opening a song puts the last song's plugins down, and a plugin started for the last
    /// song can still be coming up when that happens. Installed after the fact it would be an
    /// instrument nobody asked for, playing under the new song's notes on a track that means
    /// something else now. So a plugin that comes up into a different generation goes straight
    /// back down.
    /// </remarks>
    private int _playerGeneration;

    /// <inheritdoc/>
    /// <remarks>
    /// The table of players is rebuilt rather than edited in place: every key from the moved one
    /// onwards changes, so editing while walking it would trip over its own renumbering.
    /// </remarks>
    public void MoveTrack(int from, int to)
    {
        if (from == to) return;
        if (from < 0 || from >= Tracks || to < 0 || to >= Tracks) return;

        lock (_playerLock)
        {
            var moved = new Dictionary<int, (string Instrument, IPluginInstrument Plugin)>();

            foreach (var (track, loaded) in _players)
                moved[Song.WhereTrackWent(track, from, to)] = loaded;

            _players.Clear();
            foreach (var (track, loaded) in moved) _players[track] = loaded;
        }

        ShiftColumns(_noteGain, from, to);
        ShiftColumns(_notePan, from, to);

        _synth.Mixer.MoveTrack(from, to);

        Diagnostics.Log.Write(Diagnostics.Enums.LogArea.Tracker, () =>
            "track " + from + " moved to " + to + ", with its plugin, its effects and its levels");
    }

    /// <summary>One track's worth of per-track state, moved the way the song moves it.</summary>
    private static void Shift<T>(T[] values, int from, int to)
    {
        var moved = values[from];

        int step = from < to ? 1 : -1;
        for (int track = from; track != to; track += step) values[track] = values[track + step];

        values[to] = moved;
    }

    /// <summary>The same, for the memory that holds a block of note columns per track.</summary>
    /// <remarks>
    /// A track's columns travel with it, so the block moves whole. Written out rather than
    /// reusing the walk above, because that one moves single entries and a block move that
    /// pretended to be one would silently interleave two tracks' columns.
    /// </remarks>
    private static void ShiftColumns<T>(T[] values, int from, int to)
    {
        var moved = new T[Columns];
        Array.Copy(values, from * Columns, moved, 0, Columns);

        int step = from < to ? 1 : -1;
        for (int track = from; track != to; track += step)
            Array.Copy(values, (track + step) * Columns, values, track * Columns, Columns);

        Array.Copy(moved, 0, values, to * Columns, Columns);
    }

    /// <inheritdoc/>
    public void EnsureEngine()
    {
        _audio.EnsureInitialized();
        _synth.EnsureStarted(_audio);
    }

    /// <inheritdoc/>
    public IPluginInstrument? EnsurePlayerOn(int track, TrackerInstrument instrument)
    {
        EnsureEngine();

        return PlayerFor(track, instrument);
    }

    /// <summary>
    /// The plugin on a track, started if it is not already there.
    /// </summary>
    /// <remarks>
    /// Starting one is not quick. It is another process, a plugin binary of its own, and a
    /// patch of a quarter of a megabyte to swallow before it will make the right sound. Held
    /// under the lock, that cost fell on whichever thread asked first, which is the clock, and
    /// every other track's first note queued behind it. So the lock is taken twice around the
    /// slow part and not across it: once to see whether there is anything to do, and once to
    /// put down what came back.
    ///
    /// Which means two callers can arrive at the same track at once, and <see cref="_loading"/>
    /// is what stops that from starting the plugin twice. It is also what lets a song start
    /// all of its plugins side by side, in <see cref="PreloadPlugins"/>.
    ///
    /// Started on a thread of its own rather than a pool one. Starting a plugin is mostly
    /// waiting on another process, and a song's worth of them waiting at once on pool threads is
    /// a pool with nothing left to run the note that is waiting for one of them.
    ///
    /// The caller wanted a plugin and is entitled to wait for one. What it is not entitled to is
    /// holding the lock while it waits, which is the whole of the arrangement.
    /// </remarks>
    private IPluginInstrument? PlayerFor(int track, TrackerInstrument instrument)
    {
        if (track < 0 || instrument == null || !instrument.IsPlugin) return null;
        if (instrument.Plugin == null) return null;

        Task<IPluginInstrument?> loading;

        lock (_playerLock)
        {
            if (_players.TryGetValue(track, out var existing)
                && string.Equals(existing.Instrument, instrument.Id, StringComparison.Ordinal))
                return existing.Plugin;

            if (_loading.TryGetValue(track, out var running)
                && string.Equals(running.Instrument, instrument.Id, StringComparison.Ordinal))
            {
                loading = running.Loading;
            }
            else
            {
                int generation = _playerGeneration;

                loading = Task.Factory.StartNew(
                    () => Start(track, instrument, generation),
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default);

                _loading[track] = (instrument.Id, loading);
            }
        }

        return loading.GetAwaiter().GetResult();
    }

    /// <summary>
    /// Brings one plugin up and puts it on its track. Runs off the lock, and off whatever
    /// thread asked.
    /// </summary>
    /// <remarks>
    /// The patch goes in before the first note, or the first note is the wrong sound. A plugin
    /// that will not start is a silent track, not a silent application.
    ///
    /// Three things can be true by the time it is up, and all three are ordinary. The song it
    /// was being started for may not be the song any more, in which case it goes straight back
    /// down. Somebody may have put this very plugin on the track while it was coming up, and
    /// theirs is the one the mixer is already playing, so this one goes down instead. Or a
    /// different instrument may be on the track, and the old one comes off the mix before it is
    /// put down, or it plays into a bus that is about to be somebody else's.
    /// </remarks>
    private IPluginInstrument? Start(int track, TrackerInstrument instrument, int generation)
    {
        var description = instrument.Plugin;
        if (description == null) return null;

        IPluginInstrument? player = null;

        try
        {
            player = _plugins.LoadInstrument(description, _synth.SampleRate, MaxPluginFrames);
            if (player == null) return null;

            player.LoadState(instrument.PluginState);
        }
        catch (Exception)
        {
            try { player?.Dispose(); } catch (Exception) { }
            player = null;
        }

        lock (_playerLock)
        {
            if (_loading.TryGetValue(track, out var mine)
                && string.Equals(mine.Instrument, instrument.Id, StringComparison.Ordinal))
                _loading.Remove(track);

            if (player == null) return null;

            if (generation != _playerGeneration)
            {
                var late = player;
                Task.Run(() => { try { late.Dispose(); } catch (Exception) { } });
                return null;
            }

            if (_players.TryGetValue(track, out var existing))
            {
                if (string.Equals(existing.Instrument, instrument.Id, StringComparison.Ordinal))
                {
                    var spare = player;
                    Task.Run(() => { try { spare.Dispose(); } catch (Exception) { } });
                    return existing.Plugin;
                }

                _synth.Mixer.SetInstrument(track, null);
                existing.Plugin.Dispose();
                _players.Remove(track);
            }

            _players[track] = (instrument.Id, player);
            _synth.Mixer.SetInstrument(track, player);
        }

        InstrumentStarted?.Invoke(track);

        return player;
    }

    /// <inheritdoc/>
    public event Action<int>? InstrumentStarted;

    /// <inheritdoc/>
    /// <remarks>
    /// The engine is opened first, and only where there is something to start. A plugin is
    /// opened at a sample rate and keeps it, so the rate has to be the real one before any of
    /// them start; a song of recordings and synths does not turn the device on early for the
    /// sake of it.
    /// </remarks>
    public void PreloadPlugins(Song song)
    {
        if (song == null) return;

        var wanted = new List<(int Track, TrackerInstrument Instrument)>();

        for (int track = 0; track < song.TrackCount; track++)
        {
            var instrument = song.InstrumentAt(song.GetTrackInstrument(track));
            if (instrument == null || !instrument.IsPlugin || instrument.Plugin == null) continue;

            wanted.Add((track, instrument));
        }

        if (wanted.Count == 0) return;

        EnsureEngine();

        foreach (var (track, instrument) in wanted)
        {
            int which = track;
            var playing = instrument;

            Task.Factory.StartNew(
                () =>
                {
                    try { PlayerFor(which, playing); }
                    catch (Exception) { }
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
        }
    }

    /// <summary>The track already playing this instrument, or -1 when none is.</summary>
    private int TrackPlaying(string instrumentId)
    {
        if (string.IsNullOrEmpty(instrumentId)) return -1;

        lock (_playerLock)
        {
            foreach (var (track, loaded) in _players)
            {
                if (string.Equals(loaded.Instrument, instrumentId, StringComparison.Ordinal)) return track;
            }
        }

        return -1;
    }

    /// <inheritdoc/>
    public IPluginInstrument? PlayerOn(int track)
    {
        lock (_playerLock) return _players.TryGetValue(track, out var found) ? found.Plugin : null;
    }

    /// <summary>
    /// The plugin used for auditioning, which belongs to no track. One at a time: opening a
    /// second instrument in the editor puts the first one down.
    /// </summary>
    private (string Instrument, IPluginInstrument Plugin)? _auditioned;

    /// <inheritdoc/>
    public IPluginInstrument? PreviewPlayerFor(TrackerInstrument instrument)
    {
        if (instrument == null || !instrument.IsPlugin) return null;

        int onTrack = TrackPlaying(instrument.Id);

        if (onTrack >= 0)
        {
            var playing = PlayerOn(onTrack);
            if (playing != null) return playing;
        }

        lock (_playerLock)
        {
            if (_auditioned is { } current)
            {
                if (string.Equals(current.Instrument, instrument.Id, StringComparison.Ordinal)) return current.Plugin;

                _synth.Mixer.SetPreviewInstrument(null);
                current.Plugin.Dispose();
                _auditioned = null;
            }

            var description = instrument.Plugin;
            if (description == null) return null;

            var player = _plugins.LoadInstrument(description, _synth.SampleRate, MaxPluginFrames);
            if (player == null) return null;

            player.LoadState(instrument.PluginState);

            _auditioned = (instrument.Id, player);
            _synth.Mixer.SetPreviewInstrument(player);

            return player;
        }
    }

    /// <inheritdoc/>
    public void ClearPreviewPlayer()
    {
        IPluginInstrument? leaving;

        lock (_playerLock)
        {
            leaving = _auditioned?.Plugin;
            _auditioned = null;
        }

        if (leaving == null) return;

        _synth.Mixer.SetPreviewInstrument(null);
        leaving.Dispose();
    }

    /// <inheritdoc/>
    public void ClearPlayers()
    {
        (string Instrument, IPluginInstrument Plugin)[] leaving;

        lock (_playerLock)
        {
            leaving = _players.Values.ToArray();

            foreach (var track in _players.Keys) _synth.Mixer.SetInstrument(track, null);

            _players.Clear();
            _loading.Clear();
            _playerGeneration++;
        }

        foreach (var (_, plugin) in leaving) plugin.Dispose();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The chain is emptied by hand rather than by <c>Clear</c>, which drops the devices without
    /// putting them down: that would leave the processes running with nothing holding them,
    /// which is the leak this is supposed to be the opposite of.
    /// </remarks>
    public void LetGoOfPlugins(Song song)
    {
        if (song == null) return;

        CaptureChains(song);

        ClearPlayers();
        ClearPreviewPlayer();

        for (int track = 0; track < song.Mix.Count; track++)
        {
            if (_synth.Mixer.InsertOn(track) is not PluginChain chain) continue;

            var leaving = chain.Slots.ToArray();

            chain.Clear();

            foreach (var device in leaving)
            {
                try { (device.Insert as IDisposable)?.Dispose(); }
                catch (Exception) { }
            }
        }

        Log.Write(LogArea.Tracker, () => "let go of the plugins '" + song.Name + "' was holding");
    }

    /// <inheritdoc/>
    public void TakeUpPlugins(Song song)
    {
        if (song == null) return;

        RestoreChains(song);
        PreloadPlugins(song);
    }

    /// <inheritdoc/>
    public void ReloadInstrument(string filePath) => _samples.Invalidate(filePath);

    /// <inheritdoc/>
    public double SamplePosition(int track) => _synth.Mixer.SamplePosition(track);

    /// <inheritdoc/>
    public double OutputLevel => _synth.Level;

    /// <summary>
    /// The clock: one step a line, until it is stopped or the song runs out.
    /// </summary>
    /// <remarks>
    /// The automation is written before the notes, and that is the whole of the ordering
    /// question: a note landing on a line where the filter also moves should be played through
    /// the filter as the line leaves it, not as the line before it left it.
    ///
    /// The tempo is read per step rather than once. A tempo moved while playing has to be heard
    /// on the next line, not at the next take; the times are still absolute from the start, so
    /// the clock does not drift and a change simply lengthens or shortens the steps from there
    /// on. The song's tempo is written by the drawing thread while this one reads it, which is
    /// why every use goes through the clamped timing: even a value caught mid-write can only be
    /// a tempo, never a stall or a division by nought.
    ///
    /// On an Ableton Link session a line is due when its beat falls on the session's timeline,
    /// less the output's lead, and <c>linkBeat</c> is the beat of the line about to play there; it
    /// is not a number while the transport is on any other clock. Whose clock it is, is asked at
    /// every line, so choosing Link or leaving it is answered on the next line rather than the
    /// next pass.
    ///
    /// Running off the end is not the same as being stopped, and only the first is this
    /// thread's business to report. A newer run may already have started, in which case this
    /// thread has none.
    /// </remarks>
    /// <remarks>
    /// The mode is read on every line rather than taken once at the top, so switching between
    /// looping a pattern and playing the song is answered on the next line. Taken once, the
    /// picker changed nothing until the transport was stopped and started again, which reads as
    /// a song that will not move past its first pattern.
    /// </remarks>
    private void RunClock(CancellationToken token, int generation)
    {
        Song song;
        ITrackerSequencer sequencer;
        lock (_lock)
        {
            if (_song == null || _sequencer == null) return;
            song = _song;
            sequencer = _sequencer;
        }

        var clock = Stopwatch.StartNew();

        _ticksSent = 0;
        _tickAnchorAt = 0;
        _tickAnchorCount = 0;
        _tickSpacing = 0;

        var position = Position;
        double nextLine = 0;

        int lines = 0;

        double linkBeat = double.NaN;

        if (OnLink is { } session)
        {
            if (!StartOnLink(session, clock, token, song, out linkBeat)) return;
            if (generation != Volatile.Read(ref _generation)) return;
        }

        /* The beat each line begins on, counted from where playing began, the same count the
           plugins are told. Summed a line at a time rather than worked out from the number of
           lines, because the lines to a beat can change partway through a song. */
        double beat = 0;
        double beatsPerLine = 1.0;

        while (!token.IsCancellationRequested)
        {
            if (generation != Volatile.Read(ref _generation)) return;

            if (Interlocked.Exchange(ref _jump, null) is TrackerPosition jump) position = Held(song, jump);

            Automation?.Play(song, position);
            _recordings.Line(song, position, Playing(song).SecondsPerLine, Mode == TrackerPlayMode.Song);

            var ticks = _commands.Ticks(sequencer.EventsFor(song, position));
            double lineBegan = ClockFollow?.IsFollowing == true ? clock.Elapsed.TotalSeconds : nextLine;
            double secondsPerTick = Playing(song).SecondsPerLine / _commands.TicksPerLine;
            int played = ApplyTick(ticks, 0, 0, song);

            Position = position;
            beatsPerLine = 1.0 / Math.Max(1, Playing(song).ClampedLinesPerBeat);

            _mark = new LineMark(position, Stopwatch.GetTimestamp(),
                (long)(Playing(song).SecondsPerLine * Stopwatch.Frequency), beat, beatsPerLine,
                _mark is { } last ? last with { Last = null } : null);

            beat += beatsPerLine;
            PositionChanged?.Invoke(this, position);

            while (played < ticks.Count)
            {
                double tick = ticks[played].Moment;

                if (!WaitUntil(clock, lineBegan + tick * secondsPerTick, token, song)) return;
                if (generation != Volatile.Read(ref _generation)) return;

                played = ApplyTick(ticks, played, tick, song);
            }

            var next = _passes.After(song, position, Mode == TrackerPlayMode.Song)
                       ?? (Mode == TrackerPlayMode.Pattern
                           ? TrackerSequencer.AdvanceWithinPattern(song, position, Loop)
                           : TrackerSequencer.Advance(song, Finished(song, position), Loop));

            if (next == null) break;
            position = next.Value;

            nextLine += Playing(song).SecondsPerLine;
            lines++;

            if (ClockFollow?.IsFollowing == true)
            {
                if (!ClockFollow.WaitFor(_grid.TickOfLine(lines, song.Timing.ClampedLinesPerBeat),
                                         token))
                    return;
            }
            else
            {
                if (OnLink is { } link) nextLine = NextOnLink(link, clock, ref linkBeat, beatsPerLine);
                else linkBeat = double.NaN;

                if (!WaitUntil(clock, nextLine, token, song)) return;
            }
        }

        if (!token.IsCancellationRequested && generation == Volatile.Read(ref _generation))
        {
            OnLink?.Play(false);
            Hushed();
            MidiOut?.AllOff();

        /* And whatever the plugins had played and nobody had taken yet: those notes belong to a
           moment that has passed. */
        PluginNotes?.Forget();
            StopAllVoices();
            Position = TrackerPosition.Start;
            SetState(TrackerTransportState.Stopped);
            Stopped?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Waits for the moment a pass on a Link timeline begins, and starts the pass's stopwatch there.
    /// </summary>
    /// <remarks>
    /// The beat is the one the first line would sound on if it were played now, which is now plus
    /// however long the output takes, and <see cref="Sync.Interfaces.IAbletonLinkLines.StartBeat"/>
    /// moves it on to the next quantum where anybody else is in the session. The wait sends no
    /// MIDI clock: a tick before line nought would put whatever follows it ahead of the music by
    /// the length of the wait. The stopwatch starts again where the wait ends, so every tick and
    /// line after it is placed from the moment the music actually began, exactly as on the
    /// stopwatch's own path.
    /// </remarks>
    /// <param name="link">The session.</param>
    /// <param name="clock">The pass's stopwatch.</param>
    /// <param name="token">Cancelled when the transport stops.</param>
    /// <param name="song">The song, for the tempo the wait reads.</param>
    /// <param name="beat">The beat line nought falls on, or not a number where the session gave none.</param>
    /// <returns>False when the transport was stopped during the wait.</returns>
    private bool StartOnLink(Sync.Interfaces.IAbletonLink link, Stopwatch clock, CancellationToken token,
                             Song song, out double beat)
    {
        double quantum = _linkLines.Quantum(link.Quantum);
        long lead = LinkLead(link);

        beat = _linkLines.StartBeat(link.BeatAt(link.Now + lead, quantum), quantum, link.Peers);

        if (double.IsNaN(beat)) return true;

        double first = OnStopwatch(clock, link, link.TimeAt(beat, quantum) - lead);
        double startBeat = beat;

        Log.Write(LogArea.Tracker, () => "link: pass begins on beat " + startBeat.ToString("0.###")
                                         + " with " + link.Peers + " other peer(s), "
                                         + Math.Max(0, first - clock.Elapsed.TotalSeconds).ToString("0.000")
                                         + " s from now, running " + lead / 1000 + " ms ahead");

        if (!WaitUntil(clock, first, token, song, ticks: false)) return false;

        clock.Restart();

        return true;
    }

    /// <summary>
    /// Moves on to the next line's beat and says when, on the pass's stopwatch, that line is due.
    /// </summary>
    /// <remarks>
    /// A pass that was on another clock until now has no beat yet, and takes the beat of this
    /// moment so the next line plays at once rather than waiting for a bar: somebody who chose
    /// Link halfway through a song meant to carry on, not to stall.
    /// </remarks>
    /// <param name="link">The session.</param>
    /// <param name="clock">The pass's stopwatch.</param>
    /// <param name="beat">The beat of the line just played, moved on to the next one's.</param>
    /// <param name="beatsPerLine">How far apart two lines are, in beats.</param>
    private double NextOnLink(Sync.Interfaces.IAbletonLink link, Stopwatch clock, ref double beat, double beatsPerLine)
    {
        double quantum = _linkLines.Quantum(link.Quantum);
        long lead = LinkLead(link);

        beat = double.IsNaN(beat)
            ? link.BeatAt(link.Now + lead, quantum)
            : beat + beatsPerLine;

        return OnStopwatch(clock, link, link.TimeAt(beat, quantum) - lead);
    }

    /// <summary>
    /// Sleeps until the step is due, sending any clock ticks that fall on the way, then spins out
    /// the last couple of milliseconds.
    /// </summary>
    /// <remarks>
    /// Sleep is not precise enough to land a step on and spinning the whole wait would burn a
    /// core, so the wait is a sleep and then a spin. The wait handle is the cancellation token's,
    /// so a stop is answered at once rather than at the end of the sleep.
    ///
    /// **The ticks are sent from here rather than from a thread of their own**, and that is the
    /// whole design. A line is not a whole number of ticks at every setting, so a second thread
    /// deriving ticks from the same tempo would drift against this one, and two clocks that
    /// disagree is the fault a sync feature exists to prevent. What this does instead is wake at
    /// whichever comes first, the next line or the next tick, and place ticks on absolute time
    /// against the same stopwatch the lines are placed on. Measured at 0.07 ms late worst case on
    /// a 20.8 ms tick.
    ///
    /// **A tick is sent before the line work and never after it.** At a line boundary this thread
    /// also starts notes and pushes note-ons at plugins, which is unbounded work in somebody
    /// else's code; sending first means clock accuracy does not inherit it. That is why the ticks
    /// go out at the top of the loop, before the test that returns.
    ///
    /// **Driving nothing costs one comparison a line.** The deck answers whether it has any port
    /// at all, and everything below that is skipped, so a machine that has never opened the MIDI
    /// page pays nothing for this existing.
    ///
    /// The tempo is read per turn rather than taken once, because it can be moved while a pass
    /// runs and the point of being the clock is that everything else follows when it is.
    /// </remarks>
    /// <param name="clock">The stopwatch the whole pass is placed against.</param>
    /// <param name="targetSeconds">When the next line is due.</param>
    /// <param name="token">Cancelled when the transport stops.</param>
    /// <param name="song">The song being played, for its tempo.</param>
    /// <param name="ticks">False to send no clock while waiting, for the wait before a pass begins.</param>
    /// <returns>False when it was cancelled rather than reaching the time.</returns>
    private bool WaitUntil(Stopwatch clock, double targetSeconds, CancellationToken token, Song song, bool ticks = true)
    {
        var deck = ClockDeck;
        bool driving = ticks && deck?.IsDriving == true;

        while (true)
        {
            if (token.IsCancellationRequested) return false;

            double now = clock.Elapsed.TotalSeconds;
            double tickSeconds = driving ? _grid.TickSeconds(Playing(song).ClampedBpm) : 0;

            if (driving)
            {
                if (tickSeconds != _tickSpacing)
                {
                    if (_tickSpacing > 0)
                    {
                        _tickAnchorAt += (_ticksSent - _tickAnchorCount) * _tickSpacing;
                        _tickAnchorCount = _ticksSent;
                    }

                    _tickSpacing = tickSeconds;
                }

                long due = _tickAnchorCount + _grid.DueBy(now - _tickAnchorAt, tickSeconds);

                if (due > _ticksSent)
                {
                    deck!.Ticks((int)Math.Min(int.MaxValue, due - _ticksSent));

                    _ticksSent = due;
                }
            }

            double remaining = targetSeconds - now;

            if (remaining <= 0) return true;

            double wait = remaining;

            if (driving)
            {
                double untilTick = _tickAnchorAt + (_ticksSent + 1 - _tickAnchorCount) * tickSeconds - now;

                if (untilTick > 0 && untilTick < wait) wait = untilTick;
            }

            if (wait > SpinThresholdSeconds)
            {
                if (token.WaitHandle.WaitOne(TimeSpan.FromSeconds(wait - SpinThresholdSeconds)))
                    return false;
            }
            else
            {
                Thread.SpinWait(50);
            }
        }
    }

    /// <summary>
    /// The tempo a lane or a knob set while this pass plays, or not a number for the song's own.
    /// </summary>
    /// <remarks>
    /// Written from the clock thread by a lane and from the drawing thread by a knob, and read on
    /// the clock thread every line, so it is only ever read and written whole.
    /// </remarks>
    private double _tempo = double.NaN;

    /// <summary>How fast the song is playing: its own timing, at the tempo a lane set where one has.</summary>
    /// <remarks>
    /// On a Link session the tempo is the session's, whatever the song or a lane says, since the
    /// lines are placed on the session's timeline and a tempo worked out from anything else would
    /// put the ticks sent to the outputs and the length of a line at odds with where the lines
    /// really fall. A lane still moves it, by putting its tempo to the session: see
    /// <see cref="PlayAt"/>.
    /// </remarks>
    private TrackerTiming Playing(Song song)
    {
        if (OnLink is { } link) return new TrackerTiming(link.Tempo, song.LinesPerBeat);

        double tempo = Volatile.Read(ref _tempo);

        return double.IsNaN(tempo) ? song.Timing : new TrackerTiming(tempo, song.LinesPerBeat);
    }

    /// <inheritdoc/>
    public double PlayingBpm
    {
        get
        {
            if (OnLink is { } link && IsPlaying) return link.Tempo;

            double tempo = Volatile.Read(ref _tempo);

            if (!double.IsNaN(tempo) && IsPlaying) return tempo;

            Song? song;
            lock (_lock) song = _song;

            return song?.Timing.ClampedBpm ?? TrackerTiming.DefaultBpm;
        }
    }

    /// <inheritdoc/>
    public void PlayAt(double bpm)
    {
        if (!IsPlaying || double.IsNaN(bpm)) return;

        double held = Math.Clamp(bpm, TrackerTiming.MinBpm, TrackerTiming.MaxBpm);

        OnLink?.Propose(held);

        if (Interlocked.Exchange(ref _tempo, held) == held) return;

        SongClock.Tempo(held);
        TempoMoved?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc/>
    public event EventHandler? TempoMoved;

    /// <summary>
    /// The place to go on from once a line is played: the pattern's last line where the line was
    /// the last its slot plays, so a slot that stops short goes on to the next slot from there.
    /// </summary>
    private static TrackerPosition Finished(Song song, TrackerPosition played)
    {
        int lines = song.PatternAt(played.OrderIndex)?.Lines ?? 0;

        return lines > 0 && played.Line >= song.LastLineOf(played.OrderIndex)
            ? played with { Line = lines - 1 }
            : played;
    }

    /// <summary>
    /// Plays the events of one tick, starting at the one given, and says where the next tick's
    /// begin.
    /// </summary>
    /// <param name="ticks">The line's events in the order they happen.</param>
    /// <param name="from">The first event of this tick.</param>
    /// <param name="tick">The moment being played, in ticks from the start of the line.</param>
    /// <param name="song">The song being played.</param>
    /// <returns>The first event of a later tick, or the count where there is none.</returns>
    private int ApplyTick(System.Collections.Generic.IReadOnlyList<Commands.Records.TickEvent> ticks,
                          int from, double tick, Song song)
    {
        int at = from;

        while (at < ticks.Count && ticks[at].Moment <= tick)
        {
            Apply(ticks[at].Event, song);
            at++;
        }

        return at;
    }

    /// <summary>
    /// Plays one event. Anything for a track this pass does not have is dropped rather than
    /// reaching past the end of the per-track arrays.
    /// </summary>
    private void Apply(TrackerEvent e, Song song)
    {
        if (e.Track < 0 || e.Track >= Tracks || e.Column < 0 || e.Column >= Columns) return;
        if (song.IsAudio(e.Track)) return;

        switch (e.Kind)
        {
            case TrackerEventKind.Stop:
                _synth.Mixer.NoteOff(e.Track, e.Column);
                _synth.Mixer.PluginNoteOff(e.Track, e.Column);
                MidiOut?.NoteOff(e.Track, e.Column);

                NotePlayed?.Invoke(this, (e.Track, Note.Off, 0d));
                break;

            case TrackerEventKind.Trigger:
                Trigger(e, song);
                break;

            case TrackerEventKind.Adjust:
                Adjust(e, song);
                break;

            case TrackerEventKind.Cut:
                _synth.Mixer.Cut(e.Track, e.Column);
                _synth.Mixer.PluginNoteOff(e.Track, e.Column);
                MidiOut?.NoteOff(e.Track, e.Column);

                NotePlayed?.Invoke(this, (e.Track, Note.Off, 0d));
                break;

            case TrackerEventKind.Shift:
                Shift(e, song);
                break;
        }
    }

    /// <summary>
    /// Moves what a column is sounding off the note it was played at, which is how an arpeggio
    /// steps and a glide slides.
    /// </summary>
    /// <remarks>
    /// Our own voices are moved where they stand, by fractions of a semitone where a glide asks,
    /// so an envelope runs on under the move. A plugin and a MIDI out cannot be moved that way,
    /// since a pitch bend there would bend the whole channel and its range is the receiver's to
    /// say, so they are sent the shifted note rounded to the keyboard, and only when that note has
    /// changed: a glide is a run of semitones there rather than a slide. The column's note is
    /// always ended first, whatever the instrument says a new note does to the last, or the steps
    /// would pile up into a chord.
    /// </remarks>
    private void Shift(TrackerEvent e, Song song)
    {
        if (!e.Note.IsPlayable) return;

        var note = new Note(Math.Clamp(e.Note.Semitone + (int)MathF.Round(e.Shift), Note.MinSemitone, Note.MaxSemitone));
        float gain = _noteGain[At(e.Track, e.Column)];

        var instrument = song.InstrumentAt(e.Instrument) ?? song.InstrumentAt(song.GetTrackInstrument(e.Track));

        if (instrument?.IsPlugin != true) _synth.Mixer.SetShift(e.Track, e.Column, e.Shift);

        if (_noteSent[At(e.Track, e.Column)] == note.Semitone) return;

        _noteSent[At(e.Track, e.Column)] = note.Semitone;

        MidiOut?.NoteOn(song.Mix, e.Track, e.Column, note,
            _wire.VelocityFor((int)Math.Round(gain * TrackerCell.MaxVolume)));

        if (instrument?.IsPlugin != true || PlayerFor(e.Track, instrument) == null) return;

        var (mixed, placed) = WithMix(song, e.Track, gain, _notePan[At(e.Track, e.Column)]);

        _synth.Mixer.PluginNoteOn(e.Track, e.Column, note, mixed, placed ?? 0f, VoiceEnding.Cut);
    }

    /// <summary>
    /// Starts a note on a track, on whichever machine that track's instrument is.
    /// </summary>
    /// <remarks>
    /// Room is made on the track first, and what that means is the instrument's to say through
    /// <see cref="TrackerInstrument.NewNoteAction"/>: cut, which is what a tracker has always
    /// done, release, or nothing at all. A plugin holds its own notes, so the track's voices
    /// are let go rather than left ringing underneath it.
    ///
    /// The note is announced once, before the kinds part company: a note played on a plugin is
    /// as much a note this track played as one played on Ouroboros. With no length, since a note
    /// in a pattern lasts until whatever the track plays next and that has not happened yet.
    ///
    /// An instrument whose machine is not registered here is one of those failures. It is on
    /// that machine, and goes on naming it until the track is pointed at another instrument, so
    /// nothing sounds and the line says why.
    ///
    /// Every way of failing writes a line saying which, because from outside they are all the
    /// same thing: a track that did not sound.
    ///
    /// The note goes out of the track's MIDI out before any of that, so a track with no
    /// instrument, or one whose instrument cannot sound here, still plays whatever it sends to.
    /// </remarks>
    private void Trigger(TrackerEvent e, Song song)
    {
        MidiOut?.NoteOn(song.Mix, e.Track, e.Column, e.Note, _wire.VelocityFor(
            e.Gain is { } level ? (int)Math.Round(level * TrackerCell.MaxVolume) : TrackerCell.NoVolume));

        _noteSent[At(e.Track, e.Column)] = e.Note.Semitone;

        var instrument = song.InstrumentAt(e.Instrument);

        if (instrument == null)
        {
            Where(e.Track, e.Instrument, null, song, "there is no such instrument in the song");
            return;
        }

        if (!_machines.Has(instrument.Kind))
        {
            Where(e.Track, e.Instrument, instrument, song, "its machine is not installed here");
            return;
        }

        var (gain, pan) = LevelsFor(e, instrument);

        _noteGain[At(e.Track, e.Column)] = gain;
        _notePan[At(e.Track, e.Column)] = pan;

        var (mixed, placed) = WithMix(song, e.Track, gain, pan);

        NotePlayed?.Invoke(this, (e.Track, e.Note, 0d));

        if (instrument.IsPlugin)
        {
            PluginStands(e.Track, gain, pan);

            LetGo(instrument, e.Track, e.Column);

            if (PlayerFor(e.Track, instrument) != null)
            {
                Where(e.Track, e.Instrument, instrument, song, "sent to its plugin");
                _synth.Mixer.PluginNoteOn(e.Track, e.Column, e.Note, mixed, placed ?? 0f,
                    instrument.NewNoteAction);
            }
            else
            {
                Where(e.Track, e.Instrument, instrument, song, "its plugin would not load, so nothing was played");
            }

            return;
        }

        if (instrument.IsSampler)
        {
            var zone = instrument.Zones?.For(e.Note);

            if (zone == null)
            {
                Where(e.Track, e.Instrument, instrument, song, "no zone on its map answers to that note");
                LetGo(instrument, e.Track, e.Column);
                return;
            }

            var zoneSample = _samples.Load(zone.FilePath);

            if (zoneSample == null)
            {
                Where(e.Track, e.Instrument, instrument, song, "its zone's recording would not load");
                LetGo(instrument, e.Track, e.Column);
                return;
            }

            Where(e.Track, e.Instrument, instrument, song, "played on " + instrument.Machine.Name);

            _synth.Mixer.NoteOn(
                e.Track, e.Column, zone, instrument.Sampler ?? new Synth.SamplerPatch(), zoneSample,
                e.Note, (float)(mixed * zone.Volume), Placed(placed, zone.Pan),
                instrument.NewNoteAction, OffsetFor(e));

            return;
        }

        if (instrument.IsKit)
        {
            var pad = instrument.Kit?.For(e.Note);

            if (pad == null)
            {
                Where(e.Track, e.Instrument, instrument, song, "no pad on its kit answers to that note");
                return;
            }

            var padSample = _samples.Load(pad.FilePath);

            if (padSample == null)
            {
                Where(e.Track, e.Instrument, instrument, song, "its pad's recording would not load");
                return;
            }

            Where(e.Track, e.Instrument, instrument, song, "played on " + instrument.Machine.Name);

            _synth.Mixer.NoteOn(
                e.Track, e.Column, pad, instrument.Patch, padSample, e.Note,
                (float)(mixed * pad.Volume), Placed(placed, pad.Pan), OffsetFor(e));

            return;
        }

        if (instrument.IsMonoSynth)
        {
            Where(e.Track, e.Instrument, instrument, song, "played on " + instrument.Machine.Name);
            _synth.Mixer.NoteOn(e.Track, e.Column, instrument.MonoSynth ?? new Synth.MonoSynthPatch(),
                e.Note, mixed, placed ?? 0f, instrument.NewNoteAction);
            return;
        }

        if (instrument.IsFm)
        {
            Where(e.Track, e.Instrument, instrument, song, "played on " + instrument.Machine.Name);
            _synth.Mixer.NoteOn(e.Track, e.Column, instrument.Fm ?? new Synth.FmPatch(),
                e.Note, mixed, placed ?? 0f, instrument.NewNoteAction);
            return;
        }

        if (instrument.IsSegments)
        {
            Where(e.Track, e.Instrument, instrument, song, "played on " + instrument.Machine.Name);
            _synth.Mixer.NoteOn(e.Track, e.Column, instrument.Segments ?? new Synth.SegmentPatch(),
                e.Note, mixed, placed ?? 0f, instrument.NewNoteAction);
            return;
        }

        if (instrument.IsSynth)
        {
            Where(e.Track, e.Instrument, instrument, song, "played as a synth voice");
            _synth.Mixer.NoteOn(e.Track, e.Column, instrument.Patch, e.Note, mixed, placed ?? 0f,
                instrument.NewNoteAction);
            return;
        }

        var sample = _samples.Load(instrument.FilePath);
        if (sample == null)
        {
            Where(e.Track, e.Instrument, instrument, song, "its recording would not load, so nothing was played");
            LetGo(instrument, e.Track, e.Column);
            return;
        }

        Where(e.Track, e.Instrument, instrument, song, "played as a recording");
        _synth.Mixer.NoteOn(e.Track, e.Column, instrument, sample, e.Note, mixed, placed ?? 0f, OffsetFor(e));
    }

    /// <summary>
    /// Lets go of what a track was sounding where the note meant to follow it is not going to
    /// be added to that track's voices.
    /// </summary>
    /// <remarks>
    /// Two of those: a note going to the track's plugin instead, which holds its own, and a
    /// note that could not be played at all. Both used to end the track's voices outright, and
    /// still do, because a track sounding the tail of an instrument it is no longer pointed at
    /// is not something anybody asked for.
    ///
    /// Nothing is let go of under <see cref="VoiceEnding.Sustain"/>. That is the whole of what
    /// sustain asks for, and a note that could not be played is not a reason to end the ones
    /// that could.
    /// </remarks>
    private void LetGo(TrackerInstrument instrument, int track, int column)
    {
        if (instrument.NewNoteAction == VoiceEnding.Sustain) return;

        _synth.Mixer.NoteOff(track, column);
    }

    /// <summary>What the last note on each track was addressed to, so it is said once a second.</summary>
    private readonly int[] _lastAddressed = new int[Song.MaxTrackCount];

    /// <summary>And where that note actually went, in the words the line will use.</summary>
    private readonly string[] _lastWent = new string[Song.MaxTrackCount];

    /// <summary>How many notes each track has played since the last line was written.</summary>
    private readonly int[] _triggers = new int[Song.MaxTrackCount];

    /// <summary>
    /// When the last line was written. A note per line per track is a log nobody reads, so the
    /// whole picture is written once a second instead.
    /// </summary>
    private long _toldWhere;

    /// <summary>
    /// Where a track's notes are actually going, and what that track's own instrument is.
    /// </summary>
    /// <remarks>
    /// A cell names the instrument it wants, and a track separately has one bound to it. The
    /// two can drift apart: putting an instrument on a track takes it off whatever track it
    /// was on, and nothing rewrites the cells that were already typed. When they disagree the
    /// notes go to the instrument the cells name and the track's own instrument is never
    /// played, which sounds exactly like a plugin that has stopped working. So the line says
    /// both, and says so plainly when they are not the same.
    /// </remarks>
    private void Where(int track, int addressed, TrackerInstrument? instrument, Song song, string went)
    {
        if (!Diagnostics.Log.On(Diagnostics.Enums.LogArea.Tracker) || track < 0 || track >= _lastAddressed.Length) return;

        _lastAddressed[track] = addressed;
        _lastWent[track] = went;
        _triggers[track]++;

        long now = Environment.TickCount64;
        if (now - _toldWhere < 1000) return;

        _toldWhere = now;

        for (int line = 0; line < _lastAddressed.Length; line++)
        {
            if (_triggers[line] == 0) continue;

            int number = line;
            int wanted = _lastAddressed[line];
            string ending = _lastWent[line];
            int count = _triggers[line];

            _triggers[line] = 0;

            int bound = song.TrackInstruments.Count > number ? song.TrackInstruments[number] : -1;
            var boundTo = bound >= 0 ? song.InstrumentAt(bound) : null;
            var wantedTo = number == track ? instrument : song.InstrumentAt(wanted);

            Diagnostics.Log.Write(Diagnostics.Enums.LogArea.Tracker, () =>
                "track " + number + ": " + count + " notes in the last second, the last one asking for " +
                "instrument " + wanted.ToString("00") + " (" + (wantedTo?.Name ?? "none") + "), " + ending +
                "; this track's own instrument is " +
                (bound < 0 ? "none" : bound.ToString("00") + " (" + (boundTo?.Name ?? "none") + ")") +
                (bound >= 0 && bound != wanted
                    ? "  <-- THE CELLS AND THE TRACK DISAGREE, so " + (boundTo?.Name ?? "it") + " is never played"
                    : ""));
        }
    }

    /// <summary>
    /// Moves the level or the placement of what a track is already sounding, for a cell with a
    /// volume or effect column and no note in it.
    /// </summary>
    private void Adjust(TrackerEvent e, Song song)
    {
        var instrument = song.InstrumentAt(e.Instrument);
        var (gain, pan) = LevelsFor(e, instrument);

        _noteGain[At(e.Track, e.Column)] = gain;
        _notePan[At(e.Track, e.Column)] = pan;

        var (mixed, placed) = WithMix(song, e.Track, gain, pan);

        PluginStands(e.Track, gain, pan);

        _synth.Mixer.SetLevels(e.Track, e.Column, mixed, placed);
        _synth.Mixer.SetPluginLevels(e.Track, mixed, placed);
    }

    /// <summary>
    /// Where a pad sits, once the track's own placement has had its say.
    /// </summary>
    /// <remarks>
    /// A pad's pan is where it stands on the kit, and the track's is where the kit stands in
    /// the mix, so the two add rather than one replacing the other. Held inside the field, so
    /// a kit panned hard right cannot push a pad past the wall.
    /// </remarks>
    private static float Placed(float? track, double pad) =>
        (float)Math.Clamp((track ?? 0f) + pad, -1.0, 1.0);

    /// <summary>
    /// Puts an audio block's own gain through its track's strip, and writes it down where a note's
    /// is, which on an audio track nothing else uses, so a fader or a mute reaches it as it sounds.
    /// </summary>
    private (float Gain, float Pan) RecordingStands(Song song, int track, float gain)
    {
        _noteGain[At(track, 0)] = gain;
        _notePan[At(track, 0)] = null;

        var (mixed, placed) = WithMix(song, track, gain, null);

        return (mixed, placed ?? 0f);
    }

    /// <summary>
    /// Puts a note's own level through the track's strip. The cell's pan effect wins when it
    /// set one: an effect written into the pattern is a decision about that note.
    /// </summary>
    /// <remarks>
    /// A note belonging to no track, which is what a machine's own keyboard plays, goes through
    /// nobody's strip: the instrument it is sounding may not be in any song. So does a note
    /// played before the player has been told which song is open, which is a state nothing
    /// should be in and is answered rather than thrown at.
    ///
    /// Auditions go through this too, and did not until a chord made it obvious: the fader and
    /// the mute were applied to a pattern note and not to the same note played by hand, so a
    /// muted track still sounded under your hands and a fader anywhere but unity auditioned at
    /// a level the part would never play at. The whole point of auditioning is that it tells
    /// you what the part will sound like.
    /// </remarks>
    private static (float Gain, float? Pan) WithMix(Song? song, int track, float gain, float? pan)
    {
        if (song is null || track < 0) return (Math.Clamp(gain, 0f, MaxGain), pan);

        float mixed = Math.Clamp(gain * Levels.GainFor(song.Mix, track), 0f, MaxGain);

        return (mixed, pan ?? Levels.PanFor(song.Mix, track));
    }

    /// <summary>
    /// Writes down where a track's plugin instrument was asked to stand, before the strip.
    /// </summary>
    /// <remarks>
    /// Said wherever a plugin is given a level, so that <see cref="ApplyMix"/> has the same
    /// number to put back through the strip. What is kept is the note's own level rather than
    /// the level that went to the mixer: the strip is applied again on the way out, and keeping
    /// the mixed one would multiply a fader by itself on every move.
    /// </remarks>
    /// <param name="track">Which track's plugin.</param>
    /// <param name="gain">What the note asked for, before the strip.</param>
    /// <param name="pan">Where it asked to sit, or null for wherever the strip puts it.</param>
    private void PluginStands(int track, float gain, float? pan)
    {
        if (track < 0 || track >= _pluginGain.Length) return;

        _pluginGain[track] = gain;
        _pluginPan[track] = pan;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The side chain is part of the strip, so it is pushed with the rest of it rather than
    /// waiting for the next note.
    ///
    /// Then the strip everything has already been through. Muted is nothing rather than a level,
    /// the same as a track: a fader pulled to the bottom and a mute are two different gestures
    /// and only one of them is remembered when it is undone.
    ///
    /// **A plugin instrument is reached as well as our own voices, and it has to be reached
    /// differently.** A voice of ours is found by track and column and turned down where it
    /// stands; a plugin holds its own voices and is heard through one level on the bus it fills,
    /// so what is put back through the strip is the level that plugin was last asked for. Left
    /// out, a mute or a solo over a ringing plugin did nothing at all until the next note.
    ///
    /// Walked by the song's track count rather than by the memory's, since that memory is made
    /// when a pass starts and a strip can be pressed before one ever has: the columns are the
    /// only part of this that reads it.
    /// </remarks>
    public void ApplyMix()
    {
        Song? song;
        lock (_lock) song = _song;
        if (song == null) return;

        bool ducks = Features?.IsOn(Config.Enums.Feature.SideChain) != false;

        int tracks = Math.Min(song.TrackCount, Song.MaxTrackCount);

        for (int track = 0; track < tracks; track++)
        {
            for (int column = 0; column < song.ColumnsOn(track) && track < Tracks; column++)
            {
                var (mixed, placed) = WithMix(
                    song, track, _noteGain[At(track, column)], _notePan[At(track, column)]);

                _synth.Mixer.SetLevels(track, column, mixed, placed);
            }

            var (level, sitting) = WithMix(song, track, _pluginGain[track], _pluginPan[track]);

            _synth.Mixer.SetPluginLevels(track, level, sitting);

            _synth.Mixer.SetDucking(
                track,
                ducks ? Levels.DuckFor(song.Mix, track, song.TrackCount) : 0,
                Levels.KeyFor(song.Mix, track, song.TrackCount),
                Levels.DuckReleaseFor(song.Mix, track));
        }

        var master = song.Master;

        _synth.Mixer.SetMaster(
            master.Mute ? 0f : (float)master.Volume,
            (float)master.Pan);
    }

    /// <summary>An instrument can be pushed past unity, so the ceiling is not one.</summary>
    private const float MaxGain = 2f;

    /// <summary>
    /// The level and placement a voice should have, from the cell and the instrument. Shared by
    /// every machine, so the volume column means the same thing whichever one is playing.
    /// </summary>
    /// <remarks>
    /// The effect column wins over the volume column when both set the same thing, since an
    /// effect written into the pattern is a decision about that note.
    ///
    /// The pan effect reads the way a tracker's always has: 00 hard left, 40 centre, 80 hard
    /// right, which is why the middle is 64 rather than half of the parameter's range.
    /// </remarks>
    private static (float Gain, float? Pan) LevelsFor(TrackerEvent e, TrackerInstrument? instrument)
    {
        float gain = (e.Gain ?? 1f) * (float)(instrument?.Volume ?? 1.0);

        if (e.Effect.Command == TrackerCommand.SetVolume)
            gain = Math.Clamp(e.Effect.Parameter / (float)TrackerCell.MaxVolume, 0f, 1f);

        float? pan = null;
        if (e.Effect.Command == TrackerCommand.SetPan)
        {
            pan = Math.Clamp((e.Effect.Parameter - 64) / 64f, -1f, 1f);
        }

        return (Math.Clamp(gain, 0f, MaxGain), pan);
    }

    /// <summary>
    /// How far into its recording a note starts: the sample offset command's amount in 256ths, or
    /// nought for every other cell.
    /// </summary>
    /// <remarks>
    /// Read where a note is started, beside its level, since it is about how the note begins
    /// rather than about anything later in the line. Only a recording has somewhere to start
    /// from, so a synth and a plugin are handed nothing.
    /// </remarks>
    private static double OffsetFor(TrackerEvent e) =>
        e.Effect.Command == TrackerCommand.Offset ? Math.Clamp(e.Effect.Parameter, 0, 0xFF) / 256.0 : 0;

    /// <summary>Cuts everything sounding, without deciding anything about the transport.</summary>
    private void StopAllVoices() => _synth.Silence();

    /// <inheritdoc/>
    /// <remarks>
    /// The watch goes first, so nothing is walking the plugins while they are being put down.
    /// </remarks>
    public void Dispose()
    {
        _watch.Dispose();

        SongClock.Follow(null);

        Stop();
        _samples.Clear();
        _synth.Dispose();
    }

    /// <summary>
    /// Every track's plugins: which process each one really is, and whether it is still up.
    /// </summary>
    /// <remarks>
    /// The point of a plugin having a process of its own is that nothing it does can reach
    /// another track. That is a claim, and this is what checks it. Two tracks reporting the
    /// same process are not isolated, whatever the design says, and a plugin that has stopped
    /// is named here rather than being noticed later as a track that went quiet.
    ///
    /// Written only when something changes. A line a second per track is a log nobody reads;
    /// a line when a plugin appears, stops or changes process is a log that says what happened
    /// and when.
    ///
    /// Every track a song can have is walked, not the length of the levels array: that one is
    /// empty until a song is loaded, and a plugin can be put on a track before then. Two tracks
    /// reporting one process would mean the isolation is not there at all, which is the line
    /// worth shouting.
    ///
    /// A watch that throws is not worth taking anything down for.
    /// </remarks>
    private void Muster()
    {
        if (!Diagnostics.Log.On(Diagnostics.Enums.LogArea.Tracker)) return;

        try
        {
            var processes = new Dictionary<int, string>();
            var seen = new List<int>();

            for (int track = 0; track < Song.MaxTrackCount; track++)
            {
                string account = Account(track, processes);
                seen.Add(track);

                if (_mustered.TryGetValue(track, out string? said) && said == account) continue;

                _mustered[track] = account;

                if (account.Length == 0) continue;

                int number = track;
                Diagnostics.Log.Write(Diagnostics.Enums.LogArea.Plugins, () => "track " + number + " holds " + account);
            }

            foreach (var pair in processes)
            {
                if (!pair.Value.Contains(','.ToString())) continue;

                var shared = pair;
                Diagnostics.Log.Write(Diagnostics.Enums.LogArea.Plugins, () =>
                    "process " + shared.Key + " is serving " + shared.Value +
                    "  <-- THESE ARE NOT ISOLATED FROM EACH OTHER");
            }
        }
        catch (Exception)
        {
        }
    }

    /// <summary>What one track is holding, in a line, or nothing when it holds no plugin.</summary>
    private string Account(int track, Dictionary<int, string> processes)
    {
        IPluginInstrument? player;
        lock (_playerLock) player = _players.TryGetValue(track, out var found) ? found.Plugin : null;

        var chain = _synth.HasMixer ? _synth.Mixer.InsertOn(track) as PluginChain : null;

        if (player == null && (chain == null || chain.Count == 0)) return "";

        var line = new System.Text.StringBuilder();

        if (player != null) line.Append(Describe(player, track, processes));

        if (chain != null && chain.Count > 0)
        {
            if (line.Length > 0) line.Append("; ");

            line.Append("chain of ").Append(chain.Count).Append(": ");

            bool first = true;
            foreach (var device in chain.Slots)
            {
                if (!first) line.Append(", ");
                first = false;

                line.Append(Describe(device.Insert, track, processes));
                if (device.Bypassed) line.Append(" (bypassed)");
            }
        }

        return line.ToString();
    }

    /// <summary>One plugin: what it is, which process it really is, and whether it is up.</summary>
    private static string Describe(object plugin, int track, Dictionary<int, string> processes)
    {
        if (plugin is not BridgedPlugin bridged)
            return plugin.GetType().Name + " in this process";

        int id = bridged.ProcessId;

        if (id > 0)
        {
            processes[id] = processes.TryGetValue(id, out string? already)
                ? already + ", track " + track
                : "track " + track;
        }

        return bridged.Info.Name + " in process " + id +
            (bridged.IsActive ? "" : ", STOPPED" +
                (bridged.StoppedNote.Length == 0 ? "" : ": " + bridged.StoppedNote));
    }
}
