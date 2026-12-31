using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JingleBox2.Config;
using JingleBox2.Diagnostics;
using JingleBox2.Audio.Records;
using JingleBox2.Tracker;
using JingleBox2.SoundDevices.SoundMachines;
using JingleBox2.Views;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using JingleBox2.ViewModels.Records;
using System.Threading.Tasks;
using JingleBox2.Diagnostics.Enums;
using JingleBox2.Tracker.Enums;
using JingleBox2.Audio.Interfaces;
using JingleBox2.Rack.SoundDevices.Faces.Interfaces;
using JingleBox2.ViewModels.Interfaces;
using JingleBox2.Tracker.Records;
using JingleBox2.Files;
using JingleBox2.Files.Interfaces;
using JingleBox2.Tracker.Interfaces;
using JingleBox2.SoundDevices.SoundMachines.Interfaces;
using JingleBox2.Rack.SoundDevices.Timing;

namespace JingleBox2.ViewModels;

/// <summary>
/// Holds the song being edited and drives the player. All sequencing, editing, and cursor
/// maths live in the Tracker namespace; this class is the bridge to the view.
/// </summary>
/// <remarks>
/// It is the one object the tracker page, the mixer, the instrument panels and the surfaces all
/// reach through, which is why it answers to five interfaces rather than one: what a panel wants
/// (<see cref="ITrackerPanel"/>) is not what the transport bar wants
/// (<see cref="ITransportDeck"/>), and neither is what a MIDI keyboard wants
/// (<see cref="Midi.Interfaces.IPlaysNotes"/>). Each of those says what it is for on itself; what is here
/// is how this one implementation does it.
/// </remarks>
public sealed partial class TrackerViewModel : ObservableObject, IInstrumentAudition, ITrackerPanel, ITransportDeck, Midi.Interfaces.IPlaysNotes, Midi.Interfaces.IWheels, Midi.Interfaces.IPlays, Shortcuts.Interfaces.IShortcutContext
{
    /// <summary>What effects of ours this installation has, for the chains under the pattern.</summary>
    /// <remarks>
    /// Handed down rather than read here: the rack's Effects tab, the shelf in SETTINGS and every
    /// chain in the song are views of one list, and an effect added in SETTINGS has to show on
    /// the plus without anybody restarting.
    /// </remarks>
    private SoundDevices.SoundEffects.Interfaces.ISoundEffectProjects? Ours { get; }

    /// <summary>The machines this run has, the one instance everything shares.</summary>
    private readonly ISoundMachineProjects _machines;

    /// <summary>Every edit to a pattern, so each one lands in the undo history.</summary>
    /// <remarks>Shared rather than one apiece: it holds nothing of its own.</remarks>
    private static readonly IPatternEdit Edits = new PatternEdit();

    /// <summary>The recordings a packed song carries inside it.</summary>
    /// <remarks>Shared rather than one apiece: it holds nothing of its own.</remarks>
    private static readonly ISongSamples Carried = new SongSamples();

    /// <summary>Which instruments play a given recording.</summary>
    /// <remarks>Shared rather than one apiece: it holds nothing of its own.</remarks>
    private static readonly ISampleUsers Usage = new SampleUsers();

    /// <summary>The machines a song wants that this installation has not got.</summary>
    /// <remarks>Shared rather than one apiece: it holds nothing of its own.</remarks>
    private readonly IMissingSoundMachines Missing;

    /// <summary>Whether two paths are one file, by this machine's rules.</summary>
    /// <remarks>
    /// Shared, because the walk that reports a song's missing recordings is static and cannot
    /// reach an instance field. The rule holds nothing of its own.
    /// </remarks>
    private static readonly IFilePaths _paths = new FilePaths();

    /// <summary>The clock, the mixer and everything that makes a sound. One per tracker.</summary>
    private readonly TrackerPlayer _player;

    /// <summary>The transport itself, for a test that has to see what the clock is doing.</summary>
    /// <remarks>
    /// Internal and read only. What the pages read is <see cref="Transport"/>, which follows the
    /// player through the drawing thread and so says nothing at all where there is no window to
    /// pump it, and a test asking whether cancelling changes stopped the transport has to ask
    /// the thing that would have been stopped rather than the picture of it.
    /// </remarks>
    internal ITrackerPlayer Player => _player;

    /// <summary>The songs folder, and the reading and writing of a song file.</summary>
    private readonly SongStore _store;

    /// <summary>
    /// What you own, which is where an instrument comes from and never where one lives.
    /// </summary>
    /// <remarks>
    /// Only read here, and only when a machine is brought into the song: a song's instruments
    /// are its own, so nothing on the rack reaches back into a song already written.
    /// </remarks>
    private readonly SoundMachineRack _rack;

    /// <summary>
    /// Asks the mixer what every strip is reading, so the meters on the screen move.
    /// </summary>
    /// <remarks>
    /// Polled rather than pushed: the audio side should not be calling into the UI dozens of
    /// times a second, and a meter that misses a frame costs nothing. What it runs on is
    /// whether anything is sounding rather than whether the transport is playing; see
    /// <see cref="ReadMeters"/> for why that distinction cost two separate faults.
    /// </remarks>
    private readonly DispatcherTimer _meters;

    /// <summary>
    /// How evenly the picture really moved, measured on the thread that draws it.
    /// </summary>
    /// <remarks>
    /// **The transport being on time says nothing about the picture being even**, and the
    /// distance between the two is the toolkit's rather than this application's: a posted
    /// message waits behind whatever else is in the queue and a frame waits for the screen. So
    /// it is measured where it lands instead of being reasoned about, and it is measured on
    /// whichever machine is being complained about rather than on the one this was written on.
    /// See <see cref="UI.Interfaces.IPlayheadFlow"/>.
    /// </remarks>
    private readonly UI.Interfaces.IPlayheadFlow _flow = new UI.PlayheadFlow();

    /// <summary>
    /// The clock the flow is measured against, which runs for the life of the page.
    /// </summary>
    /// <remarks>
    /// Its own rather than the one behind <see cref="Elapsed"/>, which is the take's length and
    /// is put back to nought on every stop: a measurement of how evenly steps arrive cannot be
    /// taken against a clock that keeps starting again.
    /// </remarks>
    private readonly System.Diagnostics.Stopwatch _flowing = System.Diagnostics.Stopwatch.StartNew();

    /// <summary>Writes a line the flow had something to say, and nothing otherwise.</summary>
    private static void Say(string? line)
    {
        if (line is { } said) Log.Write(LogArea.Tracker, () => said);
    }

    /// <summary>Writes the song down while it is unsaved, so a crash costs a minute, not a session.</summary>
    /// <remarks>
    /// **Said by every edit and answered once they stop**, which is a change from a clock that
    /// fired every twenty seconds whether anything had moved or not. On the application's own
    /// clock, since waiting for a flurry to stop is the same job wherever it is done. See
    /// <see cref="Hints.Interfaces.IHintClock"/>.
    /// </remarks>
    private readonly Hints.Interfaces.IHint _keeping;

    /// <summary>How often unsaved work is written down.</summary>
    private const int KeepSeconds = 20;

    /// <summary>
    /// What a kept song is called: the name you gave it with this on the end.
    /// </summary>
    /// <remarks>
    /// Kept in the songs folder rather than somewhere of its own, so it turns up in the list of
    /// songs like anything else. Nobody has to be told where to look, and getting rid of one is
    /// the Delete button that is already there.
    /// </remarks>
    private const string RecoveredSuffix = " (recovered)";

    /// <summary>
    /// What a song is called before it is called anything.
    /// </summary>
    /// <remarks>
    /// A placeholder and never a file name. Saving under it would put a song called "untitled"
    /// in the list, and the next unnamed song would either overwrite it or sit beside it as
    /// "untitled 2", which is how a folder of songs stops being worth reading. Saving asks for
    /// a real name instead.
    /// </remarks>
    public const string Unnamed = "untitled";

    /// <summary>The file this session is keeping its unsaved work in, if it has needed to.</summary>
    private string _kept = "";

    /// <summary>Something found on the way in that the last session never got to save.</summary>
    public string Recovered { get; } = "";

    /// <summary>
    /// The shelf of takes, shared with RECORD rather than copied.
    /// </summary>
    /// <remarks>
    /// The same list the recording page owns, so a take made while the tracker is open is on
    /// the shelf an instrument picks from without anybody being told to look again. A packed
    /// song is the one case where it has to be told; see <see cref="OpenSong"/>.
    /// </remarks>
    private readonly ObservableCollection<Recording> _recordings;

    /// <summary>
    /// The settings block the handful of preferences here live in. Null in a test or a headless
    /// run.
    /// </summary>
    private readonly Config.Interfaces.ISettingsBlock? _settings;

    /// <summary>The settings as they stand, for the handful of preferences the tracker reads.</summary>
    private readonly AppConfig? _config;

    /// <summary>The song being worked on. There is always one, even if it is empty.</summary>
    [ObservableProperty] private Song song;

    /// <summary>
    /// The pattern under the cursor, which is the one the grid draws and edits.
    /// </summary>
    /// <remarks>
    /// Always set through the property and never through this field. The generated setter
    /// subscribes to the pattern's own change event, and that is the part a field assignment
    /// skips; see the constructor.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PatternLines))]
    private Pattern? currentPattern;

    /// <summary>Where the caret is: the line, the track and the column within it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedTrack))]
    [NotifyPropertyChangedFor(nameof(CursorTrackLabel))]
    [NotifyPropertyChangedFor(nameof(ColumnsHere))]
    [NotifyPropertyChangedFor(nameof(CanAddColumn))]
    [NotifyPropertyChangedFor(nameof(CanRemoveColumn))]
    private PatternCursor cursor = PatternCursor.Start;

    /// <summary>
    /// Moving the cursor moves what the panels under the pattern are about.
    /// </summary>
    /// <remarks>
    /// The track is the only part of the cursor that matters to them, and
    /// <see cref="FollowCursorTrack"/> does nothing when it has not changed, so a keystroke
    /// that walks down one column costs a comparison.
    ///
    /// A cursor put on the delay column of a track that does not show one goes to the command
    /// beside it, here because there are many ways onto another track and one place they all end.
    /// </remarks>
    partial void OnCursorChanged(PatternCursor value)
    {
        if (value.Column == CellColumn.Delay && !Song.ShowsDelay(value.Track))
        {
            Cursor = value with { Column = CellColumn.Effect };

            return;
        }

        OnPropertyChanged(nameof(ShowsDelay));
        OnPropertyChanged(nameof(CanShowDelay));

        _cursorTrack = value.Track;
        _shownRecording = "";

        FollowCursorTrack();
    }

    /// <summary>
    /// The cursor's track on its own, for the threads that are not the drawing one.
    /// </summary>
    /// <remarks>
    /// The wheels arrive on whichever thread the port delivered them on and want one number off
    /// a cursor that belongs to the drawing thread. A cursor is a shape rather than a value, so
    /// reading it there could read a line from one keystroke against a track from the next, and
    /// what that costs is a wheel bending a track it was never pointed at and leaving it bent:
    /// the message after it goes to the right track and nothing ever straightens the wrong one.
    ///
    /// Written where the cursor moves and read as a single machine word, which is the shape this
    /// codebase's own thread contract asks for when what is shared is a value.
    /// </remarks>
    private volatile int _cursorTrack;

    /// <summary>Which slot of the order is being worked on, which decides the pattern.</summary>
    [ObservableProperty] private int orderIndex;

    /// <summary>The row the clock has reached, or -1 when nothing is playing.</summary>
    [ObservableProperty] private int playingLine = -1;

    /// <summary>How many rows the pattern has, for a panel showing where its track is.</summary>
    /// <remarks>
    /// This pattern's own, and settable. A song's patterns need not be the same length: the
    /// model has always held the number per pattern and the sequencer has always read the
    /// length of whichever one the slot plays, so a 32 line chorus after a 64 line verse worked
    /// the day it was written. There was simply nowhere to type the number, and every pattern
    /// was made at the default and stayed there.
    ///
    /// Shortening a pattern loses the lines off the end, which is an edit like any other and
    /// undoes like one. The cursor is held inside what is left, or it would sit past the end of
    /// the pattern it is in.
    /// </remarks>
    public int PatternLines
    {
        get => CurrentPattern?.Lines ?? 0;
        set
        {
            if (CurrentPattern is not { } pattern) return;

            int lines = Math.Clamp(value, Pattern.MinLines, Pattern.MaxLines);
            if (lines == pattern.Lines) return;

            Changing("a pattern's length");

            pattern.Resize(lines);

            Cursor = Cursor.Clamp(pattern.Lines, Song.TrackCount, new NoteColumns(pattern.ColumnCounts(), DelaysShown));

            OnPropertyChanged();
            MarkDirty("a pattern's length");

            Status = $"Pattern {pattern.Name} is {lines} line(s) long";
        }
    }

    /// <summary>
    /// What is coming, and what has just been, shown dimmed above and below the pattern being
    /// worked on. The pattern itself is not dimmed: it is the one you can touch.
    /// </summary>
    /// <remarks>
    /// A pattern that is really coming, and nothing otherwise. In song mode that is the
    /// neighbouring slot, by its place rather than by the pattern, since the same pattern can be
    /// in a song twice and what follows it is a different answer each time; null at the two
    /// ends, because a song does not wrap. In pattern mode nothing is coming but this pattern
    /// again, so both are null and the space either side is simply blank.
    ///
    /// Null is not the same as no space. The room above and below is always there and the
    /// cursor is on the middle of the screen whatever is in it; these two only decide whether
    /// anything is drawn there.
    /// </remarks>
    public Pattern? PatternBefore =>
        ShowsNeighbours ? Song.PatternAt(OrderIndex - 1) : null;

    /// <summary>What is coming next, on the same terms as <see cref="PatternBefore"/>.</summary>
    public Pattern? PatternAfter =>
        ShowsNeighbours ? Song.PatternAt(OrderIndex + 1) : null;

    /// <summary>Whether anything is drawn either side: in song mode, while the neighbours are switched on.</summary>
    private bool ShowsNeighbours => PlayMode == TrackerPlayMode.Song && Features.NeighbourPatterns;

    /// <summary>
    /// Says both neighbours may have changed, for the things that change them without either
    /// property being touched.
    /// </summary>
    /// <remarks>
    /// Neither is stored, so nothing raises them on its own: the play mode, the slot and the
    /// order all decide what is either side of this pattern, and an order edited in place moves
    /// them without the slot number moving at all.
    /// </remarks>
    private void NeighboursMoved()
    {
        OnPropertyChanged(nameof(PatternBefore));
        OnPropertyChanged(nameof(PatternAfter));
    }

    /// <summary>
    /// What has been done to this song's patterns, so it can be taken back.
    /// </summary>
    /// <remarks>
    /// The tracker's own, and only the tracker's. Undo belongs to the thing being edited rather
    /// than to the application: what a step means here is a call to <see cref="PatternEdit"/>,
    /// and what it would mean in the machine designer is something else entirely, so one shared
    /// history would have to pretend they were the same kind of thing.
    /// </remarks>
    public TrackerHistory History { get; } = new();

    /// <summary>
    /// What writes a turned knob into a lane. Always here, and does nothing until armed.
    /// </summary>
    public AutomationRecorder Automation { get; private set; } = null!;

    /// <summary>
    /// Gives the clock the door it needs to write a lane through.
    /// </summary>
    /// <remarks>
    /// Handed in from outside because resolving a lane means knowing the whole program, and
    /// the thing that knows it is built after this is. Called once, on the way up. A tracker
    /// nobody calls it on plays songs exactly as it did before automation existed, which is
    /// what every test that makes one relies on.
    ///
    /// Two panels come out of it, one per timeline. <see cref="Lanes"/> under the pattern lists
    /// what belongs to the pattern, the instrument and the effects on the track's chain;
    /// <see cref="MixerLanes"/> on the mixer lists what belongs to the song, the mixer controls
    /// of whichever strip was last touched there. The master's chain is on that panel too,
    /// since the master is not somewhere the cursor can be.
    /// </remarks>
    public void UseAutomation(Midi.Interfaces.IControlTargets targets)
    {
        var lanes = targets.Everywhere;

        _player.Automation = new AutomationPlayer(lanes, Features.Switches);
        _player.Controls = targets;

        Lanes = new AutomationViewModel(
            lanes, () => Song, () => CurrentPattern, () => LinesPerBeat, () => PlayingLine)
        {
            Taking = History.Taking,
            Changing = Changing,
            SongPlaying = SongPlayingLine,
            Offers = choice => !Song.IsSongWide(choice.Mapping),
            Dirtied = () =>
            {
                MarkDirty("automation");
                LanesCounted();
            }
        };

        MixerLanes = new AutomationViewModel(
            lanes, () => Song, () => CurrentPattern, () => LinesPerBeat, () => PlayingLine)
        {
            Taking = History.Taking,
            Changing = Changing,
            SongPlaying = SongPlayingLine,
            Offers = choice => choice.Mapping.Track == TrackerPlayer.MasterStrip || Song.IsSongWide(choice.Mapping),
            Dirtied = () =>
            {
                MarkDirty("automation");
                LanesCounted();
            }
        };

        MixerLanes.Show(MixerStrip);
    }

    /// <summary>
    /// Undo and redo, when the tracker is what you are looking at.
    /// </summary>
    /// <remarks>
    /// Saving is not answered here on purpose. It belongs to the page rather than to the grid,
    /// and the keystroke walks outwards until something takes it, so it reaches
    /// <see cref="MainViewModel"/> and saves the song exactly as it did before.
    /// </remarks>
    bool Shortcuts.Interfaces.IShortcutContext.Can(Shortcuts.Enums.ShortcutAction action) => action switch
    {
        Shortcuts.Enums.ShortcutAction.Undo => History.CanUndo,
        Shortcuts.Enums.ShortcutAction.Redo => History.CanRedo,
        _ => false
    };

    /// <inheritdoc/>
    /// <remarks>
    /// A step knows which pattern it is about, so both go through <see cref="TakeBack"/>, which
    /// goes there first rather than changing a pattern behind your back.
    /// </remarks>
    void Shortcuts.Interfaces.IShortcutContext.Do(Shortcuts.Enums.ShortcutAction action)
    {
        switch (action)
        {
            case Shortcuts.Enums.ShortcutAction.Undo: TakeBack(History.UndoIsAbout, History.Undo); break;
            case Shortcuts.Enums.ShortcutAction.Redo: TakeBack(History.RedoIsAbout, History.Redo); break;
        }
    }

    /// <summary>
    /// Says the song itself is about to change, so the change can be taken back.
    /// </summary>
    /// <remarks>
    /// For the edits a pattern snapshot cannot describe. Taking an instrument out renumbers
    /// every pattern that referred to it, which is an edit across the whole document, and it is
    /// exactly the sort of thing somebody does by accident and wants back.
    /// </remarks>
    private void Changing(string what) => History.Taking(Song, what, Pour);

    /// <summary>Which parts of the tracker and the mixer are switched on, for the screens and the work behind them.</summary>
    public FeatureSwitchesViewModel Features { get; }

    /// <summary>
    /// Tells whatever a part's switch reaches that it moved.
    /// </summary>
    /// <remarks>
    /// Everything that does the work asks <see cref="Features"/> as it goes, so what is left here
    /// is what has already been done and has to be done again or undone: the neighbours handed to
    /// the grid, the mix already applied, the readings already read, and a tempo a lane had moved,
    /// which goes back to the song's own when the song's automation is switched off.
    /// </remarks>
    /// <param name="feature">The part that was switched.</param>
    private void FeatureMoved(Config.Enums.Feature feature)
    {
        switch (feature)
        {
            case Config.Enums.Feature.NeighbourPatterns:
                NeighboursMoved();
                break;
            case Config.Enums.Feature.SideChain:
                _player.ApplyMix();
                break;
            case Config.Enums.Feature.ChainReadings:
                TrackEffect.Reread();
                MasterEffect.Reread();
                break;
            case Config.Enums.Feature.CommandEditor:
                _editCommand?.NotifyCanExecuteChanged();
                break;
            case Config.Enums.Feature.SongAutomation:
                OnPropertyChanged(nameof(MixerShowsLanes));
                if (!Features.SongAutomation) _player.PlayAt(Bpm);
                ReadTempo();
                break;
        }
    }

    /// <summary>
    /// Pours a song read back out of the history into the one that is open.
    /// </summary>
    /// <remarks>
    /// Into rather than instead of. The player, the mixer, every panel and this view model all
    /// hold the song they were opened on, so handing back a different object would leave every
    /// one of them playing the song as it was before the undo. What comes back is its contents.
    ///
    /// The order list is built again here, and it was not before, which made every undo of an
    /// order change look like an undo that did nothing: the song went back and the rows on the
    /// screen were the strings from before it. Adding a pattern and removing a slot both had
    /// this, and copying one and dragging one both would have. The list is a list of strings
    /// rather than of the order itself, so nothing tells it the numbers underneath have moved.
    /// The picked slot is held inside the order it now has, since an undo can leave a shorter
    /// one than the slot that was picked.
    ///
    /// Field by field and found rather than listed, the same as the machine designer's, and for
    /// the same reason: a list written out here would be right the day it was written and wrong
    /// the first time a field is added to a song, and an undo that silently drops one is worse
    /// than no undo at all. The patterns keep their identity, which is what stops the cheap
    /// steps in the history pointing at objects the song no longer holds. See
    /// <see cref="Song.TakeFrom"/>.
    ///
    /// The order of the four things it does is the whole of it. Any plugin window open over a
    /// chain that is about to be taken apart is dropped first: a plugin drawing into a window
    /// whose plugin has been disposed is a crash inside its own toolkit, and this is the one
    /// moment that can happen, since a song opens with no plugin windows up and an undo can be
    /// pressed with one on screen. Then the contents. Then the chains, because the song now
    /// says which plugins each track has while the mixer still holds the ones that were loaded
    /// a moment ago; they are made to agree only for the tracks where they differ, since
    /// rebuilding a chain is seconds a plugin and almost every undo changes none of them.
    /// Then everything the tracker hangs off the song is hung off it again: the instrument
    /// list, the mixer strips, whichever pattern the order now points at, and the effect slot,
    /// which builds its rows off whatever the chain now holds.
    /// </remarks>
    private bool Pour(Song live, Song was)
    {
        LetGoOfChains();

        live.TakeFrom(was);

        var rebuilt = _player.MatchChains(live);

        if (rebuilt.Count > 0)
            Log.Write(LogArea.Plugins, () =>
                "history: " + rebuilt.Count + " track(s) had their inserts built again to match the step");

        SyncInstruments();
        RefreshStrips();

        RefreshOrder();

        if (Song.Order.Count > 0) OrderIndex = Math.Clamp(OrderIndex, 0, Song.Order.Count - 1);

        CurrentPattern = Song.PatternAt(OrderIndex) ?? Song.PatternAt(0);

        PointEffectSlot();
        LanesMoved();
        _player.ApplyMix();

        OnPropertyChanged(nameof(Song));
        OnPropertyChanged(nameof(PatternLines));
        SettingsShown();

        return true;
    }

    /// <summary>
    /// Tells the transport and the bar what the song now says about how it plays.
    /// </summary>
    /// <remarks>
    /// Every way a song's contents are put back goes through here: opening one, cancelling the
    /// changes and an undo. The transport holds its own copy of the play mode and the loop, since
    /// the clock reads them on every line, so a song changed underneath it and not told plays
    /// one way while the bar says another and the file says a third.
    /// </remarks>
    private void SettingsShown()
    {
        _player.Mode = Song.PlayMode;
        _player.Loop = Song.Looping;

        ReadTempo();

        OnPropertyChanged(nameof(Bpm));
        TempoShown();
        OnPropertyChanged(nameof(LinesPerBeat));
        OnPropertyChanged(nameof(LoopPlayback));
        OnPropertyChanged(nameof(PlayMode));
        OnPropertyChanged(nameof(QuantizeChoices));
        OnPropertyChanged(nameof(TrackCount));
    }

    /// <summary>
    /// Walks the history, having first gone to the pattern the step is about.
    /// </summary>
    /// <remarks>
    /// Undo after switching patterns puts the right one back, and the grid follows it there. The
    /// alternative is a pattern changing behind your back while you look at another, which is
    /// the one thing an undo must never do.
    /// </remarks>
    private void TakeBack(Pattern? about, Func<bool> walk)
    {
        if (about is not null && !ReferenceEquals(about, CurrentPattern))
            for (int at = 0; at < Song.Order.Count; at++)
                if (ReferenceEquals(Song.PatternAt(at), about)) { OrderIndex = at; break; }

        if (!walk()) return;

        MarkDirty("undo");
    }

    /// <summary>
    /// The player's notes, passed straight through to whatever panels are open.
    /// </summary>
    /// <remarks>
    /// Passed through rather than repeated, so there is one list of listeners and a panel that
    /// lets go really has let go. What the panels want is what the player already says.
    /// </remarks>
    public event EventHandler<(int Track, Note Note, double Seconds)>? NotePlayed
    {
        add
        {
            _player.NotePlayed += value;
            _played += value;
        }
        remove
        {
            _player.NotePlayed -= value;
            _played -= value;
        }
    }

    /// <summary>
    /// The half of <see cref="NotePlayed"/> the player knows nothing about: notes played by
    /// hand, from the computer keyboard, a panel's keys, or a MIDI keyboard.
    /// </summary>
    private EventHandler<(int Track, Note Note, double Seconds)>? _played;

    /// <summary>
    /// Says a note played by hand, so a panel's keyboard lights for it the same as for one the
    /// pattern played.
    /// </summary>
    private void Played(int track, Note note, double seconds) =>
        _played?.Invoke(this, (track, note, seconds));

    /// <summary>What plugins this machine has, for the picker on the mixer page.</summary>
    public PluginLibraryViewModel Plugins { get; }

    /// <summary>
    /// The effect slot for whichever track is picked. One slot, retargeted as the selection
    /// moves, rather than a set of controls repeated down every channel.
    /// </summary>
    public PluginChainViewModel TrackEffect { get; }

    /// <summary>The effects across the whole mix, which belong to the master and not to a track.</summary>
    public PluginChainViewModel MasterEffect { get; }

    /// <summary>
    /// True while the master's chain is unfolded under the mixer.
    /// </summary>
    /// <remarks>
    /// Shut to begin with, the same as the automation under the pattern and for the same reason:
    /// almost no song has an effect across the whole mix, and a strip showing nothing is a strip
    /// taking room from the thing you came to look at.
    /// </remarks>
    [ObservableProperty] private bool showsMasterChain;

    /// <summary>How tall it stands while it is open. See the strips under the pattern.</summary>
    [ObservableProperty] private double masterChainHeight = 104;

    /// <summary>True while the desk MASTER's effect chain is unfolded on the mixer, apart from the song's.</summary>
    [ObservableProperty] private bool showsDeskChain;

    /// <summary>How tall the desk MASTER's effect chain stands while it is open.</summary>
    [ObservableProperty] private double deskChainHeight = 104;

    /// <summary>Which track the effect slot is pointed at, so the cursor does not retarget it
    /// on every keystroke that stays in the same column.</summary>
    private int _effectTrack = -1;

    /// <summary>
    /// Points the effect slot at the track the cursor is on. Moving between tracks changes
    /// what the panel under the pattern is about; moving up and down a track does not.
    /// </summary>
    /// <remarks>
    /// The mixer is told as well, since it is the one page where the cursor is not on the
    /// screen to say which track is being worked on for itself. So is the automation under the
    /// chain, which is about the same track and for the same reason: both are what the column
    /// the cursor is in has on it. That last only while the strip is open, since reading it
    /// costs a walk over the track's machine and every plugin on it.
    /// </remarks>
    private void FollowCursorTrack()
    {
        int track = Cursor.Track;
        if (track == _effectTrack && TrackEffect.Target != null)
        {
            if (Song.IsAudio(track)) ShowsRecording(track);

            return;
        }

        _effectTrack = track;

        TrackEffect.Target = new TrackPluginTarget(_player, track);
        TrackEffect.Instrument = InstrumentBoxFor(track);
        TrackEffect.Midi = MidiBlockFor(track);

        if (track != _mixerFollowed)
        {
            _mixerFollowed = track;
            ShowMixerStrip(track);
        }

        LightInstrument();
        LanesCounted();

        if (ShowsLanes) Lanes?.Show(track);
    }

    /// <summary>Which instrument each audio block of the song plays.</summary>
    private readonly IBlockInstruments _recorded = new BlockInstruments();

    /// <summary>The instrument of the audio block another page has picked, by its id, until the cursor moves.</summary>
    private string _shownRecording = "";

    /// <summary>What the audio blocks are called on the pattern, by the id of their instrument.</summary>
    [ObservableProperty] private IReadOnlyDictionary<string, string> recordingNames = new Dictionary<string, string>();

    /// <summary>
    /// The instrument a track plays where the cursor is: the one the track is on, and on an audio
    /// track the recording of the block the cursor is in or last passed.
    /// </summary>
    /// <param name="track">The track, counted from nought.</param>
    /// <returns>Its number, or <see cref="TrackerCell.NoInstrument"/>.</returns>
    private int PlayedOn(int track)
    {
        if (!Song.IsAudio(track)) return Song.GetTrackInstrument(track);

        if (track == Cursor.Track && _shownRecording.Length > 0
            && Song.Instruments.FindIndex(one => one.Id == _shownRecording) is >= 0 and var shown) return shown;

        return _recorded.Of(Song, _recorded.At(Song, CurrentPattern, track, Cursor.Line)?.Audio);
    }

    /// <summary>The song's instrument an audio block plays, or nothing where it names none.</summary>
    /// <param name="clip">What the block plays.</param>
    public TrackerInstrument? RecordingOf(AudioClip clip) => Song.InstrumentAt(_recorded.Of(Song, clip));

    /// <summary>Shows one recording of the cursor's audio track, for a page on which a block is picked.</summary>
    /// <param name="clip">What the block plays, or nothing to go by the cursor again.</param>
    public void ShowRecording(AudioClip? clip)
    {
        string wanted = clip?.Instrument ?? "";

        if (wanted == _shownRecording || !Song.IsAudio(Cursor.Track)) return;

        _shownRecording = wanted;
        ShowsRecording(Cursor.Track);
    }

    /// <summary>Puts the recording an audio track is at in front of its chain, in the list and on the status line.</summary>
    private void ShowsRecording(int track)
    {
        var box = InstrumentBoxFor(track);

        if (!ReferenceEquals(box, TrackEffect.Instrument)) TrackEffect.Instrument = box;

        LightInstrument();
        OnPropertyChanged(nameof(Context));
    }

    /// <summary>Whether the blocks are being moved about, when they are not to be looked at half done.</summary>
    private bool _arranging;

    /// <summary>
    /// Makes the instruments and the audio blocks say the same after either was changed, and shows it.
    /// </summary>
    /// <remarks>Nothing at all in a song with no audio track, which is asked after every edit of a pattern.</remarks>
    private void RecordingsMoved()
    {
        if (_arranging || !Song.Mix.Any(strip => strip.IsAudio)) return;

        _recorded.Agree(Song, OnShelf);

        if (Instruments.Count != Song.Instruments.Count
            || Instruments.Any(row => row.Track != _recorded.TrackOf(Song, row.Index))) SyncInstruments();

        if (Song.IsAudio(Cursor.Track)) FollowCursorTrack();
    }

    /// <summary>What a recording is called on the shelf, or nothing where it is not on it.</summary>
    private string? OnShelf(string file) =>
        _recordings.FirstOrDefault(take => _paths.Same(_paths.Full(take.FilePath), _paths.Full(file)))?.Name;

    /// <summary>Says again what the audio blocks are called, where that is another thing than it was.</summary>
    private void NameRecordings()
    {
        var names = new Dictionary<string, string>();

        foreach (var row in Instruments)
            if (row.Instrument is { Kind: TrackerInstrumentKind.Sample, Id.Length: > 0 } one) names.TryAdd(one.Id, row.Number + " " + one.Name);

        if (names.Count != RecordingNames.Count || names.Any(one => RecordingNames.GetValueOrDefault(one.Key) != one.Value))
            RecordingNames = names;
    }

    /// <summary>
    /// Lights the row for whatever the track being worked on plays, and no other.
    /// </summary>
    /// <remarks>
    /// Asked of the song rather than of the rows, so a track with nothing on it lights nothing
    /// and two tracks on one instrument light the one row they share. It is also called after
    /// the list is rebuilt, since a fresh row starts unlit and the cursor has not moved.
    /// </remarks>
    private void LightInstrument()
    {
        int playing = PlayedOn(Cursor.Track);

        foreach (var slot in Instruments) slot.UnderCursor = slot.Index == playing;
    }

    /// <summary>
    /// Points the effect slot at the track the cursor is on again, whether or not the cursor
    /// has moved.
    /// </summary>
    /// <remarks>
    /// The slot follows the cursor, so it only rebuilds itself when the cursor changes track.
    /// What a track plays can change while the cursor stays where it is, which is what
    /// dropping an instrument on a track does, and the box at the head of the strip has to
    /// follow that too: without this the instrument you just put on the track has no box
    /// until you leave it and come back.
    /// </remarks>
    private void PointEffectSlot()
    {
        _effectTrack = -1;
        FollowCursorTrack();

        if (MasterEffect.Target is null)
            MasterEffect.Target = new TrackPluginTarget(_player, TrackerPlayer.MasterStrip);

        MidiPortsMoved?.Invoke();
    }

    /// <summary>
    /// Lets go of the plugins on both chains under the pattern and the mixer, ahead of the player
    /// building them again.
    /// </summary>
    /// <remarks>
    /// The rows on a chain hold the plugins themselves, so a chain rebuilt underneath them leaves
    /// rows over plugins that have been disposed: the block still reads, and its window asks a
    /// plugin with no process and is given the host's knobs. Done before the rebuild rather than
    /// after it, because a window open over a plugin being disposed is a crash inside that
    /// plugin's own toolkit, and letting go of the rows is what closes their windows.
    /// <see cref="PointEffectSlot"/> points both again.
    /// </remarks>
    private void LetGoOfChains()
    {
        TrackEffect.Target = null;
        MasterEffect.Target = null;
    }

    /// <summary>The input ports plugged in now, which a track's MIDI block offers, asked for each time the block is made.</summary>
    /// <remarks>Set by whoever knows the machine's ports; left alone, a block offers any port and nothing else.</remarks>
    public Func<IEnumerable<string>> MidiInputs { get; set; } = Array.Empty<string>;

    /// <summary>The output ports a track's MIDI block offers, the same way.</summary>
    public Func<IEnumerable<string>> MidiOutputs { get; set; } = Array.Empty<string>;

    /// <summary>
    /// Told when which ports the song's tracks listen to may have moved, so they can be opened or closed.
    /// </summary>
    /// <remarks>
    /// After a pick in a track's block, and whenever the strip is pointed again, which is after a
    /// song is opened and after an undo: both can change what the tracks listen to without anybody
    /// touching a block.
    /// </remarks>
    public Action? MidiPortsMoved { get; set; }

    /// <summary>
    /// Builds the MIDI block again for the track the cursor is on, so it offers the ports there are now.
    /// </summary>
    /// <remarks>
    /// For whoever knows the ports to call once it has said what they are and whenever the list
    /// moves. The strip is pointed at the first track while this is being built, before anybody
    /// has said, and pointing it again only happens when the cursor changes track.
    /// </remarks>
    public void ListMidiPorts()
    {
        if (TrackEffect.Target is null) return;

        TrackEffect.Midi = MidiBlockFor(Cursor.Track);
    }

    /// <summary>
    /// The MIDI block for a track, over that track's strip, or null past the end.
    /// </summary>
    /// <remarks>
    /// Made fresh each time, since it holds nothing of its own: everything it shows is on the
    /// strip, which is what undo puts back.
    /// </remarks>
    private TrackMidiViewModel? MidiBlockFor(int track)
    {
        if (track < 0 || track >= Song.Mix.Count || Song.IsAudio(track)) return null;

        return new TrackMidiViewModel(Song.Mix[track], MidiInputs(), MidiOutputs(), Changing, () =>
        {
            MarkDirty(TrackMidiViewModel.Edit);
            MidiPortsMoved?.Invoke();
        });
    }

    /// <summary>
    /// The box at the head of a track's strip: the plugin that track plays, when it plays one.
    /// </summary>
    /// <remarks>
    /// Made from what the song says is on the track, not from what is loaded: the plugin
    /// itself is not asked for until somebody opens the box.
    ///
    /// Every kind of instrument, not only plugins. What a track plays sits at the head of its
    /// strip whether the sound is Serum's or ours; they are the same thing to the track, and
    /// only what opens when you click differs.
    ///
    /// The same box is handed back every time, or coming back to a track would make a second
    /// one and open a second window onto one plugin's interface, which some plugins do not
    /// survive. A box for an instrument this track no longer plays is discarded: it is
    /// watching the tracker on behalf of a panel nobody can open any more.
    ///
    /// The box is told to report an edit through <c>InstrumentEdited</c> rather than
    /// <see cref="MarkDirty"/>, because what the panel changes is the song's own copy, so the
    /// row beside the pattern has to show it as well as the file having to be written.
    /// </remarks>
    private PluginInstrumentViewModel? InstrumentBoxFor(int track)
    {
        var instrument = Song.InstrumentAt(PlayedOn(track));

        if (instrument != null && Song.IsAudio(track)) return RecordingBoxFor(track, instrument);

        if (instrument == null)
        {
            if (_instrumentBoxes.Remove(track, out var gone)) gone.Discard();
            return null;
        }

        if (_instrumentBoxes.TryGetValue(track, out var existing) &&
            ReferenceEquals(existing.Instrument, instrument))
        {
            return existing;
        }

        if (existing != null) existing.Discard();

        var box = new PluginInstrumentViewModel(
            instrument,
            () => _player.EnsurePlayerOn(track, instrument),
            _machines,
            InstrumentEdited,
            () => new TrackInstrumentPanel(track, instrument, _machines, this, InstrumentEdited, _waveforms, this, _rack, _recordings, MidiKeys)
            {
                Waves = Waves
            },
            () => ClearTrackInstrument(track),
            features: Features.Switches);

        _instrumentBoxes[track] = box;

        return box;
    }

    /// <summary>The box for a recording on an audio track, one to a recording.</summary>
    /// <remarks>
    /// By the instrument and not by the track, since the track shows another one as the cursor goes
    /// down it and a window open over one of them stays open. Taking it off is not offered: the
    /// blocks are what puts it there.
    /// </remarks>
    private PluginInstrumentViewModel RecordingBoxFor(int track, TrackerInstrument instrument)
    {
        foreach (var gone in _recordingBoxes.Keys.Where(one => !Song.Instruments.Contains(one)).ToList())
            if (_recordingBoxes.Remove(gone, out var old)) old.Discard();

        if (_recordingBoxes.TryGetValue(instrument, out var box)) return box;

        return _recordingBoxes[instrument] = new PluginInstrumentViewModel(
            instrument, () => null, _machines, InstrumentEdited,
            () => new TrackInstrumentPanel(track, instrument, _machines, this, InstrumentEdited, _waveforms, this, _rack, _recordings, MidiKeys)
            {
                Waves = Waves
            },
            readings: false);
    }

    /// <summary>The boxes of the recordings on audio tracks.</summary>
    private readonly Dictionary<TrackerInstrument, PluginInstrumentViewModel> _recordingBoxes = new();

    /// <summary>
    /// Where a sample instrument's waveform is drawn from, for a designer opened on a track.
    /// Null draws nothing rather than failing, which is a flat line instead of a crash.
    /// </summary>
    private readonly IWaveformService? _waveforms;

    /// <summary>One box per track, kept so that a track always shows the same one.</summary>
    private readonly System.Collections.Generic.Dictionary<int, PluginInstrumentViewModel> _instrumentBoxes = new();

    /// <summary>
    /// Puts away every plugin instrument window, for a song being left. What is behind them is
    /// about to be somebody else's plugin.
    /// </summary>
    private void CloseInstrumentBoxes()
    {
        foreach (var box in _instrumentBoxes.Values.Concat(_recordingBoxes.Values)) Views.PluginWindow.CloseFor(box);

        _instrumentBoxes.Clear();
        _recordingBoxes.Clear();

        TrackEffect.Instrument = null;
    }

    /// <summary>
    /// The block being worked on, or nothing. Kept here rather than in the grid so the menu
    /// and the keyboard both act on the same thing.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyPropertyChangedFor(nameof(SelectionLabel))]
    private PatternSelection selection = PatternSelection.None;

    /// <summary>
    /// Drops how hard a key was hit, on the way in. A preference rather than part of a song,
    /// so it is remembered between runs.
    /// </summary>
    [ObservableProperty] private bool ignoreVelocity;

    /// <summary>
    /// Whether a note typed on the letter rows writes a velocity, the way a played one does.
    /// </summary>
    /// <remarks>
    /// Off unless somebody says otherwise, which is exactly what happened before it existed and
    /// is also Renoise's own default. <see cref="IgnoreVelocity"/> still wins over it: that one
    /// says no velocity is written into this pattern at all, whatever produced the note, and two
    /// switches disagreeing about one column is the fault this codebase keeps naming.
    /// </remarks>
    [ObservableProperty] private bool typedVelocity;

    /// <summary>What a letter key sends when it sends anything at all.</summary>
    /// <remarks>
    /// **A key at full strength, which is 0x7F and not 0x80.** The column runs to 0x80 and that
    /// top step is the one level above anything a key can produce, typed rather than played; a
    /// letter row standing in for a keyboard is producing a key press, so it writes what the
    /// hardest possible key press writes. Renoise's own number for this is 127, which is the
    /// same value said in decimal.
    /// </remarks>
    public const int TypedLevel = 0x7F;

    /// <summary>
    /// Stopped, playing or paused, which is what the transport bar's three buttons read off.
    /// </summary>
    /// <remarks>
    /// One state rather than a flag per button, since the three are exclusive and two flags
    /// would eventually disagree about which.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPlaying))]
    [NotifyPropertyChangedFor(nameof(IsPaused))]
    [NotifyPropertyChangedFor(nameof(IsStopped))]
    [NotifyPropertyChangedFor(nameof(CanPause))]
    private TrackerTransportState transport = TrackerTransportState.Stopped;

    /// <summary>How long the transport has been running, for the clock on the bar.</summary>
    /// <remarks>
    /// A span rather than a string, since the wording belongs to the control that draws it, and
    /// it is the same control the recorder's clock is.
    ///
    /// **Wall time from the moment play was pressed**, not where the song has got to. The two
    /// agree from the top of a song and part company the moment somebody starts halfway down,
    /// and this is the one that answers the question a clock is usually being asked: how long has
    /// this been going. Where the music is is already on the screen twice, as the playhead and as
    /// the order slot.
    /// </remarks>
    [ObservableProperty] private TimeSpan elapsed;

    /// <summary>What the clock is counting, which pauses and resumes rather than restarting.</summary>
    private readonly System.Diagnostics.Stopwatch _running = new();

    /// <summary>
    /// Starts, holds or zeroes the clock with the transport.
    /// </summary>
    /// <remarks>
    /// Pause holds the reading rather than throwing it away, since a pause is somewhere you come
    /// back from, and stop puts it to nought because the next play starts from wherever the
    /// cursor is. The reading itself is taken on the meter poll rather than here: this is the
    /// three moments it changes state, and the poll is already running whenever the transport is.
    /// </remarks>
    /// <param name="value">The state being moved to.</param>
    partial void OnTransportChanged(TrackerTransportState value)
    {
        switch (value)
        {
            case TrackerTransportState.Playing:
                _running.Start();
                break;

            case TrackerTransportState.Paused:
                _running.Stop();
                break;

            default:
                _running.Reset();
                Elapsed = TimeSpan.Zero;
                break;
        }
    }

    /// <summary>Typed notes are written into the pattern only while this is on.</summary>
    [ObservableProperty] private bool isRecording;

    /// <summary>
    /// A knob turned while the song plays is written into a lane only while this is on.
    /// </summary>
    /// <remarks>
    /// Its own switch rather than the one above, because they arm two different hands. Typing a
    /// note is deliberate and a controller nudged on a desk is not, and a person mixing while a
    /// song loops would otherwise be editing it by leaning on the furniture.
    /// </remarks>
    [ObservableProperty] private bool isAutomating;

    /// <summary>
    /// The song's own watch: whether anything in it is off disc, and what put it there.
    /// </summary>
    /// <remarks>
    /// One object rather than a flag here, because a flag can only ever answer that something
    /// happened. Thirty edits say what they were and they all say it to this, so the song can be
    /// asked why it is unsaved rather than only whether it is.
    ///
    /// The File button and the two lines in its menu, green on Save and warm on Cancel changes, are told when
    /// it really moves rather than on every edit, or a fader dragged across its range would
    /// rebuild them a hundred times.
    /// </remarks>
    public Tracker.Interfaces.ISongWatch Watch { get; } = new Tracker.SongWatch();

    /// <summary>Set by every edit, cleared by a save. Nothing here is on disk until then.</summary>
    private bool IsDirty
    {
        get => Watch.Unsaved;
        set
        {
            if (value) Watch.Changed(Watch.Because.Length > 0 ? Watch.Because : "an edit");
            else Watch.Saved();
        }
    }

    /// <summary>The switch and the recorder are one thing said twice, so they are kept in step.</summary>
    /// <remarks>
    /// Disarming ends the pass as well as stopping it. Otherwise a knob touched after it was
    /// switched off and on again would go on adding to the step the earlier pass took, and one
    /// undo would take back two sessions of mixing.
    /// </remarks>
    partial void OnIsAutomatingChanged(bool value)
    {
        Automation.Armed = value;

        if (!value) Automation.Stopped();
    }

    /// <summary>Pattern by default: most editing is done against a single looping pattern.</summary>
    /// <summary>
    /// Whether this song plays its order or loops the one pattern, which is the song's own.
    /// </summary>
    /// <remarks>
    /// A song setting like the tempo, not a preference like the loop switch beside it, so
    /// changing it is an edit: undoable, and it makes the song want saving. A song that is
    /// finished plays as a song and one being worked on loops the pattern in hand, and which of
    /// those it is, is a fact about where the work has got to rather than about the desk.
    ///
    /// The transport is told at once, so a pass already running answers it at the end of the
    /// pattern rather than at the end of the pass.
    /// </remarks>
    public TrackerPlayMode PlayMode
    {
        get => Song.PlayMode;
        set
        {
            if (Song.PlayMode == value) return;

            Changing("the play mode");

            Song.PlayMode = value;
            _player.Mode = value;

            OnPropertyChanged();
            MarkDirty("the play mode");

            NeighboursMoved();
        }
    }

    /// <summary>
    /// The octave notes are typed and auditioned at, which is the song's and not the view's.
    /// </summary>
    [ObservableProperty] private int octave = 4;

    /// <summary>The lowest and highest the octave goes, which is what the field beside it allows.</summary>
    /// <remarks>
    /// Said here as well as in the layout because the keyboard reaches it too now, and a limit
    /// written in one place and enforced in another is how the two come to disagree.
    /// </remarks>
    public const int LeastOctave = 0;

    /// <inheritdoc cref="LeastOctave"/>
    public const int MostOctave = 9;

    /// <summary>
    /// Moves the octave a step, which is what the keyboard's own octave keys do.
    /// </summary>
    /// <remarks>
    /// **A part is typed with both hands on the letter rows**, so the octave has to be reachable
    /// without going to the mouse: a phrase that crosses an octave otherwise means stopping,
    /// reaching for the field in the bar, and finding the place in the music again. Every tracker
    /// has this and this one had nothing at all, which is a gap nobody could see because there
    /// was no key that did the wrong thing.
    ///
    /// Held at the ends rather than coming round. An octave that wrapped from nine to nought
    /// would put a part eight octaves out for one keystroke too many, and the note is written as
    /// soon as it is typed.
    /// </remarks>
    /// <param name="by">How far, which is one either way.</param>
    public void StepOctave(int by) =>
        Octave = Math.Clamp(Octave + by, LeastOctave, MostOctave);

    /// <summary>
    /// The octave is the song's, not the view's: a song reopens where it was left, and every
    /// instrument panel reads the same number rather than keeping one of its own.
    /// </summary>
    partial void OnOctaveChanged(int value)
    {
        if (Song.KeyboardOctave == value) return;

        Song.KeyboardOctave = value;

        if (!_followingOctave) MarkDirty("the keyboard octave");
    }

    /// <summary>True while the octave is chasing a note rather than being set by hand.</summary>
    private bool _followingOctave;

    /// <inheritdoc/>
    /// <remarks>
    /// Done by setting the same property a hand would, with <see cref="_followingOctave"/> up,
    /// rather than by a second path into the song: two ways of moving one number is how they
    /// come to disagree. The flag is what <c>OnOctaveChanged</c> reads to decide whether
    /// the song has been edited or has merely been kept up.
    /// </remarks>
    public void FollowOctave(int octave)
    {
        if (Octave == octave) return;

        _followingOctave = true;

        try
        {
            Octave = octave;
        }
        finally
        {
            _followingOctave = false;
        }
    }
    /// <summary>
    /// Which instrument is picked out in the list beside the pattern.
    /// </summary>
    /// <remarks>
    /// About the list and not about the sound: what a new track would be given, and what the
    /// rack is showing. What a track plays is the track's own instrument. The tracker answered
    /// the first question with this one whenever a track had none of its own, so the keyboard
    /// sounded an instrument the track had not got and the status bar named it.
    /// </remarks>
    [ObservableProperty] private int selectedInstrument;

    /// <summary>How far the caret drops after a note is typed, in lines.</summary>
    [ObservableProperty] private int editStep = 1;

    /// <summary>The line under the tracker page, saying what just happened.</summary>
    [ObservableProperty] private string status = "Ready";

    /// <summary>What the song is called, which is <see cref="Unnamed"/> until it is saved.</summary>
    [ObservableProperty] private string songName = Unnamed;

    /// <summary>The song's instruments, as rows: the list beside the pattern.</summary>
    public ObservableCollection<InstrumentSlot> Instruments { get; } = new();

    /// <summary>One channel strip per track, for the MIXER page.</summary>
    public ObservableCollection<TrackStripViewModel> Strips { get; } = new();

    /// <summary>
    /// The whole mix, after every track: a level, a place and one effect the song goes through.
    /// </summary>
    /// <remarks>
    /// Its own property rather than the last of <see cref="Strips"/>, because everything that
    /// walks the strips means the tracks: the meters, the surface's eight faders, the mix that
    /// is written down. A master on the end of that list would be found by all of them and be
    /// wrong in each.
    /// </remarks>
    [ObservableProperty] private TrackStripViewModel? masterStrip;

    /// <summary>
    /// The machine picked out on the rack, which is where an instrument added to this song
    /// comes from.
    /// </summary>
    /// <remarks>
    /// A machine on the rack or a plugin on this computer, since to a track those are one
    /// question. What goes into the song is a copy of its own either way. See
    /// <see cref="AddInstrumentCommand"/>.
    /// </remarks>
    [ObservableProperty] private Records.InstrumentChoice? pickedMachine;

    /// <summary>The order, as rows: which pattern is played at each slot, in words.</summary>
    public ObservableCollection<OrderSlot> OrderEntries { get; } = new();

    /// <summary>Every song on the shelf, which is what the open dialog is narrowed from.</summary>
    public ObservableCollection<SongFile> SavedSongs { get; } = new();

    /// <summary>
    /// The songs the open dialog shows: what is saved, narrowed by what has been typed.
    /// </summary>
    /// <remarks>
    /// Its own list rather than a filter on the one above, because the one above is what there
    /// is and this is what you are looking at. Deleting from the dialog acts on a song, not on
    /// a row, so the two never have to agree about anything but which songs exist.
    /// </remarks>
    public ObservableCollection<SongFile> ShownSongs { get; } = new();

    /// <summary>Part of a song's name to look for, or empty to look for nothing in particular.</summary>
    /// <remarks>
    /// The name and not the note under it. A note is what a song is about and a name is what it
    /// is called, and somebody opening a song is looking for the one they named.
    /// </remarks>
    [ObservableProperty] private string songSearch = "";

    /// <summary>Typing narrows the list as it is typed, so nothing has to be pressed.</summary>
    partial void OnSongSearchChanged(string value) => RestockSongs();

    /// <summary>True when there are songs but none of them match what was typed.</summary>
    /// <remarks>
    /// Told apart from having no songs at all, because an empty list means two different things
    /// and only one of them is worth doing something about.
    /// </remarks>
    public bool NoSongsFound => SavedSongs.Count > 0 && ShownSongs.Count == 0;

    /// <summary>The row picked out in the open dialog, which is what Open and Delete act on.</summary>
    [ObservableProperty] private SongFile? selectedSongFile;

    /// <summary>
    /// Builds a tracker on an audio engine and a rack, with nothing open but an empty song.
    /// </summary>
    /// <remarks>
    /// Everything after the rack is optional so the whole class can be made in a test with no
    /// settings file, no plugin library and no waveform service: those are the four things that
    /// would otherwise need a running application behind them.
    ///
    /// The order the pieces are built in matters, and in one place it has already cost a bug.
    ///
    /// <see cref="IPatternEdit.Watching"/> is pointed at the history here rather than by
    /// <see cref="PatternEdit"/> itself, because a history belongs to the thing being edited
    /// and a pattern has never heard of one. Every edit to any pattern goes through that class
    /// and tells the history before it happens, which is what makes an edit added later
    /// undoable without anybody remembering to hook it up.
    ///
    /// The master's chain is its own <see cref="PluginChainViewModel"/> rather than the one
    /// under the pattern, because that one follows the cursor and the master is not a track the
    /// cursor can be in: pointing it there would mean losing it the moment you touched an arrow
    /// key. Its target is set once and never again, unlike a track's, since it is always about
    /// the same strip.
    ///
    /// The two preferences are assigned to their backing fields rather than to the properties,
    /// deliberately: this is what was saved, not a change to save again.
    ///
    /// The automation recorder and the two chain history hooks are wired after the player
    /// because they read it. A lane written into is a pattern edit like any other and goes
    /// through the same history, one step per lane per pass. A chain about to change captures
    /// what is really loaded onto the song first, because a step has to hold that rather than
    /// whatever the song was last told, and the song's record of the chains is otherwise only
    /// refreshed at particular moments.
    ///
    /// The sample rate is settled before anything can sound, since it cannot move once the
    /// engine is built.
    ///
    /// <see cref="CurrentPattern"/> is set through the property and not through the field.
    /// Setting the field is what the generated setter does plus nothing, and the plus nothing
    /// is the part that subscribes to the pattern's own change event. Assigned directly, the
    /// song the application starts on never heard about its own edits: typing a note into it
    /// left the song looking saved, the Save button unmarked, and nothing in the log to say so.
    /// Every song opened afterwards went through the property and was fine, which is exactly
    /// why it survived. Worth remembering as a shape: a backing field assignment skips exactly
    /// the part that was worth having.
    /// </remarks>
    /// <param name="audio">The one engine, shared with the pads rather than opened again.</param>
    /// <param name="rack">Where a sound starts, which is not where a song's instruments live.</param>
    /// <param name="recordings">The shelf of takes, shared with RECORD rather than copied.</param>
    /// <param name="settings">
    /// The settings block the handful of preferences here live in. Null in a test, where there
    /// is nothing to keep them in and nothing reading them.
    /// </param>
    /// <param name="hints">
    /// The one clock every piece of deferred work in the application hangs off, which here is the
    /// rescue copy kept while a song is dirty. One of its own in a test.
    /// </param>
    /// <param name="plugins">The plugin library, shared with the pads. One is made if none is given.</param>
    /// <param name="effects">What effects of ours this installation has, for the chains.</param>
    /// <param name="front">
    /// Where a face opened off one of these chains says it is in front, so a knob pointed at one
    /// of ours reaches the box you are looking at. Nothing in a test, and then a link on one of
    /// ours is looked for on the track you are working on, as it always was.
    /// </param>
    /// <param name="waveforms">What draws a recording's shape. Null draws a flat line.</param>
    /// <param name="machines">
    /// The machines this run has, the one instance everything shares. Required rather than
    /// defaulted: a fresh one is empty, so a default would draw blank panels and report every
    /// machine missing, without an error anywhere to say why.
    /// </param>
    public TrackerViewModel(
        IAudioEngine audio,
        SoundMachineRack rack,
        ObservableCollection<Recording> recordings,
        ISoundMachineProjects machines,
        Config.Interfaces.ISettingsBlock? settings = null,
        Hints.Interfaces.IHintClock? hints = null,
        PluginLibraryViewModel? plugins = null,
        IWaveformService? waveforms = null,
        SoundDevices.SoundEffects.Interfaces.ISoundEffectProjects? effects = null,
        ISoundEffectInFront? front = null)
    {
        _machines = machines;
        Ours = effects;
        _waveforms = waveforms;

        Edits.Watching = History.Taking;

        _settings = settings;
        _config = settings?.Config;

        var config = _config;

        Features = new FeatureSwitchesViewModel(new Config.Features(config, () => settings?.Moved()));
        Features.Switches.Changed += FeatureMoved;

        Plugins = plugins ?? new PluginLibraryViewModel();
        TrackEffect = new PluginChainViewModel(Plugins, Ours, front: front) { Features = Features.Switches };
        TrackEffect.Changed += () => MarkDirty("a track's effects");

        MasterEffect = new PluginChainViewModel(Plugins, Ours, front: front)
        {
            Nothing = "No effect across the mix yet.",
            Features = Features.Switches
        };

        MasterEffect.Changed += () => MarkDirty("the master's effects");

        ignoreVelocity = config?.IgnoreKeyVelocity ?? false;
        typedVelocity = config?.TypedVelocity ?? false;
        recordNoteOffs = config?.RecordNoteOffs ?? false;

        _player = new TrackerPlayer(audio, machines, effects) { Features = Features.Switches };

        _out = new Midi.PortPlays(() => _player.MidiOut, () => Song.Mix, () => _cursorTrack);

        _player.UseSampleRate(config?.EngineSampleRate ?? Audio.TrackerOutput.FollowDevice);

        _player.UseSizes(new Audio.AudioDefaults().Chosen(new Audio.Records.AudioSizes(
            config?.OutputBufferSize ?? 0,
            config?.OutputUpdatePeriodMs ?? 0,
            config?.OutputUpdateThreads ?? 0)));

        _player.UseRenderAhead(new Audio.AudioDefaults().Cushion(config?.RenderAheadMs ?? AppConfig.FollowsRecommendation));

        Automation = new AutomationRecorder(
            () => Song,
            () => Transport == TrackerTransportState.Playing,
            () => _player.Position,
            () => FocusedTrack,
            work => Dispatcher.UIThread.Post(work),
            Features.Switches)
        {
            Taking = History.Taking,
            Changing = Changing,
            Dirtied = () =>
            {
                MarkDirty("automation");
                LanesCounted();
            }
        };

        TrackEffect.Changing += () =>
        {
            _player.CaptureChains(Song);

            Changing("a plugin on a track");
        };

        MasterEffect.Changing += () =>
        {
            _player.CaptureChains(Song);

            Changing("a plugin on the master");
        };

        MasterEffect.Target = new TrackPluginTarget(_player, TrackerPlayer.MasterStrip);

        _store = new SongStore();
        _rack = rack;
        Missing = new MissingSoundMachines(rack: _rack);
        _recordings = recordings;

        song = Song.CreateDefault();
        _player.Use(song);

        CurrentPattern = song.Patterns[0];

        _meters = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _meters.Tick += (_, _) => ReadMeters();

        Watch.Moved += () =>
        {
            OnPropertyChanged(nameof(NeedsSaving));
            OnPropertyChanged(nameof(CanRevertSong));
        };

        _keeping = (hints ?? new Hints.HintClock()).Gathered(
            "the song's rescue copy",
            TimeSpan.FromSeconds(KeepSeconds),
            TimeSpan.FromSeconds(KeepSeconds),
            () => Dispatcher.UIThread.Post(Keep));

        Recovered = LookForRecovered();

        _player.PositionChanged += OnPositionChanged;
        _player.StateChanged += OnPlayerStateChanged;
        _player.TempoMoved += (_, _) => Dispatcher.UIThread.Post(TempoShown);
        _player.InstrumentStarted += _ => Dispatcher.UIThread.Post(LanesMoved);
        _player.Stopped += OnPlayerStopped;

        RefreshOrder();
        RefreshSavedSongs();
        RefreshRack();
        RefreshStrips();

        FollowCursorTrack();
    }

    /// <summary>
    /// The tempo, in beats a minute, which belongs to the song rather than to the transport.
    /// </summary>
    /// <remarks>
    /// Announced to the history before it moves, so a tempo dragged across its range is one
    /// step rather than a hundred: steps are gathered by what they say they are about and when
    /// they happened.
    /// </remarks>
    public double Bpm
    {
        get => Song.Bpm;
        set
        {
            if (Math.Abs(Song.Bpm - value) < 0.001) return;
        Changing("the tempo");

            Song.Bpm = Math.Clamp(value, TrackerTiming.MinBpm, TrackerTiming.MaxBpm);

            /* The plugins hear it at once, whether or not the transport is rolling: a plugin
               whose rate is in note lengths has to be told before the next block, not when the
               song is next started. */
            SongClock.Tempo(Song.Timing.ClampedBpm);

            OnPropertyChanged();
            TempoShown();
            MarkDirty("the tempo");
        }
    }

    /// <summary>
    /// The tempo the box above the pattern shows: the one the song is playing at while it plays,
    /// so a tempo lane is seen moving it, and the song's own otherwise. Typing into it sets the
    /// song's own.
    /// </summary>
    /// <remarks>
    /// While a lane is driving the tempo, what is typed is saved with the song and the box goes on
    /// showing the lane, since the lane is what is playing; stopped, it shows what was typed.
    /// </remarks>
    public double ShownBpm
    {
        get => _player.IsPlaying ? _player.PlayingBpm : Bpm;
        set => Bpm = value;
    }

    /// <summary>Whether the song is playing at a tempo other than its own, which the box says in its colour.</summary>
    public bool TempoMoving => _player.IsPlaying && Math.Abs(_player.PlayingBpm - Song.Timing.ClampedBpm) >= 0.001;

    /// <summary>
    /// Says the box's tempo and its colour may have moved, and so may the reading on the song
    /// master's lane panel when it is showing the tempo.
    /// </summary>
    private void TempoShown()
    {
        OnPropertyChanged(nameof(ShownBpm));
        OnPropertyChanged(nameof(TempoMoving));

        MixerLanes?.Chosen?.Reread();
    }

    /// <summary>The song's tempo lane in beats a minute.</summary>
    private readonly ITempoPoints _tempo = new TempoPoints();

    /// <summary>The song's tempo points along the whole song; none for a song at one tempo.</summary>
    [ObservableProperty] private IReadOnlyList<TempoPoint> tempoPoints = Array.Empty<TempoPoint>();

    /// <summary>Whether the tempo stays at each point until the next, rather than moving towards it.</summary>
    [ObservableProperty] private bool tempoHolds;

    /// <summary>
    /// The points that fall in the slot being worked on, on that pattern's own lines, or nothing
    /// where the whole song has none.
    /// </summary>
    [ObservableProperty] private IReadOnlyList<TempoPoint>? tempoHere;

    /// <summary>
    /// Reads the tempo lane again for the pages that draw it, and says nothing where it is the same.
    /// </summary>
    /// <remarks>
    /// Asked after every edit, since moving a pattern along the song moves its tempo as much as
    /// dragging a point does. With the song's automation switched off no lane is played, so there
    /// is none to show.
    /// </remarks>
    private void ReadTempo()
    {
        var points = Features.SongAutomation ? _tempo.Of(Song) : Array.Empty<TempoPoint>();

        if (!points.SequenceEqual(TempoPoints)) TempoPoints = points;

        TempoHolds = Song.Tempo?.Play == AutomationPlay.Points;

        int start = Song.LineOf(OrderIndex, 0), lines = CurrentPattern?.Lines ?? 0;
        var here = points.Count == 0 ? null : points.Where(point => point.Line >= start && point.Line < start + lines)
            .Select(point => point with { Line = point.Line - start }).ToArray();

        if (here is null || TempoHere is null || !here.SequenceEqual(TempoHere)) TempoHere = here;
    }

    /// <summary>Puts a point in the song's tempo at the tempo it has there, to be moved from there.</summary>
    /// <param name="line">The line, counted along the song.</param>
    public void AddTempo(int line)
    {
        if (line < 0 || line >= Song.TotalLines || TempoPoints.Any(point => point.Line == line)) return;

        Changing("a tempo point");
        _tempo.Add(Song, line);
        TempoEdited();
    }

    /// <summary>Moves a point of the song's tempo.</summary>
    /// <param name="from">The line it is on.</param>
    /// <param name="to">The line it goes to.</param>
    /// <param name="bpm">Its tempo.</param>
    /// <param name="begins">Whether this is the start of a drag, which is one step of undo.</param>
    /// <returns>The line it is on now, or -1 where there was no point.</returns>
    public int MoveTempo(int from, int to, double bpm, bool begins)
    {
        if (TempoPoints.All(point => point.Line != from)) return -1;

        if (begins) Changing("moving a tempo point");

        int at = _tempo.Move(Song, from, to, bpm);
        TempoEdited();

        return at;
    }

    /// <summary>Takes a point out of the song's tempo.</summary>
    /// <param name="line">The line it is on.</param>
    public void RemoveTempo(int line)
    {
        if (TempoPoints.All(point => point.Line != line)) return;

        Changing("taking a tempo point out");
        _tempo.Remove(Song, line);
        TempoEdited();
    }

    /// <summary>The tempo lane was changed here: the mixer's picture of it follows.</summary>
    private void TempoEdited()
    {
        MarkDirty("a tempo");
        LanesMoved();
        TempoShown();
    }

    /// <summary>
    /// How many rows make a beat, which is what the pattern's stripes are drawn from.
    /// </summary>
    /// <remarks>
    /// Clamped to what the timing allows rather than refused, so a number typed into the box
    /// lands somewhere sensible instead of doing nothing.
    /// </remarks>
    public int LinesPerBeat
    {
        get => Song.LinesPerBeat;
        set
        {
            if (Song.LinesPerBeat == value) return;

            Changing("lines per beat");

            Song.LinesPerBeat = Math.Clamp(value, TrackerTiming.MinLinesPerBeat, TrackerTiming.MaxLinesPerBeat);
            OnPropertyChanged();
            OnPropertyChanged(nameof(QuantizeChoices));
            MarkDirty("lines per beat");
        }
    }

    /// <summary>
    /// How many tracks the song has, which is an edit like any other: adding one and taking it
    /// back is undoable.
    /// </summary>
    /// <remarks>
    /// The work is in <see cref="SetTrackCount"/>, because changing it moves the mixer, the
    /// cursor and every pattern at once.
    /// </remarks>
    public int TrackCount
    {
        get => Song.TrackCount;
        set => SetTrackCount(value);
    }

    /// <summary>The fewest tracks a song can have, for the box that sets the number.</summary>
    public int MinTrackCount => Song.MinTrackCount;

    /// <summary>And the most, which is also what bounds anything indexed by track.</summary>
    public int MaxTrackCount => Song.MaxTrackCount;

    /// <summary>The track the cursor is in, for the header to pick out.</summary>
    public int SelectedTrack => Cursor.Track;

    /// <summary>
    /// Which keys are down, handed to every panel this page opens.
    /// </summary>
    /// <remarks>
    /// The application's one monitor of the notes. Held here rather than looked up, because an
    /// instrument's window is built by this and there is nowhere else for it to come from.
    /// </remarks>
    public Midi.Interfaces.IMidiMonitor? MidiKeys { get; set; }

    /// <summary>RECORD's wave editor, handed to every instrument window this opens, for a pad's wave.</summary>
    public IWaveEditing? Waves { get; set; }

    /// <summary>The clock is running and the pattern is moving under the cursor.</summary>
    public bool IsPlaying => Transport == TrackerTransportState.Playing;

    /// <summary>Held at a line: still somewhere, rather than back at the beginning.</summary>
    public bool IsPaused => Transport == TrackerTransportState.Paused;

    /// <summary>Nothing is running, which is not the same as nothing sounding: a tail outlives a stop.</summary>
    public bool IsStopped => Transport == TrackerTransportState.Stopped;

    /// <summary>Pause only means anything while something is running.</summary>
    public bool CanPause => Transport == TrackerTransportState.Playing;

    /// <summary>
    /// True while there is work that is not on disc, which is what the Save button reads.
    /// </summary>
    /// <remarks>
    /// Shown by the Save button warming rather than by a star after its label. A star is a
    /// character somebody has to know the meaning of, and it moves the button's width when it
    /// comes and goes; a colour is read without being decoded and from further away.
    /// </remarks>
    public bool NeedsSaving => IsDirty;

    /// <summary>The two things the play button can walk through.</summary>
    public TrackerPlayMode[] PlayModes { get; } = { TrackerPlayMode.Pattern, TrackerPlayMode.Song };

    /// <summary>
    /// The song, as the transport at the top of the window sees it. Running means sounding or
    /// held at a line; armed for typing is not running, since nothing is being heard.
    /// </summary>
    bool ITransportDeck.IsRunning => Transport != TrackerTransportState.Stopped;

    /// <inheritdoc/>
    /// <remarks>A song can always be typed into, so the button is never dead here.</remarks>
    bool ITransportDeck.CanRecord => true;

    /// <inheritdoc/>
    /// <remarks>And can always be played, even when every pattern in it is empty.</remarks>
    bool ITransportDeck.CanPlay => true;

    /// <inheritdoc/>
    /// <remarks>
    /// Arming for typing rather than starting a recording: what the tracker records is
    /// keystrokes into a pattern, not audio.
    /// </remarks>
    /// <remarks>
    /// Both presses, since on this page record is an arm rather than a take: the first arms the
    /// pattern for note entry and the second disarms it. Stopping the transport is a different
    /// act and deliberately leaves the arm alone, which is why a key that reached for Stop here
    /// armed the track and could never disarm it.
    /// </remarks>
    void ITransportDeck.Record() => IsRecording = !IsRecording;

    /// <inheritdoc/>
    /// <remarks>
    /// A play while the song is already playing does nothing. A device with its transport sent
    /// in two dialects says play twice for one press, a realtime Start and machine control Play
    /// back to back, and the second one started the song again from the top a few milliseconds
    /// into the first. Asked of the player rather than of <see cref="Transport"/>, which is
    /// posted to the drawing thread and has not arrived by the time the second message has.
    /// The page's own Play button does not come through here and still starts again.
    /// </remarks>
    void ITransportDeck.Play()
    {
        if (_player.IsPlaying) return;

        Play();
    }

    /// <inheritdoc/>
    void ITransportDeck.Pause() => Pause();

    /// <inheritdoc/>
    void ITransportDeck.Stop() => Stop();

    /// <summary>Starts the pattern or the song, whichever mode is set. Always enabled.</summary>
    public IRelayCommand PlayCommand => new RelayCommand(Play);

    /// <summary>Holds where it is, so play carries on from there. Always enabled; a pause with
    /// nothing running does nothing rather than being refused.</summary>
    public IRelayCommand PauseCommand => new RelayCommand(Pause);

    /// <summary>Stops and goes back to the top of the pattern. Always enabled.</summary>
    public IRelayCommand StopCommand => new RelayCommand(Stop);

    /// <summary>Arms and disarms typing into the pattern. Always enabled.</summary>
    public IRelayCommand ToggleRecordCommand => new RelayCommand(() => IsRecording = !IsRecording);

    /// <summary>Adds a pattern to the song and a slot at the end of the order. Always enabled.</summary>
    public IRelayCommand AddPatternCommand => new RelayCommand(AddPattern);

    /// <summary>Takes the picked slot out of the order, leaving the pattern itself alone.</summary>
    public IRelayCommand RemoveOrderEntryCommand => new RelayCommand(RemoveOrderEntry);

    /// <summary>Copies the pattern this slot plays, and puts the copy in the order after it.</summary>
    public IRelayCommand CopyPatternCommand => new RelayCommand(CopyPattern);

    /// <summary>Plays this slot's pattern again, in a slot of its own after it.</summary>
    public IRelayCommand<int> RepeatPatternCommand => new RelayCommand<int>(RepeatPattern);

    /// <summary>
    /// How many more times the menu offers to play a pattern.
    /// </summary>
    /// <remarks>
    /// Written out rather than a number to type, because repeating a part is a musical decision
    /// with a handful of answers: once more, a pair, a four bar phrase, eight, sixteen. Anything
    /// else is a second visit to the menu, which is cheaper than a dialog for the case nobody
    /// has.
    /// </remarks>
    public int[] RepeatCounts { get; } = { 1, 2, 4, 8, 16 };

    /// <summary>How many times a slot can play its pattern, for the slot's menu.</summary>
    public RepeatChoice[] SlotTimes { get; } =
        new[] { 1, 2, 3, 4, 6, 8, 12, 16 }.Select(t => new RepeatChoice(t, t == 1 ? "Once" : "\u00d7" + t)).ToArray();

    /// <summary>How many times a stretch of lines can play on each pass, for the pattern's menu.</summary>
    public RepeatChoice[] StretchTimes { get; } =
        new[] { 2, 3, 4, 6, 8, 12, 16 }.Select(t => new RepeatChoice(t, "\u00d7" + t)).ToArray();

    /// <summary>Sets how many times the slot under the cursor plays its pattern.</summary>
    public IRelayCommand<int> RepeatSlotCommand => new RelayCommand<int>(times => RepeatSlot(OrderIndex, times));

    /// <summary>
    /// Makes the lines selected in the pattern go round so many times on each pass of the slot
    /// playing it, which is the old trackers' pattern loop set on the slot.
    /// </summary>
    /// <remarks>
    /// The lines are the whole row whichever track they were selected on, so a stretch that shares
    /// a line with one already on the slot is refused, and says which one is in the way; the same
    /// lines again change how many times they go round.
    /// </remarks>
    public IRelayCommand<int> LoopLinesCommand => new RelayCommand<int>(times =>
    {
        if (HasSelection) LoopLines(OrderIndex, Selection.FirstLine, Selection.LastLine, times);
    });

    /// <summary>Makes lines of a slot go round so many times on each pass, by the same rules.</summary>
    /// <param name="slot">Which slot of the order.</param>
    /// <param name="first">The first of the lines.</param>
    /// <param name="last">The last of them.</param>
    /// <param name="times">How many times they play, twice at the least.</param>
    public void LoopLines(int slot, int first, int last, int times)
    {
        if (Song.Order.Count == 0) return;

        int at = Math.Clamp(slot, 0, Song.Order.Count - 1);
        int lines = Song.PatternAt(at)?.Lines ?? 0;
        var wanted = new LineLoop(first, last, Math.Clamp(times, 2, Song.MaxRepeats));

        var held = Song.RepeatAt(at);
        held.WithLoop(wanted, lines, out var blocking);

        if (last > held.LastLine(lines))
        {
            Status = $"Slot {at:00} stops after line {held.LastLine(lines):00}, so lines past it never play";
            return;
        }

        if (blocking != null)
        {
            Status = $"Lines {first:00} to {last:00} share lines with the loop "
                     + $"{blocking.From:00} to {blocking.To:00} already on slot {at:00}";
            return;
        }

        Repeat("looping lines", repeat => repeat.WithLoop(wanted, lines, out _), at);
    }

    /// <summary>Takes off every stretch on the slot that shares a line with the lines selected.</summary>
    public IRelayCommand UnloopLinesCommand => new RelayCommand(() =>
    {
        if (HasSelection) UnloopLines(OrderIndex, Selection.FirstLine, Selection.LastLine);
    });

    /// <summary>Takes off every stretch on a slot that shares a line with the lines given.</summary>
    /// <param name="slot">Which slot of the order.</param>
    /// <param name="first">The first of the lines.</param>
    /// <param name="last">The last of them.</param>
    public void UnloopLines(int slot, int first, int last)
    {
        int lines = Song.PatternAt(slot)?.Lines ?? 0;

        Repeat("unlooping lines", repeat => repeat.WithoutLoopsIn(first, last, lines), slot);
    }

    /// <summary>Sets how many times a slot plays its pattern.</summary>
    /// <param name="slot">Which slot of the order.</param>
    /// <param name="times">How many times.</param>
    public void RepeatSlot(int slot, int times) =>
        Repeat("repeating a slot", repeat => repeat with { Times = Math.Clamp(times, 1, Song.MaxRepeats) }, slot);

    /// <summary>Puts a slot back to playing its pattern once, straight through.</summary>
    /// <param name="slot">Which slot of the order.</param>
    public void ClearRepeats(int slot) => Repeat("clearing a slot's repeats", _ => SlotRepeat.None, slot);

    /// <summary>Takes one loop of lines off the slot it is on, which is the red cross on its line.</summary>
    public IRelayCommand<StretchRow?> RemoveStretchCommand => new RelayCommand<StretchRow?>(row =>
    {
        if (row != null) UnloopLines(row.Slot, row.Loop.From, row.Loop.To);
    });

    /// <summary>Puts the slot under the cursor back to playing its pattern once, straight through.</summary>
    public IRelayCommand ClearSlotRepeatCommand => new RelayCommand(() => ClearRepeats(OrderIndex));

    /// <summary>
    /// Changes what the slot under the cursor does about repeating, as one step of undo, and says
    /// what it does now.
    /// </summary>
    /// <param name="what">What is being done, for undo and for the mark saying there is something unsaved.</param>
    /// <param name="change">The change, from what the slot did before.</param>
    /// <param name="slot">Which slot, the one under the cursor where nothing is said.</param>
    private void Repeat(string what, Func<SlotRepeat, SlotRepeat> change, int slot = -1)
    {
        if (Song.Order.Count == 0) return;

        int at = Math.Clamp(slot >= 0 ? slot : OrderIndex, 0, Song.Order.Count - 1);

        Changing(what);

        Song.SetRepeat(at, change(Song.RepeatAt(at)));

        RefreshOrder();
        MarkDirty(what);

        if (!IsPlaying) OrderIndex = at;

        string said = RepeatText(Song.RepeatAt(at));

        Status = said.Length == 0 ? $"Slot {at:00} plays once" : $"Slot {at:00}: {said}";
    }

    /// <summary>
    /// What a slot does about repeating, as short as the order list's row needs: times two, and a
    /// loop of lines thirty two to sixty three four times. Empty for playing once.
    /// </summary>
    /// <param name="repeat">What the slot does.</param>
    private static string RepeatText(SlotRepeat repeat)
    {
        var parts = new List<string>();

        if (repeat.Times > 1) parts.Add("\u00d7" + repeat.Times);

        if (BreakText(repeat) is { Length: > 0 } stops) parts.Add(stops);

        foreach (var loop in repeat.Lines()) parts.Add(new StretchRow(0, loop).Label);

        return string.Join(" ", parts);
    }

    /// <summary>Where a slot stops short of its pattern's end, as the order row says it; empty for the whole pattern.</summary>
    private static string BreakText(SlotRepeat repeat) =>
        repeat.Last >= 0 ? "to " + repeat.Last.ToString("00", CultureInfo.InvariantCulture) : "";

    /// <summary>
    /// Makes the slot playing this pattern stop after the line the cursor is on and go on to the
    /// next slot, which is the old trackers' pattern break set on the slot.
    /// </summary>
    /// <remarks>
    /// The slot under the cursor and not the pattern, so the same pattern can play whole in one
    /// slot and stop short in another. On the last line it is the whole pattern again. Loops of
    /// lines reaching past the new end go, since they could never come round.
    /// </remarks>
    public IRelayCommand EndSlotHereCommand => new RelayCommand(() =>
    {
        if (Song.Order.Count == 0) return;

        EndSlot(Math.Clamp(OrderIndex, 0, Song.Order.Count - 1), Cursor.Line);
    });

    /// <summary>Makes a slot stop after a line of its pattern, by the same rules.</summary>
    /// <param name="slot">Which slot of the order.</param>
    /// <param name="line">The last line it plays, or negative for all of them.</param>
    public void EndSlot(int slot, int line)
    {
        int lines = Song.PatternAt(slot)?.Lines ?? 0;

        Repeat(line < 0 ? "playing a whole pattern" : "ending a slot early", repeat => repeat.EndingAt(line, lines), slot);
    }

    /// <summary>Lets a slot play its whole pattern again, which is the red cross on its break.</summary>
    public IRelayCommand<int> PlayWholePatternCommand => new RelayCommand<int>(slot =>
    {
        if (slot >= 0 && slot < Song.Order.Count) EndSlot(slot, -1);
    });

    /// <summary>Points the picked slot at another pattern, named by its place in the song.</summary>
    public IRelayCommand<int> PlayPatternCommand => new RelayCommand<int>(PlayPattern);

    /// <summary>Takes the loop range off the order, leaving the song playing straight through.</summary>
    public IRelayCommand ClearLoopCommand => new RelayCommand(() => MarkLoop(Song.NoLoop, Song.NoLoop));

    /// <summary>True while the order has a loop range on it, for the menu that clears it.</summary>
    public bool HasLoop => Song.HasLoop;

    /// <summary>
    /// Marks a loop range over the order, or takes one off.
    /// </summary>
    /// <remarks>
    /// An edit of the song like any other: undoable, and it makes the song unsaved, since the
    /// range travels in the file. Drawn by dragging, so it arrives many times a second while a
    /// hand is moving; the history gathers by description and time the same as a fader does, so
    /// one drag is one step rather than one per row crossed.
    ///
    /// The transport is told nothing. It reads the range off the song when it works out where
    /// to go next, so a range drawn while something is playing is answered at the end of the
    /// slot it is on, with no jump.
    /// </remarks>
    /// <param name="from">One end, or <see cref="Song.NoLoop"/> to clear it.</param>
    /// <param name="to">The other end.</param>
    public void MarkLoop(int from, int to)
    {
        if (Song.LoopFrom == from && Song.LoopTo == to) return;

        Changing("the loop range");

        Song.SetLoop(from, to);

        RefreshOrder();
        MarkDirty("the loop range");

        OnPropertyChanged(nameof(HasLoop));

        Status = Song.HasLoop
            ? $"Looping slots {Song.LoopFirst:00} to {Song.LoopLast:00}"
            : "The order plays straight through";
    }

    /// <summary>
    /// Saves the song, asking for a name only if it has never had one.
    /// </summary>
    /// <remarks>
    /// Always enabled: saving a song with nothing to save is cheap and refusing it would mean
    /// explaining why the button is dead.
    /// </remarks>
    public IAsyncRelayCommand SaveCommand => new AsyncRelayCommand(SaveOrAsk);

    /// <summary>Saves under a name you give it, whether or not it already has one.</summary>
    public IAsyncRelayCommand SaveAsCommand => new AsyncRelayCommand(SaveAs);

    /// <summary>Shows the songs there are and opens the one picked.</summary>
    public IAsyncRelayCommand OpenSongCommand => new AsyncRelayCommand(OpenSong);

    /// <summary>Opens the song picked out in the list, without a dialog. Always enabled.</summary>
    public IRelayCommand LoadCommand => new RelayCommand(Load);

    /// <summary>Puts this song down and starts an empty one. Always enabled.</summary>
    public IRelayCommand NewSongCommand => new RelayCommand(NewSong);

    /// <summary>Reads the songs folder again, for a file that arrived from outside.</summary>
    public IRelayCommand RefreshSongsCommand => new RelayCommand(RefreshSavedSongs);

    /// <summary>
    /// Brings a song file from anywhere on the machine into the songs folder and picks it.
    /// </summary>
    /// <remarks>
    /// The other half of Pack, which wrote a song out to somewhere of your choosing and left no
    /// way of reading one back: a song could leave an installation and could not arrive at one,
    /// so a packed song carried to another machine was a file nothing would open.
    ///
    /// It is picked rather than opened, so the dialog it stands in behaves as it always did and
    /// the arriving song is where the eye already is. Opening it is then the same press it is for
    /// every other row, which is also what unpacks whatever it carried.
    /// </remarks>
    /// <param name="path">The file to bring in.</param>
    /// <returns>Whether it was read as a song and copied.</returns>
    public bool ImportSong(string path)
    {
        string? landed = _store.Import(path);

        if (landed == null) return false;

        RefreshSavedSongs();

        SelectedSongFile = SavedSongs.FirstOrDefault(f => _paths.Same(f.Path, landed));

        return true;
    }

    /// <summary>
    /// The songs on disc, for anything that has to ask them a question.
    /// </summary>
    /// <remarks>
    /// RECORD asks before deleting a take, because a song owns its instruments and a recording
    /// nothing on the rack uses can still be the sound of three songs.
    /// </remarks>
    public SongStore Songs => _store;

    /// <summary>Raised when opening a song put recordings on the shelf that were not there.</summary>
    public event EventHandler? RecordingsArrived;

    /// <summary>
    /// Puts down every plugin the song is holding, for going away to work somewhere else.
    /// </summary>
    /// <remarks>
    /// What is loaded is read back onto the song first, plugin windows included, exactly as
    /// saving does: a knob turned in Serum's own window and then a change of page would
    /// otherwise be a knob turned and lost, and nobody would connect the two.
    ///
    /// Not while it is playing. Leaving the page is not asking for the song to stop, and taking
    /// the plugins out from under a running pattern would be a bar of silence and a fright.
    /// </remarks>
    public void LetGoOfPlugins()
    {
        if (IsPlaying) return;

        _player.CaptureChains(Song);

        foreach (var box in _instrumentBoxes.Values) box.SyncPatch();

        CloseInstrumentBoxes();
        LetGoOfChains();

        _player.LetGoOfPlugins(Song);

        _pluginsPutDown = true;
    }

    /// <summary>And picks them up again, for coming back.</summary>
    /// <remarks>
    /// Only where they really were put down. Coming back to a song that went on playing finds
    /// every plugin still loaded, and picking them up again would start each one over in a new
    /// process, seconds apiece, under a running pattern. The chains are pointed again afterwards,
    /// since the rows were let go of with the plugins.
    /// </remarks>
    public void TakeUpPlugins()
    {
        if (!_pluginsPutDown) return;

        _pluginsPutDown = false;

        _player.TakeUpPlugins(Song);

        PointEffectSlot();
    }

    /// <summary>Whether <see cref="LetGoOfPlugins"/> put the song's plugins down and nothing has picked them up since.</summary>
    private bool _pluginsPutDown;

    /// <summary>
    /// The track a hardware control drives when its mapping does not name one.
    /// </summary>
    /// <remarks>
    /// An instrument's own window, when one is in front, and the cursor otherwise.
    ///
    /// The cursor is where you are working while you are working in the pattern, and that is
    /// most of the time. It stops being true the moment a panel is open in a window of its
    /// own: two of those on screen at once and the cursor is on neither of them, so a knob
    /// would drive whichever track the pattern last happened to be on while you look at
    /// something else entirely. A window brought to the front is as plain a statement of what
    /// you are working on as there is.
    /// </remarks>
    public int FocusedTrack => _panelTrack ?? Cursor.Track;

    /// <summary>The track whose panel is in front, or nothing when none is.</summary>
    private int? _panelTrack;

    /// <inheritdoc/>
    /// <remarks>Remembered in <see cref="_panelTrack"/>, which is what <see cref="FocusedTrack"/>
    /// prefers over the cursor while it holds anything.</remarks>
    public void PanelInFront(int track) => _panelTrack = track;

    /// <summary>
    /// A track was picked somewhere other than the pattern, which is the mixer.
    /// </summary>
    /// <remarks>
    /// Through the cursor rather than a second answer beside it, so there is one place that
    /// says which track you are on and the mixer, the pattern, the chain under it and the
    /// automation under that all agree without being told about each other. Coming back from the
    /// mixer leaves the cursor on the track you were mixing, which is where a hand would have
    /// put it anyway.
    ///
    /// A panel in front still wins, since that is a window somebody is looking at.
    /// </remarks>
    public void PickTrack(int track)
    {
        if (track == TrackerPlayer.MasterStrip || track == DeskStrip)
        {
            ShowMixerStrip(track);
            return;
        }

        if (track >= 0 && track < Song.TrackCount) ShowMixerStrip(track);

        if (track < 0 || track >= Song.TrackCount || track == Cursor.Track) return;

        Cursor = Cursor with { Track = track };
    }

    /// <summary>
    /// A row in the song's instrument list was clicked: the cursor goes to the track that
    /// instrument plays.
    /// </summary>
    /// <remarks>
    /// Through <see cref="PickTrack"/>, so it is the same move a click on the mixer makes. An
    /// instrument on no track leaves the cursor where it is, since there is nowhere it could
    /// mean.
    /// </remarks>
    public void PickInstrument(int instrument)
    {
        if (Song.InstrumentAt(instrument) == null) return;

        int track = _recorded.TrackOf(Song, instrument);
        if (track < 0) return;

        PickTrack(track);

        if (Song.IsAudio(track) && CurrentPattern?.Blocks.Where(block => block.Track == track && _recorded.Of(Song, block.Audio) == instrument)
                .Select(block => (int?)block.Line).Min() is { } line) Cursor = Cursor with { Line = line };
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Only when the one that left is the one that was in front. Closing the window behind the
    /// one you are using is not you leaving the one you are using.
    /// </remarks>
    public void PanelGone(int track)
    {
        if (_panelTrack == track) _panelTrack = null;
    }

    /// <summary>
    /// Which instrument a track plays, or nothing where it plays none.
    /// </summary>
    /// <remarks>
    /// Beside <see cref="MachineOn"/> rather than folded into it, because the two answer
    /// different questions: which machine decides what a parameter means, and the instrument is
    /// what may have said something about it of its own.
    /// </remarks>
    /// <param name="track">The track, counted from nought.</param>
    public TrackerInstrument? InstrumentOn(int track) =>
        Song.InstrumentAt(Song.GetTrackInstrument(track));

    /// <summary>
    /// The plugin a track plays as its instrument, once it has been started, or nothing when the
    /// track plays one of ours, plays nothing, or its plugin has not loaded yet.
    /// </summary>
    /// <param name="track">The track, counted from nought.</param>
    public Audio.Plugins.Interfaces.IPluginParameters? InstrumentPluginOn(int track) =>
        track >= 0 && track < Song.TrackCount && InstrumentOn(track)?.IsPlugin == true
            ? _player.PlayerOn(track)
            : null;

    /// <summary>Which machine a track plays, by its slot id, or nothing when it plays a plugin.</summary>
    public string MachineOn(int track)
    {
        var instrument = Song.InstrumentAt(Song.GetTrackInstrument(track));

        return instrument is null || instrument.IsPlugin ? "" : instrument.Machine.SlotId;
    }

    /// <summary>
    /// Where a track's machine keeps its settings, for something that wants to move one.
    /// </summary>
    /// <remarks>
    /// Through the track's own box, which is the same one the panel uses, so a knob turned by
    /// hand and a knob turned from a controller are turning the one thing. Built if it has not
    /// been opened yet: a controller works whether or not the panel is on screen, and the panel
    /// showing the change afterwards is the same object having been moved.
    /// </remarks>
    public IPanelValues? MachineValuesOn(int track) =>
        InstrumentBoxFor(track)?.Designer?.Editor?.Values;

    /// <summary>
    /// What is inserted on a strip, the master included, for something that wants to move one
    /// of their knobs.
    /// </summary>
    /// <remarks>
    /// The master answers here because its chain is a chain like any other; it is only the
    /// tracks that have to be counted, and it is not one of them.
    /// </remarks>
    public Audio.Plugins.PluginChain? InsertsOn(int track) =>
        track == TrackerPlayer.MasterStrip || (track >= 0 && track < Song.TrackCount)
            ? _player.ChainFor(track)
            : null;


    /// <summary>
    /// Throws away the song that is open, as it stands on disc. What is on the screen stays
    /// there, unsaved, so a delete by mistake costs a save rather than the work.
    /// </summary>
    public IAsyncRelayCommand DeleteSongCommand => new AsyncRelayCommand(DeleteSong);

    /// <summary>
    /// What the song says about itself, for the bar to show beside its name.
    /// </summary>
    /// <remarks>
    /// Read through here rather than bound straight to the song, because a song is a plain
    /// object and says nothing when one of its fields changes. This is the one that is told.
    /// </remarks>
    public string SongDescription => Song.Description;

    /// <summary>
    /// True when there is something to go back from, whether or not it was ever written down.
    /// </summary>
    /// <remarks>
    /// **A song that has never been saved has somewhere to go back to as much as one that has**,
    /// and it used to be refused on the reasoning that there was no file to read. That reasoning
    /// was about where the answer comes from rather than about whether there is one: a song
    /// nobody has written down began as an empty song this session made, and going back to it is
    /// exactly what cancelling means. What it looked like from a chair is a mixer fader moved,
    /// Save lighting up to say so, and the button beside it that undoes exactly that sitting
    /// grey.
    ///
    /// The other half still matters: a song with nothing changed has nothing to lose, so the
    /// button is dead rather than a thing that looks like it might do something.
    /// </remarks>
    public bool CanRevertSong => IsDirty;

    /// <summary>
    /// Throws away everything since the last save and reads the song back off disc.
    /// </summary>
    /// <remarks>
    /// Asked first, because this is the one button on the bar that destroys work and cannot be
    /// undone: the history goes with the song, which is the point of it.
    ///
    /// Read from the file rather than kept in memory. What is on disc is what the song is, and
    /// holding a copy of the last save in memory would be a second answer to that question and
    /// a chance for the two to disagree.
    /// </remarks>
    public IAsyncRelayCommand RevertSongCommand => new AsyncRelayCommand(RevertSong);

    /// <summary>
    /// Asks, then reads the song back off disc and pours it into the one that is open.
    /// </summary>
    /// <remarks>
    /// A song that will not read is reported and nothing is changed, rather than the open song
    /// being emptied to make room for what did not arrive.
    /// </remarks>
    private async Task RevertSong()
    {
        if (!CanRevertSong) return;

        string name = SongName.Trim();

        if (!CanDeleteSong)
        {
            await StartAgain();

            return;
        }

        bool confirmed = await ConfirmDialog.AskAsync(
            "Cancel the changes",
            $"Throw away everything done to '{name}' since it was last saved, and read it back "
                + "as it was? What you have undone and redone goes with it.",
            "Cancel changes");

        if (!confirmed) return;

        string path = _store.PathFor(name);

        var loaded = _store.Load(path, out var arrived);

        if (loaded == null)
        {
            Status = $"'{name}' could not be read, so nothing was changed.";
            return;
        }

        Restore(loaded);

        if (arrived.Count > 0) RecordingsArrived?.Invoke(this, EventArgs.Empty);

        Status = $"'{name}' is back as it was last saved.";
    }

    /// <summary>
    /// Puts a song that was never written down back to the empty one this session started it as.
    /// </summary>
    /// <remarks>
    /// **There is no file to read, and that is the only thing that differs.** What is being gone
    /// back to is what an unsaved song came from, which is the same song
    /// <see cref="Song.CreateDefault"/> makes, so the act is the ordinary cancel with a different
    /// source: poured into the song everything is already holding rather than swapped for a new
    /// one, so the transport is left running and no page has to be told.
    ///
    /// Said differently in the asking, because "read it back as it was last saved" would be a
    /// sentence about a file that is not there.
    /// </remarks>
    private async Task StartAgain()
    {
        bool confirmed = await ConfirmDialog.AskAsync(
            "Cancel the changes",
            "This song has never been saved, so cancelling takes it back to the empty song it "
                + "started as. Everything in it goes, and so does what you have undone and redone.",
            "Cancel changes");

        if (!confirmed) return;

        Restore(Song.CreateDefault());

        Status = "The song is back as it started.";
    }

    /// <summary>False for a song that has never been written down, which has nothing to delete.</summary>
    public bool CanDeleteSong
    {
        get
        {
            string name = SongName.Trim();

            return !Needs(name) && _store.Exists(name);
        }
    }
    /// <summary>
    /// Takes the picked instrument out of the song, asking first.
    /// </summary>
    /// <remarks>
    /// The edit that reaches furthest: every pattern that named it is renumbered around the
    /// gap, so the step it leaves is the whole song rather than one pattern.
    /// </remarks>
    public IAsyncRelayCommand RemoveInstrumentCommand => new AsyncRelayCommand(RemoveSelectedInstrument);

    /// <summary>
    /// Brings the machine picked out on the rack into the song as an instrument of its own.
    /// </summary>
    /// <remarks>
    /// Enabled by there being a machine picked; with none it does nothing rather than being
    /// refused.
    /// </remarks>
    public IAsyncRelayCommand AddInstrumentCommand => new AsyncRelayCommand(AddInstrument);

    /// <summary>
    /// How this page asks a yes or no question: a title, the question and the word on the button
    /// that says yes.
    /// </summary>
    /// <remarks>
    /// The dialog by default. Settable so a test can answer without a window, since what is under
    /// test is what the answer does rather than the asking.
    /// </remarks>
    public Func<string, string, string, Task<bool>> Asks { get; set; } = ConfirmDialog.AskAsync;

    /// <summary>Reads the rack again, for a machine or plugin added while the song was open.</summary>
    public IRelayCommand RefreshLibraryCommand => new RelayCommand(RefreshRack);

    /// <summary>Whether the song has any instruments, for the list to say so when it has none.</summary>
    public bool HasInstruments => Instruments.Count > 0;

    /// <summary>
    /// Starts the clock, from where it was paused or from the top of the pattern.
    /// </summary>
    /// <remarks>
    /// No audio device is a quiet application rather than a broken one, which is why what this
    /// does is caught and said in the status line rather than thrown.
    /// </remarks>
    private void Play()
    {
        try
        {
            if (Transport == TrackerTransportState.Paused)
            {
                _player.Resume();
                Status = "Resumed";
                return;
            }

            Song.Normalize();
            ForgetLiveLines();

            if (StartsAt?.Invoke() is { } at)
            {
                _player.Play(Song, at, TrackerPlayMode.Song);
                Status = "Playing song";
                return;
            }

            _player.Play(Song, new TrackerPosition(OrderIndex, 0), PlayMode);
            Status = PlayMode == TrackerPlayMode.Pattern ? "Playing pattern" : "Playing song";
        }
        catch (Exception ex)
        {
            Status = $"Play failed: {ex.Message}";
        }
    }

    /// <summary>
    /// Moves the playing song by so many lines, which is what scrolling the pattern while it plays
    /// does; nothing while it is not playing.
    /// </summary>
    /// <remarks>
    /// Counted from the line the last scroll asked for until the song has reached it, so a quick
    /// spin of the wheel moves as many lines as it has notches rather than one per frame drawn.
    /// Held inside the pattern on screen.
    /// </remarks>
    /// <param name="lines">How many lines on, negative for back.</param>
    public void ScrollPlaying(int lines)
    {
        if (!IsPlaying || lines == 0 || CurrentPattern is not { } pattern) return;

        int from = _scrolledTo ?? Math.Max(0, PlayingLine);
        int to = Math.Clamp(from + lines, 0, pattern.Lines - 1);

        _scrolledTo = to;
        _player.JumpTo(new TrackerPosition(OrderIndex, to));
    }

    /// <summary>The line the last scroll asked for, until the song has reached a line of its own.</summary>
    private int? _scrolledTo;

    /// <summary>
    /// Starts the transport at a line, which is what a master telling us to go means.
    /// </summary>
    /// <remarks>
    /// **A start from outside is not the same as the button.** The button always begins at the
    /// top of the pattern; a master says where, since it sends a position and then a continue,
    /// and starting from the top regardless would put this a chorus out from everything else on
    /// the desk. It is otherwise the same act, so it goes through the same call and reports
    /// itself the same way.
    ///
    /// Held inside the pattern, since a pointer from a longer song than this one names a line
    /// that is not there.
    /// </remarks>
    /// <param name="line">Which line to begin on.</param>
    public void PlayFrom(int line)
    {
        try
        {
            Song.Normalize();

            int lines = CurrentPattern?.Lines ?? 0;
            int at = lines > 0 ? Math.Clamp(line, 0, lines - 1) : 0;

            ForgetLiveLines();
            _player.Play(Song, new TrackerPosition(OrderIndex, at), PlayMode);

            Status = "Following, from line " + at;
        }
        catch (Exception ex)
        {
            Status = $"Play failed: {ex.Message}";
        }
    }

    /// <summary>Stops the transport, which is what a master saying stop means.</summary>
    /// <remarks>
    /// The ordinary stop and not a quieter one, so everything that hangs off the transport
    /// stopping happens exactly as it does when somebody presses the button.
    /// </remarks>
    public void StopTransport() => Stop();

    /// <summary>Holds the clock where it is, so play carries on from the same line.</summary>
    private void Pause()
    {
        _player.Pause();
        Status = "Paused";
    }

    /// <summary>
    /// Stops the clock and takes the playhead off the pattern.
    /// </summary>
    /// <remarks>
    /// The meters are not stopped here, deliberately: a release tail outlives the stop, and
    /// what the meters are about is whether anything is sounding. See <see cref="ReadMeters"/>.
    /// </remarks>
    private void Stop()
    {
        _player.Stop();
        PlayingLine = -1;
        Status = "Stopped";

        ForgetLiveLines();
    }

    /// <summary>Forgets which line the last live note went on, for every keyboard playing in.</summary>
    /// <remarks>
    /// Which line a note shares with the one before it is a question about one pass, so a pass
    /// beginning or ending gives the answer up. Without it a pass started again on the line the
    /// last one was left on would take its first note as the second note of a chord played
    /// before the transport stopped.
    /// </remarks>
    private void ForgetLiveLines()
    {
        _trackLine.Clear();
        _chordLine = -1;
    }

    /// <summary>Both automation panels follow the playing line, so their pictures show it.</summary>
    private void Running()
    {
        Lanes?.Running();
        MixerLanes?.Running();
    }

    /// <summary>
    /// The clock reached a new line, so the playhead, the order and the pattern follow it.
    /// </summary>
    /// <remarks>
    /// Posted to the drawing thread, since this arrives on the clock's. A song crossing into
    /// the next slot changes which pattern is on the screen, which is the one thing here that
    /// is not simply a number moving.
    /// </remarks>
    private void OnPositionChanged(object? sender, TrackerPosition position) =>
        Dispatcher.UIThread.Post(() =>
        {
            Say(_flow.Stepped(_flowing.Elapsed));

            PlayingLine = position.Line;
            _scrolledTo = null;

            Running();

            if (position.OrderIndex != OrderIndex)
            {
                OrderIndex = position.OrderIndex;
                CurrentPattern = Song.PatternAt(position.OrderIndex);
            }
        });

    /// <summary>
    /// The player owns the transport state; the view model only mirrors it. Deriving it here
    /// instead is what let a teardown from one run switch the buttons off during the next.
    /// </summary>
    /// <remarks>
    /// A pass ending ends the automation pass with it, so the next one takes its own steps
    /// rather than adding to the last one's: stopping and starting again is two things a person
    /// did.
    ///
    /// The meters are started here and never stopped here. What they are about is whether
    /// anything is sounding, and a pass ending is not that: a release tail outlives the stop,
    /// and a note played by hand does not need a pass at all. See <see cref="ReadMeters"/>.
    /// </remarks>
    private void OnPlayerStateChanged(object? sender, TrackerTransportState state) =>
        Dispatcher.UIThread.Post(() =>
        {
            Transport = state;
            TempoShown();

            if (state == TrackerTransportState.Stopped)
            {
                PlayingLine = -1;

                Automation.Stopped();
            }

            if (state == TrackerTransportState.Playing) Meters();
        });

    /// <summary>
    /// Polls the meters, for anything that is about to make a sound.
    /// </summary>
    /// <remarks>
    /// Told from wherever the sound was asked for, which is not always the drawing thread: a
    /// panel's keyboard is, a MIDI key on its way to the pattern is not, and a timer belongs to
    /// the thread that owns it.
    /// </remarks>
    private void Meters()
    {
        if (_meters.IsEnabled) return;

        if (Dispatcher.UIThread.CheckAccess()) _meters.Start();
        else Dispatcher.UIThread.Post(() => _meters.Start());
    }

    /// <summary>Reads what each track is sounding and hands it to its strip and instruments.</summary>
    /// <remarks>
    /// Polling ends when there is nothing left to read rather than when the transport says so,
    /// which are two different moments. Stopping on the transport is what left the master lit:
    /// the last thing the timer did was read a level that was still true, and the first thing it
    /// did not do was read it again, so the reading stayed on screen for ever. It also meant a
    /// note played by hand with the transport stopped moved no meter at all, since nothing was
    /// reading them.
    ///
    /// <see cref="Tracker.Synth.TrackMixer.Sounding"/> is the rule: polling runs while anything
    /// is sounding, and only then while a pass runs, since a pass between two notes is silent
    /// and is not over. Auditioning starts the timer through <see cref="Meters"/> and the timer
    /// stops itself when everything reads nought. The mixer was never wrong about any of this;
    /// both faults were in what was asking.
    /// </remarks>
    /// <summary>When the plugins' notes were last written about, so the line is said once a second.</summary>
    private long _saidPlayed;

    /// <summary>Somewhere to take the plugins' own notes into, made once.</summary>
    private readonly Audio.Plugins.Records.TrackPlayedNote[] _fromPlugins =
        new Audio.Plugins.Records.TrackPlayedNote[128];

    /// <summary>
    /// Passes on whatever the tracks' plugins have played of their own accord.
    /// </summary>
    /// <remarks>
    /// A plugin that plays its own pattern, a drum machine or an arpeggiator, hands its notes
    /// back with the audio they belong to. Here they go where a note played by hand on that track
    /// goes: out of the track's MIDI port where it has one, and into the pattern while the
    /// tracker is recording.
    ///
    /// Taken on the meters' clock rather than in the audio, because what is done with them ends
    /// in editing a pattern and opening ports, neither of which belongs on the audio thread. So
    /// they are passed on within a twentieth of a second of being played rather than at the exact
    /// sample, which is what a note played by hand gets as well.
    /// </remarks>
    private void TakePluginNotes()
    {
        var waiting = _player.PluginNotes;

        if (waiting == null) return;

        int many = waiting.Take(_fromPlugins);

        if (many > 0 && Diagnostics.Log.On(Diagnostics.Enums.LogArea.Tracker)
            && Environment.TickCount64 - _saidPlayed > 1000)
        {
            _saidPlayed = Environment.TickCount64;

            long counted = waiting.Counted;

            Diagnostics.Log.Write(Diagnostics.Enums.LogArea.Tracker, () =>
                "plugin notes: " + counted + " played so far; record is "
                + (IsRecording ? "armed" : "off"));
        }

        for (int at = 0; at < many; at++)
        {
            var (track, played) = _fromPlugins[at];

            /* Two ways of saying the same note, because the two ends of this differ: a plugin is
               played by a row's own number, and a port is played by that number twelve higher.
               Writing the port's way into a pattern would hand the plugin a different pad every
               time the row came round. */
            var note = new Note(played.Note);

            if (!note.IsPlayable || !_wire.TryNote(played.Note, out var sent)) continue;

            /* Its own voice, well past the pattern's own columns, so a plugin's notes and the
               track's own cannot cut each other short. The same trick the live keys use. */
            int voice = Midi.TrackMidiOut.LiveVoices + played.Note;

            if (played.On)
            {
                int volume = _wire.VolumeFor((int)Math.Round(played.Velocity * _wire.MaxVelocity));

                _player.MidiOut?.NoteOn(Song.Mix, track, voice, sent, _wire.VelocityFor(volume));

                if (IsRecording) EnterTrackNote(track, note, volume, play: false);
            }
            else
            {
                _player.MidiOut?.NoteOff(track, voice);

                if (IsRecording) LetTrackNote(track, note);
            }
        }
    }

    private void ReadMeters()
    {
        if (_running.IsRunning) Elapsed = _running.Elapsed;

        TakePluginNotes();

        float loudest = 0;

        foreach (var strip in Strips)
        {
            var (left, right) = _player.LevelFor(strip.Track);

            strip.Left = left;
            strip.Right = right;

            loudest = Math.Max(loudest, Math.Max(left, right));
        }

        if (MasterStrip is { } master)
        {
            var (left, right) = _player.LevelFor(TrackerPlayer.MasterStrip);

            master.Left = left;
            master.Right = right;

            loudest = Math.Max(loudest, Math.Max(left, right));
        }

        foreach (var instrument in Instruments)
        {
            if (instrument.Track < 0) continue;

            var (left, right) = _player.LevelFor(instrument.Track);
            instrument.Level = Math.Max(left, right);
        }

        if (!Tracker.Synth.TrackMixer.Sounding(IsPlaying, loudest)) Quiet();
    }

    /// <summary>Stops polling and empties every meter, so none is left holding a level.</summary>
    private void Quiet()
    {
        _meters.Stop();

        foreach (var strip in Strips)
        {
            strip.Left = 0;
            strip.Right = 0;
        }

        if (MasterStrip is { } master)
        {
            master.Left = 0;
            master.Right = 0;
        }

        foreach (var instrument in Instruments)
        {
            instrument.Level = 0;
        }
    }

    /// <summary>
    /// The player came to rest, which is the moment to say what would not load.
    /// </summary>
    /// <remarks>
    /// Said here rather than as each one fails: a song whose recordings are not on this machine
    /// would otherwise report every missing file on every pass, and the one line that matters is
    /// how many there were.
    /// </remarks>
    private void OnPlayerStopped(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            Say(_flow.Stopped());

            var failed = _player.FailedInstruments;
            if (failed.Count > 0)
                Status = $"Stopped. {failed.Count} instrument file(s) could not be loaded.";
        });

    /// <summary>
    /// Moving to another slot moves the pattern under the cursor, and both neighbours with it.
    /// </summary>
    partial void OnOrderIndexChanged(int value)
    {
        CurrentPattern = Song.PatternAt(value);
        NeighboursMoved();
        ReadTempo();
    }

    /// <summary>
    /// Patterns are edited in place, so the one on screen is watched rather than every edit
    /// method remembering to report itself.
    /// </summary>
    /// <remarks>
    /// The selection is dropped, because a block belongs to the pattern it was drawn on: kept,
    /// it would name lines and tracks in a pattern that never had them.
    /// </remarks>
    partial void OnCurrentPatternChanged(Pattern? oldValue, Pattern? newValue)
    {
        Selection = PatternSelection.None;

        if (oldValue != null) oldValue.Changed -= OnPatternEdited;
        if (newValue != null) newValue.Changed += OnPatternEdited;

        NeighboursMoved();
        LanesMoved();
    }

    /// <summary>Any edit to the pattern on screen is work that is not on disc, and may have moved a lane.</summary>
    private void OnPatternEdited(object? sender, EventArgs e)
    {
        MarkDirty("the pattern");
        LanesCounted();
        RecordingsMoved();
    }

    /// <summary>
    /// How many lanes on the cursor's track in the pattern on screen have anything in them, which
    /// is what the automation strip's tab shows.
    /// </summary>
    /// <remarks>
    /// Worked out here rather than by the strip's panel, which only reads itself while it is open:
    /// the count is most worth having on a strip that is folded away.
    /// </remarks>
    public int LaneCount => CurrentPattern?.LanesOn(Cursor.Track).Count(lane => lane.Points.Count > 0) ?? 0;

    /// <summary>
    /// How many of the song's lanes on the mixer's strip have anything in them, the tempo
    /// included on the master, and the master's own chain lanes in the pattern on screen.
    /// </summary>
    public int MixerLaneCount =>
        Song.Lanes.Count(lane => lane.Track == MixerStrip && lane.Points.Count > 0)
        + (MixerStrip == TrackerPlayer.MasterStrip
            ? CurrentPattern?.LanesOn(MixerStrip).Count(lane => lane.Points.Count > 0) ?? 0
            : 0);

    /// <summary>Where the playing line is along the order, below nought while nothing plays.</summary>
    private int SongPlayingLine() => PlayingLine < 0 ? -1 : Song.LineOf(OrderIndex, PlayingLine);

    /// <summary>
    /// The lanes underneath may be other lanes now: another song, another pattern, or a step of
    /// undo poured into the same pattern. The open lane panels read themselves again and the
    /// counts are said again.
    /// </summary>
    /// <remarks>
    /// Left out, a panel went on showing the lanes of the song before, so points drawn into it
    /// went into a song that was not playing and nothing on the screen said so.
    /// </remarks>
    private void LanesMoved()
    {
        if (ShowsLanes) Lanes?.Restock();
        if (ShowsMixerLanes) MixerLanes?.Restock();

        LanesCounted();
    }

    /// <summary>Says both lane counts may have moved.</summary>
    private void LanesCounted()
    {
        OnPropertyChanged(nameof(LaneCount));
        OnPropertyChanged(nameof(MixerLaneCount));
    }

    /// <summary>
    /// A different song is a different description, different neighbours, and a different mix
    /// for anything played by hand.
    /// </summary>
    /// <remarks>
    /// The player is told first. It used to learn which song was open only when a pass started,
    /// so until somebody pressed play a note played by hand went through no strip at all and a
    /// fader moved reached nothing that was sounding.
    /// </remarks>
    partial void OnSongChanged(Song value)
    {
        _player.Use(value);

        OnPropertyChanged(nameof(SongDescription));
        NeighboursMoved();
    }

    /// <summary>
    /// Renaming a song is an edit, and it changes what Delete and Cancel changes can do, since
    /// both ask whether a file of that name exists.
    /// </summary>
    partial void OnSongNameChanged(string value)
    {
        MarkDirty("the song's name");
        OnPropertyChanged(nameof(CanDeleteSong));
        OnPropertyChanged(nameof(CanRevertSong));
    }

    /// <summary>Whether a block is drawn, which decides what the edit commands act on.</summary>
    public bool HasSelection => !Selection.IsEmpty;

    /// <summary>What the menu is about to act on: a block, or the track the cursor is on.</summary>
    public string SelectionLabel => HasSelection ? Selection.Describe() : CursorTrackLabel;

    /// <summary>Starts a block at the cursor, for a shift-click or a drag.</summary>
    public void BeginSelection(PatternCursor at) => Selection = PatternSelection.At(at);

    /// <summary>Drags the loose corner of the block to here.</summary>
    public void ExtendSelection(PatternCursor to) => Selection = Selection.ExtendTo(to);

    /// <summary>Lets the block go, leaving the cursor where it is.</summary>
    public void ClearSelection() => Selection = PatternSelection.None;

    /// <summary>Draws a block over the whole pattern. Always enabled.</summary>
    public IRelayCommand SelectAllCommand => new RelayCommand(SelectAll);

    /// <summary>Copies the block, or the cell under the cursor when there is none.</summary>
    public IRelayCommand CopySelectionCommand => new RelayCommand(CopySelection);

    /// <summary>Copies and then empties what was copied.</summary>
    public IRelayCommand CutSelectionCommand => new RelayCommand(CutSelection);

    /// <summary>Puts the copy down with its corner at the cursor.</summary>
    public IRelayCommand PasteCommand => new RelayCommand(Paste);

    /// <summary>
    /// What was last copied. Held here rather than in a pattern, so a phrase can be carried
    /// between patterns and between songs for as long as the app is open.
    /// </summary>
    private PatternBlock? _clipboard;

    /// <summary>Whether there is anything to paste, for the menu to grey itself out.</summary>
    public bool HasClipboard => _clipboard != null;

    /// <summary>What the paste would put down, for the menu.</summary>
    public string ClipboardLabel => _clipboard == null ? "nothing copied" : _clipboard.Describe();

    /// <summary>
    /// Copies the block, or the single cell under the cursor when there is no block. Copying
    /// one cell is the quickest way to repeat a note down a track.
    /// </summary>
    public void CopySelection()
    {
        var block = PatternBlock.Copy(CurrentPattern, HasSelection ? Selection : PatternSelection.At(Cursor));
        if (block == null) return;

        _clipboard = block;

        OnPropertyChanged(nameof(HasClipboard));
        OnPropertyChanged(nameof(ClipboardLabel));

        Status = "Copied " + block.Describe();
    }

    /// <summary>
    /// Copies the block and then empties it, which is two edits and one gesture.
    /// </summary>
    /// <remarks>
    /// What is emptied is worked out before the copy, since copying with no block selects the
    /// cell under the cursor and the two answers have to be the same one.
    /// </remarks>
    public void CutSelection()
    {
        var taken = HasSelection ? Selection : PatternSelection.At(Cursor);

        CopySelection();

        if (CurrentPattern == null || _clipboard == null) return;

        Edits.ClearRegion(CurrentPattern, taken);
        Status = "Cut " + _clipboard.Describe();
    }

    /// <summary>
    /// Puts the copy down with its corner at the cursor, and leaves it selected: paste, move,
    /// paste again is how a pattern gets built.
    /// </summary>
    public void Paste()
    {
        if (CurrentPattern == null || _clipboard == null) return;
        if (Enumerable.Range(Cursor.Track, Math.Max(1, _clipboard.Tracks)).Any(HoldsNoNotes)) return;

        var landed = PatternSelection.None;
        ShowingDelays(() => landed = _clipboard.Paste(Edits, CurrentPattern, Cursor));

        if (landed.IsEmpty)
        {
            Status = "Nowhere to paste from here";
            return;
        }

        Selection = landed;
        Status = "Pasted " + landed.Describe();
    }

    /// <summary>Empties the block without copying it.</summary>
    public IRelayCommand ClearSelectionCommand => new RelayCommand(DeleteSelection);

    /// <summary>Draws a block over every line and every track of the pattern.</summary>
    public void SelectAll()
    {
        if (CurrentPattern == null) return;

        Selection = PatternSelection.All(CurrentPattern.Lines, CurrentPattern.TrackCount);
        Status = "Selected " + Selection.Describe();
    }

    /// <summary>
    /// Empties the block. This is what Delete does when there is one, and it is not gated on
    /// record: selecting a block and pressing delete is not something anyone does by accident.
    /// </summary>
    public void DeleteSelection()
    {
        if (CurrentPattern == null || !HasSelection) return;

        int cleared = Edits.ClearRegion(CurrentPattern, Selection);

        Status = cleared == 0
            ? "Nothing to clear in " + Selection.Describe()
            : $"Cleared {cleared} cell(s) in " + Selection.Describe();
    }

    /// <summary>The command in the cell under the cursor, which the command popup opens on.</summary>
    public TrackerCommand CommandAtCursor =>
        CurrentPattern is { } pattern && pattern.Contains(Cursor.Line, Cursor.Track, Cursor.NoteColumn)
            ? pattern[Cursor.Line, Cursor.Track, Cursor.NoteColumn].Effect
            : TrackerCommand.None;

    /// <summary>
    /// Writes a command into the cell under the cursor, or into every line of the selection, as
    /// one step of undo; nothing clears it.
    /// </summary>
    /// <remarks>
    /// Every line of a selection rather than its first, because the commands that last are written
    /// on every line they last for: an arpeggio over eight lines is eight cells saying the same
    /// thing. A tempo is the exception: it goes into the song's tempo lane from the selection's
    /// first line, since tempo is kept there and nowhere else. Not held back by record, like Delete: a dialog somebody opened and pressed OK on is
    /// not a key hit by accident while jamming.
    /// </remarks>
    /// <param name="command">The command, or <see cref="TrackerCommand.None"/> to clear it.</param>
    public void SetCommand(TrackerCommand command)
    {
        if (CurrentPattern == null) return;

        if (HoldsNoNotes(Cursor.Track)) return;

        var where = HasSelection ? Selection : PatternSelection.At(Cursor);

        if (command.Command == TrackerCommand.Tempo)
        {
            TempoAt(where.FirstLine, command.Parameter);
            return;
        }
        int changed = Edits.SetCommand(CurrentPattern, where, Cursor.NoteColumn, command);

        string what = command.IsNone ? "Cleared the command" : "Wrote " + command;

        Status = changed == 0
            ? "Nothing changed in " + where.Describe()
            : what + (where.LineCount > 1 ? $" on {changed} line(s) in " + where.Describe() : "");
    }

    /// <summary>
    /// Opens the command popup on the cell under the cursor, and writes what it gives back into
    /// that cell or into every line of the selection.
    /// </summary>
    public IAsyncRelayCommand EditCommandCommand => _editCommand ??= new AsyncRelayCommand(async () =>
    {
        if (CurrentPattern == null) return;

        string where = HasSelection
            ? Selection.Describe()
            : "line " + Cursor.Line.ToString("00", CultureInfo.InvariantCulture) + ", " + CursorTrackLabel;

        if (await Views.CommandDialog.AskAsync(CommandAtCursor, where) is { } command) SetCommand(command);
    }, () => Features.CommandEditor);

    /// <summary>Backs <see cref="EditCommandCommand"/>, kept so it can be told when the editor is switched.</summary>
    private IAsyncRelayCommand? _editCommand;

    /// <summary>The track the cursor is on, named as the grid and the mixer name it.</summary>
    public string CursorTrackLabel => "Track " + (Cursor.Track + 1).ToString("00", CultureInfo.InvariantCulture);

    /// <summary>
    /// Where you are, for the bar along the bottom: the song, the page, and what the cursor is on.
    /// </summary>
    /// <remarks>
    /// True for as long as you are there rather than something that just happened, which is the
    /// whole difference between the two halves of that bar.
    ///
    /// The instrument it names is what the track under the cursor plays, not what is picked out
    /// in the list beside the pattern. Those are two questions: the bar says where you are, and
    /// where you are is the track. Reading the list instead named an instrument on a track that
    /// had none.
    /// </remarks>
    public string Context
    {
        get
        {
            string song = SongName.Length > 0 ? SongName : Unnamed;


            if (ShowsMachines)
                return song + "  ·  rack  ·  " + Song.Instruments.Count +
                       (Song.Instruments.Count == 1 ? " instrument in this song" : " instruments in this song");

            string line = "line " + Cursor.Line.ToString("00", CultureInfo.InvariantCulture);
            string track = CursorTrackLabel;

            var playing = Song.InstrumentAt(PlayedOn(Cursor.Track));
            string sound = playing?.Name ?? (Song.IsAudio(Cursor.Track) ? "no recording" : "no instrument");

            return song + "  ·  " + line + "  ·  " + track + "  ·  " + sound;
        }
    }

    /// <summary>Pulls the notes onto every nth line. See <see cref="QuantizeChoices"/>.</summary>
    public IRelayCommand<int> QuantizeTrackCommand => new RelayCommand<int>(QuantizeTrack);

    /// <summary>What quantizing can snap to. See <see cref="IQuantizeGrid"/>.</summary>
    /// <remarks>Shared rather than one apiece: it holds nothing of its own.</remarks>
    private static readonly IQuantizeGrid Grids = new QuantizeGrid();

    /// <summary>
    /// The quantize menu, which is worked out from the song's lines per beat rather than being
    /// a list of numbers somebody has to translate.
    /// </summary>
    /// <remarks>
    /// Read again whenever lines per beat moves, since every entry in it is about that number.
    /// </remarks>
    public IReadOnlyList<QuantizeChoice> QuantizeChoices => Grids.Choices(LinesPerBeat);

    /// <summary>Empties the track the cursor is on, across the whole pattern.</summary>
    public IRelayCommand ClearTrackCommand => new RelayCommand(ClearTrack);

    /// <summary>Empties every track of the pattern.</summary>
    public IRelayCommand ClearPatternCommand => new RelayCommand(ClearPattern);

    /// <summary>Moves the notes up or down, by however many semitones the menu carries.</summary>
    public IRelayCommand<string> TransposeTrackCommand => new RelayCommand<string>(TransposeTrack);

    /// <summary>Sets the volume column on every note, or takes it off. See <see cref="SetTrackVolume"/>.</summary>
    public IRelayCommand<string> SetTrackVolumeCommand => new RelayCommand<string>(SetTrackVolume);

    /// <summary>Takes the instrument off the track the cursor is on, leaving its notes alone.</summary>
    public IRelayCommand ClearTrackInstrumentCommand =>
        new RelayCommand(() => ClearTrackInstrument(Cursor.Track));

    /// <summary>
    /// Pulls the track's notes onto every nth line, the menu having already worked out which n
    /// the chosen note value comes to at this song's lines per beat.
    /// </summary>
    /// <remarks>
    /// A block quantises whole tracks even when it covers only part of their height: a note is
    /// early or late against the beat, which is a property of the track's timeline rather than
    /// of the lines somebody happened to draw round.
    /// </remarks>
    private void QuantizeTrack(int lines)
    {
        if (CurrentPattern == null) return;
        if (lines < 1) return;

        int moved = 0;

        if (HasSelection)
        {
            for (int track = Selection.FirstTrack; track <= Selection.LastTrack; track++)
                moved += Edits.Quantize(CurrentPattern, track, lines);
        }
        else
        {
            moved = Edits.Quantize(CurrentPattern, Cursor.Track, lines);
        }

        string grid = lines == 1 ? "every line" : $"every {lines} lines";

        Status = moved == 0
            ? $"{SelectionLabel} was already on {grid}"
            : $"Quantized {SelectionLabel} to {grid}: {moved} note(s) moved";
    }

    /// <summary>
    /// Empties the cursor's track across every line of the pattern, and gives back the note
    /// columns that emptied it leaves nothing in.
    /// </summary>
    /// <remarks>
    /// The cells first and the room after, which is the order the two steps have to be pushed
    /// in: undo then widens the track back before it puts the notes into it, and each press
    /// does something you can see.
    /// </remarks>
    private void ClearTrack()
    {
        if (CurrentPattern == null) return;

        Edits.ClearTrack(CurrentPattern, Cursor.Track);
        Narrow(Cursor.Track);

        Status = $"Cleared {CursorTrackLabel}";
    }

    /// <summary>
    /// Empties every track of the pattern, and gives back every note column that leaves nothing
    /// in.
    /// </summary>
    /// <remarks>
    /// One edit and one step for the cells. The room is one more, however many tracks give some
    /// back, because a song step is gathered by what it says it is about and these all say the
    /// same thing.
    /// </remarks>
    private void ClearPattern()
    {
        if (CurrentPattern == null) return;

        Edits.ClearPattern(CurrentPattern);

        for (int track = 0; track < Song.TrackCount; track++) Narrow(track);

        Status = $"Cleared pattern '{CurrentPattern.Name}'";
    }

    /// <summary>
    /// Levels a track's notes out. The menu carries the value as text, with -1 meaning the
    /// volume column comes off and the instrument's own level takes over.
    /// </summary>
    private void SetTrackVolume(string? volume)
    {
        if (CurrentPattern == null) return;
        if (!int.TryParse(volume, NumberStyles.Integer, CultureInfo.InvariantCulture, out int level)) return;

        int changed = HasSelection
            ? Edits.SetRegionVolume(CurrentPattern, Selection, level)
            : Edits.SetTrackVolume(CurrentPattern, Cursor.Track, level);

        string what = level == TrackerCell.NoVolume
            ? "the instrument's own level"
            : level.ToString("X2", CultureInfo.InvariantCulture);

        Status = changed == 0
            ? $"{SelectionLabel} was already at {what}"
            : $"{SelectionLabel} set to {what}: {changed} note(s) changed";
    }

    /// <summary>
    /// Moves the notes by that many semitones, over the block when there is one and over the
    /// whole track otherwise.
    /// </summary>
    private void TransposeTrack(string? semitones)
    {
        if (CurrentPattern == null) return;
        if (!int.TryParse(semitones, NumberStyles.Integer, CultureInfo.InvariantCulture, out int steps)) return;

        if (HasSelection) Edits.TransposeRegion(CurrentPattern, Selection, steps);
        else Edits.TransposeTrack(CurrentPattern, Cursor.Track, steps);

        Status = $"Transposed {SelectionLabel} by {steps:+0;-0} semitone(s)";
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The tracker is the one deck this means anything on, so it is the one that implements it.
    /// Straight through <see cref="LoopPlayback"/> rather than at the player, so a cycle key on
    /// the desk and the switch in the bar are the same act: the song is marked changed, the
    /// status line says which way it went, and the switch on the screen follows.
    /// </remarks>
    public void Loop() => LoopPlayback = !LoopPlayback;

    /// <summary>
    /// Whether the transport comes round again at the end of what it is playing. On, and
    /// remembered between runs.
    /// </summary>
    /// <remarks>
    /// What "the end" is depends on the picker beside it: the end of the pattern in Pattern
    /// mode, the end of the order in Song mode. Off, playing a song is a play-through that stops
    /// on its own, which is what you want for a jingle and what you never want while writing a
    /// part.
    ///
    /// The song's own, like the mode, and for the same reason: the two are one question and
    /// splitting them across a song and a settings file would be one question answered in two
    /// places. It started in the settings and that was wrong. A song that plays once and a song
    /// you go round are different songs, not the same song on different days.
    /// </remarks>
    public bool LoopPlayback
    {
        get => Song.Looping;
        set
        {
            if (Song.Looping == value) return;

            Changing("looping");

            Song.Looping = value;
            _player.Loop = value;

            OnPropertyChanged();
            MarkDirty("looping");

            Status = value
                ? "Looping: it comes round again at the end"
                : "Not looping: it plays to the end and stops";
        }
    }

    /// <summary>
    /// Whether a key coming up on a MIDI keyboard writes a note-off, as Renoise's own
    /// RecordNoteOffs does. Off by default, and remembered between runs.
    /// </summary>
    [ObservableProperty] private bool recordNoteOffs;

    /// <summary>
    /// Says which way it went and writes it down: it is a preference, so it outlives the run.
    /// </summary>
    partial void OnRecordNoteOffsChanged(bool value)
    {
        Status = value
            ? "Note-offs recorded: letting a key up writes OFF where the cursor is"
            : "Note-offs not recorded: use the note-off key to write one";

        if (_settings == null || _config == null) return;

        _config.RecordNoteOffs = value;
        _settings.Moved();
    }

    /// <summary>
    /// The same for how hard a key was hit. Nothing is stored in a test or a headless run,
    /// where there is no settings file to write to.
    /// </summary>
    /// <summary>
    /// The same for whether the letter rows send a velocity of their own.
    /// </summary>
    partial void OnTypedVelocityChanged(bool value)
    {
        Status = value
            ? "Typed notes carry a velocity: the letter rows write " + TypedLevel.ToString("X2") +
              " like a keyboard played at full strength"
            : "Typed notes carry no velocity: the volume column is left blank and the instrument's own level plays";

        if (_settings == null || _config == null) return;

        _config.TypedVelocity = value;
        _settings.Moved();
    }

    partial void OnIgnoreVelocityChanged(bool value)
    {
        Status = value
            ? "Key velocity ignored: notes come in at the instrument's own level"
            : "Key velocity followed: how hard you play is written into the volume column";

        if (_settings == null || _config == null) return;

        _config.IgnoreKeyVelocity = value;
        _settings.Moved();
    }

    /// <summary>What the engine ended up running at, for SETTINGS to report.</summary>
    public int EngineSampleRate => _player.SampleRate;

    /// <summary>What the tracker's own stream is putting out, 0 to 1.</summary>
    /// <remarks>
    /// Half of what the status bar's meter shows; the pads are the other half, on a channel of
    /// their own, and whoever wants the main output takes the louder of the two.
    /// </remarks>
    public double OutputLevel => _player.OutputLevel;

    /// <summary>How far through its recording a track is, for a panel drawing a playhead.</summary>
    public double SamplePosition(int track) => _player.SamplePosition(track);

    /// <summary>
    /// Which of the tracker's two pages is on show, the pattern or the rack.
    /// </summary>
    /// <remarks>
    /// The rack is the tracker's rather than the application's: it exists so a song has something
    /// to play, and the pads never touch it. As sibling tabs along the top the two looked like
    /// separate parts of the program rather than two ways of looking at one song.
    ///
    /// Written out rather than an enum with a converter, because these strings are what the
    /// buttons pass and what the bindings ask about, and a name that only exists inside a format
    /// string is a name nothing can find.
    /// </remarks>
    private const string PatternPage = "Pattern";

    /// <summary>The rack: what this song has to play, and where an instrument comes from.</summary>
    private const string MachinesPage = "Machines";

    /// <summary>Which of the two pages is up. The pattern, since that is what a song is.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsPattern))]
    [NotifyPropertyChangedFor(nameof(ShowsMachines))]
    private string page = PatternPage;

    /// <summary>True while the pattern is showing, which is where the music is written.</summary>
    public bool ShowsPattern => Page == PatternPage;

    /// <summary>True while the rack is showing.</summary>
    public bool ShowsMachines => Page == MachinesPage;

    /// <summary>
    /// One track's automation, which exists only once something has told the tracker how to
    /// resolve a parameter. See <see cref="UseAutomation"/>.
    /// </summary>
    public AutomationViewModel? Lanes
    {
        get => _lanes;
        private set
        {
            _lanes = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Behind <see cref="Lanes"/>, which is set once and then only read.</summary>
    private AutomationViewModel? _lanes;

    /// <summary>What the master makes move over this pattern, and what else on it could.</summary>
    public AutomationViewModel? MixerLanes
    {
        get => _mixerLanes;
        private set
        {
            _mixerLanes = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Behind <see cref="MixerLanes"/>.</summary>
    private AutomationViewModel? _mixerLanes;

    /// <summary>
    /// The strip the mixer's automation is about: the last one touched on the mixer, or the
    /// track the cursor moved to, with the master until either happens.
    /// </summary>
    public int MixerStrip { get; private set; } = TrackerPlayer.MasterStrip;

    /// <summary>
    /// What <see cref="MixerStrip"/> is while the desk's MASTER is the strip touched: not a strip
    /// of the song, so it has no automation, only the master effect chain.
    /// </summary>
    public const int DeskStrip = -2;

    /// <summary>Whether the desk's MASTER is the strip picked on the mixer.</summary>
    public bool MixerShowsDesk => MixerStrip == DeskStrip;

    /// <summary>Whether the mixer shows automation, which is for any strip of the song and not for the desk.</summary>
    public bool MixerShowsLanes => !MixerShowsDesk && Features.SongAutomation;

    /// <summary>
    /// The cursor track the mixer's automation last followed, so reading the cursor's track again
    /// without it having moved leaves a strip picked on the mixer where it is.
    /// </summary>
    private int? _mixerFollowed;

    /// <summary>
    /// Whether the mixer shows the song's effect chain, which is while SONG is the strip picked
    /// there and only then: a track's chain is under its pattern, and a track has no song chain.
    /// </summary>
    public bool MixerShowsSongChain => MixerStrip == TrackerPlayer.MasterStrip;

    /// <summary>
    /// The heading over the mixer's automation, naming the strip it is about in the words that
    /// strip's own badge uses, so it is never mistaken for the whole mixer.
    /// </summary>
    public string MixerLanesTitle =>
        "automation \u00b7 " + ((MixerStrip == TrackerPlayer.MasterStrip
            ? MasterStrip
            : Strips.FirstOrDefault(one => one.Track == MixerStrip))?.Label ?? "");

    /// <summary>
    /// Points the mixer's automation at a strip, lights that strip and no other, and reads the
    /// panel again while it is open.
    /// </summary>
    /// <param name="strip">A track, or <see cref="TrackerPlayer.MasterStrip"/>.</param>
    private void ShowMixerStrip(int strip)
    {
        MixerStrip = strip;

        foreach (var one in Strips) one.IsSelected = one.Track == strip;
        if (MasterStrip is { } master) master.IsSelected = strip == TrackerPlayer.MasterStrip;

        if (ShowsMixerLanes && strip != DeskStrip) MixerLanes?.Show(strip);

        OnPropertyChanged(nameof(MixerStrip));
        OnPropertyChanged(nameof(MixerShowsDesk));
        OnPropertyChanged(nameof(MixerShowsLanes));
        OnPropertyChanged(nameof(MixerLanesTitle));
        OnPropertyChanged(nameof(MixerShowsSongChain));
        LanesCounted();
    }

    /// <summary>True while the master's automation is unfolded under the mixer.</summary>
    [ObservableProperty] private bool showsMixerLanes;

    /// <summary>How tall it stands while it is open. See the strips under the pattern.</summary>
    [ObservableProperty] private double mixerLanesHeight = 120;

    /// <summary>
    /// Read when it is opened, the same rule the pattern's automation follows, since reading a
    /// strip's parameters costs a walk over everything on it.
    /// </summary>
    partial void OnShowsMixerLanesChanged(bool value)
    {
        if (value && MixerStrip != DeskStrip) MixerLanes?.Show(MixerStrip);
    }

    /// <summary>
    /// True while the automation strip is open under the pattern.
    /// </summary>
    /// <remarks>
    /// Folded away by default, because this sits under the pattern and every pixel it takes is
    /// a line of music nobody can see. The chain above it is always there since a track always
    /// has one; automation a track has not got is nothing to look at, and the handle is one row
    /// tall whether it is open or shut.
    /// </remarks>
    [ObservableProperty] private bool showsLanes;

    /// <summary>
    /// Read when it is opened rather than kept in step while it is shut. Everything on it moves
    /// underneath it, an instrument swapped, a plugin taken off a chain, a pattern changed to,
    /// and following all of that would be a subscription per kind for a panel that is folded
    /// away most of the time.
    /// </summary>
    partial void OnShowsLanesChanged(bool value)
    {
        if (value) Lanes?.Show(Cursor.Track);
    }

    /// <summary>
    /// True while the chain under the pattern is unfolded. It starts open.
    /// </summary>
    /// <remarks>
    /// The chain and the automation fold the same way and for the same reason, which is that
    /// every pixel under the pattern is a line of music nobody can see. The chain starts open
    /// because a track always has one; the automation starts shut because a track usually has
    /// none.
    /// </remarks>
    [ObservableProperty] private bool showsChain = true;

    /// <summary>
    /// How tall each strip stands while it is open, kept here rather than in the control.
    /// </summary>
    /// <remarks>
    /// Kept so a strip folded away and opened again comes back the size it was, and so the two
    /// answers survive changing page. Neither is a share of anything: each strip asks for what
    /// it wants and the pattern is measured in what is left, which is what makes one grip move
    /// one strip.
    /// </remarks>
    [ObservableProperty] private double chainHeight = 104;

    /// <summary>And how tall the automation stands, which is its own answer and not a share.</summary>
    [ObservableProperty] private double lanesHeight = 120;

    /// <summary>
    /// What the hardware on this desk does to the mixer, for the button in the mixer's corner.
    /// </summary>
    /// <remarks>
    /// The same list a machine's own Menu shows and the same class behind it, pointed at the
    /// mixer instead of at one machine. It names no particular strip: a link there is on a strip,
    /// and the whole desk is one thing to point a controller at, so what somebody wants to see is
    /// what their nanoKONTROL2 does to the mixer rather than a menu per fader.
    ///
    /// Made here and never rebuilt, since it holds nothing and reads the links every time it is
    /// worked.
    /// </remarks>
    public Rack.SoundDevices.Faces.Interfaces.IPanelMenu MixerMenu => _mixerMenu;

    /// <summary>The mixer's own hook, which is the same one its Menu is a face over.</summary>
    /// <remarks>
    /// Hung on the page so every fader, knob and strip button on it can be marked when the mode
    /// goes on. Beside the menu rather than reached through it, because the two are different
    /// halves of the same thing: the menu is where a template is chosen and this is what the page
    /// asks about each of its own controls.
    /// </remarks>
    public Midi.Interfaces.IControlExchange MixerHook => _mixerMenu.Hook;

    /// <summary>The one behind both, held as itself so both halves can be given out.</summary>
    private readonly Midi.ControlMenu _mixerMenu =
        new(() => "", () => "the mixer", kind: Midi.LinkTargets.Mixer);

    /// <summary>
    /// Shows a page, or goes back to the pattern when the page asked for is already up.
    /// </summary>
    /// <remarks>
    /// The pattern is where you are: the others are somewhere you go and come back from, and
    /// pressing the lit button again is the way back.
    /// </remarks>
    public IRelayCommand<string> ShowCommand => new RelayCommand<string>(which =>
        Page = which == Page || which != MachinesPage
            ? PatternPage
            : which);

    /// <summary>
    /// Puts the pattern in front on this page, the rack included.
    /// </summary>
    /// <remarks>
    /// Said by the sequencer's page as it comes up. A keyboard plays whichever of the two this
    /// page has in front, so a rack left open here would take the keys away from the song.
    /// </remarks>
    public void ShowPattern() => Page = PatternPage;

    /// <summary>
    /// Forgets a decoded recording, for a file that has been edited under us.
    /// </summary>
    /// <remarks>
    /// A take is decoded once and shared by every instrument pointing at it, so trimming one on
    /// RECORD leaves the tracker playing what the file used to be until it is told.
    /// </remarks>
    public void ReloadSample(string filePath) => _player.ReloadInstrument(filePath);

    /// <summary>
    /// Follows a recording that has been renamed, for the song that is open.
    /// </summary>
    /// <remarks>
    /// A song owns its instruments, so the shelf being repointed does nothing for the one being
    /// worked on. Both are told, and neither knows about the other.
    /// </remarks>
    public void RenameSample(string from, string to)
    {
        bool moved = false;

        foreach (var instrument in Song.Instruments)
            if (Usage.Repoint(instrument, from, to)) moved = true;

        if (Song.RepointAudio(path => _paths.Same(_paths.Full(path), _paths.Full(from)), to)) moved = true;

        _player.ReloadInstrument(from);
        _player.ReloadInstrument(to);

        if (moved) MarkDirty("renaming a recording");
    }

    /// <summary>
    /// Opens the audio again after the output device has been changed underneath it.
    /// </summary>
    /// <remarks>
    /// The tracker's stream belongs to whichever device was open when it was made, and
    /// changing devices closes that one. Without this the stream is gone and nothing notices
    /// until the next note, which means a track's effects stop being given anything at all.
    ///
    /// A failure is swallowed on purpose: no audio device is a quiet application, not a broken
    /// one, and there is nothing a person could do about it here.
    /// </remarks>
    public void ReopenAudio()
    {
        try
        {
            _player.EnsureEngine();
        }
        catch (Exception)
        {
        }
    }

    /// <summary>
    /// Puts new audio sizes on the output and opens it again, so they are in force now.
    /// </summary>
    /// <remarks>
    /// **A setting that needs a restart is a setting nobody tunes**, and finding a buffer that
    /// suits a machine means trying several. The cushion goes with them because it is the same
    /// question asked at the other end and is read at the same moment.
    ///
    /// The sample rate is not here on purpose: the mixer, every voice and every plugin is built
    /// at that rate, so it is the one that still waits for a restart.
    ///
    /// A failure is swallowed the way <see cref="ReopenAudio"/> swallows one: a sound card that
    /// will not reopen is not something the settings page can do anything about, and it has
    /// already said so in the log.
    /// </remarks>
    /// <param name="sizes">The buffer, the update period and the thread count.</param>
    /// <param name="cushionMs">How far ahead to mix.</param>
    public void ApplyAudioSizes(Audio.Records.AudioSizes sizes, int cushionMs)
    {
        try
        {
            _player.UseSizes(sizes);
            _player.UseRenderAhead(cushionMs);
            _player.RestartOutput();
        }
        catch (Exception)
        {
        }
    }

    /// <summary>
    /// Writes the song down as it stands, if it has anything in it that is not saved.
    /// </summary>
    /// <remarks>
    /// Not a save: it goes to a file of its own and the song is still unsaved afterwards. What
    /// it is for is the twenty minutes of work between two saves, which is what a plugin taking
    /// the application down costs today. Doing nothing while there is nothing to do, so a
    /// tracker sitting idle writes no files.
    ///
    /// Never written under the placeholder name: a rescue file is the one song on the shelf
    /// nobody named, and calling it "untitled" makes it look like one somebody saved. What goes
    /// into it is what the tracks are actually playing, chains and patches read back exactly as
    /// a real save reads them, or the rescue would be worth less than the thing it is rescuing.
    ///
    /// A song that will not be written down is logged and let go rather than allowed to stop
    /// the song being written: it will be tried again in <see cref="KeepSeconds"/> seconds.
    /// </remarks>
    private void Keep()
    {
        if (!IsDirty) return;

        try
        {
            string name = SongName.Trim();
            if (name.Length == 0 || Needs(name)) name = "unsaved song";

            if (name.EndsWith(RecoveredSuffix, StringComparison.Ordinal)) return;
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return;

            _player.CaptureChains(Song);
            foreach (var box in _instrumentBoxes.Values) box.SyncPatch();

            string path = _store.PathFor(name + RecoveredSuffix);

            _store.Save(Song, path);

            if (!_paths.Same(_kept, path))
            {
                Drop();
                _kept = path;

                Log.Write(LogArea.Tracker, () => "unsaved work is being kept in " + path);
            }
        }
        catch (Exception error)
        {
            Log.Fault(LogArea.Tracker, "keeping the unsaved song", error);
        }
    }

    /// <summary>
    /// Throws away the copy being kept for a crash, because this is not one.
    /// </summary>
    /// <remarks>
    /// The keeping exists for the twenty minutes between two saves that a plugin taking the
    /// application down would cost. Closing the window costs nothing of the sort: what was
    /// unsaved then was left unsaved on purpose, and a rescue file sitting in the songs list the
    /// next morning saying the last session never saved reads as a fault rather than as a
    /// rescue. Closing the window on unsaved work is Cancel changes said another way, and this
    /// is the half of Cancel changes that reaches the copy kept for a crash.
    ///
    /// What was owed is forgotten first, or the answer arriving while the window is going would
    /// write the file back after it had been thrown away.
    /// </remarks>
    public void Finished()
    {
        _keeping.Forget();

        Drop();
    }

    /// <summary>
    /// Throws away what was being kept, for work that is now saved or deliberately abandoned.
    /// </summary>
    private void Drop()
    {
        if (_kept.Length == 0) return;

        try { _store.Delete(_kept); } catch (Exception) { }

        _kept = "";
    }

    /// <summary>
    /// Anything the last session was keeping when it stopped, said out loud rather than left
    /// lying in the songs list for somebody to notice.
    /// </summary>
    private string LookForRecovered()
    {
        foreach (var file in _store.ListSongs())
        {
            if (file.Name.EndsWith(RecoveredSuffix, StringComparison.Ordinal))
            {
                return "'" + file.Name + "' in the songs list is work the last session never saved.";
            }
        }

        return "";
    }

    /// <summary>Something about the song changed and the file on disk no longer matches.</summary>
    /// <remarks>
    /// The log line is written once, where it changes, and not on every call: one turn of a
    /// plugin's knob is eighty of these.
    /// </remarks>
    private void MarkDirty(string what)
    {
        Watch.Changed(what);

        _keeping.Moved();

        ReadTempo();
    }

    /// <summary>Says which way it went, since the difference is invisible until you type.</summary>
    partial void OnIsRecordingChanged(bool value) =>
        Status = value ? "Record armed: typing writes into the pattern" : "Record off: typing only auditions";

    /// <summary>Auditions the note under the cursor's instrument, for note entry feedback.</summary>
    public void PreviewNote(Note note) => PreviewNote(note, TrackerCell.NoVolume);

    /// <summary>
    /// Auditions at a given volume, which is what makes a keyboard's velocity audible.
    /// </summary>
    /// <remarks>
    /// Played on the track the cursor is in, which is the whole point: it goes through that
    /// track's inserts, so a plugin instrument sounds through the copy the track plays rather
    /// than through an audition copy of its own, and the strip's meter and the master's move
    /// for it exactly as they do for a pass, and through its fader, its mute and its placement,
    /// which is what makes an audition tell you what the part will actually sound like. Everything but the plugin path used
    /// to go to the loose audition bus instead and moved no track meter at all.
    ///
    /// The meters are started here rather than by the transport, since a note played by hand
    /// with the transport stopped is exactly the case nothing was reading them for.
    ///
    /// And the note is said out loud through <see cref="Played"/>, so a panel's keyboard lights
    /// for a note played by hand the same as for one the pattern played. Only the pattern used
    /// to say anything, which is why a MIDI key sounded and nothing on the screen moved.
    /// </remarks>
    public void PreviewNote(Note note, int volume)
    {
        var instrument = Song.InstrumentAt(InstrumentForTrack(Cursor.Track));
        if (instrument == null) return;

        double held = _player.Preview(instrument, note, GainFor(volume), Cursor.Track, TrackerPlayer.HeldNoteSeconds);

        _sounding[note.Semitone] = instrument;

        Meters();

        /* How long it will sound rather than nought, which is what a panel needs to run a
           playhead across a recording for the length of the take: told nought, it falls back to
           the short moment a generated sound is held for and the picture stops in the middle. */
        Played(Cursor.Track, note, held);
    }

    /// <summary>
    /// Which instrument each held note was sounded on, so the release reaches the same one.
    /// </summary>
    /// <remarks>
    /// Read back rather than worked out again from the cursor. The cursor can be moved between
    /// a press and its release, and an audition is let go of by naming the instrument that is
    /// holding it: a release that named the track's new instrument would reach nothing and
    /// leave the note sounding until its safety net ran out.
    /// </remarks>
    private readonly Dictionary<int, TrackerInstrument> _sounding = new();

    /// <summary>
    /// Types a note from a key that has no velocity sensor, which is the letter rows and a
    /// drawn keyboard being clicked.
    /// </summary>
    /// <remarks>
    /// **What such a key sends is a decision rather than an absence.** Nothing written leaves the
    /// column blank, which the sequencer reads as the instrument's own level and is a consistent
    /// answer; a fixed level written in says the same thing out loud, and reads back as what a
    /// keyboard that always plays at one strength would have sent. <see cref="TypedVelocity"/>
    /// picks, off by default, which is what happened before and is Renoise's own default too.
    /// </remarks>
    public void EnterNote(Note note) =>
        EnterNote(note, TypedVelocity ? TypedLevel : TrackerCell.NoVolume);

    /// <summary>
    /// Sounds a note and, while record is armed, writes it into the pattern.
    /// </summary>
    /// <remarks>
    /// A velocity sensitive keyboard makes every hit a little different. With
    /// <see cref="IgnoreVelocity"/> on, how hard a key was pressed is dropped here, on the way
    /// in, so a part comes out even and the instrument's own level is the only thing deciding
    /// how loud it is.
    ///
    /// While the song is playing a note lands on the line nearest the moment it was played, in
    /// whichever pattern that line is in, rather than the line you left the cursor on, and the
    /// cursor is not stepped down: the music is already moving. Nearest rather than the line last
    /// drawn, since that is told to this thread after the line has begun, so a key struck just
    /// ahead of the beat it meant landed a line early. See <see cref="ITrackerPlayer.NearestLine"/>.
    ///
    /// **What a chord is depends on the transport, because what decides a line does.** Stepping,
    /// it is keys held together: there is no clock to ask, so the notes under one hand are the
    /// ones that belong on one line, and the second of them goes into the next note column.
    /// Running, the line is already decided by the moment each key was struck, so a chord is
    /// simply two notes that landed on the same line, whether or not the first key is still
    /// down. Playing legato is what makes the difference audible: a phrase where each key is
    /// still held as the next is struck is one hand's ordinary playing, and read as a chord it
    /// went into the columns of the line the first note happened to land on, however far the
    /// transport had moved since.
    ///
    /// A key already down arriving again is the letter row repeating, which is how a column is
    /// filled quickly and stays. It is dropped while another key is down, because there it is
    /// not somebody filling a column: it is a hand resting on a chord, and every repeat would
    /// spray a single note down the pattern under the chord that was just written. Hardware
    /// never reaches this, since a key that is down cannot be pressed again. A repeat is never
    /// a chord either, whichever way the line was decided, or a held key would fill the track's
    /// columns with copies of one note.
    ///
    /// On a track that shows its delay column the note keeps the moment it was played: it goes on
    /// the line it was struck in with the rest as its delay. The notes of one chord can then fall
    /// either side of a line, and each stays where it was struck, in a column of its own.
    ///
    /// The three answers are <see cref="Tracker.Interfaces.INotePress"/>, out on their own so
    /// what a press means can be put a question to without a song or a keyboard.
    ///
    /// **A repeat writes and does not sound**, which is the other half of that rule and was
    /// missing. The note it would sound is already sounding: the first press started a voice and
    /// the key has not come up, so a second one is the same note twice. Held for a couple of
    /// seconds that is sixty voices, at thirty repeats a second, each alive for
    /// <see cref="TrackerPlayer.HeldNoteSeconds"/>.
    ///
    /// It was measured rather than reasoned about, in a log taken while somebody held one key:
    /// the mixer went from one voice to forty eight in two seconds, which is where it starts
    /// stealing, and what reached the master summed to 4.34 where full scale is one. So the same
    /// hold was heard twice over, as four times too much signal into the master's saturation and
    /// as the collector reacting to the churn, 345 ms of every thread stopped in one five second
    /// window with blocks hitting 182% of the time they had. The machine was not struggling: the
    /// quiet windows either side of it read 2% and nothing collected.
    /// </remarks>
    /// <param name="note">The note.</param>
    /// <param name="volume">The velocity, as the volume column holds it.</param>
    /// <param name="arrived">When it was played, as <c>Stopwatch.GetTimestamp</c> gives it; nought for now.</param>
    public void EnterNote(Note note, int volume, long arrived = 0)
    {
        if (IgnoreVelocity) volume = TrackerCell.NoVolume;

        bool again = _holding.Contains(note.Semitone);

        var wanted = _pressed.Wants(again, _holding.Count);

        if (wanted == Tracker.Enums.NoteWant.Nothing) return;

        bool together = _holding.Count > 0 && !again;

        if (wanted == Tracker.Enums.NoteWant.SoundAndWrite)
            Plays.Press(Midi.MidiRouter.TheHand, note, volume);

        _holding.Add(note.Semitone);

        if (CurrentPattern == null || !IsRecording || HoldsNoNotes(Cursor.Track)) return;

        bool running = _player.IsPlaying;
        long when = arrived == 0 ? System.Diagnostics.Stopwatch.GetTimestamp() : arrived;
        var pattern = CurrentPattern;
        var target = Cursor;
        int? delay = null;

        if (running)
        {
            var (at, late) = Moment(Cursor.Track, when);

            pattern = Song.PatternAt(at.OrderIndex) ?? CurrentPattern;
            target = Cursor with { Line = at.Line };
            delay = late;
        }

        bool chord = _chordLine >= 0 && !again && (running
            ? _window.Together(_chordWhen, when, LineTicks)
                || (_chordLine == target.Line && ReferenceEquals(_chordPattern, pattern))
            : together);

        if (chord)
        {
            var chordPattern = _chordPattern ?? CurrentPattern;

            MakeRoom(Cursor.Track, _chordStart + _chordFilled);

            if (Song.ShowsDelay(Cursor.Track) && (_chordLine != target.Line || !ReferenceEquals(chordPattern, pattern)) && running)
            {
                int beside = _chordStart + _chordFilled;

                if (target.Line >= pattern.Lines || beside >= Song.ColumnsOn(target.Track)) return;

                Edits.EnterNote(pattern, target with { NoteColumn = beside }, note, InstrumentForTrack(target.Track), volume, delay);

                _chordPattern = pattern;
                _chordLine = target.Line;
                _chordFilled++;

                return;
            }

            var into = Cursor with { Line = _chordLine, NoteColumn = _chordStart };

            if (into.Line >= chordPattern.Lines) return;

            Edits.EnterChordNote(
                chordPattern, into, _chordFilled, note, InstrumentForTrack(into.Track), volume, delay ?? 0);

            _chordFilled++;

            return;
        }

        if (target.Line >= pattern.Lines) return;

        Edits.EnterNote(pattern, target, note, InstrumentForTrack(target.Track), volume, delay);

        _chordPattern = pattern;
        _chordLine = target.Line;
        _chordStart = target.NoteColumn;
        _chordFilled = 1;
        _chordWhen = when;

        if (!running) StepDown();
    }

    /// <summary>
    /// Where a moment is written on a track while the transport runs: the line it falls in and how
    /// far into it where the track shows its delay column, otherwise the nearest line.
    /// </summary>
    private (TrackerPosition At, int Delay) Moment(int track, long when) =>
        Song.ShowsDelay(track) ? _player.MomentAt(when) : (_player.NearestLine(when), 0);

    /// <summary>
    /// The note column the next note of a chord goes into, widening the track to fit it.
    /// </summary>
    /// <remarks>
    /// The rule is <see cref="Song.RoomForChord"/>, which is where it can be put a question to
    /// without a window. What is here is what a view model has to do about it: tell the page
    /// that the track just got wider. Where the note then goes is not this: a chord is kept in
    /// pitch order, so <see cref="IPatternEdit.EnterChordNote"/> decides that and this only
    /// makes sure the column exists.
    ///
    /// Deliberately no undo step of its own. The notes leave one, so undo takes the chord back
    /// off and leaves the track wide, which is an empty column and not worth a press. A step
    /// here would mean a three note chord costing three presses to undo, two of which appear to
    /// do nothing.
    /// </remarks>
    private void MakeRoom(int track, int column)
    {
        int was = Song.ColumnsOn(track);

        Song.RoomForChord(track, column - 1);

        if (Song.ColumnsOn(track) == was) return;

        OnPropertyChanged(nameof(ColumnsHere));
        OnPropertyChanged(nameof(CanAddColumn));
        OnPropertyChanged(nameof(CanRemoveColumn));
        OnPropertyChanged(nameof(Widths));
    }

    /// <summary>
    /// Changes the notes of a pattern on the cursor's track, as one step of undo.
    /// </summary>
    /// <remarks>
    /// The way in for the sequencer's page, which edits a pattern as notes with lengths and need not
    /// be on the one the transport is passing. The track is widened first, for the reason
    /// <see cref="MakeRoom"/> gives: the step holds the pattern at the width it now has, so undo
    /// takes the notes back and leaves the song and its patterns agreeing on the width.
    /// </remarks>
    /// <param name="pattern">The pattern.</param>
    /// <param name="what">What the edit is, as the undo step is called.</param>
    /// <param name="columns">How many note columns the track has to have for it.</param>
    /// <param name="edit">The edit itself.</param>
    /// <param name="gathered">Whether it belongs to the step before it, as one turn of a wheel does.</param>
    public void WriteNotes(Pattern pattern, string what, int columns, Action edit, bool gathered = false)
    {
        MakeRoom(Cursor.Track, columns - 1);

        if (!gathered) History.Taking(pattern, what);

        ShowingDelays(edit);
        MarkDirty(what);
    }

    /// <summary>
    /// Changes the arrangement: which blocks stand where, how long the song is, what loops.
    /// </summary>
    /// <remarks>
    /// One step of undo holding the whole song, since moving a block writes in several patterns and
    /// may add some. Everything that shows the song is told afterwards.
    /// </remarks>
    /// <param name="what">What the edit is, as the undo step is called.</param>
    /// <param name="edit">The edit itself.</param>
    /// <param name="gathered">Whether it belongs to the step before it, where that was the same edit a moment ago.</param>
    public void Arrange(string what, Action<Song> edit, bool gathered = false)
    {
        if (!gathered) History.Settle();
        Changing(what);

        _arranging = true;

        try
        {
            ShowingDelays(() => edit(Song));
        }
        finally
        {
            _arranging = false;
        }

        RecordingsMoved();

        RefreshOrder();
        OnPropertyChanged(nameof(ColumnsHere));
        OnPropertyChanged(nameof(CanAddColumn));
        OnPropertyChanged(nameof(CanRemoveColumn));
        OnPropertyChanged(nameof(Widths));
        OnPropertyChanged(nameof(PatternLines));
        MarkDirty(what);
    }

    /// <summary>
    /// Where the play button starts the song, for a page with a place of its own to start from.
    /// </summary>
    /// <remarks>
    /// Nothing, and it plays from the top of the pattern in the mode the picker says. Answered, and
    /// it plays the song from there: a page drawn along the song has the song under its button.
    /// </remarks>
    public Func<TrackerPosition?>? StartsAt { get; set; }

    /// <summary>Takes the playing song to a place in it; nothing while it is not playing.</summary>
    /// <param name="to">The place.</param>
    public void PlayOnFrom(TrackerPosition to) => _player.JumpTo(to);

    /// <summary>
    /// Takes a track out of the song, with its notes, its effects and its mixer strip.
    /// </summary>
    /// <remarks>
    /// Carried to the end and cut off there, so the tracks after it move up in the song and in what
    /// is playing alike. The last one left stays.
    /// </remarks>
    /// <param name="track">The track.</param>
    public void RemoveTrack(int track)
    {
        int last = Song.TrackCount - 1;

        if (track < 0 || track > last || last < Song.MinTrackCount) return;

        Changing("removing a track");

        if (Song.MoveTrack(track, last)) _player.MoveTrack(track, last);

        Song.SetTrackCount(last);
        Cursor = Cursor.Clamp(CurrentPattern?.Lines ?? 0, last, Widths);
        SyncInstruments();
        RefreshStrips();
        PointEffectSlot();
        MarkDirty("removing a track");

        OnPropertyChanged(nameof(TrackCount));

        Status = $"Removed track {track + 1:00}";
    }

    /// <summary>Which notes are still held, however they arrived, so a chord can be recognised.</summary>
    /// <remarks>
    /// A press while another key is still down is a chord while the transport is stopped, and
    /// goes into the next note column; the same key arriving again is the keyboard repeating
    /// and is an ordinary note. Both sources are counted together, since a hand on the hardware
    /// and a hand on the letter rows are the same hand.
    ///
    /// While the transport runs it says nothing about chords, since the line a note belongs to
    /// is the moment it was struck rather than the hand it was struck with. It is still what
    /// tells a repeat from a press.
    /// </remarks>
    private readonly HashSet<int> _holding = new();

    /// <summary>What a press means, given what is already held.</summary>
    private readonly Tracker.Interfaces.INotePress _pressed = new Tracker.NotePress();

    /// <summary>How close together two notes have to be struck to be one chord.</summary>
    private readonly Tracker.Interfaces.IChordWindow _window = new Tracker.ChordWindow();

    /// <summary>How long a line is in stopwatch ticks, which is what the window is held to.</summary>
    private long LineTicks =>
        (long)(Song.Timing.SecondsPerLine * System.Diagnostics.Stopwatch.Frequency);

    /// <summary>Which line the notes under the hand are being written on, or -1 when none is.</summary>
    /// <remarks>
    /// Stepping, it is the line the first note of the chord went on and it is forgotten when the
    /// last key comes up. Running, it is the line the last note went on and it is forgotten by
    /// the next note landing on another one, which is what lets two notes a few milliseconds
    /// apart share a line without either key being held for the other.
    /// </remarks>
    private int _chordLine = -1;

    /// <summary>
    /// When the first note on that line was struck, which is what the window is measured from.
    /// </summary>
    /// <remarks>
    /// The first and not the one before, so a chord is the notes within one window of its
    /// beginning rather than a chain that carries on for as long as somebody keeps playing
    /// inside it.
    /// </remarks>
    private long _chordWhen;

    /// <summary>
    /// Which pattern that line is in, which is not always the one on the screen: a chord struck
    /// just before the end of a pattern belongs to the first line of the next.
    /// </summary>
    private Pattern? _chordPattern;

    /// <summary>Which note column it began in, which is the one the cursor was on.</summary>
    private int _chordStart;

    /// <summary>
    /// And how many of its columns are written, which is how many notes it has so far.
    /// </summary>
    /// <remarks>
    /// A count rather than the last column used, because the notes are kept in pitch order and
    /// the one that just arrived may have gone anywhere among them.
    /// </remarks>
    private int _chordFilled;

    /// <summary>
    /// A key has come up, so the chord it was part of may be over.
    /// </summary>
    /// <remarks>
    /// The note is let go of here, which is the whole of what a key coming up means: it starts
    /// the sound's own release, the same as a pattern's OFF. A recording that is one shot is
    /// left alone by <c>LetAudition</c>, since a take cut off part way through is not the sound
    /// the instrument makes.
    ///
    /// Called for both kinds of keyboard. A letter key has no release of its own in the note
    /// path, so the view raises one, and without it the first chord anybody typed would go on
    /// filling columns for the rest of the session.
    ///
    /// The last key coming up ends the chord only while the transport is stopped, since that is
    /// the only time the hand is what decides a line. Running, the line does, so a staccato pair
    /// struck inside one line still shares it, and the line is given up by the next note landing
    /// on another one.
    /// </remarks>
    public void LetNote(Note note)
    {
        if (!note.IsPlayable) return;

        _holding.Remove(note.Semitone);

        if (_holding.Count == 0 && !_player.IsPlaying) _chordLine = -1;

        if (_sounding.Remove(note.Semitone, out var instrument)) _player.LetPreview(instrument, note);
    }

    /// <summary>A key went down on a channel this track listens to.</summary>
    /// <remarks>
    /// It arrives on the MIDI thread, and the pattern and the cursor belong to the drawing thread.
    /// The moment is taken here as it arrives rather than when the drawing thread gets round to
    /// it, since that is the moment the note belongs to.
    ///
    /// What it does not do is send the note out of the track's port. That is the road's, through
    /// <see cref="Midi.PortPlays"/>, and it happens on the thread the key arrived on rather than
    /// after this post: a note handed to the drawing thread first is a note that leaves late.
    /// </remarks>
    /// <param name="track">The track, counted from nought.</param>
    /// <param name="note">The note.</param>
    /// <param name="volume">The velocity, as the volume column holds it.</param>
    public void PressOnTrack(int track, Note note, int volume)
    {
        long arrived = System.Diagnostics.Stopwatch.GetTimestamp();

        Dispatcher.UIThread.Post(() => EnterTrackNote(track, note, volume, arrived));
    }

    /// <summary>That key came up.</summary>
    /// <remarks>Both halves, for the reason <see cref="PressOnTrack"/> gives.</remarks>
    /// <param name="track">The track, counted from nought.</param>
    /// <param name="note">The note.</param>
    public void ReleaseOnTrack(int track, Note note)
    {
        long arrived = System.Diagnostics.Stopwatch.GetTimestamp();

        Dispatcher.UIThread.Post(() => LetTrackNote(track, note, arrived));
    }

    /// <summary>
    /// Everything a hand does on this half of the application, told once.
    /// </summary>
    /// <remarks>
    /// The tracker's own road, the same shape a panel's is: what it hears it sounds on the track
    /// the hand is on, and the monitor is told in the same breath so a drawn keyboard lights for
    /// a letter typed into the pattern. It never used to, since typing sounded a note and said so
    /// to nothing, and a keyboard open beside the pattern sat dark while a part was being written
    /// into it.
    ///
    /// The port is on it beside the engine, which is what closes the last hole in the out half:
    /// the pattern fed a track's MIDI out and a track's own MIDI in fed it, and the keyboard
    /// under somebody's hand did not, so a track with a hardware synth on its out and no
    /// instrument of its own was silent under the hands and played perfectly from the pattern.
    /// The engine is first, since a port can block and the sound may not wait on a device.
    ///
    /// Built per ask, which costs an array: what it holds are three objects this already has, and
    /// two of them are settled after this is constructed.
    /// </remarks>
    public Midi.Interfaces.IPlays Plays => MidiKeys is { } watching
        ? new Midi.MidiRouter(this, _out, watching)
        : new Midi.MidiRouter(this, _out);

    /// <summary>
    /// The track's MIDI out standing on the road.
    /// </summary>
    /// <remarks>
    /// One of these rather than one per ask, unlike everything else the road is made of, and the
    /// memory is what forces it: a release is sent where its press went, and a press and the
    /// release after it are two events. It reads the port per event, since that is set after this
    /// is built and a track with none simply sends nothing.
    /// </remarks>
    private readonly Midi.PortPlays _out;

    /// <inheritdoc cref="Midi.Interfaces.IPlays.Press"/>
    /// <remarks>
    /// The hand is the cursor's track here, which is what this half of the application means by
    /// it, and a track named outright is a track's own MIDI in naming itself.
    /// </remarks>
    public void Press(int track, Note note, int volume)
    {
        if (track == Midi.MidiRouter.TheHand) PreviewNote(note, volume);
        else PressOnTrack(track, note, volume);
    }

    /// <inheritdoc cref="Midi.Interfaces.IPlays.Let"/>
    /// <remarks>To wherever the press went. See <see cref="Press"/>.</remarks>
    public void Let(int track, Note note)
    {
        if (track == Midi.MidiRouter.TheHand) LetNote(note);
        else ReleaseOnTrack(track, note);
    }

    /// <inheritdoc cref="Midi.Interfaces.IPlays.Bend"/>
    /// <remarks>See <see cref="Press"/> for what the hand means here.</remarks>
    public void Bend(int track, double lean) =>
        _player.BendTrack(track == Midi.MidiRouter.TheHand ? _cursorTrack : track, lean);

    /// <inheritdoc cref="Midi.Interfaces.IPlays.Modulate"/>
    /// <remarks>See <see cref="Press"/> for what the hand means here.</remarks>
    public void Modulate(int track, double amount) =>
        _player.ModulateTrack(track == Midi.MidiRouter.TheHand ? _cursorTrack : track, amount);

    /// <inheritdoc cref="Midi.Interfaces.IWheels.Bend"/>
    /// <remarks>
    /// **Not posted to the drawing thread**, unlike a note, and the difference is what each of
    /// them touches. A note moves the cursor and writes into the pattern, which are the drawing
    /// thread's; a wheel touches the sounding voices and nothing on the screen, and the mixer
    /// takes its own lock. Posted, a bend would arrive at whatever rate the window is being
    /// drawn at, which is a slide that steps.
    ///
    /// The cursor's track, which is the track a key from this keyboard plays: the wheel is on
    /// the same instrument as the keys and means the notes they are making. Read off
    /// <see cref="_cursorTrack"/> rather than off the cursor itself, since a cursor is a shape
    /// and this is not the thread that owns it.
    /// </remarks>
    public void Bend(double lean) => _player.BendTrack(_cursorTrack, lean);

    /// <inheritdoc cref="Midi.Interfaces.IWheels.Modulate"/>
    /// <remarks>The same track and for the same reason. See <see cref="Bend(double)"/>.</remarks>
    public void Modulate(double amount) => _player.ModulateTrack(_cursorTrack, amount);

    /// <summary>Holds one track's notes off their pitch, for a wheel that named its track.</summary>
    /// <remarks>
    /// The track that claimed the port rather than the cursor's, which is the whole of what a
    /// track's MIDI in means: a sequencer feeding four tracks is four hands and each keeps its
    /// own wheel.
    /// </remarks>
    /// <param name="track">The track, counted from nought.</param>
    /// <param name="lean">Where the wheel is, -1 to 1.</param>
    public void BendTrack(int track, double lean) => _player.BendTrack(track, lean);

    /// <summary>And its modulation wheel.</summary>
    /// <remarks>The same track and for the same reason. See <see cref="BendTrack"/>.</remarks>
    /// <param name="track">The track, counted from nought.</param>
    /// <param name="amount">How far up the wheel is, 0 to 1.</param>
    public void ModulateTrack(int track, double amount) => _player.ModulateTrack(track, amount);

    /// <inheritdoc/>
    /// <remarks>
    /// The rack borrowing the engine, so it goes to the loose bus a note played by hand goes to
    /// rather than to any track. See <see cref="Midi.Interfaces.IWheels.Bend"/> for why it is not
    /// posted.
    /// </remarks>
    public void Bend(TrackerInstrument? instrument, double lean) =>
        _player.BendPreview(instrument, lean);

    /// <inheritdoc/>
    public void Modulate(TrackerInstrument? instrument, double amount) =>
        _player.ModulatePreview(instrument, amount);

    /// <summary>
    /// Every key held on a track through its MIDI in: the instrument it sounded on, the column it
    /// went into, and the line and place in the order it was written on.
    /// </summary>
    /// <remarks>
    /// Apart from the keyboard's own held keys, because these are about a track and not about
    /// the cursor, and the two can be playing at once.
    /// </remarks>
    private readonly Dictionary<(int Track, int Semitone), (TrackerInstrument? Instrument, int Column, int Line, int Order)> _trackHeld = new();

    /// <summary>
    /// The line the last note played into each track was written on while the transport ran, how
    /// many of its columns that filled, and when the first of them was struck.
    /// </summary>
    /// <remarks>
    /// What makes a chord a chord while the transport runs, since the keys held say nothing
    /// about it there: two notes belong on one line because they were struck within one line of
    /// each other, and either key may already be up by the time the other arrives. A note
    /// landing on another line takes the track's entry with it, so the first note on a line
    /// writes into the first column and whatever was already there is played over rather than
    /// pushed along. The moment is <see cref="Tracker.Interfaces.IChordWindow"/>'s, which is what
    /// keeps a chord struck either side of the half way point between two lines on one of them.
    ///
    /// Per track, because a sequencer feeding four tracks is four hands as far as this is
    /// concerned, and apart from <see cref="_chordLine"/>, which is the cursor's keyboard.
    /// </remarks>
    private readonly Dictionary<int, (int Order, int Line, int Filled, long When)> _trackLine = new();

    /// <summary>How a volume becomes a velocity for a track's MIDI out.</summary>
    private readonly Music.Interfaces.IMidiNoteInput _wire = new Music.MidiNoteInput();

    /// <summary>
    /// Plays a note on a track that claimed it by its MIDI in, sends it on through the track's
    /// MIDI out, and writes it into that track while record is armed.
    /// </summary>
    /// <remarks>
    /// The cursor is not moved to the track: a sequencer playing four tracks into four tracks
    /// here would otherwise drag it about four times a beat.
    ///
    /// Where it is written is the line nearest the moment it arrived while the transport runs,
    /// in whichever pattern that line is in, and the cursor's line while it does not, stepping
    /// down the way typing does.
    ///
    /// Notes that land on one line share it, a column each, and the track widens to fit them; a
    /// line with more notes on it than a track can hold keeps the ones it has room for. Running,
    /// landing on one line is the whole of what makes a chord, which is why a part played legato
    /// is written as it was played rather than stacked into the columns of whichever line the
    /// first note of the phrase fell on. Stopped, there is no clock to ask, so the keys held
    /// together are the chord and they go on the line the first of them went on.
    ///
    /// A key already down is not struck again, since a device does not send a second press
    /// without a release and a repeat here would stack a voice for nothing.
    /// </remarks>
    /// <param name="track">The track, counted from nought.</param>
    /// <param name="note">The note.</param>
    /// <param name="volume">The velocity, as the volume column holds it.</param>
    /// <param name="arrived">When the note arrived, as <c>Stopwatch.GetTimestamp</c> gives it; nought for now.</param>
    /// <param name="play">
    /// Whether the note is also sounded on that track. False where whatever played it has already
    /// made the sound, which is a plugin's own pattern being written down. What goes out of the
    /// track's port is not decided here at all: that is the road's, through
    /// <see cref="Midi.PortPlays"/>, so this is the writing down and nothing else.
    /// </param>
    internal void EnterTrackNote(int track, Note note, int volume, long arrived = 0, bool play = true)
    {
        if (track < 0 || track >= Song.TrackCount || !note.IsPlayable) return;
        if (_trackHeld.ContainsKey((track, note.Semitone))) return;

        if (IgnoreVelocity) volume = TrackerCell.NoVolume;

        int held = 0;
        int line = -1;
        int order = OrderIndex;

        foreach (var ((onTrack, _), was) in _trackHeld)
        {
            if (onTrack != track) continue;

            held++;
            line = was.Line;
            order = was.Order;
        }

        var instrument = play ? Song.InstrumentAt(InstrumentForTrack(track)) : null;
        double sounds = 0d;

        if (instrument != null)
            sounds = _player.Preview(instrument, note, GainFor(volume), track, TrackerPlayer.HeldNoteSeconds);

        bool running = _player.IsPlaying;
        long when = arrived == 0 ? System.Diagnostics.Stopwatch.GetTimestamp() : arrived;

        bool chord = !running && held > 0;
        int late = 0;

        if (!chord)
        {
            if (running)
            {
                (var at, late) = Moment(track, when);
                line = at.Line;
                order = at.OrderIndex;
            }
            else
            {
                line = Cursor.Line;
                order = OrderIndex;
            }
        }

        int column = held;
        int? delay = null;
        long began = when;

        if (running)
        {
            column = 0;
            delay = late;

            if (_trackLine.TryGetValue(track, out var last) &&
                (_window.Together(last.When, when, LineTicks) || (last.Order == order && last.Line == line)))
            {
                column = last.Filled;
                began = last.When;

                if (!Song.ShowsDelay(track))
                {
                    order = last.Order;
                    line = last.Line;
                }
            }
        }

        _trackHeld[(track, note.Semitone)] = (instrument, column, line, order);

        Meters();

        /* How long it will sound. See PreviewNote for what nought costs a recording's playhead. */
        Played(track, note, sounds);

        var pattern = running ? Song.PatternAt(order) : CurrentPattern;

        if (pattern == null || !IsRecording || HoldsNoNotes(track)) return;
        if (line < 0 || line >= pattern.Lines) return;

        MakeRoom(track, column);

        if (column >= Song.ColumnsOn(track)) return;

        if (running) _trackLine[track] = (order, line, column + 1, began);

        Edits.EnterNote(pattern, new PatternCursor(line, track, CellColumn.Note, column), note,
            InstrumentForTrack(track), volume, delay);

        if (!chord && !running) StepDown();
    }

    /// <summary>
    /// Lets go of a note a track's MIDI in played, where it was sounded.
    /// </summary>
    /// <remarks>
    /// A note-off is written into the column it went into, on the line nearest the moment it
    /// arrived, only while the transport runs and <see cref="RecordNoteOffs"/> has asked for it: a
    /// release with the transport stopped has no line of its own to land on.
    ///
    /// A cell holds one thing, so a key let go of inside the line it was struck in ends on the next
    /// one rather than over its own note, and a line that already has a note needs no ending.
    /// </remarks>
    /// <param name="track">The track, counted from nought.</param>
    /// <param name="note">The note.</param>
    /// <param name="arrived">When the release arrived, as <c>Stopwatch.GetTimestamp</c> gives it; nought for now.</param>
    internal void LetTrackNote(int track, Note note, long arrived = 0)
    {
        if (!_trackHeld.Remove((track, note.Semitone), out var was)) return;

        if (was.Instrument != null) _player.LetPreview(was.Instrument, note);

        if (!RecordNoteOffs || !IsRecording || !_player.IsPlaying) return;

        var (at, delay) = Moment(track, arrived == 0 ? System.Diagnostics.Stopwatch.GetTimestamp() : arrived);

        if (was.Column >= Song.ColumnsOn(track)) return;

        if (at.OrderIndex == was.Order && at.Line == was.Line) (at, delay) = (at with { Line = at.Line + 1 }, 0);

        if (Song.PatternAt(at.OrderIndex) is not { } pattern || at.Line >= pattern.Lines) return;
        if (pattern[at.Line, track, was.Column].Note.IsPlayable) return;

        Edits.EnterNoteOff(pattern, new PatternCursor(at.Line, track, CellColumn.Note, was.Column), delay);
    }

    /// <summary>Forgets every held key, for the moment the keyboard goes somewhere else.</summary>
    /// <remarks>
    /// The release will be delivered wherever the keys went instead and this will never hear
    /// it, so without this the next note typed would be read as part of a chord begun before
    /// somebody clicked away.
    /// </remarks>
    public void LetAllNotes()
    {
        _holding.Clear();
        _chordLine = -1;

        foreach (var (semitone, instrument) in _sounding)
            _player.LetPreview(instrument, new Note(semitone));

        _sounding.Clear();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It arrives on the MIDI thread, and everything it touches from there, the cursor, the
    /// pattern and the grid's redraw, belongs to the drawing thread.
    /// </remarks>
    public void PlayMidiNote(Note note, int volume)
    {
        long arrived = System.Diagnostics.Stopwatch.GetTimestamp();

        Dispatcher.UIThread.Post(() => EnterNote(note, volume, arrived));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// **Down the road, because the press went down the road**, which is what
    /// <see cref="EnterNote(Note, int, long)"/> does with it: the two halves of one key press have to reach the
    /// same listeners or one of them is left holding it. The half that would be left is the
    /// track's MIDI out, and what it holds is a note, so a synth on the other end of the port
    /// would have held that key for as long as the application ran.
    ///
    /// Here it also writes a note-off into the pattern, and only when
    /// <see cref="RecordNoteOffs"/> has asked for that.
    ///
    /// The note is not looked at for the writing. A note-off ends whatever that track is
    /// sounding rather than one particular note, so which key was let go of does not change what
    /// gets written; it is here because the caller has it and the road needs it.
    /// </remarks>
    public void ReleaseMidiNote(Note note)
    {
        Dispatcher.UIThread.Post(() => Plays.Let(Midi.MidiRouter.TheHand, note));

        if (!RecordNoteOffs) return;

        Dispatcher.UIThread.Post(EnterNoteOff);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// No track is named, deliberately: the rack's keyboard may be playing an instrument that
    /// is in no song at all, so it goes through nobody's fader and moves no strip's meter.
    /// The master's still moves, because everything reaches the card through the master and
    /// that meter is the one measuring what you actually hear.
    /// </remarks>
    public double Audition(TrackerInstrument instrument, Note note, int volume,
                           double holdSeconds = TrackerPlayer.PreviewHoldSeconds)
    {
        Meters();

        return _player.Preview(instrument, note, GainFor(volume), holdSeconds: holdSeconds);
    }

    /// <inheritdoc/>
    public void Let(TrackerInstrument instrument, Note note) => _player.LetPreview(instrument, note);

    /// <inheritdoc/>
    public void Silence(TrackerInstrument instrument) => _player.CutPreview(instrument);

    /// <inheritdoc/>
    /// <remarks>
    /// The engine is brought up first, so the first note played is not the one that waits for
    /// the plugin to open.
    /// </remarks>
    public Audio.Plugins.Interfaces.IPluginParameters? PluginFor(TrackerInstrument instrument)
    {
        if (instrument == null || !instrument.IsPlugin) return null;

        _player.EnsureEngine();

        return _player.PreviewPlayerFor(instrument);
    }

    /// <summary>
    /// Turns a volume column into a gain, with an empty column meaning the instrument's own
    /// level rather than silence.
    /// </summary>
    private static float GainFor(int volume) =>
        volume == TrackerCell.NoVolume
            ? 1f
            : Math.Clamp(volume, 0, TrackerCell.MaxVolume) / (float)TrackerCell.MaxVolume;

    /// <summary>
    /// Writes OFF where the cursor is, which ends whatever that track is sounding.
    /// </summary>
    /// <remarks>
    /// Only while record is armed, unlike Delete: this is typing, and typing into a pattern
    /// nobody armed is how a song gets edited by accident.
    /// </remarks>
    public void EnterNoteOff()
    {
        if (CurrentPattern == null || !IsRecording || HoldsNoNotes(Cursor.Track)) return;

        Edits.EnterNoteOff(CurrentPattern, Cursor);
        StepDown();
    }

    /// <summary>
    /// Types one hexadecimal digit into whichever column the cursor is in.
    /// </summary>
    /// <remarks>
    /// The caret only steps down when the digit finished the value it was filling, so a two
    /// digit column takes two keystrokes and moves once.
    /// </remarks>
    public void EnterHexDigit(char digit)
    {
        if (CurrentPattern == null || !IsRecording || HoldsNoNotes(Cursor.Track)) return;
        if (!Edits.EnterHexDigit(CurrentPattern, Cursor, digit)) return;

        _digits = _digitsAt == Cursor ? _digits + 1 : 1;
        _digitsAt = Cursor;

        if (_digits < 2) return;

        _digitsAt = null;

        if (Cursor.Column == CellColumn.Amount && CommandAtCursor.Command == TrackerCommand.Tempo)
        {
            int typed = CommandAtCursor.Parameter;
            var pattern = CurrentPattern;
            var at = Cursor;

            pattern[at.Line, at.Track, at.NoteColumn] = pattern[at.Line, at.Track, at.NoteColumn] with { Effect = TrackerCommand.None };
            TempoAt(at.Line, typed);
        }

        StepDown();
    }

    /// <summary>Writes a typed tempo into the pattern's tempo lane rather than keeping it in a cell.</summary>
    private readonly ITempoSteps _tempoSteps = new TempoSteps();

    /// <summary>
    /// Writes a tempo from a line on into the song's tempo lane, as one step of undo, and says so;
    /// a tempo no song can have is refused and said.
    /// </summary>
    /// <remarks>
    /// What typing <c>T</c> and two digits does, and what the command popup's tempo does: tempo is
    /// kept in the lane and nowhere else, so neither leaves anything in the cell.
    /// </remarks>
    /// <param name="line">The line the tempo starts on.</param>
    /// <param name="bpm">Beats a minute.</param>
    private void TempoAt(int line, int bpm)
    {
        if (CurrentPattern is not null) StepTempo(Song.LineOf(OrderIndex, line), bpm);
    }

    /// <summary>Writes a step into the song's tempo, as a typed tempo command does.</summary>
    /// <param name="line">The line, counted along the song.</param>
    /// <param name="bpm">The tempo from there on.</param>
    public void StepTempo(int line, int bpm)
    {

        if (bpm < TrackerTiming.MinBpm)
        {
            Status = $"T{bpm:X2} is {bpm} beats a minute, under the {TrackerTiming.MinBpm:0} a song allows, so no tempo was written";
            return;
        }

        Changing("a tempo");

        _tempoSteps.Step(Song, line, bpm);

        Lanes?.Restock();
        MixerLanes?.Restock();
        MarkDirty("a tempo");

        Status = $"{bpm} beats a minute from line {line:00} of the song";
    }

    /// <summary>The field the last digit went into, or nothing once its value was finished.</summary>
    private PatternCursor? _digitsAt;

    /// <summary>How many digits have gone into <see cref="_digitsAt"/> in a row.</summary>
    private int _digits;

    /// <summary>
    /// Names the command under the cursor by a letter or digit, keeping its amount, and moves on to
    /// the amount, which is what gets typed next.
    /// </summary>
    public void EnterEffectCommand(char command)
    {
        if (CurrentPattern == null || !IsRecording || HoldsNoNotes(Cursor.Track)) return;
        if (Edits.EnterEffectCommand(CurrentPattern, Cursor, command))
            Cursor = Cursor with { Column = CellColumn.Amount };
    }

    /// <summary>
    /// Delete. Clears the block if there is one, otherwise the column under the cursor.
    /// </summary>
    /// <remarks>
    /// Not gated on record, unlike typing a note. Hitting a letter key while jamming is easy
    /// to do by accident; pressing Delete is not, and a tracker where notes cannot be taken
    /// out without arming a record button is a tracker nobody can edit.
    /// </remarks>
    public void ClearAtCursor()
    {
        if (CurrentPattern == null) return;

        if (HasSelection)
        {
            DeleteSelection();
            return;
        }

        Edits.ClearAtCursor(CurrentPattern, Cursor);
        if (IsRecording) StepDown();
    }

    /// <summary>
    /// Pushes the track's cells down from the cursor, leaving an empty line where it is.
    /// </summary>
    /// <remarks>
    /// One track and not the whole pattern: a line inserted across every track would move parts
    /// nobody was editing out of time with the ones that were.
    /// </remarks>
    public void InsertLine()
    {
        if (CurrentPattern != null) Edits.InsertLine(CurrentPattern, Cursor);
    }

    /// <summary>Pulls the track's cells up over the cursor, which is the other half of it.</summary>
    public void DeleteLine()
    {
        if (CurrentPattern != null) Edits.DeleteLine(CurrentPattern, Cursor);
    }

    /// <summary>Moves the cursor and drops whatever block was drawn, which is the plain case.</summary>
    public void MoveCursor(int lineDelta, int trackDelta, int columnDelta) =>
        MoveCursor(lineDelta, trackDelta, columnDelta, extend: false);

    /// <summary>
    /// Moves the cursor, and with <paramref name="extend"/> drags the block along with it.
    /// Moving without extending drops the block, the way every editor does it.
    /// </summary>
    public void MoveCursor(int lineDelta, int trackDelta, int columnDelta, bool extend)
    {
        if (CurrentPattern == null) return;

        var moved = Cursor;
        if (lineDelta != 0) moved = moved.MoveLine(lineDelta, CurrentPattern.Lines);
        if (trackDelta != 0) moved = moved.MoveTrack(trackDelta, CurrentPattern.TrackCount);
        if (columnDelta != 0) moved = moved.MoveColumn(columnDelta, CurrentPattern.TrackCount, Widths);

        if (extend) Selection = Selection.IsEmpty ? PatternSelection.At(Cursor).ExtendTo(moved) : Selection.ExtendTo(moved);
        else Selection = PatternSelection.None;

        Cursor = moved;
    }

    /// <summary>
    /// How many note columns each track of this song shows, as the cursor and the metrics ask.
    /// </summary>
    /// <remarks>
    /// The song's list rather than the pattern's copy of it, because this is what the cursor is
    /// moved against and the cursor belongs to the song rather than to whichever pattern is
    /// open. They cannot differ: every pattern is given the song's counts.
    /// </remarks>
    public NoteColumns Widths => new(Song.NoteColumns, DelaysShown);

    /// <summary>Whether each track shows its delay column, for the grid. A new list each time, so a change is seen.</summary>
    public IReadOnlyList<bool> DelaysShown => Enumerable.Range(0, Song.TrackCount).Select(Song.ShowsDelay).ToArray();

    /// <summary>Whether the cursor's track holds notes, and so can show a delay column.</summary>
    public bool CanShowDelay => !Song.IsAudio(Cursor.Track);

    /// <summary>Whether the cursor's track shows its delay column.</summary>
    /// <remarks>
    /// The song's and undone like the note columns. Hiding it leaves the delays that are written
    /// where they are, and they are still played.
    /// </remarks>
    public bool ShowsDelay
    {
        get => Song.ShowsDelay(Cursor.Track);
        set
        {
            int track = Cursor.Track;

            if (track < 0 || track >= Song.Mix.Count || Song.IsAudio(track) || value == Song.ShowsDelay(track)) return;

            Changing("the delay column");

            Song.Mix[track].ShowsDelay = value;

            MarkDirty("the delay column");
            DelaysMoved();
        }
    }

    /// <summary>A track shows its delay column or stopped showing it, which the cursor may have been on.</summary>
    private void DelaysMoved()
    {
        if (Cursor.Column == CellColumn.Delay && !ShowsDelay) Cursor = Cursor with { Column = CellColumn.Effect };

        OnPropertyChanged(nameof(ShowsDelay));
        OnPropertyChanged(nameof(CanShowDelay));
        OnPropertyChanged(nameof(DelaysShown));
        OnPropertyChanged(nameof(Widths));
    }

    /// <summary>
    /// Makes an edit that can carry delays from one track to another, and shows the column on a
    /// track that had none and now does.
    /// </summary>
    /// <remarks>
    /// Or a pasted note would start late with nothing on the screen saying why. A track whose
    /// column was hidden over delays it already had stays as it was left.
    /// </remarks>
    private void ShowingDelays(Action edit)
    {
        var had = Song.DelayedTracks();

        edit();

        bool shown = false;

        foreach (int track in Song.DelayedTracks())
        {
            if (had.Contains(track) || Song.ShowsDelay(track) || track >= Song.Mix.Count) continue;

            Song.Mix[track].ShowsDelay = true;
            shown = true;
        }

        if (shown) DelaysMoved();
    }

    /// <summary>How many note columns the track the cursor is in shows.</summary>
    public int ColumnsHere => Song.ColumnsOn(Cursor.Track);

    /// <summary>Whether that track could show one more, and one fewer.</summary>
    public bool CanAddColumn => ColumnsHere < Song.MaxNoteColumns;

    /// <summary>And whether it could show one fewer.</summary>
    public bool CanRemoveColumn => ColumnsHere > Song.MinNoteColumns;

    /// <summary>
    /// Gives the track the cursor is in one more note column, or takes its last one away.
    /// </summary>
    /// <remarks>
    /// An edit like any other: it leaves an undo step, marks the song unsaved and is announced
    /// as a song step rather than a pattern step, since the count belongs to the song and a
    /// narrowing throws cells out of every pattern at once.
    ///
    /// The cursor is pulled back inside the track afterwards, or taking away the column it was
    /// sitting in would leave it pointing at a cell that is no longer there.
    /// </remarks>
    public void SetColumns(int count)
    {
        int track = Cursor.Track;
        if (track < 0 || track >= Song.TrackCount) return;
        if (count == Song.ColumnsOn(track)) return;

        Changing("a track's note columns");

        if (!Song.SetColumns(track, count)) return;

        Cursor = Cursor.Clamp(CurrentPattern?.Lines ?? 0, Song.TrackCount, Widths);
        Selection = PatternSelection.None;

        MarkDirty("a track's note columns");
        ColumnsMoved();
    }

    /// <summary>A track is a different width, so everything measured in columns is stale.</summary>
    private void ColumnsMoved()
    {
        OnPropertyChanged(nameof(ColumnsHere));
        OnPropertyChanged(nameof(CanAddColumn));
        OnPropertyChanged(nameof(CanRemoveColumn));
        OnPropertyChanged(nameof(Widths));
    }

    /// <summary>
    /// Takes back the note columns nothing is written in any more.
    /// </summary>
    /// <remarks>
    /// What clearing asks for. A track that grew to three columns while a chord was played into
    /// it stays three columns wide once the chord is deleted, and every one of them is width on
    /// the screen, so emptying a track has to be allowed to give the room back.
    ///
    /// By what the whole song uses rather than what this pattern does, since the count is the
    /// song's: narrowing on one pattern's emptiness would throw away another pattern's chords.
    ///
    /// It leaves a step of its own and is meant to. Clearing a track is two things that undo
    /// separately, the notes and the room, and both of them are visible: the first press back
    /// widens the track and the second puts the music in it.
    /// </remarks>
    private void Narrow(int track)
    {
        int used = Song.ColumnsUsed(track);
        if (used == Song.ColumnsOn(track)) return;

        Changing("a track's note columns");

        if (!Song.SetColumns(track, used)) return;

        Cursor = Cursor.Clamp(CurrentPattern?.Lines ?? 0, Song.TrackCount, Widths);
        Selection = PatternSelection.None;

        MarkDirty("a track's note columns");
        ColumnsMoved();
    }

    /// <summary>One more note column on the track the cursor is in.</summary>
    [RelayCommand]
    private void AddColumn() => SetColumns(ColumnsHere + 1);

    /// <summary>And one fewer, which throws away what was written in the one that goes.</summary>
    [RelayCommand]
    private void RemoveColumn() => SetColumns(ColumnsHere - 1);

    /// <summary>
    /// Puts the cursor exactly there, for a click on the grid.
    /// </summary>
    /// <remarks>
    /// The block is left alone, since a click that begins a drag sets the cursor before the
    /// drag has said anything about a selection.
    /// </remarks>
    public void SetCursor(PatternCursor value) => Cursor = value;

    /// <summary>
    /// Points a track at an instrument. Existing notes keep the instrument they were written
    /// with; this only decides what new notes on that track get.
    /// </summary>
    public async Task AssignInstrumentToTrack(int track, int instrument)
    {
        if (track < 0 || track >= Song.TrackCount) return;

        var chosen = Song.InstrumentAt(instrument);
        if (chosen == null || HoldsNoNotes(track)) return;

        int previous = Song.GetInstrumentTrack(instrument);
        var displaced = Song.InstrumentAt(Song.GetTrackInstrument(track));

        Changing("pointing a track at an instrument");

        Song.SetTrackInstrument(track, instrument);
        SyncInstruments();
        RefreshStrips();
        PointEffectSlot();
        MarkDirty("pointing a track at an instrument");

        if (previous == track)
            Status = $"'{chosen.Name}' is already on track {track + 1:00}";
        else if (displaced != null && displaced != chosen)
            Status = $"Track {track + 1:00} now plays '{chosen.Name}'. '{displaced.Name}' came off it.";
        else if (previous >= 0)
            Status = $"Moved '{chosen.Name}' from track {previous + 1:00} to track {track + 1:00}";
        else
            Status = $"Track {track + 1:00} plays '{chosen.Name}'";

        await OfferToPointNotesAt(track, instrument, chosen);
    }

    /// <summary>
    /// Notes already written on a track keep the instrument they were typed with, so binding a
    /// new one to the track leaves them addressed to the old. This is where that is offered to
    /// be put right.
    /// </summary>
    /// <remarks>
    /// Asked rather than done. Renumbering is the answer nearly every time, because a track
    /// showing one instrument and playing another is not something anybody means; but a track
    /// deliberately carrying two instruments turn and turn about is a real thing to write, and
    /// rewriting that without being asked would be taking somebody's arrangement apart.
    /// </remarks>
    private async Task OfferToPointNotesAt(int track, int instrument, TrackerInstrument chosen)
    {
        int stranded = Song.NotesAddressedElsewhere(track, instrument);
        if (stranded == 0) return;

        bool confirmed = await ConfirmDialog.AskAsync(
            "Point the notes at it",
            $"Track {track + 1:00} has {stranded} note(s) still addressed to another instrument. "
                + $"They will go on playing what they name, and '{chosen.Name}' will never sound. "
                + "Point them at it? The notes, volumes and effects stay as they are.",
            "Point them at it");

        if (!confirmed)
        {
            Status = $"Track {track + 1:00} plays '{chosen.Name}', but its {stranded} note(s) still name another instrument.";
            return;
        }

        Changing("pointing the notes at an instrument");

        int changed = Song.PointNotesAtTrackInstrument(track, instrument);

        RefreshStrips();
        MarkDirty("pointing the notes at an instrument");

        Status = $"Pointed {changed} note(s) on track {track + 1:00} at '{chosen.Name}'";
    }

    /// <summary>
    /// Moves a whole track to another position: its notes, its instrument, its effects and its
    /// mixer strip, in the song and in what is playing.
    /// </summary>
    /// <remarks>
    /// The song and what is playing have to move together, or the notes arrive at the new track
    /// and the sound answers on the old one.
    ///
    /// The cursor follows the track it was on rather than staying at its number, so dragging a
    /// track does not also move the caret to somebody else's part. An instrument lives on one
    /// track, which is why the status line says what moved and what was pushed off it.
    /// </remarks>
    public void MoveTrack(int from, int to)
    {
        if (from == to) return;
        if (from < 0 || from >= Song.TrackCount || to < 0 || to >= Song.TrackCount) return;

        var moved = Song.InstrumentAt(Song.GetTrackInstrument(from));

        Changing("moving a track");

        if (!Song.MoveTrack(from, to)) return;

        _player.MoveTrack(from, to);

        SyncInstruments();
        RefreshStrips();
        PointEffectSlot();
        MarkDirty("moving a track");

        Cursor = Cursor with { Track = Song.WhereTrackWent(Cursor.Track, from, to) };

        Status = moved == null
            ? $"Moved track {from + 1:00} to {to + 1:00}"
            : $"Moved track {from + 1:00} to {to + 1:00}, '{moved.Name}' with it";
    }

    /// <summary>Takes the instrument off a track, which leaves the track with no sound source.</summary>
    /// <remarks>
    /// Nothing, rather than something else. It used to fall back to whichever instrument was
    /// picked out in the list, which is how a track with nothing on it came to make a sound.
    /// </remarks>
    public void ClearTrackInstrument(int track)
    {
        Changing("taking an instrument off a track");

        Song.SetTrackInstrument(track, TrackerCell.NoInstrument);
        SyncInstruments();
        RefreshStrips();
        PointEffectSlot();
        MarkDirty("taking an instrument off a track");
        Status = $"Track {track + 1:00} has no instrument";
    }

    /// <summary>
    /// What a track plays, and nothing when it plays nothing. This is also the instrument a
    /// note typed on that track carries.
    /// </summary>
    /// <remarks>
    /// The track's own instrument and never the one picked out in the list beside the pattern.
    /// Those are two different questions and answering the first with the second is what made a
    /// track with no sound source play somebody else's: the keyboard sounded an instrument the
    /// track had not got, and typing wrote that instrument's number into a cell on it. A track
    /// with nothing on it makes no sound, playing or stopped, and a note typed into it goes in
    /// with the instrument column blank, which is what the sequencer already understands as
    /// "whatever this track last played", and that is nothing either.
    ///
    /// Which one is picked in the list is about the list: it is what a new track would be given
    /// and what the rack is showing, and it has never been a fact about this track.
    /// </remarks>
    private int InstrumentForTrack(int track) => Song.GetTrackInstrument(track);

    /// <summary>
    /// Drops the caret by the edit step, which is how typing a part walks down a track.
    /// </summary>
    /// <remarks>
    /// A step of nought is a deliberate setting and means the caret stays put, which is how a
    /// chord is typed into one line.
    /// </remarks>
    private void StepDown()
    {
        if (CurrentPattern == null || EditStep <= 0) return;
        Cursor = Cursor.MoveLine(EditStep, CurrentPattern.Lines);
    }

    /// <summary>
    /// Adds an empty pattern and a slot at the end of the order pointing at it, then goes there.
    /// </summary>
    private void AddPattern()
    {
        Changing("adding a pattern");

        int index = Song.AddPattern();
        Song.InsertSlot(Song.Order.Count, index);
        RefreshOrder();
        MarkDirty("adding a pattern");
        OrderIndex = Song.Order.Count - 1;
        Status = $"Added pattern {Song.Patterns[index].Name}";
    }

    /// <summary>
    /// Copies the pattern the picked slot plays, and puts the copy in the order right after it.
    /// </summary>
    /// <remarks>
    /// After it rather than at the end, because copying a pattern is almost always the start of
    /// a variation on the part you are listening to and you want to hear it in its place. Adding
    /// a fresh empty pattern still goes on the end, which is a different thing to want.
    ///
    /// A copy and not a second slot pointing at the same pattern. The order already allows the
    /// same pattern twice, and it is what you want for a part that really does repeat; this is
    /// for the other case, where the second one is about to become different. The cells and the
    /// automation lanes are both taken, so nothing moves together afterwards, and the new slot
    /// repeats and loops its lines the way the one it was copied from does.
    ///
    /// The cursor follows it, since a copy nobody is looking at is a copy nobody asked for.
    /// </remarks>
    private void CopyPattern()
    {
        if (Song.Order.Count == 0) return;

        int at = Math.Clamp(OrderIndex, 0, Song.Order.Count - 1);
        int pattern = Song.Order[at];

        if (Song.PatternAt(at) == null) return;

        Changing("copying a pattern");

        int copy = Song.ClonePattern(pattern);
        if (copy < 0) return;

        Song.InsertSlot(at + 1, copy, Song.RepeatAt(at));

        RefreshOrder();
        MarkDirty("copying a pattern");

        OrderIndex = at + 1;

        Status = $"Copied pattern {Song.Patterns[pattern].Name} into {Song.Patterns[copy].Name}";
    }

    /// <summary>
    /// Puts this slot's pattern into the order again, right after it.
    /// </summary>
    /// <remarks>
    /// The other half of copying, and the half that was missing altogether: the order is a list
    /// of patterns and until now there was no way to put one in it twice. A song is verse,
    /// verse, chorus, verse, and without this the only way to get the second verse was to copy
    /// the first, which makes two patterns that then have to be edited together for ever.
    ///
    /// Renoise offers both from the same button, a copy on the left and a repeat on the right,
    /// which is a distinction nobody can see. Two commands here, since the difference between
    /// them is the whole question: one of them makes a pattern and one of them does not.
    ///
    /// And it takes a count, because repeating a part is almost never once: a phrase is four or
    /// eight bars and asking for it one slot at a time is the same gesture four times. Real
    /// slots rather than a number on one slot saying how often it goes round, so a run reads
    /// down the list as a run, the loop range can be drawn across part of it, and the playhead
    /// has somewhere to be while it is on the third time through.
    /// </remarks>
    /// <param name="times">How many more slots to add. One when the menu says nothing.</param>
    private void RepeatPattern(int times)
    {
        if (Song.Order.Count == 0) return;

        int more = Math.Clamp(times <= 0 ? 1 : times, 1, Song.MaxRepeats);

        Changing("repeating a pattern");

        int at = Math.Clamp(OrderIndex, 0, Song.Order.Count - 1);
        int pattern = Song.Order[at];

        for (int i = 0; i < more; i++) Song.InsertSlot(at + 1 + i, pattern);

        RefreshOrder();
        MarkDirty("repeating a pattern");

        OrderIndex = at + more;

        string name = Song.Patterns.Count > pattern ? Song.Patterns[pattern].Name : "--";

        Status = more == 1
            ? $"Pattern {name} plays again at slot {OrderIndex:00}"
            : $"Pattern {name} plays {more + 1} times, slots {at:00} to {OrderIndex:00}";
    }

    /// <summary>What patterns a slot could be pointed at, for the menu that offers them.</summary>
    /// <remarks>
    /// Every pattern the song holds, whether or not it is in the order: one that has fallen out
    /// of the order is still somebody's work and pointing a slot back at it is how it is
    /// recovered. Named the way the order list names them, so the two read alike.
    /// </remarks>
    public IReadOnlyList<PatternChoice> PatternChoices =>
        Song.Patterns.Select((pattern, index) => new PatternChoice(index, pattern.Name)).ToList();

    /// <summary>
    /// Points the picked slot at another pattern.
    /// </summary>
    /// <remarks>
    /// The slot changes and nothing about either pattern does, which is what makes an order a
    /// list of what plays rather than a list of what exists. Renoise spells this as arrows
    /// beside the number and a number you can type into; the list here has no number field of
    /// its own, so it is offered where the rest of what a slot can do is.
    /// </remarks>
    /// <param name="pattern">Which pattern, by its place in the song.</param>
    private void PlayPattern(int pattern)
    {
        if (Song.Order.Count == 0) return;
        if (pattern < 0 || pattern >= Song.Patterns.Count) return;

        int at = Math.Clamp(OrderIndex, 0, Song.Order.Count - 1);
        if (Song.Order[at] == pattern) return;

        Changing("pointing a slot at a pattern");

        Song.Order[at] = pattern;

        RefreshOrder();
        MarkDirty("pointing a slot at a pattern");

        CurrentPattern = Song.PatternAt(at);

        Status = $"Slot {at:00} plays pattern {Song.Patterns[pattern].Name}";
    }

    /// <summary>
    /// Moves one slot of the order to another place in it, which is what dragging a row does.
    /// </summary>
    /// <remarks>
    /// The slot moves and the pattern stays where it is in the song: a pattern in the order
    /// three times has three slots and only the dragged one is touched. The cursor goes with the
    /// slot rather than staying at the number it was on, since the hand that dragged it is
    /// looking at where it landed.
    /// </remarks>
    /// <param name="from">The slot picked up.</param>
    /// <param name="to">Where it was let go of.</param>
    public void MoveOrderEntry(int from, int to)
    {
        Changing("moving an order slot");

        if (!Song.MoveOrder(from, to)) return;

        RefreshOrder();
        MarkDirty("moving an order slot");

        OrderIndex = Math.Clamp(to, 0, Song.Order.Count - 1);
        CurrentPattern = Song.PatternAt(OrderIndex);

        Status = $"Moved slot {from:00} to {OrderIndex:00}";
    }

    /// <summary>
    /// Takes the picked slot out of the order. The pattern itself stays in the song, since it
    /// may be in the order somewhere else and is somebody's work either way.
    /// </summary>
    /// <remarks>
    /// The last slot is kept: a song with an empty order has nothing to play and nowhere to put
    /// the cursor.
    /// </remarks>
    private void RemoveOrderEntry()
    {
        Changing("removing an order slot");

        if (Song.Order.Count <= 1) return;

        Song.RemoveSlot(Math.Clamp(OrderIndex, 0, Song.Order.Count - 1));
        RefreshOrder();
        MarkDirty("removing an order slot");
        OrderIndex = Math.Clamp(OrderIndex, 0, Song.Order.Count - 1);
        CurrentPattern = Song.PatternAt(OrderIndex);
    }

    /// <summary>
    /// Sets how many tracks the song has, clamped to what a song allows rather than refused.
    /// </summary>
    /// <remarks>
    /// The grid redraws off the pattern's own change event, so only the label has to be told
    /// that the number moved.
    /// </remarks>
    private void SetTrackCount(int trackCount)
    {
        int clamped = Math.Clamp(trackCount, Song.MinTrackCount, Song.MaxTrackCount);
        if (clamped == Song.TrackCount) return;

        Changing("how many tracks");

        Song.SetTrackCount(clamped);
        Cursor = Cursor.Clamp(CurrentPattern?.Lines ?? 0, clamped, Widths);
        SyncInstruments();
        RefreshStrips();
        MarkDirty("how many tracks");

        OnPropertyChanged(nameof(TrackCount));
    }

    /// <summary>Adds an audio track at the end of the song and goes to it.</summary>
    /// <remarks>It holds recordings as blocks and no notes, for as long as it is there.</remarks>
    public void AddAudioTrack()
    {
        if (Song.TrackCount >= Song.MaxTrackCount)
        {
            Status = "A song has " + Song.MaxTrackCount + " tracks at the most";
            return;
        }

        History.Settle();
        Changing("adding an audio track");

        int track = Song.AddAudioTrack();

        SyncInstruments();
        RefreshStrips();
        MarkDirty("adding an audio track");

        OnPropertyChanged(nameof(TrackCount));

        PickTrack(track);
    }

    /// <summary>Whether a track is an audio track, saying so where somebody tries to put notes on it.</summary>
    private bool HoldsNoNotes(int track)
    {
        if (!Song.IsAudio(track)) return false;

        Status = "Track " + (track + 1).ToString("00", CultureInfo.InvariantCulture) + " is an audio track, which holds recordings and no notes";

        return true;
    }

    /// <summary>The recordings on the shelf.</summary>
    public ObservableCollection<Recording> Shelf => _recordings;

    /// <summary>
    /// Rebuilds the mixer from the song. Called whenever the track count or the instrument on a
    /// track changes, since a strip is named after what plays through it.
    /// </summary>
    /// <remarks>
    /// The master is made separately and kept out of <see cref="Strips"/>, so nothing that
    /// walks the tracks ever finds it by counting. Rebuilding is what
    /// <see cref="MixShown"/> exists for: anything holding a strip is holding the last song's.
    /// </remarks>
    private void RefreshStrips()
    {
        Song.Normalize();

        Strips.Clear();
        for (int track = 0; track < Song.TrackCount && track < Song.Mix.Count; track++)
        {
            var instrument = Song.InstrumentAt(Song.GetTrackInstrument(track));
            Strips.Add(new TrackStripViewModel(
                track, Song.Mix[track], Song.IsAudio(track) ? "Audio" : instrument?.Name ?? "", Song.TrackCount,
                OnMixChanged, OnMixPlayed, OnMixChanging)
            {
                IsSelected = track == MixerStrip
            });
        }

        ShowMaster();
        OnPropertyChanged(nameof(MixerLanesTitle));
        DelaysMoved();
    }

    /// <summary>
    /// A strip is named after whatever plays through it, so a rename in the rack shows up
    /// here. Updated in place rather than rebuilt: the mixer is full of controls you may be
    /// holding on to.
    /// </summary>
    /// <remarks>
    /// The master is remade rather than updated, since it carries no name to update.
    /// </remarks>
    private void RefreshStripNames()
    {
        foreach (var strip in Strips)
        {
            var instrument = Song.InstrumentAt(Song.GetTrackInstrument(strip.Track));
            strip.InstrumentName = Song.IsAudio(strip.Track) ? "Audio" : instrument?.Name ?? "";
        }

        ShowMaster();
    }

    /// <summary>
    /// Told whenever the mix moves, for anything showing it that is not on the screen.
    /// </summary>
    /// <remarks>
    /// A control surface, which has the levels under its own faders and the names on its own
    /// display and has no other way of hearing that either changed. Deliberately not a
    /// subscription to each strip: the strips are rebuilt whenever the song is, so anything
    /// holding them would be holding the last song's.
    /// </remarks>
    public Action? MixShown { get; set; }

    /// <summary>A fader or a mute is about to move: keep the song as it is, to go back to.</summary>
    /// <remarks>
    /// The step it takes is gathered by what it says it is about, or a fader dragged across its
    /// range would be a hundred of them and one undo would move it by a hair.
    /// </remarks>
    private void OnMixChanging() => Changing("the mix");

    /// <summary>A fader or a mute moved: hear it now, and remember the song has changed.</summary>
    private void OnMixChanged()
    {
        MarkDirty("the mix");

        OnMixPlayed();
    }

    /// <summary>
    /// The same fader moving because the song is playing a lane back rather than because
    /// somebody moved it.
    /// </summary>
    /// <remarks>
    /// Everything a hand's move does except the two things only a hand earns: the undo step and
    /// the mark saying there is something unsaved. Without this, playing a song wrote itself
    /// into its own undo history and left it dirty for ever, so the rescue copy was written
    /// every twenty seconds and each of those walked every plugin on every track.
    ///
    /// The sound and the picture are not left out. The mix still has to reach what is already
    /// sounding, the master strip still has to read itself again, and a control surface still
    /// wants its motor moved: a lane that moved the number and not the fader would look like a
    /// lane that had not been played at all.
    /// </remarks>
    private void OnMixPlayed()
    {
        _player.ApplyMix();

        ShowMaster();
    }

    /// <summary>
    /// Builds the master strip again and says the mix has moved.
    /// </summary>
    /// <remarks>
    /// Rebuilt rather than left alone because the master is made over the song's own
    /// <c>Master</c> and anything holding one after a song is opened is holding the last song's.
    /// It was written out in full in three places, one of them the path a fader drag and a lane
    /// both run through, which is three chances for the three to stop agreeing.
    /// </remarks>
    private void ShowMaster()
    {
        MasterStrip = new TrackStripViewModel(
            TrackerPlayer.MasterStrip, Song.Master, "", Song.TrackCount, OnMixChanged, OnMixPlayed, OnMixChanging)
        {
            IsSelected = MixerStrip == TrackerPlayer.MasterStrip
        };

        MixShown?.Invoke();
    }

    /// <summary>
    /// Rebuilds the order list, keeping the slot that was selected. Emptying the list makes
    /// the ListBox drop its selection, and that writes -1 straight back into OrderIndex, which
    /// takes the pattern off the screen with it. So the wanted slot is held here and put back
    /// once the list is whole again.
    /// </summary>
    /// <remarks>
    /// The pattern and the two neighbours are set outright at the end rather than left to the
    /// change hooks. Restoring the same slot number is not a change, so nothing would fire and
    /// the grid would stay empty; and the order is what decides what is either side of this
    /// pattern, so a slot added or taken out moves both without the number moving at all.
    ///
    /// What patterns there are to choose from is said again here as well. Every path that makes
    /// a pattern or reads a song back ends at this method, so it is the one place that knows the
    /// list has moved: <see cref="PatternChoices"/> is worked out on demand from the song and
    /// has nothing of its own to notice a change with, and left unsaid the menu offering them
    /// shows whatever there was the last time something happened to think of it.
    /// </remarks>
    private void RefreshOrder()
    {
        int wanted = OrderIndex;

        OnPropertyChanged(nameof(PatternChoices));

        OrderEntries.Clear();
        for (int i = 0; i < Song.Order.Count; i++)
        {
            var pattern = Song.PatternAt(i);
            var repeat = Song.RepeatAt(i);
            int slot = i;

            OrderEntries.Add(new OrderSlot(i, pattern?.Name ?? "--", Song.InLoop(i),
                repeat.Times > 1 ? "\u00d7" + repeat.Times : "",
                repeat.Lines().Select(loop => new StretchRow(slot, loop)).ToArray(),
                BreakText(repeat)));
        }

        OrderIndex = OrderEntries.Count == 0 ? -1 : Math.Clamp(wanted, 0, OrderEntries.Count - 1);

        CurrentPattern = Song.PatternAt(OrderIndex);

        NeighboursMoved();
    }

    /// <summary>
    /// The rack has changed under the picker that brings an instrument into this song.
    /// </summary>
    /// <remarks>
    /// The picker is filled straight from the rack now rather than from a second reading of the
    /// folder, so there is no list here to rebuild. There was, and it was read before the rack
    /// had been brought into shape, which is how the picker came to be offering four machines
    /// twice each. What is left is letting go of a choice that is no longer on it.
    ///
    /// And reading the shelf, then the song's own instruments, because whether this installation
    /// is offering a machine is what greys their rows: a machine put back on the rack or
    /// registered again has to take its colour back. The shelf is read here rather than trusted
    /// from whoever last changed it, since the answer is cached for the audio thread and a cache
    /// nobody refreshed is exactly what leaves a row grey after the machine came back. Called
    /// when the rack changes and when the tracker is opened, since a machine is registered on
    /// the settings page and the way back from there is to this one.
    /// </remarks>
    public void RefreshRack()
    {
        _machines.OnRack(_rack.List().Select(one => one.Id).ToList());

        SyncInstruments();

        if (PickedMachine?.Machine is not { } machine) return;

        if (_rack.Load(machine.Id) == null) PickedMachine = null;
    }

    /// <summary>
    /// Gives the song a slot for a rack instrument, so its cells can name it. The slot holds
    /// a copy: a song opened without the rack of instruments still plays, and the copy is
    /// brought back up to date whenever the rack has the instrument. The machine it is on is a
    /// separate matter and does have to be installed, or the instrument is silent.
    /// </summary>
    /// <remarks>
    /// The copy is given an id of its own, because it is the song's from here on: name it what
    /// you like, set it how you like, and take a second one off the same machine if you want
    /// one. Sharing the rack's id would have meant one Zampler to a song and a name you could
    /// not change, since a machine on the rack keeps the machine's name.
    ///
    /// What it does keep is which machine it came off. The rack's id was the one thing saying so,
    /// and two machines can share an engine.
    ///
    /// The cursor's track is given it as well, which is the drag onto the track's tab done in the
    /// same press. A track that already plays something is asked about first, and answering no
    /// adds the instrument to the list and leaves the track as it was: pushing an instrument off
    /// the part it is playing is not something a button called Add may do quietly. One undo step
    /// for both, since to a hand it was one act, and the notes already on that track naming
    /// another instrument are offered to be pointed at it exactly as a drag offers.
    /// </remarks>
    private async Task AddInstrument()
    {
        if (PickedMachine is not { } picked)
        {
            Status = "Pick an instrument first.";
            return;
        }

        int track = Cursor.Track;
        var playing = track >= 0 && track < Song.TrackCount
            ? Song.InstrumentAt(Song.GetTrackInstrument(track))
            : null;
        bool placed = track >= 0 && track < Song.TrackCount && !Song.IsAudio(track);

        if (playing != null)
        {
            placed = await Asks(
                "Replace the instrument",
                $"Track {track + 1:00} plays '{playing.Name}'. Put '{picked.Said}' on it instead? "
                    + $"'{playing.Name}' stays in the song.",
                "Replace");
        }

        Changing("adding an instrument");

        TrackerInstrument taken;

        if (picked.Machine is { } box)
        {
            taken = box.Instrument.Clone();

            taken.MachineId ??= box.Instrument.Machine.Id;
            taken.Id = "";
        }
        else if (picked.Plugin is { } plugin)
        {
            taken = TrackerInstrument.CreatePlugin(plugin.Name, plugin);
        }
        else
        {
            Status = "Pick an instrument first.";
            return;
        }

        taken.EnsureId();

        Song.Instruments.Add(taken);
        int index = Song.Instruments.Count - 1;

        if (placed) Song.SetTrackInstrument(track, index);

        SyncInstruments();
        if (placed)
        {
            RefreshStrips();
            PointEffectSlot();
        }
        MarkDirty("adding an instrument");

        SelectedInstrument = index;

        if (!placed)
        {
            Status = $"Added '{taken.Name}' to the song as instrument {index:00}";
            return;
        }

        Status = playing != null
            ? $"Added '{taken.Name}' to the song as instrument {index:00}, on track {track + 1:00}. '{playing.Name}' came off it."
            : $"Added '{taken.Name}' to the song as instrument {index:00}, on track {track + 1:00}";

        await OfferToPointNotesAt(track, index, taken);
    }


    /// <summary>
    /// An instrument was edited in the rack. The picker follows it; the song does not.
    /// </summary>
    /// <remarks>
    /// The song's instruments are the song's, so an edit made on the rack does not reach a song
    /// that already has one. Nor is there anything to update in the picker any more: it is
    /// filled from the rack's own rows, which the rack has already refreshed by the time this
    /// is called. What is left is letting go of a choice that has gone.
    /// </remarks>
    public void ApplyMachineEdit(TrackerInstrument edited)
    {
        if (edited == null || string.IsNullOrEmpty(edited.Id)) return;

        RefreshRack();
    }

    /// <summary>
    /// Takes the picked instrument out of the song, asking first.
    /// </summary>
    /// <remarks>
    /// Cells point at instruments by number, so removing one renumbers every cell that named a
    /// later one: this rewrites the patterns as well as the list, which is why it is asked
    /// about and why the step is taken before it happens. It is the edit that reaches furthest,
    /// and nothing smaller than the whole song would put it back.
    /// </remarks>
    private async Task RemoveSelectedInstrument()
    {
        int index = SelectedInstrument;
        var instrument = Song.InstrumentAt(index);
        if (instrument == null) return;

        bool confirmed = await ConfirmDialog.AskAsync(
            "Remove from song",
            $"Take '{instrument.Name}' out of this song? Cells that used it lose their instrument, "
                + (Song.Patterns.Any(pattern => pattern.Blocks.Any(block => _recorded.Of(Song, block.Audio) == index))
                    ? "its blocks on the audio tracks go with it, "
                    : "")
                + "and the rest are renumbered. The instrument stays in the rack.",
            "Remove");

        if (!confirmed) return;

        Changing("taking an instrument out");

        if (!Song.RemoveInstrumentAt(index)) return;

        SyncInstruments();
        PointEffectSlot();
        MarkDirty("taking an instrument out");
        SelectedInstrument = Math.Clamp(index, 0, Math.Max(0, Song.Instruments.Count - 1));
        Status = $"Removed '{instrument.Name}' from the song. It is still in the rack.";
    }

    /// <summary>
    /// Shows the list of saved songs and opens whichever one is picked.
    /// </summary>
    /// <remarks>
    /// The list is read again first: songs are files, and a folder somebody has copied one
    /// into since the app started should not need the app restarting to notice.
    /// </remarks>
    private async Task OpenSong()
    {
        RefreshSavedSongs();

        if (!await Views.SongDialog.PickAsync(this)) return;

        Load();

        await NoteMissingMachines();
    }

    /// <summary>
    /// Says which machines this song needs and this installation has not got, or has not on the
    /// rack.
    /// </summary>
    /// <remarks>
    /// A dialog and a line, and it was briefly only the line. The argument for the line alone
    /// was that a dialog interrupts the opening of a song to talk about instruments nobody has
    /// looked at yet, and that the panel refusing to open says the same thing at the moment it
    /// is wanted. Both halves of that are true and neither is the point: a song that will not
    /// play part of itself is not a detail to be discovered later, and a line on the status bar
    /// stands for a few seconds and is then replaced by the context. Somebody who looked away
    /// while the song loaded is told nothing at all.
    ///
    /// So the dialog is back, and the line stays: the line for somebody watching, the dialog for
    /// somebody who was not. The panel's own refusal stays too, since that is the answer at the
    /// moment an instrument is actually asked for.
    ///
    /// Two different situations and they are not equally bad, so they are said separately.
    /// A machine that is not registered means the instruments on it make no sound at all, which
    /// is the one worth interrupting for. A machine that is registered but not on the rack plays
    /// perfectly, since a song owns its own copy of every instrument; what it cannot do is be
    /// picked for another track, which is worth knowing and is not a fault.
    ///
    /// It names the machines and what that costs, and stops. Where to go and put it right is
    /// not said, here or in the panel's refusal or on the status line: somebody who has a song
    /// with machines in it knows this application, and a sentence sending them to a page they
    /// already know is a sentence they read every time to learn nothing.
    /// </remarks>
    public async System.Threading.Tasks.Task NoteMissingMachines()
    {
        var all = Missing.For(Song);

        if (all.Count == 0) return;

        Status = "Silent: " + Listed(all.Select(machine => machine.Name).ToList());

        await Views.MissingSoundMachineDialog.ShowAsync(all);
    }

    /// <summary>Names in a row, the way anybody would say them out loud.</summary>
    private static string Listed(IReadOnlyList<string> names) => names.Count switch
    {
        0 => "",
        1 => names[0],
        _ => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[names.Count - 1],
    };

    /// <summary>
    /// Asks what to call it and saves it under that.
    /// </summary>
    /// <remarks>
    /// The name box used to stand on the page, which meant a song could be renamed by a stray
    /// keystroke in a field nobody was looking at. Asking is a moment, and the moment is the
    /// point: this is the one place a song changes its name, and the one place it says what it
    /// is. Save as on a song that already has a name is therefore also how the description is
    /// changed later.
    /// </remarks>
    private async Task SaveAs()
    {
        var details = await Views.SongDetailsDialog.AskAsync(SongName, Song.Description);

        if (details == null) return;

        if (Needs(details.Name))
        {
            Status = "'" + Unnamed + "' is not a name. Call it something you will know again.";
            return;
        }

        SongName = details.Name;
        Song.Description = details.Description;
        OnPropertyChanged(nameof(SongDescription));

        Save();
    }

    /// <summary>Saves it, asking for a name first when it has not got one.</summary>
    private async Task SaveOrAsk()
    {
        if (Needs(SongName))
        {
            await SaveAs();
            return;
        }

        Save();
    }

    /// <summary>True while what the song is called is not yet a name.</summary>
    private static bool Needs(string name)
    {
        string wanted = name.Trim();

        return wanted.Length == 0 || string.Equals(wanted, Unnamed, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Writes the song into the songs folder under its own name.
    /// </summary>
    /// <remarks>
    /// What is saved is what the tracks are actually playing rather than whatever the song was
    /// opened with: the chains are read off the player, and the patch of every plugin
    /// instrument is read back out of the plugin before the file is written, so a knob turned in
    /// Serum's own window is in the song.
    ///
    /// Every track, not the one the cursor is on. The effect slot follows the cursor, so asking
    /// it alone saved one track's plugin and quietly dropped what every other track's plugin was
    /// set to.
    ///
    /// A real save also drops whatever was being kept: the rescue file is no longer anybody's
    /// safety net once the work is on disc under its own name.
    /// </remarks>
    private void Save()
    {
        string name = SongName.Trim();
        if (name.Length == 0)
        {
            Status = "Give the song a name before saving.";
            return;
        }

        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            Status = "That name cannot be used as a file name.";
            return;
        }

        try
        {
            SongName = name;
            Song.Name = name;

            _player.CaptureChains(Song);

            foreach (var box in _instrumentBoxes.Values) box.SyncPatch();

            string path = _store.PathFor(name);
            _store.Save(Song, path);

            RefreshSavedSongs();
            SelectedSongFile = SavedSongs.FirstOrDefault(f => _paths.Same(f.Path, path));

            IsDirty = false;

            Drop();

            RefreshSavedSongs();

            OnPropertyChanged(nameof(CanDeleteSong));
            OnPropertyChanged(nameof(CanRevertSong));
        OnPropertyChanged(nameof(CanRevertSong));

            Status = $"Saved '{name}'";
        }
        catch (Exception ex)
        {
            Status = $"Save failed: {ex.Message}";
        }
    }

    /// <summary>
    /// Opens the song picked out in the list.
    /// </summary>
    /// <remarks>
    /// A packed song brought its takes with it and they are on the shelf by the time this
    /// returns, so <see cref="RecordingsArrived"/> is raised: without it they are there and
    /// nobody can see them.
    /// </remarks>
    private void Load()
    {
        var file = SelectedSongFile;
        if (file == null)
        {
            Status = "Pick a song to open.";
            return;
        }

        var loaded = _store.Load(file.Path, out var arrived);
        if (loaded == null)
        {
            Status = $"'{file.Name}' could not be read.";
            return;
        }

        Adopt(loaded, file.Name);

        if (arrived.Count > 0) RecordingsArrived?.Invoke(this, EventArgs.Empty);

        Status = arrived.Count == 0
            ? $"Opened '{file.Name}'"
            : arrived.Count == 1
                ? $"Opened '{file.Name}', and one recording it carried is now on the shelf"
                : $"Opened '{file.Name}', and {arrived.Count} recordings it carried are now on the shelf";
    }

    /// <summary>The recordings this song names that are not on this machine.</summary>
    private static IReadOnlyList<string> Lost(Song song)
    {
        var lost = new List<string>();
        if (song == null) return lost;

        var seen = new HashSet<string>(_paths.Comparer);

        foreach (string path in song.Instruments.SelectMany(Usage.Files).Concat(song.AudioFiles()))
        {
            if (string.IsNullOrWhiteSpace(path)) continue;

            string full = _paths.Full(path);

            if (!seen.Add(full)) continue;
            if (File.Exists(full)) continue;

            lost.Add(Path.GetFileName(full));
        }

        return lost;
    }

    /// <summary>
    /// Writes the open song somewhere with its recordings inside it, for handing over.
    /// </summary>
    /// <remarks>
    /// Not a save: this one does not become the song being worked on, does not clear the star
    /// on the save button, and is not written to the songs folder. It is a copy that plays on a
    /// machine that has none of your takes.
    /// </remarks>
    public void Pack(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            _player.CaptureChains(Song);
            foreach (var box in _instrumentBoxes.Values) box.SyncPatch();

            int carried = Carried.Wanted(Song).Count;

            _store.Save(Song, path, withSamples: true);

            Status = carried == 0
                ? $"Packed '{SongName}'. Everything it plays ships with the program, so it carries nothing."
                : carried == 1
                    ? $"Packed '{SongName}' with one recording inside it."
                    : $"Packed '{SongName}' with {carried} recordings inside it.";
        }
        catch (Exception ex)
        {
            Status = $"Pack failed: {ex.Message}";
        }
    }

    /// <summary>
    /// Puts the open song down and starts an empty one under the placeholder name.
    /// </summary>
    /// <remarks>
    /// Nothing is asked, because nothing is lost that was not already unsaved; what was being
    /// kept goes with it through <see cref="Adopt"/>.
    /// </remarks>
    private void NewSong()
    {
        Adopt(Song.CreateDefault(), Unnamed);
        SelectedSongFile = null;
        Status = "New song";
    }

    /// <summary>
    /// Swaps in a different song and brings every view-facing collection with it. Loading
    /// touches the pattern, the order, the instruments, and the cursor, so it all happens here
    /// rather than being spread across the callers.
    /// </summary>
    /// <remarks>
    /// The song's instruments are the song's own and are not fetched from the rack on the way
    /// in: a song opens sounding exactly the way it was saved, and an instrument built here
    /// belongs to the work it was built for. The rack is where a sound starts, not something
    /// that reaches back into a song already written.
    ///
    /// The history is emptied, because a history outliving its song would hand somebody another
    /// song's notes back. The octave came with the song, so the pattern editor and every panel
    /// open on it follow it there.
    ///
    /// The plugins the last song had on its tracks belong to that song: left in place they
    /// would go on playing under the new song's notes. The new song's come back with it, and a
    /// plugin that is not on this machine is reported rather than passed over in silence, as are
    /// recordings the song names and this machine has not got: a song missing those opens
    /// perfectly and plays nothing on those tracks, and nothing about that looks like a fault
    /// until you go looking for one.
    ///
    /// Plugin instruments are loaded now rather than on the note that wants one. Each is a
    /// process of its own with a patch to swallow, and left to the clock they came up one at a
    /// time, each stall landing on the first bar somebody was listening to.
    ///
    /// The order list is rebuilt before the slot is chosen, so a fresh song opens on its first
    /// pattern rather than on nothing. The song's own controller layout came with it, so
    /// anything showing that layout is showing the last song's until it is told; nothing else
    /// notices, since the mappings are read per message and were already right, and it is only
    /// the list on the screen that was wrong.
    ///
    /// Whatever was being kept belonged to the song that has just been put down. Leaving it
    /// would offer somebody their old work back every time they opened anything.
    ///
    /// The tempo and the track count live on the song, so the whole transport bar is stale and
    /// is told so at the end.
    /// </remarks>
    private void Adopt(Song replacement, string name)
    {
        _player.Stop();

        replacement.Normalize();

        Song = replacement;
        SongName = name;
        Song.Name = name;

        History.Forget();

        Octave = Math.Clamp(Song.KeyboardOctave, 0, 9);

        SyncInstruments();
        RefreshStrips();

        CloseInstrumentBoxes();
        _player.ClearPlayers();

        LetGoOfChains();

        var missing = _player.RestoreChains(Song);
        var lost = Lost(Song);

        if (missing.Count > 0 || lost.Count > 0)
        {
            var said = new List<string>();

            if (missing.Count > 0) said.Add("Missing plugin(s): " + string.Join(", ", missing));

            if (lost.Count > 0) said.Add("Missing recording(s): " + string.Join(", ", lost));

            Status = string.Join("  ", said);
        }

        _player.PreloadPlugins(Song);

        PointEffectSlot();

        RefreshOrder();

        OrderIndex = 0;
        CurrentPattern = Song.PatternAt(0);
        Cursor = PatternCursor.Start.Clamp(CurrentPattern?.Lines ?? 0, Song.TrackCount);
        PlayingLine = -1;

        IsDirty = false;

        Drop();

        SettingsShown();
    }

    /// <summary>
    /// Pours a song read back off disc into the one that is open, which is Cancel changes.
    /// </summary>
    /// <remarks>
    /// Into rather than instead of, which is <see cref="Pour"/>'s reasoning and the whole of
    /// what separates this from <see cref="Adopt"/>. Cancel changes is an undo taken all the
    /// way back to the file rather than a different song being opened, so the player, the
    /// mixer, the panels and this view model go on holding the object they already hold, and
    /// the transport is left running.
    ///
    /// Adopting a fresh object could not do that. A pass is bound to the song it was started
    /// on, since <c>RunClock</c> takes the song and the sequencer once at the top, so a new
    /// object meant stopping the clock, and cancelling a change silenced a song that was
    /// playing for no reason anybody watching could see.
    ///
    /// The chains are made to agree only where they differ, the same as an undo and for the
    /// same reason, since rebuilding one is seconds a plugin. A plugin instrument keeps its
    /// process wherever the track still names the same id, because the players are held by
    /// track and matched by id, and is started again where it does not; they are asked for
    /// here rather than left to the first note that wants one, so a plugin the file brings
    /// back does not stall the bar it arrives on.
    ///
    /// What it does that an undo does not is throw the history away and mark the song clean,
    /// which is the point of the button, and drop the copy kept for a crash, since there is
    /// nothing unsaved left for that to rescue.
    ///
    /// The cursor is held inside what came back rather than sent to the top: the file may hold
    /// a shorter pattern or fewer tracks than the work being thrown away, and moving somebody's
    /// cursor is not part of what they asked for.
    /// </remarks>
    internal void Restore(Song fromDisc)
    {
        LetGoOfChains();

        fromDisc.Normalize();

        Song.TakeFrom(fromDisc);

        var rebuilt = _player.MatchChains(Song);

        if (rebuilt.Count > 0)
            Log.Write(LogArea.Plugins, () =>
                "cancel changes: " + rebuilt.Count + " track(s) had their inserts built again");

        History.Forget();

        Octave = Math.Clamp(Song.KeyboardOctave, 0, 9);

        SyncInstruments();
        RefreshStrips();

        _player.PreloadPlugins(Song);

        RefreshOrder();

        if (Song.Order.Count > 0) OrderIndex = Math.Clamp(OrderIndex, 0, Song.Order.Count - 1);

        CurrentPattern = Song.PatternAt(OrderIndex) ?? Song.PatternAt(0);
        Cursor = Cursor.Clamp(CurrentPattern?.Lines ?? 0, Song.TrackCount, Widths);
        LanesMoved();

        PointEffectSlot();

        IsDirty = false;

        Drop();

        OnPropertyChanged(nameof(Song));
        SettingsShown();
        OnPropertyChanged(nameof(PatternLines));
    }

    /// <summary>
    /// Gives the song's instrument a name of your choosing.
    /// </summary>
    /// <remarks>
    /// A dialog rather than an editable row, because the row has to stay readable while you
    /// pick through the list. This is the song's own copy, so the name is the song's: the
    /// machine it came off the rack from keeps its own.
    /// </remarks>
    public IAsyncRelayCommand RenameInstrumentCommand => new AsyncRelayCommand(RenameInstrument);

    /// <summary>
    /// Asks for the new name and puts it on the song's own copy.
    /// </summary>
    /// <remarks>
    /// Nothing happens when the name comes back unchanged, so opening the dialog and pressing
    /// return does not leave a step in the history.
    /// </remarks>
    private async Task RenameInstrument()
    {
        var slot = Instruments.ElementAtOrDefault(SelectedInstrument);

        if (slot == null) return;

        string? wanted = await NameDialog.AskAsync(
            "Rename instrument",
            "What this instrument is called in this song. The machine it came from keeps its own name.",
            slot.Name);

        if (wanted == null || wanted == slot.Name) return;

        Changing("renaming an instrument");

        slot.Instrument.Name = wanted;
        slot.Refresh();
        NameRecordings();
        OnPropertyChanged(nameof(Context));

        MarkDirty("renaming an instrument");

        Status = "Renamed instrument " + slot.Number + " to '" + wanted + "'";
    }

    /// <summary>
    /// Says the rows again after the panel changed one of the song's instruments.
    /// </summary>
    /// <remarks>
    /// The song holds its own copy of every instrument, so what a panel changes is changed in
    /// the song: the row beside it has to show that rather than what the sound was when it was
    /// taken off the rack.
    /// </remarks>
    public void InstrumentEdited()
    {
        foreach (var slot in Instruments) slot.Refresh();

        RecordingsMoved();
        NameRecordings();

        MarkDirty("an instrument's own settings");
    }

    /// <summary>
    /// Rebuilds the rows beside the pattern so every one carries its current number and the
    /// track it is on.
    /// </summary>
    /// <remarks>
    /// Rebuilding the list drops the selection, which is then put back where it was: without
    /// that, every edit that touched the list moved the picked instrument to the top.
    /// </remarks>
    private void SyncInstruments()
    {
        int selected = SelectedInstrument;

        Instruments.Clear();
        for (int i = 0; i < Song.Instruments.Count; i++)
            Instruments.Add(new InstrumentSlot(
                i,
                Song.Instruments[i],
                _recorded.TrackOf(Song, i),
                _machines.Has(Song.Instruments[i].Kind)));

        SelectedInstrument = Math.Clamp(selected, 0, Math.Max(0, Instruments.Count - 1));

        LightInstrument();
        NameRecordings();

        OnPropertyChanged(nameof(HasInstruments));
    }

    /// <summary>
    /// Removes the open song from disc, which is what the button in the bar does.
    /// </summary>
    /// <remarks>
    /// What is open stays open, even though it is the one that was deleted: what you are working
    /// on is in memory and throwing away the file is not a reason to take it off you. It simply
    /// has nowhere to go back to, which is what an untitled song is, so it is marked unsaved and
    /// the picker forgets it.
    ///
    /// The work is <see cref="DeleteSongFile"/>, so there is one delete and one question rather
    /// than two that could come to disagree.
    /// </remarks>
    private async Task DeleteSong()
    {
        string name = SongName.Trim();

        if (!CanDeleteSong)
        {
            Status = "'" + name + "' has never been saved, so there is nothing to delete.";
            return;
        }

        string path = _store.PathFor(name);

        await DeleteSongFile(new SongFile(name, path, Song.Description));
    }

    /// <summary>
    /// Deletes a song off the list, whichever one, rather than the one that is open.
    /// </summary>
    /// <remarks>
    /// The same delete and the same question, so there is one way of getting rid of a song and
    /// not two. Deleting the one that happens to be open leaves it on the screen, unsaved, the
    /// way the button in the bar does: what is in front of you is not something a list of files
    /// gets to take away.
    ///
    /// The open song is marked unsaved when its file goes, because what is on the screen is now
    /// the only copy of itself.
    /// </remarks>
    public async Task DeleteSongFile(SongFile? file)
    {
        if (file is null) return;

        bool confirmed = await ConfirmDialog.AskAsync(
            "Delete song",
            "Delete '" + file.Name + "' from disc? The instruments it used are untouched. " +
                "This cannot be undone.",
            "Delete");

        if (!confirmed) return;

        try
        {
            bool wasOpen = _paths.Same(file.Path, _store.PathFor(SongName.Trim()));

            _store.Delete(file.Path);

            if (SelectedSongFile != null && _paths.Same(SelectedSongFile.Path, file.Path))
                SelectedSongFile = null;

            RefreshSavedSongs();

            if (wasOpen)
            {
                MarkDirty("the song's file being deleted");
                OnPropertyChanged(nameof(CanDeleteSong));
                OnPropertyChanged(nameof(CanRevertSong));
            OnPropertyChanged(nameof(CanRevertSong));
        OnPropertyChanged(nameof(CanRevertSong));

                Status = "Deleted '" + file.Name + "'. What is open is still here, but unsaved.";
            }
            else
            {
                Status = "Deleted '" + file.Name + "'.";
            }
        }
        catch (Exception ex)
        {
            Status = "Could not delete '" + file.Name + "': " + ex.Message;
        }
    }

    /// <summary>
    /// Reads the songs folder again, keeping whichever row was picked.
    /// </summary>
    /// <remarks>
    /// Kept by path rather than by object, since every read builds new
    /// <see cref="SongFile"/> records and the old one would never match.
    /// </remarks>
    private void RefreshSavedSongs()
    {
        string? keep = SelectedSongFile?.Path;

        SavedSongs.Clear();
        foreach (var file in _store.ListSongs())
            SavedSongs.Add(file);

        RestockSongs();

        SelectedSongFile = SavedSongs.FirstOrDefault(f => _paths.Same(f.Path, keep));
    }

    /// <summary>
    /// Puts the songs the search allows in the shown list, and only those.
    /// </summary>
    /// <remarks>
    /// A song that is in both lists is left where it is rather than being taken out and put
    /// back, so the one you had picked stays picked while you type past it and back.
    ///
    /// Both passes ask the same question, which is what a song is rather than which object it
    /// is. Every refresh reads the folder again and builds new <see cref="SongFile"/> records,
    /// so a pass that kept a row by what it says and then replaced it by what it is put every
    /// song in the list twice.
    /// </remarks>
    private void RestockSongs()
    {
        var wanted = SavedSongs.Where(Named).ToList();

        for (int i = ShownSongs.Count - 1; i >= 0; i--)
            if (!wanted.Contains(ShownSongs[i])) ShownSongs.RemoveAt(i);

        for (int i = 0; i < wanted.Count; i++)
            if (i >= ShownSongs.Count || !Equals(ShownSongs[i], wanted[i]))
                ShownSongs.Insert(i, wanted[i]);

        OnPropertyChanged(nameof(NoSongsFound));
    }

    /// <summary>
    /// Whether a song's name carries what was typed, in the reader's own alphabet rather than
    /// the machine's: an accented name should match the way somebody would expect it to.
    /// </summary>
    private bool Named(SongFile file) =>
        SongSearch.Length == 0 ||
        (file.Name ?? "").Contains(SongSearch, StringComparison.CurrentCultureIgnoreCase);

    /// <summary>
    /// Stops the meters and puts the player down, which takes the audio and every plugin with
    /// it.
    /// </summary>
    /// <remarks>
    /// The player owns the stream and the plugin processes, so this is where they go. Nothing
    /// here writes the song down: what was unsaved is already in the kept file.
    /// </remarks>
    public void Dispose()
    {
        _meters.Stop();
        _player.Dispose();
    }
}
