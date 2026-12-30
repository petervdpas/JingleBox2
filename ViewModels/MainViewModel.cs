using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using JingleBox2.Audio;
using JingleBox2.Config;
using System.Threading.Tasks;
using JingleBox2.Midi;
using JingleBox2.Controllers;
using JingleBox2.Audio.Records;
using JingleBox2.UI;
using System;
using Avalonia.Threading;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using JingleBox2.Config.Enums;
using JingleBox2.Midi.Enums;
using JingleBox2.Audio.Interfaces;
using JingleBox2.Audio.Routing.Interfaces;
using JingleBox2.Midi.Interfaces;
using JingleBox2.ViewModels.Interfaces;
using JingleBox2.SoundDevices.SoundMachines.Interfaces;
using JingleBox2.Audio.Plugins.Interfaces;
using JingleBox2.Audio.Plugins;
using JingleBox2.Controllers.Interfaces;
using JingleBox2.SoundDevices.SoundMachines;
using ShortcutAction = JingleBox2.Shortcuts.Enums.ShortcutAction;
using IShortcutContext = JingleBox2.Shortcuts.Interfaces.IShortcutContext;

namespace JingleBox2.ViewModels;

/// <summary>
/// The window itself: the pages, the settings behind them, and the wiring between the sound,
/// the MIDI ports and what is on screen.
/// </summary>
/// <remarks>
/// Almost nothing here is a page. The pages are their own view models and this holds them,
/// which is what lets the parts that belong to the whole window rather than to any one page
/// live in one place: the transport caps, the status bar, the pointing of a hardware knob at a
/// software one, and the settings that are read while the app is starting.
///
/// The pads are the exception. Their profile, their matrix and their history are here rather
/// than on a page view model of their own, because two pages show them: PADS is where they are
/// laid out and FIRE is where they are played.
/// </remarks>
public sealed partial class MainViewModel : ObservableObject, Interfaces.IPageInFront, IOutputChosen, IAudioFlowing, IShortcutContext
{
    /// <summary>
    /// What is known about the controllers plugged in, for the whole application.
    /// </summary>
    /// <remarks>
    /// One of them, made here and handed to everything that asks. It remembers what a device
    /// has been seen doing, and which of a device's programs is running is worked out from the
    /// numbers arriving: a second one would be told nothing and would answer for a device it
    /// had never heard speak. Everything that takes one defaults to its own, so a test or a
    /// panel built on its own still works; the application passes this.
    /// </remarks>
    private readonly IControllerProfiles _profiles = new ControllerProfiles();

    /// <summary>A chain of effects, written down and read back. Holds nothing, so one is enough.</summary>
    private readonly IPluginChainState _chains = new PluginChainState();

    /// <summary>The machines this run has, the one instance everything shares.</summary>
    private readonly ISoundMachineProjects _machines;

    /// <summary>What effects this installation has, the one instance everything shares.</summary>
    /// <remarks>
    /// Handed in by whoever read the disc, or an empty one, so that everything already built on
    /// this view model keeps working with no effect world at all, which is what a test wants. One
    /// instance either way: the rack's Effects tab and the shelf in SETTINGS are two views of the
    /// same list, and adding an effect on one has to show on the other.
    /// </remarks>
    private readonly SoundDevices.SoundEffects.Interfaces.ISoundEffectProjects _effects;

    /// <summary>The controller scripts, kept because they watch their own folder.</summary>
    private readonly ControllerCodecs _codecs;

    /// <summary>
    /// Which chain has a face of ours open in front, shared by everything that makes a chain
    /// view and by the thing that resolves a link.
    /// </summary>
    /// <remarks>
    /// One screen, one thing on the front of it. A link on one of our effects names the effect
    /// and the key and never where it is standing, so this is what says which EchoBox: the
    /// tracks' chain follows the cursor, the master's follows nothing, and a pad's is not on a
    /// track at all, which is three ways for a track number to be the wrong answer.
    /// </remarks>
    private readonly Interfaces.ISoundEffectInFront _effectInFront = new SoundEffectInFront();

    /// <summary>
    /// What a controller does before anybody has pointed it at anything.
    /// </summary>
    /// <remarks>
    /// Eight faders are the first eight tracks' levels and the encoders are the knobs on the
    /// face in front of you, on hardware this application has never heard of and with nothing
    /// stored. Anything anybody linked beats it. See <see cref="Midi.DefaultLayout"/>.
    /// </remarks>
    public Midi.DefaultLayout Layout { get; }

    /// <summary>
    /// What has been done to the pads, so it can be taken back.
    /// </summary>
    /// <remarks>
    /// A step is every pad at once, which costs almost nothing at this size and answers the one
    /// question a per-pad history could not: how many pads there are is an edit too, and it is
    /// not about any one of them.
    ///
    /// It is opened afresh on the pads of whichever profile is open, and again whenever another
    /// one is opened. Nothing from before that can be undone, which is right: a history
    /// outliving its profile would put one profile's pads back onto another.
    /// </remarks>
    public PadHistory PadHistory { get; } = new();

    /// <summary>The pads' sound, shared with the tracker rather than opened twice.</summary>
    private readonly IAudioEngine _audio;

    /// <summary>
    /// Which of the offered outputs is the one that was chosen last time.
    /// </summary>
    /// <remarks>
    /// A rule of its own because a device's number is a place in a list and the list moves: see
    /// <see cref="Audio.Interfaces.IOutputChoice"/>, which is why the name is stored beside it.
    /// </remarks>
    private readonly Audio.Interfaces.IOutputChoice _chosen = new Audio.OutputChoice();

    /// <summary>
    /// The recorder, kept for the one thing above it that has to reach it: the output moving.
    /// </summary>
    /// <remarks>
    /// Every stream on a device goes when that device does, and the path the input is heard
    /// through is one of them. Nothing else here would know to ask for it again.
    /// </remarks>
    private readonly IRecordingService _recording;

    /// <summary>The one clock every piece of deferred work in the application hangs off.</summary>
    /// <remarks>
    /// Handed down rather than made per page, which is what it was: a rack, a pad's chain, the
    /// recorder's chain and the song's rescue copy each kept a timer of their own at a rate of
    /// their own. See <see cref="Hints.Interfaces.IHintClock"/>.
    /// </remarks>
    private readonly Hints.Interfaces.IHintClock _hints;

    /// <summary>The settings block: the document to read and write, and the word that it moved.</summary>
    /// <remarks>
    /// **What this page can do to the settings file is say that something changed.** When and how
    /// that reaches the disc is <see cref="Config.Interfaces.ISettingsOnDisc"/>'s, which follows
    /// the block on a clock of its own. There used to be twenty two decisions in this one class
    /// that now was the moment to write a file.
    /// </remarks>
    private readonly Config.Interfaces.ISettingsBlock _settings;

    /// <summary>The settings as they stand, which is what everything here reads and writes.</summary>
    private readonly AppConfig _cfg;

    /// <summary>
    /// Everything this run knows, in one place, held above every page.
    /// </summary>
    /// <remarks>
    /// **Held rather than reached for.** One of them because there is one application, built
    /// where the settings are read, and handed to whoever needs a block: a page that is built,
    /// shown, hidden and thrown away then owns nothing about the machine. See
    /// <c>docs/memory-blocks.md</c>, and <see cref="Config.Interfaces.IMemoryBlocks"/> for why
    /// there is deliberately no way to ask for it from anywhere.
    /// </remarks>
    private readonly Config.Interfaces.IMemoryBlocks _blocks;

    /// <summary>
    /// Set while this object is writing to its own properties, so the writes are not read back
    /// as edits and stored again.
    /// </summary>
    /// <remarks>
    /// Filling a combo box with the profile that is already selected, or pouring a profile into
    /// the pads, moves a dozen properties that nobody touched. Without this each of them saves
    /// the settings and the last one wins, which is how opening a profile used to overwrite it.
    /// </remarks>
    private bool _suspendSave;

    /// <summary>The MIDI ports, their roles, and what is being learned on them.</summary>
    public MidiViewModel Midi { get; }

    /// <summary>
    /// Which keys are down, for anything drawing a keyboard.
    /// </summary>
    /// <remarks>
    /// One monitor for the whole application, standing in front of the half that plays the
    /// notes and passing every one on untouched. A drawn keyboard reads this rather than the
    /// presses its own panel happened to hear, because a key on the hardware never touches a
    /// panel: it goes to whoever the notes are being played on. See
    /// <see cref="Midi.MidiMonitor"/>.
    /// </remarks>
    public Midi.MidiMonitor? Keys { get; private set; }

    /// <summary>
    /// What a hardware control is pointed at, in both layers: the desk's links and the open
    /// song's.
    /// </summary>
    /// <remarks>
    /// On the window rather than on a page, because a knob is pointed at machine panels, plugin
    /// panels and mixer strips alike and the answer has to be the same wherever the pointer
    /// happens to be. Pointing is done in the other mouse mode, Ctrl+Shift+M, by resting the
    /// pointer on a control and touching the one on the desk; a message is offered to this
    /// first and then driven anyway, so the turn that makes the link also moves the thing you
    /// pointed at, which is the only confirmation worth having.
    /// </remarks>
    public Midi.ControlLink ControlLink { get; private set; } = null!;

    /// <summary>What the controller is pointed at, for the list in SETTINGS.</summary>
    public ControlLinksViewModel Links { get; private set; } = null!;

    /// <summary>
    /// What the hardware on this desk does to the pads, for the button in FIRE's corner.
    /// </summary>
    /// <remarks>
    /// The same list a machine's own Menu shows and the same class behind it, pointed at the pads
    /// instead of at one machine. It names no particular pad: the whole bank is one thing to
    /// point a controller at, so what somebody wants to see is what their MPD218 does to the
    /// pads rather than a menu per pad.
    ///
    /// Made here and never rebuilt, since it holds nothing and reads the links every time it is
    /// worked.
    /// </remarks>
    public Rack.SoundDevices.Faces.Interfaces.IPanelMenu PadsMenu => _padsMenu;

    /// <summary>The pads' own hook, which is the same one their Menu is a face over.</summary>
    /// <remarks>
    /// Hung on FIRE so every pad can be marked when the mode goes on, which is the other half of
    /// the exchange: a template is chosen on the menu and what it wired is seen on the pads.
    /// </remarks>
    public JingleBox2.Midi.Interfaces.IControlExchange PadsHook => _padsMenu.Hook;

    /// <summary>The one behind both, held as itself so both halves can be given out.</summary>
    private readonly JingleBox2.Midi.ControlMenu _padsMenu =
        new(() => "", () => "the pads", kind: JingleBox2.Midi.LinkTargets.Pads);

    /// <summary>
    /// Which MIDI ports are plugged in now, asked rather than held.
    /// </summary>
    /// <remarks>
    /// A template names its controller as a profile calls it, since a port is spelled
    /// differently on every system, so opening one means looking through what is actually
    /// plugged in. Asked each time because a controller can be connected while the page is
    /// open, and a list read when the page was built would refuse the device somebody has just
    /// put on the desk.
    /// </remarks>
    private IEnumerable<string> Ports() => Midi.Devices.Where(one => one.IsConnected).Select(one => one.Name).ToList();

    /// <summary>Whether a controller is plugged in with a job to do, which is what learning a control needs.</summary>
    private bool Connected() => Midi.Devices.Any(one => one.IsConnected && one.Role != MidiPortRole.None);

    /// <summary>
    /// Every link named by its controller rather than by the port it arrived on, and one link
    /// where there were two.
    /// </summary>
    /// <remarks>
    /// **What a link stores is the controller, which is what its own contract has always said**,
    /// and what was written into it for a long time was the port. A box arrives as several ports,
    /// a MiniLab 3 as four, so a knob learned while a second of them was delivering made a second
    /// link that nothing displaced: two rows under one card, and both firing.
    ///
    /// Carried on the way in rather than left to be displaced a knob at a time, since a file half
    /// in one vocabulary and half in the other is two shapes in one file. The twins collapse as
    /// they are read, keeping the first of each, which is the same answer pointing the control at
    /// something again would have given.
    ///
    /// A device with no profile keeps its port name, which there is the only name it has.
    /// </remarks>
    /// <param name="links">What was read.</param>
    /// <param name="profiles">What is known about the controllers plugged in.</param>
    /// <returns>The links to work over.</returns>
    private static List<ControlMapping> Named(
        IReadOnlyList<ControlMapping> links,
        IControllerProfiles profiles)
    {
        var named = new List<ControlMapping>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        int twins = 0;

        foreach (var one in links)
        {
            one.Device = profiles.Called(one.Device);

            string what = one.Device + "|" + one.Sends + "|" + one.Channel + "|" + one.Cc
                          + "|" + one.Kind + "|" + one.Machine + "|" + one.Key + "|" + one.Plugin
                          + "|" + one.Parameter + "|" + one.Mix + "|" + one.Transport
                          + "|" + one.Pad + "|" + one.Track;

            if (!seen.Add(what))
            {
                twins++;
                continue;
            }

            named.Add(one);
        }

        if (twins > 0)
            Diagnostics.Log.Write(
                Diagnostics.Enums.LogArea.Midi,
                () => "links: " + twins + " were the same control on another port of one box, and are one now");

        return named;
    }


    /// <summary>Names every link in the block, and says so where anything moved.</summary>
    /// <param name="block">The links block, read from the file a moment ago.</param>
    private void Name(Midi.Interfaces.IControlLinkBlock block)
    {
        var named = Named(block.Links, _profiles);

        if (named.Count == block.Links.Count
            && !named.Where((one, at) => !ReferenceEquals(one, block.Links[at])).Any())
            return;

        block.Links.Clear();
        block.Links.AddRange(named);

        block.Moved();
    }


    /// <summary>RECORD: taking a recording, and the shelf everything else fetches takes off.</summary>
    public RecordViewModel Record { get; }

    /// <summary>The shelf of takes, for filling a pad from it.</summary>
    /// <remarks>
    /// The same shelf the machines fetch takes off, narrowed the same way: a pad plays a
    /// recording you own, not a file that happened to be on the disc the day the profile was
    /// built.
    /// </remarks>
    public TakeFilter Takes { get; }

    /// <summary>TRACKER: the song, its patterns, its mixer and the rack beside it.</summary>
    public TrackerViewModel Tracker { get; }

    /// <summary>SEQUENCER: the tracker's song again, as lanes and a piano roll.</summary>
    public SequencerViewModel Sequencer { get; }

    /// <summary>
    /// Says the application is closing because somebody closed it.
    /// </summary>
    /// <remarks>
    /// Two things have to hear it. The tracker keeps a copy of unsaved work for a crash and has
    /// no other way of telling a crash from a Friday afternoon. And RECORD's scratchpad holds a
    /// take nobody named, which is by definition a take nobody asked to keep. Said through here
    /// rather than reached for from the window, since the pages are this one's to know about.
    /// </remarks>
    public void Finished()
    {
        Tracker.Finished();
        Record.Finished();
        _abletonLink.Dispose();
    }

    /// <summary>The machines you have, as a list to pick from and to open one of.</summary>
    public RackViewModel Machines { get; }

    /// <summary>Where a machine is built, as opposed to the rack, which is what is installed.</summary>
    /// <remarks>
    /// Given the same shelf of takes everything else reads, because it draws real waveforms and
    /// a panel laid out against a picture that is not there is laid out wrong. Its picker
    /// offers that shelf too: a machine that plays a recording is started from a recording, so
    /// what stands at the top of the panel is your takes and the categories they are filed
    /// under.
    /// </remarks>
    public DesignerViewModel Designer { get; } = new();

    /// <summary>
    /// The same page again, designing an effect instead of a machine.
    /// </summary>
    /// <remarks>
    /// A second one of the same class rather than a mode on the first: two pages of work that
    /// each have their own project open, their own undo and their own unsaved changes. Told which
    /// world it is in through <see cref="SoundDevices.SoundEffects.SoundEffectWorld"/>, which is where the
    /// handful of things that differ live, and given none of the machine world's take pickers,
    /// since an effect is sent no recordings.
    /// </remarks>
    public DesignerViewModel EffectDesigner { get; } = new(new SoundDevices.SoundEffects.SoundEffectWorld());

    /// <summary>What machines are on the disc, for the settings page to list and add to.</summary>
    /// <remarks>
    /// The disc rather than the rack: what is installed, including anything that has arrived
    /// since the app was started and is therefore not on the rack yet. A machine imported or
    /// thrown out while the app is running changes which boxes the rack has rather than what
    /// one of them looks like, so the rack builds its list again there and then rather than
    /// waiting for the next start, and builds the list rather than redrawing an open panel.
    /// </remarks>
    public SoundMachineShelfViewModel MachineShelf { get; }

    /// <summary>
    /// How busy the computer is and how much of it is this program, for SETTINGS, System.
    /// </summary>
    /// <remarks>Reads nothing until the card is on screen; see <see cref="SystemLoadViewModel.Watch"/>.</remarks>
    public SystemLoadViewModel Load { get; } = new(Diagnostics.SystemLoad.ForThisMachine());

    /// <summary>Which section of SETTINGS is showing, counted down the rail from Audio.</summary>
    [ObservableProperty] private int settingsSection;

    /// <summary>SETTINGS, System's place down the rail.</summary>
    private const int SystemSection = 6;

    /// <summary>Opens the mixer, which is what clicking the footer's level meters does.</summary>
    public IRelayCommand ShowMixerCommand => new RelayCommand(() => SelectedTab = MixerTab);

    /// <summary>Opens SETTINGS, System, which is what clicking the footer's load meters does.</summary>
    public IRelayCommand ShowSystemCommand => new RelayCommand(() =>
    {
        SelectedTab = SettingsTab;
        SettingsSection = SystemSection;
    });

    /// <summary>
    /// The same page again for effects, which are imported and thrown out exactly as machines are.
    /// </summary>
    public SoundEffectShelfViewModel EffectShelf { get; }

    /// <summary>
    /// Where everything in the app says where you are and what it has just done.
    /// </summary>
    /// <remarks>
    /// One bar for the whole window rather than one line per page. Three pages had grown their
    /// own back when they were three tabs, and putting two of them inside the third meant
    /// looking at two at once, one of which was the other one's own property rendered a second
    /// time.
    /// </remarks>
    public StatusBus Bus { get; } = new();

    /// <summary>What the bar along the bottom of the window shows.</summary>
    public StatusViewModel StatusLine { get; }

    /// <summary>The toasts in the corner of the window, fed by <see cref="Bus"/>.</summary>
    public ToastsViewModel Toasts { get; }

    /// <summary>The pads, as the transport sees them: one cap, and it silences the lot.</summary>
    private PadDeck? _padDeck;

    /// <summary>
    /// What goes on the wire when other gear runs on this machine's clock.
    /// </summary>
    /// <remarks>
    /// Held here rather than made by either half, because it is what the settings page and the
    /// transport have in common and neither owns the other: the page says which outputs, the
    /// player says when.
    /// </remarks>
    private readonly Midi.Interfaces.IMidiClockDeck _clockDeck;

    /// <summary>
    /// Somebody else's clock, when the transport is set to run on one.
    /// </summary>
    /// <remarks>
    /// Held here for the same reason the deck is: the settings page says whose clock and which
    /// port, the dispatcher feeds it what arrives, and the player waits on it. None of the three
    /// owns the other two.
    /// </remarks>
    private readonly Midi.Interfaces.IMidiClockFollow _clockFollow = new Midi.MidiClockFollow();

    /// <summary>
    /// The Ableton Link session, when the transport is set to run on one.
    /// </summary>
    /// <remarks>
    /// Held here for the reason the follower is: the settings page says whether, the player places
    /// its lines on it, and the tracker's tempo and transport are told what the other peers do.
    /// Made at startup and costing nothing until it is chosen, since the native side is only made
    /// the first time somebody joins.
    /// </remarks>
    private readonly Sync.Interfaces.IAbletonLink _abletonLink = new Sync.AbletonLink();

    /// <summary>Whether this is a peer in an Ableton Link session, which the footer's link lamp shows.</summary>
    /// <remarks>
    /// What the session says after being asked to join or leave, rather than what was chosen, so a
    /// machine whose build cannot load the library shows the lamp off with Link chosen.
    /// </remarks>
    [ObservableProperty] private bool linkOn;

    /// <summary>
    /// Makes the other Link programs' tempo, start and stop move this transport, and this one's
    /// tempo move theirs.
    /// </summary>
    /// <remarks>
    /// The same shape as <see cref="WhenTheMasterSays"/>, and for the same reasons. All three
    /// arrive on Link's own thread and are handed to the drawing thread.
    ///
    /// A peer's tempo goes into the song's, as a master's does, so the tempo field says what is
    /// playing. A tempo set here goes the other way: the song's tempo moved by a hand is put to
    /// the session. The two cannot chase each other, since the session ignores a tempo it is
    /// already at and does not announce one this peer proposed.
    ///
    /// A start or a stop from a peer goes through the page's own play and stop, so everything that
    /// hangs off the transport moving happens exactly as when somebody presses the button. Each is
    /// asked whether it would change anything first, since this peer's own start comes back from
    /// the session too.
    /// </remarks>
    private void WhenTheSessionSays()
    {
        bool onIt() => _cfg.Midi?.ClockSource == JingleBox2.Midi.Enums.MidiClockSource.AbletonLink;

        _abletonLink.Quantum = Midi.LinkQuantum;
        _abletonLink.SharesStartStop = Midi.LinkStartStop;
        _abletonLink.OffsetMilliseconds = _cfg.Midi?.LinkOffsetMs ?? 0;

        _abletonLink.PeersMoved += peers => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            Midi.LinkPeers = peers);

        _abletonLink.TempoHeard += bpm => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (onIt()) Tracker.Bpm = bpm;
        });

        _abletonLink.PlayingHeard += playing => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!onIt()) return;

            if (playing && !Tracker.IsPlaying) Tracker.PlayCommand.Execute(null);
            else if (!playing && Tracker.IsPlaying) Tracker.StopTransport();
        });

        Tracker.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TrackerViewModel.Bpm) && onIt()) _abletonLink.Propose(Tracker.Bpm);
        };
    }

    /// <summary>
    /// Makes the master's start, continue and stop move this transport.
    /// </summary>
    /// <remarks>
    /// Following a clock is no use without them: ticks say how fast and these say whether at all.
    ///
    /// **Both arrive on the port's own thread**, so the work is handed to the thread things are
    /// drawn on, which is where every other message that ends at a view model already goes.
    ///
    /// A start is from the top and a continue is from wherever the pointer said, which is read
    /// back through the same grid the sending half uses so the two ends cannot disagree about
    /// what a sixteenth is. Stopping goes through the ordinary stop, so everything that hangs off
    /// the transport stopping happens exactly as it does when somebody presses the button.
    ///
    /// The master's tempo goes into the song's, so the tempo field says what is really playing and
    /// a tempo turned on the master shows here. It is an ordinary change to the song, with an undo
    /// step and a save to be had, since the song does now run at that tempo.
    /// </remarks>
    private void WhenTheMasterSays()
    {
        _clockFollow.Began += fromTheTop => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            int line = fromTheTop
                ? 0
                : new JingleBox2.Midi.MidiClockGrid().LineAtPointer(
                    _clockFollow.Pointer, Tracker.Song.Timing.ClampedLinesPerBeat);

            Tracker.PlayFrom(line);
        });

        _clockFollow.Ended += () => Avalonia.Threading.Dispatcher.UIThread.Post(Tracker.StopTransport);

        _clockFollow.TempoHeard += bpm => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_clockFollow.IsFollowing) Tracker.Bpm = bpm;
        });
    }

    /// <summary>
    /// Hands the deck whichever outputs are ticked, opening each one.
    /// </summary>
    /// <remarks>
    /// Called once at startup and again whenever the setting moves, which is what makes ticking a
    /// box take effect without a restart. **The opening happens here and never on the clock**:
    /// opening a MIDI output was measured at eighty milliseconds on a real port, and a tick at
    /// 120 to the minute lasts twenty. An open on the first tick of a pass is four ticks missed,
    /// on the thread that also starts notes, at the moment somebody pressed play.
    /// </remarks>
    private void DriveTheClock()
    {
        var midi = _cfg.Midi;

        _clockDeck.Drive(midi?.ClockDriven);

        bool following = midi?.ClockSource == JingleBox2.Midi.Enums.MidiClockSource.Followed
                         && !string.IsNullOrWhiteSpace(midi?.ClockPort);

        _clockFollow.Follow(following);

        _abletonLink.Use(midi?.ClockSource == JingleBox2.Midi.Enums.MidiClockSource.AbletonLink);

        LinkOn = _abletonLink.IsOn;

        SaidTheEcho(midi);
    }

    /// <summary>
    /// Says out loud where an output was ticked and is not driven because it is the clock.
    /// </summary>
    /// <remarks>
    /// <see cref="JingleBox2.Midi.MidiConfig.ClockDriven"/> drops the followed port so a clock
    /// cannot be echoed at the machine that sent it, and a tick that quietly does nothing is
    /// exactly the sort of thing somebody spends an evening on. It is the ordinary way to set this
    /// up wrong, too: a device that both sends and takes clock is one name in both lists.
    ///
    /// Nothing is said in the ordinary case, which is every machine driving something other than
    /// what it follows, and every machine on its own clock.
    /// </remarks>
    /// <param name="midi">The settings as they now stand, or nothing.</param>
    private void SaidTheEcho(JingleBox2.Midi.MidiConfig? midi)
    {
        if (midi is null) return;
        if (midi.ClockDriven.Count == midi.ClockOutputs.Count) return;

        string said = "'" + midi.ClockPort + "' is the clock being followed, so this machine's own "
                      + "clock is not sent back to it.";

        Bus.Say(said);

        JingleBox2.Diagnostics.Log.Write(JingleBox2.Diagnostics.Enums.LogArea.Midi,
            () => "clock: " + said);
    }

    /// <summary>
    /// What the four caps at the top of the window are working.
    /// </summary>
    /// <remarks>
    /// They belong to the page you are on: the deck behind them is patched by
    /// <see cref="DeckForPage"/> and repatched whenever the page changes. See
    /// <see cref="TransportSwitch"/>.
    /// </remarks>
    public TransportSwitch Transport { get; private set; } = null!;

    /// <summary>
    /// The deck of the page you are on.
    /// </summary>
    /// <remarks>
    /// Written out rather than defaulting, so a page added later has to say what its transport
    /// means. SETTINGS and PADS are not pages you play on, and they hand the caps the pads,
    /// which can only stop: what is sounding while you are setting things up is a pad.
    /// </remarks>
    private ITransportDeck DeckForPage => SelectedTab switch
    {
        RecordTab => Record,
        MixerTab or TrackerTab or SequencerTab => Tracker,
        _ => _padDeck!
    };

    /// <summary>Which tab is open, so the bar can say where you are rather than where you were.</summary>
    [ObservableProperty] private int selectedTab;

    /// <summary>
    /// The page you are on, when it answers keystrokes for itself.
    /// </summary>
    /// <remarks>
    /// Written out per page, like the transport's deck, and needed for a reason the dispatcher
    /// cannot fix on its own: it walks outwards from whatever has the keyboard, and when nothing
    /// has it the only thing that walk reaches is the window. A page with no focused control
    /// inside it would then never be asked, and pressing undo on RECORD straight after clicking
    /// a button in a dialog is exactly that situation: it silently did nothing.
    ///
    /// So the window hands off to the page rather than the page waiting to be found. Anything
    /// that does have focus is still asked first and still wins.
    /// </remarks>
    private IShortcutContext? Page => SelectedTab switch
    {
        RecordTab => Record,
        MixerTab or TrackerTab or SequencerTab => Tracker,
        _ => null
    };

    /// <inheritdoc/>
    /// <remarks>
    /// This is the outermost answer, so it is the last one asked and the one nothing nearer the
    /// keyboard claimed. What the open page says comes first, and only what it does not answer
    /// is decided here.
    ///
    /// Saying no is a good answer and the common one: the keystroke then carries on as though
    /// none of this were here, which is what stops Ctrl+S on the pads doing something nobody
    /// asked for. Every page is written out rather than defaulting, the same way the transport's
    /// deck is, so a page added later has to say what saving on it means instead of quietly
    /// inheriting somebody else's answer.
    /// </remarks>
    bool IShortcutContext.Can(ShortcutAction action) => action switch
    {
        _ when Page?.Can(action) == true => true,

        ShortcutAction.Save => SelectedTab is TrackerTab or SequencerTab && Tracker.SaveCommand.CanExecute(null),

        ShortcutAction.Undo => OnThePads && PadHistory.CanUndo,
        ShortcutAction.Redo => OnThePads && PadHistory.CanRedo,

        _ => PageFor(action) is { } tab && (tab != DesignerTab || ShowMachineEditor)
    };

    /// <summary>
    /// Which page along the top a shortcut is pointed at, or nothing when it is not pointed at
    /// one.
    /// </summary>
    /// <remarks>
    /// Written out rather than worked out from the order of the enum, for the reason the tab
    /// numbers are written out at all: a number read off a control is not a name, and an action
    /// that quietly meant whichever page happened to be fifth would move the day a page is added
    /// in the middle.
    ///
    /// DESIGNER is the one that can be absent, since it is in the strip only when SETTINGS asks
    /// for it. A key pointed at a page that is not there does nothing rather than putting
    /// somebody on a page they have hidden, and the key carries on to whatever else might want
    /// it.
    /// </remarks>
    /// <param name="action">The shortcut that arrived.</param>
    private static int? PageFor(ShortcutAction action) => action switch
    {
        ShortcutAction.Mixer => MixerTab,
        ShortcutAction.Record => RecordTab,
        ShortcutAction.Pads => PadsTab,
        ShortcutAction.Fire => UseTab,
        ShortcutAction.Tracker => TrackerTab,
        ShortcutAction.Sequencer => SequencerTab,
        ShortcutAction.Designer => DesignerTab,
        ShortcutAction.Settings => SettingsTab,
        ShortcutAction.MidiCc => MidiCcTab,
        _ => null
    };

    /// <summary>
    /// True on the pages the pads are laid out or played on.
    /// </summary>
    /// <remarks>
    /// Which is where undo means the pads. They are not a document you save, so they are undone
    /// from wherever they are laid out, which is PADS, and from where they are fired, which is
    /// FIRE and USE.
    /// </remarks>
    private bool OnThePads => SelectedTab is PadsTab or UseTab;

    /// <summary>
    /// True while the mixer is the thing in front of you: its page, or its own window.
    /// </summary>
    /// <remarks>
    /// **The gate a sound device has had all along, for the two things that are not devices.** A
    /// link on a machine answers only while that machine's face is in front, which is what lets
    /// one knob carry a template for the mixer and another for a machine: at most one of them can
    /// be looking back at you. A mixer link names strip one outright, so without this it answered
    /// wherever you were, and one turn of a knob moved a machine on the rack and the pan of track
    /// one together, marking the song unsaved for a knob that had nothing to do with the song.
    ///
    /// A page **or a window**, since the mixer is taken out into one of its own and is still the
    /// mixer. Asked of the two facts this object already keeps rather than of the view: whether a
    /// control is on the screen is <c>IsEffectivelyVisible</c>, which Avalonia does not raise a
    /// change for, so anything counting it would be right once and stale afterwards.
    /// </remarks>
    public bool MixerInFront => MixerInWindow || SelectedTab == MixerTab;

    /// <inheritdoc/>
    bool Interfaces.IPageInFront.Mixer => MixerInFront;

    /// <inheritdoc/>
    bool Interfaces.IPageInFront.Pads => PadsInFront;

    /// <summary>True while either page that draws the pads is in front.</summary>
    /// <remarks>
    /// Both of them: FIRE is where a show is run from and PADS is where one is set up, and a pad
    /// hit while filling one in is how you hear what you have just pointed at a file.
    /// </remarks>
    public bool PadsInFront => OnThePads;

    /// <summary>True while the mixer is out in a window of its own.</summary>
    /// <remarks>
    /// Told by the window that takes it out, since the page being elsewhere is that window's own
    /// business and nothing else can see it. While it is out, its tab is hidden and you are sent
    /// to the tracker, so the tab alone would say the mixer is not in front while it is the one
    /// thing on the screen.
    /// </remarks>
    public bool MixerInWindow { get; set; }

    /// <inheritdoc/>
    /// <remarks>
    /// The page first, and only what it does not answer falls through to the window's own. The
    /// page is asked whether it can before being asked to, since an action it declines has to
    /// reach the answer below rather than being swallowed by whoever was offered it first.
    /// </remarks>
    void IShortcutContext.Do(ShortcutAction action)
    {
        if (Page is { } page && page.Can(action))
        {
            page.Do(action);

            return;
        }

        switch (action)
        {
            case ShortcutAction.Save when SelectedTab is TrackerTab or SequencerTab:
                Tracker.SaveCommand.Execute(null);
                break;

            case ShortcutAction.Undo when OnThePads:
                PadsBack(PadHistory.Undo());
                break;

            case ShortcutAction.Redo when OnThePads:
                PadsBack(PadHistory.Redo());
                break;

            default:
                if (PageFor(action) is { } tab && (tab != DesignerTab || ShowMachineEditor))
                    SelectedTab = tab;
                break;
        }
    }

    /// <summary>Whether the last page was the tracker, so leaving it can be told from arriving.</summary>
    private bool _wasOnTracker;

    /// <summary>
    /// Whether the tracker puts its plugins down when you leave it.
    /// </summary>
    /// <remarks>
    /// Takes effect at the next change of page rather than at once: switched on while you are
    /// standing in the tracker, the thing it is about has not happened yet.
    /// </remarks>
    public bool FreeTrackerPlugins
    {
        get => _cfg.FreeTrackerPlugins;
        set
        {
            if (_cfg.FreeTrackerPlugins == value) return;

            _cfg.FreeTrackerPlugins = value;
            _settings.Moved();

            OnPropertyChanged();
        }
    }

    /// <summary>Whether the bar along the bottom shows the main input and output levels.</summary>
    public bool ShowFooterLevels
    {
        get => _cfg.FooterLevels;
        set
        {
            if (_cfg.FooterLevels == value) return;

            _cfg.FooterLevels = value;
            _settings.Moved();

            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Whether the bar along the bottom shows the processors and the memory.
    /// </summary>
    /// <remarks>The glance that feeds it runs only while this is on.</remarks>
    public bool ShowFooterLoad
    {
        get => _cfg.FooterLoad;
        set
        {
            if (_cfg.FooterLoad == value) return;

            _cfg.FooterLoad = value;
            _settings.Moved();

            if (value) Load.Glance();
            else Load.StopGlancing();

            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Changing pages: the bar is retold where you are, the transport is repatched, and the
    /// tracker's plugins are put down or picked up if that has been asked for.
    /// </summary>
    /// <remarks>
    /// Each plugin the song holds is a process with its patch loaded, and they go on holding it
    /// while you work on the pads, which is why leaving the tracker is the moment to let go of
    /// them. Whether that happens at all is <see cref="FreeTrackerPlugins"/>, and it is only
    /// ever done on the way out and undone on the way back in.
    ///
    /// The caps at the top are patched to the page you are on, so moving pages moves them.
    /// </remarks>
    partial void OnSelectedTabChanged(int value)
    {
        Retell();

        if (_cfg.FreeTrackerPlugins)
        {
            bool onTracker = value is TrackerTab or SequencerTab or MixerTab;

            if (_wasOnTracker && !onTracker) Tracker.LetGoOfPlugins();
            else if (!_wasOnTracker && onTracker) Tracker.TakeUpPlugins();
        }

        _wasOnTracker = value is TrackerTab or SequencerTab or MixerTab;

        Transport?.Moved();

        if (value == TrackerTab) Tracker.RefreshRack();

        Sequencer.IsShown = value == SequencerTab;

        OnPropertyChanged(nameof(ShowsTransport));
        OnPropertyChanged(nameof(TabStripRoom));
    }

    /// <summary>
    /// Whether the transport is worth showing on the page you are on.
    /// </summary>
    /// <remarks>
    /// The pages you play on: the pads on FIRE, a recording on RECORD, the song on TRACKER, on
    /// SEQUENCER and on MIXER. PADS and SETTINGS are where things are set up rather than played, and a
    /// transport standing over either is four buttons about something you are not doing.
    ///
    /// Written out rather than "not settings", so that adding a page makes somebody decide
    /// which kind it is instead of quietly getting a transport it has no use for.
    /// </remarks>
    public bool ShowsTransport => SelectedTab is MixerTab or UseTab or RecordTab or TrackerTab or SequencerTab;

    /// <summary>
    /// Room kept at the end of the tab strip for the transport, and none when it is away.
    /// </summary>
    /// <remarks>
    /// Without this the tabs on SETTINGS wrap onto a second line to keep clear of buttons that
    /// are not being drawn.
    ///
    /// There is room under it as well. The transport is taller than the names beside it, so a
    /// strip only as tall as the words leaves it hanging over whatever the page starts with.
    /// Measured rather than judged: the caps ended six pixels above the first card once the
    /// pages were tightened, which is close enough to read as a mistake.
    ///
    /// The same on both branches, because the strip has to be one height whether or not the
    /// transport is standing in it: a page that started higher for having no transport would be
    /// the drift that was just taken out of the six pages.
    /// </remarks>
    public Avalonia.Thickness TabStripRoom =>
        ShowsTransport ? new Avalonia.Thickness(0, 0, 160, 15) : new Avalonia.Thickness(0, 0, 0, 15);

    /// <summary>
    /// The pages, in the order the tab strip has them. Written out, because the context the bar
    /// shows depends on which one is open and a number read off a control is not a name.
    /// </summary>
    private const int MixerTab = 0;

    /// <summary>Where the takes are made.</summary>
    private const int RecordTab = 1;

    /// <summary>Where the pads are laid out.</summary>
    private const int PadsTab = 2;

    /// <summary>And where they are played, which is FIRE.</summary>
    private const int UseTab = 3;

    /// <summary>The song, and the rack beside it.</summary>
    private const int TrackerTab = 4;

    /// <summary>The same song as lanes and a piano roll.</summary>
    private const int SequencerTab = 5;

    /// <summary>Where a machine's face is laid out, and only in the strip when it is asked for.</summary>
    private const int DesignerTab = 6;

    /// <summary>Named for the sake of the list, though nothing asks about it by name.</summary>
    private const int SettingsTab = 7;

    /// <summary>The control templates, which is the last word along the top.</summary>
    private const int MidiCcTab = 8;

    /// <summary>
    /// Tells the bar where you are now.
    /// </summary>
    /// <remarks>
    /// Pulled from whichever page is open rather than pushed by all of them, because only one of
    /// them is on screen and the others' idea of where you are is not true while you are not
    /// there. SETTINGS says nothing: there is nowhere to be on it.
    /// </remarks>
    private void Retell() => Bus.Context = SelectedTab switch
    {
        UseTab or PadsTab => Pads.Count + (Pads.Count == 1 ? " pad" : " pads") +
                             "  ·  profile " + (string.IsNullOrWhiteSpace(SelectedProfileName) ? "default" : SelectedProfileName),
        RecordTab => Record.Context,
        MixerTab or TrackerTab or SequencerTab => Tracker.Context,
        _ => ""
    };

    /// <summary>Re-asks the open page where you are whenever anything about it changes.</summary>
    /// <remarks>
    /// Any property, not just a named one: where you are is made of the cursor, the selection,
    /// the song's name and half a dozen other things, and listing them here would be a list to
    /// keep up to date every time a page grew one more. Where you are changes as you move about
    /// inside a page and not only as you change pages, which is the whole reason this exists.
    ///
    /// This object is one of the pages it follows, since the profile and the matrix live here
    /// rather than on a pad page view model of their own.
    /// </remarks>
    private void Follow(ObservableObject page) => page.PropertyChanged += (_, _) => Retell();

    /// <summary>
    /// Repeats whatever a page puts in its own status onto the bus.
    /// </summary>
    /// <remarks>
    /// A bridge, not the design. The pages still keep a Status property because a good deal of
    /// code writes to it, and this saves rewriting all of that at once; anything new should say
    /// what it has to say on the bus directly.
    /// </remarks>
    /// <param name="page">The page whose Status property is being repeated onto the bus.</param>
    /// <param name="from">Who is speaking, which is what the bar puts beside the line.</param>
    private void Watch(ObservableObject page, string from)
    {
        page.PropertyChanged += (sender, e) =>
        {
            if (e.PropertyName != "Status") return;

            string said = sender switch
            {
                TrackerViewModel tracker => tracker.Status,
                RackViewModel instruments => instruments.Status,
                RecordViewModel record => record.Status,
                _ => ""
            };

            if (said.Length > 0) Bus.Say(said, from);
        };
    }

    /// <summary>
    /// The rates the engine can run at, the sound server's own marked recommended, since running
    /// at it is what keeps the audio from being converted on its way out.
    /// </summary>
    public (int Rate, string Label)[] EngineRates =>
        _choices.Rates
            .Select(rate => (rate, rate + " Hz"
                                   + (rate == _choices.RecommendedRate(_clock.Read()) ? RecommendedMark : "")))
            .ToArray();

    /// <summary>
    /// The chosen rate, as the words the picker shows rather than as a number.
    /// </summary>
    /// <remarks>
    /// The rate in force: what was chosen, or the recommended one where nothing was. Takes effect
    /// when the app is started again.
    /// </remarks>
    public string SelectedEngineRate
    {
        get
        {
            foreach (var (rate, label) in EngineRates)
            {
                if (rate == Rate) return label;
            }

            return EngineRates[0].Label;
        }
        set
        {
            foreach (var (rate, label) in EngineRates)
            {
                if (label != value || _cfg.EngineSampleRate == rate) continue;

                _cfg.EngineSampleRate = rate;
                _settings.Moved();

                OnPropertyChanged();
                OnPropertyChanged(nameof(EngineRateHint));

                OfferRestart();
                return;
            }
        }
    }

    /// <summary>
    /// What the audio is sized at where nothing has been chosen, per platform.
    /// </summary>
    /// <remarks>
    /// Held rather than made per read, since every one of the three settings below asks it what
    /// nought means.
    /// </remarks>
    private readonly Audio.Interfaces.IAudioDefaults _audioDefaults = new Audio.AudioDefaults();

    /// <summary>The three sizes as they stand, with nought resolved to what is recommended here.</summary>
    private Audio.Records.AudioSizes Sizes => _audioDefaults.Chosen(new Audio.Records.AudioSizes(
        _cfg.OutputBufferSize, _cfg.OutputUpdatePeriodMs, _cfg.OutputUpdateThreads));

    /// <summary>
    /// The buffer sizes on offer, in frames.
    /// </summary>
    /// <remarks>
    /// **Frames on the slider and the latency printed beside it**, which is what every other
    /// audio application does: LMMS, Ardour and Reaper all read "Buffer size 512" with the
    /// milliseconds next to it. Frames are what the sound library takes and what somebody
    /// comparing this with their interface looks for; the milliseconds are what is actually felt,
    /// and they follow from the rate, so 512 frames is 12 ms at 44100 and 11 at 48000.
    ///
    /// The slider runs over the **places** in this list rather than over the sizes, because the
    /// sizes double at each step: a slider over the numbers themselves would give the whole low
    /// half of the range a hair's width and hand the top two sizes most of the travel.
    /// </remarks>
    private IReadOnlyList<int> BufferChoices => _choices.BufferFrames(_realtime.Allowed);

    /// <summary>
    /// What is offered and what is recommended, with and without real time, which is the system's
    /// to decide. See <see cref="Audio.Interfaces.IAudioChoices"/>.
    /// </summary>
    private readonly Audio.Interfaces.IAudioChoices _choices = new Audio.AudioChoices();

    /// <summary>What is put after the value that is recommended, wherever one is listed.</summary>
    private const string RecommendedMark = " (recommended)";

    /// <summary>How far along that list the slider may go.</summary>
    public double BufferSteps => BufferChoices.Count - 1;

    /// <summary>
    /// Which place on the list is chosen, which is what the slider moves.
    /// </summary>
    /// <remarks>
    /// Nothing stored reads as this machine's own default, so the slider opens where the sound
    /// actually is rather than at one end. Storing it is what makes it stop being the default.
    /// </remarks>
    public double BufferStep
    {
        get
        {
            int wanted = Sizes.BufferFrames;
            int nearest = 0;

            for (int at = 1; at < BufferChoices.Count; at++)
            {
                if (Math.Abs(BufferChoices[at] - wanted) < Math.Abs(BufferChoices[nearest] - wanted))
                    nearest = at;
            }

            return nearest;
        }
        set
        {
            int at = Math.Clamp((int)Math.Round(value), 0, BufferChoices.Count - 1);
            int frames = BufferChoices[at];

            if (_cfg.OutputBufferSize == frames) return;

            _cfg.OutputBufferSize = frames;
            _settings.Moved();

            ApplyAudioSizes();

            OnPropertyChanged(nameof(BufferStep));
            OnPropertyChanged(nameof(BufferReading));
            OnPropertyChanged(nameof(OutputSizesHint));
        }
    }

    /// <summary>What this machine can be asked about scheduling, for the settings page.</summary>
    private readonly Audio.Interfaces.IRealtimeThread _realtime = new Audio.RealtimeThread();

    /// <summary>
    /// Puts the sample rate, the buffer, the top-up, the filling threads, the cushion and the drive
    /// curve back to what is recommended here.
    /// </summary>
    /// <remarks>
    /// The rate, the buffer, the top-up, the threads and the cushion go back to following what is
    /// recommended, so they move with the sound server and the system if those ever change, and
    /// the fast drive curve is switched on. All of it takes effect at once, the same way choosing
    /// them does, except the rate, which takes effect when the application is started again, as
    /// the line under it says.
    ///
    /// The sound server is asked its cycle again first, since that is what the buffer and the rate
    /// are recommended from and it may have been changed since the application started.
    /// </remarks>
    public IRelayCommand ResetAudioCommand => new RelayCommand(ResetAudio);

    /// <summary>Does what <see cref="ResetAudioCommand"/> says.</summary>
    private void ResetAudio()
    {
        _clock.ReadAgain();

        _cfg.OutputBufferSize = 0;
        _cfg.OutputUpdatePeriodMs = 0;
        _cfg.OutputUpdateThreads = 0;
        _cfg.RenderAheadMs = AppConfig.FollowsRecommendation;
        _cfg.EngineSampleRate = 0;

        FastDriveCurve = true;

        _settings.Moved();

        ApplyAudioSizes();

        OnPropertyChanged(nameof(BufferStep));
        OnPropertyChanged(nameof(BufferReading));
        OnPropertyChanged(nameof(SelectedUpdatePeriod));
        OnPropertyChanged(nameof(SelectedUpdateThreads));
        OnPropertyChanged(nameof(OutputSizesHint));
        OnPropertyChanged(nameof(SelectedRenderAhead));
        OnPropertyChanged(nameof(RenderAheadHint));
        OnPropertyChanged(nameof(SelectedEngineRate));
        OnPropertyChanged(nameof(EngineRateHint));

        OfferRestart();
    }

    /// <summary>Raised when somebody agreed to restart the application now.</summary>
    public event Action? RestartAsked;

    /// <summary>
    /// Asks whether to restart now, where the rate chosen is not the rate running.
    /// </summary>
    /// <remarks>
    /// The rate is only taken when the application starts, so a change that is left waiting is a
    /// setting that looks chosen and is not in force. Saying yes closes the application the
    /// ordinary way and starts it again; saying no leaves it to the next start, as the line under
    /// the rate says.
    /// </remarks>
    private async void OfferRestart()
    {
        int wanted = Rate;

        if (wanted == Tracker.EngineSampleRate) return;

        bool now = await Views.ConfirmDialog.AskAsync(
            "Restart JingleBox2",
            "The sample rate becomes " + wanted + " Hz when JingleBox2 starts again. Restart now?",
            "Restart");

        if (now) RestartAsked?.Invoke();
    }

    /// <summary>Whether the audio runs in real time, which the system decides.</summary>
    /// <remarks>
    /// Shown and never set: where the system allows real-time scheduling it is used, and where it
    /// does not it cannot be. See <see cref="Audio.Interfaces.IRealtimeThread.Allowed"/>.
    /// </remarks>
    public bool RealtimeAudio => _realtime.Allowed;

    /// <summary>
    /// Whether the drive's curve is read off a table rather than worked out by the system.
    /// </summary>
    /// <remarks>
    /// Nothing is reopened and no note is disturbed. The curve is asked for per sample, so the
    /// switch lands inside the block being mixed, which is what makes this something to sit and
    /// listen to both ways rather than something to restart for.
    /// </remarks>
    public bool FastDriveCurve
    {
        get => _cfg.FastDriveCurve;
        set
        {
            if (_cfg.FastDriveCurve == value) return;

            _cfg.FastDriveCurve = value;
            _settings.Moved();

            Audio.TangentSwitch.Wants(value);

            OnPropertyChanged();
            OnPropertyChanged(nameof(FastDriveCurveHint));
        }
    }

    /// <summary>
    /// Whether a block's crossings to plugin processes are begun together rather than in turn.
    /// </summary>
    /// <remarks>
    /// Nothing is reopened and nothing reloaded. It is read once a block, so the switch lands on
    /// the next block mixed and a song can be sat with and heard both ways.
    /// </remarks>
    public bool OverlapPlugins
    {
        get => _cfg.OverlapPlugins;
        set
        {
            if (_cfg.OverlapPlugins == value) return;

            _cfg.OverlapPlugins = value;
            _settings.Moved();

            Audio.OverlapSwitch.Wants(value);

            OnPropertyChanged();
            OnPropertyChanged(nameof(OverlapPluginsHint));
        }
    }

    /// <summary>The fader scale, so a level in decibels can be turned into what an engine wants.</summary>
    private readonly UI.Interfaces.IGainScale _gain = new UI.GainScale();

    /// <summary>
    /// The mixer desk: the four strips that belong to this machine rather than to a song.
    /// </summary>
    /// <remarks>
    /// Built here because this is where the engine's busses and the settings block meet, and
    /// handed to the strips that draw it. See <see cref="Config.Interfaces.IMixerDesk"/> for why
    /// it is a section of the settings rather than a block with a writer of its own.
    /// </remarks>
    private readonly Config.MixerDesk _desk;

    /// <summary>Backing field for <see cref="RecorderInput"/>.</summary>
    private SourceStripViewModel? recorderInput;

    /// <summary>
    /// The recording input, as a strip on the mixer.
    /// </summary>
    /// <remarks>
    /// **The desk's input channel, and in the mix while somebody is listening to it.** Its fader
    /// is the input's own gain rather than a level on the bus, which is what an input channel's
    /// gain has always been: it decides what a take holds, and therefore what is heard as well.
    /// Its meter is what is coming in, read before the bus, so it says what is arriving whether
    /// or not anybody is listening.
    ///
    /// Its mute, its placement and a solo are the bus's, like every other strip's, and they are
    /// about the one thing the bus carries, which is what is coming in being heard here. With
    /// Hear it off nothing is on that bus and they are a channel with nothing plugged into it.
    ///
    /// Its own range rather than a track's, since a recording input's useful travel is not a
    /// fader's: the recorder says what it will take.
    /// </remarks>
    public SourceStripViewModel RecorderInput =>
        recorderInput ??= new SourceStripViewModel(
            "IN",
            "What RECORD is listening at, and what is coming in. The fader is the input's gain, so it sets what a take holds as well as what you hear.",
            Record.MinGainDb,
            Record.MaxGainDb,
            () => Record.RecordGainDb,
            value => Record.RecordGainDb = value,
            _audio.MonitorBus,
            ApplySolo,
            source: Record,
            reading: "Gain",
            strip: _desk.In);

    /// <summary>
    /// Quiet enough to be nothing. A meter that has just fallen still reads a hair above nought.
    /// </summary>
    private const double Hearable = 0.0005;

    /// <inheritdoc/>
    /// <remarks>
    /// Off the strips the mixer is already reading, so nothing is measured twice and a patchbay
    /// costs one comparison per path rather than a second poll. The song is asked whether it is
    /// playing rather than measured, since a pattern between two notes is silent and is not over.
    /// </remarks>
    public UI.Records.PatchSignals Signals => new(
        Input: Loud(RecorderInput),
        Heard: Heard(),
        Takes: Loud(RecorderPlay),
        Pads: Loud(PadsStrip),
        Tracks: Sounding(),
        Output: Loud(RecorderPlay) || Loud(PadsStrip) || Heard() || Tracker.IsPlaying);

    /// <summary>Whether what is coming in is being heard, which is RECORD feeding the desk.</summary>
    /// <remarks>
    /// The cable out of RECORD carries two things and this is the second: a take being auditioned
    /// and the input being listened to both leave that block for the mixer. Drawn as one cable
    /// because there is one, and it is solid while either of them is sounding.
    /// </remarks>
    private bool Heard() => Record.Hearing && Loud(RecorderInput);

    /// <summary>Which of the song's tracks are sounding, by the name their strip wears.</summary>
    /// <remarks>
    /// Off the strips the mixer is already reading, so a track that is written but silent stays
    /// dashed: a picture that lit every track because the song was playing would be saying an
    /// empty track is carrying audio.
    /// </remarks>
    private System.Collections.Generic.IReadOnlySet<string> Sounding()
    {
        var sounding = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);

        foreach (var strip in Tracker.Strips)
            if (Math.Max(strip.Left, strip.Right) > Hearable) sounding.Add(strip.Label);

        return sounding;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The strips' own labels rather than a second spelling of TR-01 here, so what the patchbay
    /// says about a track and what the desk says about it cannot drift apart.
    /// </remarks>
    public System.Collections.Generic.IReadOnlyList<string> Tracks
    {
        get
        {
            var names = new System.Collections.Generic.List<string>();

            foreach (var strip in Tracker.Strips) names.Add(strip.Label);

            return names;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The whole block, which is one of the points on the table like any other: a block is asked
    /// for its own reading and the table is the one place that says what a reading is.
    /// </remarks>
    public UI.Records.PatchLevel Level(UI.Records.SignalPoint point) => Points.At(point);

    /// <summary>Backing field for <see cref="Points"/>.</summary>
    private UI.Interfaces.ISignalPoints? points;

    /// <summary>
    /// Which points the routing has, and what each one reads.
    /// </summary>
    /// <remarks>
    /// **The list rather than a switch here**, so what the patchbay draws can be walked against
    /// what the meters answer for. It was a switch inside this class, which meant the two halves
    /// shared a vocabulary and nothing could check it: a port renamed on the picture left the
    /// meter behind it reading nought, with nothing that would fail.
    ///
    /// Handed the readings and never the engine, so the table itself can be put a question to
    /// without a sound card. Every reading is taken where the audio actually is: a strip would be
    /// a reading of a reading, and since the strips are fed from this it would be a circle. The
    /// tracker is the one thing read off its strips and is not an exception, since a track's level
    /// is worked out from the voices sounding on it and nothing else can see that.
    /// </remarks>
    public UI.Interfaces.ISignalPoints Points => points ??= new UI.SignalPoints(
        capture: () => new UI.Records.PatchLevel(true, Record.CaptureLeft, Record.CaptureRight),
        heard: () => Reading(_audio.MonitorBus),
        takes: () => Reading(_audio.TakeBus),
        pads: () => Reading(_audio.PadBus),
        song: Sung,
        tracks: Joined,
        leaving: () => Reading(_audio.Output));

    /// <summary>Backing field for <see cref="Levels"/>.</summary>
    private UI.Interfaces.ISignalTable? levels;

    /// <inheritdoc cref="UI.Interfaces.ISignalTable"/>
    /// <remarks>
    /// Built once and kept, since what is watching a point outlives any page: the three strips
    /// this holds are watched from here for the life of the application.
    /// </remarks>
    public UI.Interfaces.ISignalTable Levels => levels ??= Watched();

    /// <summary>Builds the table and puts the desk's own meters on it.</summary>
    /// <remarks>
    /// **The listeners write into the strips rather than the strips reading for themselves.**
    /// That is the whole of the change: what each of these reads is exactly what it read before,
    /// measured in one place instead of three, so the desk and the picture cannot end up showing
    /// one point differently.
    /// </remarks>
    private UI.Interfaces.ISignalTable Watched()
    {
        var table = new UI.SignalTable(Points.At);

        table.Watch(ArrivingPoint, Onto(RecorderInput));
        table.Watch(ArrivingPoint, Heard);
        table.Watch(TakesPoint, Onto(RecorderPlay));
        table.Watch(PadsPoint, Onto(PadsStrip));

        table.Watch(MasterPoint, Onto(DeskMaster));

        return table;
    }

    /// <summary>The meter's own rule for what a reading is in decibels.</summary>
    private readonly Rack.Controls.Interfaces.IMeterScale _meterScale = new Rack.Controls.MeterScale();

    /// <summary>The loudest the IN strip was told since the last line, and when that line was.</summary>
    private float _heardLoudest;

    /// <inheritdoc cref="_heardLoudest"/>
    private readonly System.Diagnostics.Stopwatch _heardAt = System.Diagnostics.Stopwatch.StartNew();

    /// <summary>
    /// Writes down, every two seconds, the loudest reading the IN strip's meter was handed, in
    /// decibels, beside the line RECORD writes about the same bus.
    /// </summary>
    /// <remarks>
    /// Two lines about one bus from two readers, so a meter that disagrees with the other one
    /// can be told apart from a meter that is drawing what it was given.
    /// </remarks>
    /// <param name="level">The reading the strip was just handed.</param>
    private void Heard(UI.Records.PatchLevel level)
    {
        float loudest = Math.Max(level.Left, level.Right);

        if (loudest > _heardLoudest) _heardLoudest = loudest;

        if (_heardAt.Elapsed < TimeSpan.FromSeconds(2)) return;

        _heardAt.Restart();

        float said = _heardLoudest;
        _heardLoudest = 0;

        if (said <= 0) return;

        Diagnostics.Log.Write(Diagnostics.Enums.LogArea.Audio, () =>
            "mixer: the IN strip was handed " + _meterScale.Decibels(said, -120, 24).ToString("+0.0;-0.0;0.0", System.Globalization.CultureInfo.InvariantCulture)
            + " dB at its loudest, on a scale of " + RecorderInput.Minimum + " to " + RecorderInput.Maximum + " dB");
    }

    /// <summary>Puts a reading onto one strip's meter.</summary>
    private static Action<UI.Records.PatchLevel> Onto(SourceStripViewModel strip) =>
        level => strip.Show(level.Left, level.Right);

    /// <summary>The recorder's bus, which is what the IN strip shows.</summary>
    /// <remarks>
    /// The bus and not the capture, because the bus is what a take is written from: the capture
    /// after the gain, and anything patched across to RECORD. A strip reading the capture alone
    /// sat dark while a song patched into the recorder was being written into the take.
    /// </remarks>
    private static readonly UI.Records.SignalPoint ArrivingPoint =
        new(UI.PatchNodes.Record, UI.PatchPorts.Input);

    /// <summary>The take bus, which is what the PLAY strip shows.</summary>
    private static readonly UI.Records.SignalPoint TakesPoint =
        new(UI.PatchNodes.Play, UI.PatchPorts.Takes);

    /// <summary>The pad bus, which is what the PADS strip shows.</summary>
    private static readonly UI.Records.SignalPoint PadsPoint =
        new(UI.PatchNodes.Fire, UI.PatchPorts.Pads);

    /// <summary>What the whole desk sums to, which is what the MASTER strip shows.</summary>
    private static readonly UI.Records.SignalPoint MasterPoint =
        new(UI.PatchNodes.Mixer, UI.PatchPorts.Master);


    /// <summary>What the song sums to, which is the strip the tracker's own clock fills.</summary>
    /// <remarks>
    /// Off the strip rather than measured again, because the tracker really is the one that
    /// knows: a track's level is worked out from the voices sounding on it, and the song's master
    /// is what those come to after the song's chain, its level and the saturation. Nothing else
    /// in the application can see that number.
    /// </remarks>
    private UI.Records.PatchLevel Sung() =>
        Tracker.MasterStrip is { } master
            ? new UI.Records.PatchLevel(true, (float)master.Left, (float)master.Right)
            : new UI.Records.PatchLevel(true, 0, 0);

    /// <summary>One bus, as an answer this table can give.</summary>
    private static UI.Records.PatchLevel Reading(Audio.Interfaces.IOutputBus bus)
    {
        var (left, right) = bus.Reading;

        return new UI.Records.PatchLevel(true, left, right);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The tracker's outputs are its tracks, matched by the name the strip itself wears, so
    /// there is one spelling of TR-01 rather than two agreeing by luck.
    /// </remarks>
    public IStripSwitches? Switches(string node, string port) => node switch
    {
        UI.PatchNodes.Tracker => Track(port),
        UI.PatchNodes.Song => Tracker.MasterStrip,
        UI.PatchNodes.Mixer => DeskMaster,
        UI.PatchNodes.Fire => PadsStrip,
        UI.PatchNodes.Record => RecorderInput,
        UI.PatchNodes.Play => RecorderPlay,
        _ => null
    };

    /// <summary>The strip for one track, by the name it wears on the desk.</summary>
    private IStripSwitches? Track(string label)
    {
        foreach (var strip in Tracker.Strips)
            if (string.Equals(strip.Label, label, StringComparison.Ordinal)) return strip;

        return null;
    }

    /// <summary>
    /// Every track at once, which is what a block putting out a whole song is doing.
    /// </summary>
    /// <remarks>
    /// The loudest of them a side rather than the sum, since a peak added to a peak is a number
    /// no track ever reached and would light a clip lamp on a mix that never clipped. What is
    /// really summed is the master, and that is the block after this one.
    /// </remarks>
    private UI.Records.PatchLevel Joined()
    {
        float left = 0;
        float right = 0;

        foreach (var strip in Tracker.Strips)
        {
            left = Math.Max(left, (float)strip.Left);
            right = Math.Max(right, (float)strip.Right);
        }

        return new UI.Records.PatchLevel(true, left, right);
    }

    /// <summary>Whether a strip's meter is showing anything worth calling sound.</summary>
    private static bool Loud(SourceStripViewModel strip) =>
        Math.Max(strip.Left, strip.Right) > Hearable;

    /// <summary>Backing field for <see cref="Patchbay"/>.</summary>
    private PatchbayViewModel? patchbay;

    /// <summary>
    /// The patchbay under the mixer, over the same sources the IN strip picks from.
    /// </summary>
    /// <remarks>
    /// Made once and kept, so where somebody has dragged a block survives leaving the page. Over
    /// the recorder because that is what the picture is about: every block on it either feeds
    /// this application or is this application.
    /// </remarks>
    public PatchbayViewModel Patchbay => patchbay ??= new PatchbayViewModel(
        Record,
        this,
        new Config.PatchPlaces(_settings),
        this,
        patched: new Config.PatchedIn(_settings),
        audio: Wired,
        features: Tracker.Features.Switches);

    /// <summary>Backing field for <see cref="Wired"/>.</summary>
    private Interfaces.IPatchedAudio? wired;

    /// <summary>
    /// What makes the busses agree with the routing as it is drawn.
    /// </summary>
    /// <remarks>
    /// Held here because this is the one place both halves are in view: the settings a cable is
    /// written in, the picture it is drawn on, and the busses it is a cable between. It remembers
    /// nothing itself, so a second one would behave exactly as this one does.
    /// </remarks>
    public Interfaces.IPatchedAudio Wired => wired ??= new PatchedAudio(
        new System.Collections.Generic.Dictionary<string, Audio.Interfaces.IOutputBus>(StringComparer.Ordinal)
        {
            [UI.PatchNodes.Mixer] = _audio.Output,
            [UI.PatchNodes.Record] = _audio.MonitorBus
        },
        new System.Collections.Generic.Dictionary<string, Func<int>>(StringComparer.Ordinal)
        {
            [UI.PatchNodes.Song] = () => Tracker.Player.SongStream,
            [UI.PatchNodes.Fire] = () => _audio.PadBus.Handle
        });

    /// <summary>Backing field for <see cref="DeskMaster"/>.</summary>
    private SourceStripViewModel? deskMaster;

    /// <summary>
    /// The desk's master, which is what everything on this application is summed onto.
    /// </summary>
    /// <remarks>
    /// **There are two masters and they are in series, which is what a desk has always had.** The
    /// song has one and it is the tracker's: the tracks are summed onto it, it carries the song's
    /// own effect chain, its automation and the saturation, and it travels in the file. This one
    /// is the desk's: the song arrives on it as one source beside the pads, a take being
    /// auditioned and the input being listened to, and what leaves it is what the machine plays.
    /// Pulling the song's down changes the song wherever it is opened; pulling this one down
    /// turns down everything this installation is making a sound with.
    ///
    /// It was one strip doing both jobs and doing neither: the strip on the right was the song's,
    /// so a desk with four sources on it had a master that could only hear one of them, and its
    /// meter read nought while a browser was audibly playing through the input.
    ///
    /// **No solo**, since soloing everything is what it is already doing, and the solos beside it
    /// are worked out against the sub-busses rather than against this. Nothing kept between runs,
    /// which is what the pads' and the take's faders already do: a desk level is about this
    /// session rather than about the work.
    /// </remarks>
    public SourceStripViewModel DeskMaster =>
        deskMaster ??= new SourceStripViewModel(
            "MASTER",
            "Everything this application is playing, on its way out of the machine.",
            _gain.MinimumDecibels,
            _gain.MaximumDecibels,
            () => _desk.Master.Level,
            value => _desk.Master.Level = value,
            _audio.Output,
            ApplySolo,
            strip: _desk.Master);

    /// <summary>
    /// The desk MASTER's effect chain, which everything this application plays goes through on
    /// its way out. Shown on the mixer while MASTER is the strip touched there.
    /// </summary>
    public PluginChainViewModel? DeskEffect { get; private set; }

    /// <summary>The chain under <see cref="DeskEffect"/>, hung on the output bus.</summary>
    private DeskPluginTarget? _deskChain;

    /// <summary>Reads and writes <see cref="DeskEffect"/> to and from the settings.</summary>
    private IPluginChainState? _deskChains;

    /// <summary>
    /// Gives the desk its chain and puts back what was on it, the way the recording input's is.
    /// </summary>
    /// <remarks>
    /// Written down a moment after the hand stops, on the drawing thread, since reading a patch
    /// is a round trip to every plugin on it.
    /// </remarks>
    private void UseDeskChain()
    {
        _deskChains = new PluginChainState(new SoundDevices.SoundEffects.SoundEffectEngines(_effects));
        _deskChain = new DeskPluginTarget(_audio.Output);

        DeskEffect = new PluginChainViewModel(Plugins, _effects, front: _effectInFront)
        {
            Target = _deskChain,
            Nothing = "Nothing on the master yet, so everything leaves as it is mixed.",
            Features = Tracker.Features.Switches
        };

        Tracker.Features.Switches.Changed += feature =>
        {
            if (feature == Config.Enums.Feature.ChainReadings) DeskEffect.Reread();
        };

        var save = _hints.Gathered(
            "the master's chain",
            TimeSpan.FromMilliseconds(600),
            TimeSpan.FromMilliseconds(6000),
            () => Dispatcher.UIThread.Post(() =>
            {
                _cfg.DeskEffects = _deskChains.Capture(_deskChain.Chain, patches: true);
                _settings.Moved();
            }));

        DeskEffect.Changed += save.Moved;

        if (_cfg.DeskEffects is { IsEmpty: false } saved)
        {
            var missing = _deskChains.Restore(_deskChain.Chain, saved, _deskChain.SampleRate, PluginChainViewModel.MaxFrames);

            DeskEffect.Reload();

            if (missing.Count > 0) DeskEffect.Status = "Missing: " + string.Join(", ", missing);
        }

        OnPropertyChanged(nameof(DeskEffect));
    }

    /// <summary>Backing field for <see cref="RecorderPlay"/>.</summary>
    private SourceStripViewModel? recorderPlay;

    /// <summary>
    /// The take being auditioned on RECORD, as a strip.
    /// </summary>
    /// <remarks>
    /// One strip for both the list on RECORD and the editing dialog, because to the desk they are
    /// one source: they share a bus, and a fader over that bus is the auditioning against
    /// everything else however many of them are open.
    /// </remarks>
    public SourceStripViewModel RecorderPlay =>
        recorderPlay ??= Over("PLAY", "A take being auditioned on RECORD, against the rest of the mix.", _audio.TakeBus, _desk.Play);

    /// <summary>Backing field for <see cref="PadsStrip"/>.</summary>
    private SourceStripViewModel? padsStrip;

    /// <summary>
    /// The pads, as one strip however many are down.
    /// </summary>
    /// <remarks>
    /// One rather than one per pad, which is what the pads' own bus is for. A pad already has its
    /// own level on PADS, and sixteen faders here would mostly be faders turning silence down;
    /// what the desk wants is the pads against the song.
    /// </remarks>
    public SourceStripViewModel PadsStrip =>
        padsStrip ??= Over("PADS", "Every pad, together, against the rest of the mix.", _audio.PadBus, _desk.Pads);

    /// <summary>A strip over one of the output bus's own sub-busses.</summary>
    /// <remarks>
    /// A track's range and a track's scale, because these sit beside the tracks and a fader that
    /// read differently from the one next to it would be a trap. The level is kept as an amplitude
    /// by the bus and shown in decibels here, which is the arrangement a track already has.
    /// </remarks>
    /// <param name="label">What the badge says.</param>
    /// <param name="tip">The longer version.</param>
    /// <param name="bus">The sub-bus this strip is over.</param>
    /// <param name="strip">What it is set to on the desk, which is where those settings live.</param>
    private SourceStripViewModel Over(
        string label, string tip, Audio.Interfaces.IOutputBus bus, Config.Interfaces.IDeskStrip strip) =>
        new(label,
            tip,
            _gain.MinimumDecibels,
            _gain.MaximumDecibels,
            () => strip.Level,
            value => strip.Level = value,
            bus,
            ApplySolo,
            strip: strip);

    /// <summary>
    /// Works out what the row's solos come to and tells the output bus.
    /// </summary>
    /// <remarks>
    /// One pass over the whole row rather than a change to whichever button was pressed, because
    /// solo means only this and that is a statement about every source at once. Nothing soloed is
    /// said as an empty list, which the bus reads as hearing everything: the difference between
    /// "solo nothing" and "solo everything" is a distinction nobody wants to make with a button.
    ///
    /// The tracker is not named and needs no case of its own. It is a source on that bus like the
    /// other two, so soloing the pads pauses it with everything else that was not named, and the
    /// song's own track solos go on meaning what they meant inside it.
    ///
    /// **A take being made is heard whatever is soloed, and that is not about hearing.** A source
    /// that is not heard is paused rather than turned down, which is the whole of why a solo costs
    /// nothing, and a paused bus is not pulled at all; the take is read off the recorder's bus as
    /// it is pulled, so soloing anything else during a take would leave a hole in the file with
    /// nothing anywhere saying so.
    ///
    /// So it stays audible for the length of the take, which is the price and is said out loud
    /// rather than worked around: a solo is a listening decision somebody can make again in a
    /// moment, and a hole in the only copy of a performance is not. Silencing it instead would
    /// mean writing the bus's level, and that is what Hear it writes: two things on one switch is
    /// the fault this codebase keeps paying for.
    /// </remarks>
    private void ApplySolo()
    {
        var heard = new List<int>();

        if ((RecorderInput.Solo || Record.IsRecording) && _audio.MonitorBus.Handle != 0)
            heard.Add(_audio.MonitorBus.Handle);
        if (RecorderPlay.Solo && _audio.TakeBus.Handle != 0) heard.Add(_audio.TakeBus.Handle);
        if (PadsStrip.Solo && _audio.PadBus.Handle != 0) heard.Add(_audio.PadBus.Handle);

        _audio.Output.HearOnly(heard);
    }

    /// <summary>
    /// Says whether soloing is possible, which is only while everything is on one bus.
    /// </summary>
    /// <remarks>
    /// A solo is worked out by the bus, so it can only be offered where the bus really opened. It
    /// always does, since the bus is the only path a source has and a machine without BASSmix says
    /// so rather than playing the pads another way; asked all the same, because the button is lit
    /// by it and a lit button that solos nothing is worse than a grey one.
    ///
    /// Said at startup and again whenever the output is opened, which is picking another device. A
    /// solo that was on when the bus went away is dropped rather than left standing.
    /// </remarks>
    private void SaySoloable()
    {
        bool can = _audio.Output.IsOpen;

        RecorderInput.CanSolo = can;
        RecorderPlay.CanSolo = can;
        PadsStrip.CanSolo = can;

        if (can)
        {
            ApplySolo();

            return;
        }

        RecorderInput.Solo = false;
        RecorderPlay.Solo = false;
        PadsStrip.Solo = false;
    }

    /// <summary>
    /// Reads the meter of every strip that is not a track's.
    /// </summary>
    /// <remarks>
    /// Only these three: the tracks and the master are read by the tracker, which knows when
    /// anything is sounding. These can sound with the transport stopped, since a pad and a take
    /// audition owe the song nothing, so they are read whenever the page is up.
    /// </remarks>
    public void ReadSourceMeters() => Levels.Read();

    /// <summary>What the switch means, said plainly enough to choose by.</summary>
    public string OverlapPluginsHint =>
        _cfg.OverlapPlugins
            ? "Every track is started before any of them is waited for, so the plugin processes "
              + "wake at the same time instead of one after another, and a track that has its "
              + "answer carries on while another track is still waiting. What a block costs is "
              + "then the longest single track rather than everything on every track added up, "
              + "so this is worth the most where there are several plugins on several tracks. "
              + "Not one sample is different."
            : "Each track is finished before the next is started, which is what this application "
              + "has always done. Switch it on if songs with several plugins on several tracks "
              + "break up: the log's bridge line says what a crossing is costing on this "
              + "machine, and it is the number this changes.";

    /// <summary>What the switch means, said plainly enough to choose by.</summary>
    public string FastDriveCurveHint =>
        _cfg.FastDriveCurve
            ? "On: every drive reads its curve from a table, which costs a fraction of working it "
              + "out each time and sounds the same, so a busy song has more room for voices and "
              + "plugins."
            : "Off: every drive works its curve out on every sample, which is slower and sounds "
              + "the same. Switch it on for more room on busy songs.";

    /// <summary>What the switch means, said plainly enough to choose by.</summary>
    public string RealtimeHint =>
        RealtimeAudio
            ? "This system allows real-time audio, so it is used: the mixing and every plugin's " +
              "audio go ahead of other programs, a busy browser or a build cannot hold up the " +
              "sound, and smaller sizes are offered below to try."
            : OperatingSystem.IsWindows()
                ? "This system does not give audio priority right now, so the audio takes its " +
                  "turn with everything else. Windows gives it through its multimedia class " +
                  "scheduler, which is normally on; start JingleBox2 again once it is."
                : "This system does not allow real-time audio, so the audio takes its turn with " +
                  "everything else. To allow it, add your user to the audio group or install " +
                  "rtkit, then start JingleBox2 again.";

    /// <summary>
    /// Puts the sizes on the running output, so a change is heard now rather than next time.
    /// </summary>
    /// <remarks>
    /// **A setting that needs a restart is a setting nobody tunes**, and finding a buffer that
    /// suits a machine means trying several: every one of those used to be a restart and a fresh
    /// listen. One place, called by all four setters, because they are one decision and four
    /// copies of this line would be four chances for one of them to forget.
    ///
    /// Not the sample rate, which is the one that still waits: the mixer, every voice in it and
    /// every plugin that has been told what it is fed at are all built from it.
    /// </remarks>
    private void ApplyAudioSizes() => Tracker.ApplyAudioSizes(Sizes, Cushion);

    /// <summary>The cushion in force, with following resolved to what is recommended here.</summary>
    private int Cushion => _audioDefaults.Cushion(_cfg.RenderAheadMs);

    /// <summary>
    /// What the slider is on: the size, and the latency it comes to.
    /// </summary>
    /// <remarks>
    /// Short, because it stands beside the slider and the pair has to fit a narrow window, and
    /// marked when it is the recommended size. What it means is said once underneath.
    /// </remarks>
    public string BufferReading =>
        Sizes.BufferFrames + " · " + MillisecondsFor(Sizes.BufferFrames) + " ms"
        + (Sizes.BufferFrames == RecommendedSizes.BufferFrames ? RecommendedMark : "");

    /// <summary>What rate the arithmetic between frames and milliseconds is done at.</summary>
    /// <remarks>
    /// The setting rather than what the device came up at, since the slider has to answer before
    /// anything is open. They are the same number in every case anybody has run.
    /// </remarks>
    private int Rate => new Audio.OutputRate(_clock, _choices).Chosen(_cfg.EngineSampleRate);

    /// <summary>The sound server's cycle, which the recommended buffer and rate follow.</summary>
    private readonly Audio.Interfaces.ISoundServerClock _clock = new Audio.SoundServerClock();

    /// <summary>What is recommended here, for what the system allows and the server runs at.</summary>
    private Audio.Records.AudioSizes RecommendedSizes => _choices.Recommended(_realtime.Allowed, _clock.Read(), Rate);

    /// <summary>What a number of frames comes to in milliseconds, at the engine's rate.</summary>
    private int MillisecondsFor(int frames) =>
        Math.Max(1, (int)Math.Round(frames * 1000.0 / Rate));

    /// <summary>
    /// How often the sound library tops the buffer up.
    /// </summary>
    /// <remarks>
    /// Chosen beside the buffer because it is half of the same decision: a period that cannot keep
    /// up with the buffer is a dropout with no other explanation.
    /// </remarks>
    private (int Milliseconds, string Label)[] UpdatePeriods =>
        _choices.UpdatePeriods(_realtime.Allowed)
            .Select(ms => (ms, "every " + ms + " ms"
                               + (ms == RecommendedSizes.UpdatePeriodMs ? RecommendedMark : "")))
            .ToArray();

    /// <summary>The choices, for the picker to show.</summary>
    public string[] UpdatePeriodLabels => UpdatePeriods.Select(u => u.Label).ToArray();

    /// <summary>Which one is in force, read back off the settings by its number.</summary>
    public string SelectedUpdatePeriod
    {
        get => Chosen(UpdatePeriods, Sizes.UpdatePeriodMs);
        set => Take(UpdatePeriods, value, _cfg.OutputUpdatePeriodMs, ms =>
        {
            _cfg.OutputUpdatePeriodMs = ms;
            ApplyAudioSizes();
            OnPropertyChanged(nameof(SelectedUpdatePeriod));
            OnPropertyChanged(nameof(OutputSizesHint));
        });
    }

    /// <summary>
    /// How many threads do the topping up.
    /// </summary>
    /// <remarks>
    /// One is the sound library's own default and means one thread fills every stream in the
    /// application in turn: a pad decoding a file delays the tracker, and the tracker rendering a
    /// block with a plugin in it delays every pad back. More lets a slow stream stop holding up
    /// the others. Past four they wake to look at buffers that are already full.
    /// </remarks>
    private (int Milliseconds, string Label)[] UpdateThreads =>
        new[] { 1, 2, 3, 4 }
            .Select(count => (count, count + (count == 1 ? " thread" : " threads")
                                     + (count == RecommendedSizes.UpdateThreads ? RecommendedMark : "")))
            .ToArray();

    /// <summary>The choices, for the picker to show.</summary>
    public string[] UpdateThreadLabels => UpdateThreads.Select(u => u.Label).ToArray();

    /// <summary>Which one is in force, read back off the settings by its number.</summary>
    public string SelectedUpdateThreads
    {
        get => Chosen(UpdateThreads, Sizes.UpdateThreads);
        set => Take(UpdateThreads, value, _cfg.OutputUpdateThreads, count =>
        {
            _cfg.OutputUpdateThreads = count;
            ApplyAudioSizes();
            OnPropertyChanged(nameof(SelectedUpdateThreads));
            OnPropertyChanged(nameof(OutputSizesHint));
        });
    }

    /// <summary>The label whose number matches, or the first, which is always the default.</summary>
    private static string Chosen((int Milliseconds, string Label)[] offered, int held)
    {
        foreach (var (number, label) in offered)
        {
            if (number == held) return label;
        }

        return offered[0].Label;
    }

    /// <summary>Takes a label back to its number, stores it, and says so.</summary>
    /// <remarks>
    /// Shared by the three above, which differ only in which field they write: three copies of
    /// this loop would be three chances for one of them to forget to save.
    /// </remarks>
    private void Take(
        (int Milliseconds, string Label)[] offered, string label, int held, Action<int> put)
    {
        foreach (var (number, name) in offered)
        {
            if (name != label || held == number) continue;

            put(number);
            _settings.Moved();

            return;
        }
    }

    /// <summary>What the three add up to, in the numbers actually in force.</summary>
    /// <remarks>
    /// The numbers actually in force rather than what is stored, since a stored nought tells
    /// nobody what their machine is doing. Said once under the three, because they are one
    /// decision and reading them apart is how somebody sets a buffer of twenty and leaves it
    /// topped up every twenty.
    /// </remarks>
    public string OutputSizesHint =>
        DrivenHint +
        "Running with " + Sizes.BufferFrames + " frames of buffer, " +
        MillisecondsFor(Sizes.BufferFrames) + " ms, topped up every " +
        Sizes.UpdatePeriodMs + " ms by " +
        Sizes.UpdateThreads + (Sizes.UpdateThreads == 1 ? " thread" : " threads") +
        ". The buffer is the latency: what you hear was mixed that long ago, and it is what a key " +
        "waits before it sounds. Too small for the machine and the mixing cannot keep up, which is " +
        "a stutter with no other explanation. These are per platform, since Linux is buffering " +
        "underneath us already and Windows is not the same. All three take effect at once, so the " +
        "right one can be found by listening. If the sound goes strange afterwards, restart: " +
        "reopening the output is not the same as starting clean, and the setting is remembered.";

    /// <summary>
    /// What an ASIO driver is really doing, said before the three sizes when one is running.
    /// </summary>
    /// <remarks>
    /// **How big a block is is the driver's, and the slider under this is not about it.** An ASIO
    /// driver has its own control panel, that panel is where the block size is set, and this
    /// program asks for nothing else: a host that overrode it would be fighting the panel. So a
    /// card whose panel says 256 runs 256, and a page saying "running with 1024 frames of buffer"
    /// beside it is describing the system's own path, which is the path an ASIO driver takes out
    /// of the picture altogether.
    ///
    /// Empty on the system's own output, where the slider is the whole answer and a sentence
    /// about drivers would be noise.
    /// </remarks>
    public string DrivenHint =>
        _audio.OutputKind != Audio.Enums.AudioOutputKind.Asio ? ""
        : _audio.OutputFrames <= 0
            ? "The driver has the card. Its own control panel decides how big a block is, and it "
              + "has not said what it is on. The three below are about the system's own output "
              + "path, which is not in use. "
            : "The driver has the card, in blocks of " + _audio.OutputFrames + " frames, which is "
              + "what its own control panel is set to and is the only place that is decided. The "
              + "three below are about the system's own output path, which is not in use. ";

    /// <summary>
    /// How far ahead of the sound card the tracker mixes, offered as words rather than numbers.
    /// </summary>
    /// <remarks>
    /// The names are what the choice actually does to you. In step is tightest and is what this
    /// did before there was a choice; the rest buy a plugin room to be late in, and cost you
    /// exactly what they say between playing a note and hearing it.
    ///
    /// It stopped at 40 and had to be measured to be believed. A cushion is drained by one
    /// block of mixing that runs long, and a song of three bridged plugins on a laptop reaches
    /// 489% of the 11.6 ms a 512 frame chunk has, which is 57 ms: no cushion under about sixty
    /// could have absorbed it, and the log said so 33 times in five minutes while the largest
    /// one on offer was in force. The engine's own ceiling is
    /// <c>TrackerOutput.MostAheadMs</c>, which is 200, so what was really wrong is that the
    /// picker stopped a long way under what the thing behind it allows.
    ///
    /// Nothing here changes what anybody has: a picker with more rows in it still shows
    /// whichever row the settings already name.
    /// </remarks>
    private (int Milliseconds, string Label)[] RenderAheads =>
        _choices.Cushions(_realtime.Allowed)
            .Select(ms => (ms, (ms == 0 ? "In step (tightest)" : ms + " ms cushion")
                               + (ms == _choices.RecommendedCushion(_realtime.Allowed) ? RecommendedMark : "")))
            .ToArray();

    /// <summary>The four choices, for the picker to show.</summary>
    public string[] RenderAheadLabels => RenderAheads.Select(a => a.Label).ToArray();

    /// <summary>
    /// Which cushion is in force, as the words rather than the milliseconds.
    /// </summary>
    /// <remarks>
    /// Read back off the settings by matching the number, so a cushion the settings hold that
    /// nobody offers falls back to the tightest. Takes effect at once: the output is opened again
    /// with the new cushion, which starts or stops the mixing-ahead thread with it.
    /// </remarks>
    public string SelectedRenderAhead
    {
        get
        {
            foreach (var (milliseconds, label) in RenderAheads)
            {
                if (milliseconds == Cushion) return label;
            }

            return RenderAheads[0].Label;
        }
        set
        {
            foreach (var (milliseconds, label) in RenderAheads)
            {
                if (label != value || _cfg.RenderAheadMs == milliseconds) continue;

                _cfg.RenderAheadMs = milliseconds;
                _settings.Moved();

                ApplyAudioSizes();

                OnPropertyChanged();
                OnPropertyChanged(nameof(RenderAheadHint));
                return;
            }
        }
    }

    /// <summary>What the choice means, said plainly enough to choose by.</summary>
    public string RenderAheadHint =>
        Cushion <= 0
            ? "Each block is mixed inside the call that asks for it, which is as tight as this gets. " +
              "A plugin that takes a moment longer than usual has nowhere to take it from, and what " +
              "comes out is a gap. Give it a cushion if the sound breaks up while plugins are playing. " +
              "Takes effect at once."
            : "The mixer works " + Cushion + " ms ahead on a thread of its own, so a plugin " +
              "being late eats into that instead of into the output. It also means what you hear was " +
              "mixed " + Cushion + " ms ago, which is what a key you press waits before it " +
              "sounds. Takes effect at once.";

    /// <summary>
    /// Whether the app and its plugin processes write down what they are doing.
    /// </summary>
    /// <remarks>
    /// Off by default: a log nobody is reading is a file quietly growing on somebody's disk.
    /// On, it takes effect at once, for everything already running as well as for the next
    /// plugin process started. See <see cref="Diagnostics.Log"/>.
    /// </remarks>
    public bool WriteLog
    {
        get => _cfg.WriteLog;
        set
        {
            if (_cfg.WriteLog == value) return;

            _cfg.WriteLog = value;
            _settings.Moved();

            if (value) Diagnostics.Log.Open(new Files.AppFolder().Path(), true, Written);
            else Diagnostics.Log.Close();

            OnPropertyChanged();
            OnPropertyChanged(nameof(LogHint));
        }
    }

    /// <summary>
    /// Throws away the log and the one before it, and starts a new one.
    /// </summary>
    /// <remarks>
    /// Not asked about first, unlike deleting a recording or throwing away a song's changes: a
    /// log is not somebody's work, it is what the program has been muttering about itself, and a
    /// question before every clear would be in the way of the one case this exists for, which is
    /// emptying it before doing the thing you want to read about.
    /// </remarks>
    public IRelayCommand ClearLogCommand => new RelayCommand(() =>
    {
        bool went = Diagnostics.Log.Clear();

        OnPropertyChanged(nameof(LogHint));

        Bus.Say(went ? "The log was cleared" : "There was no log to clear");
    });

    /// <summary>
    /// Which parts of the app write to the log, one switch each.
    /// </summary>
    /// <remarks>
    /// Built from the areas the log itself knows about rather than from a list written out
    /// here, so an area added to <see cref="Diagnostics.Enums.LogArea"/> turns up on the page without
    /// anybody being told to add it.
    /// </remarks>
    public System.Collections.ObjectModel.ObservableCollection<LogAreaViewModel> LogParts { get; } = new();

    /// <summary>The areas the settings ask for, with nothing said meaning all of them.</summary>
    private Diagnostics.Enums.LogArea Written =>
        _cfg.LogAreas == 0 ? Diagnostics.Enums.LogArea.Everything : (Diagnostics.Enums.LogArea)_cfg.LogAreas;

    /// <summary>
    /// Builds the tick boxes from the areas the log knows about, once, while starting.
    /// </summary>
    private void BuildLogParts()
    {
        var on = Written;

        foreach (var (area, name) in Diagnostics.Log.Everywhere)
            LogParts.Add(new LogAreaViewModel(area, name, (on & area) != 0, LogPartChanged));
    }

    /// <summary>
    /// One of the tick boxes moved, so the areas are gathered up and put in force.
    /// </summary>
    /// <remarks>
    /// Nothing ticked is the log off, and not the log on with nothing to say. Nought is stored
    /// as "whatever there is", which is what makes a settings file written before the areas
    /// existed read as the whole log rather than as silence. The cost of that is this: taking
    /// the last area off would store nought, which reads back as all of them, so the one action
    /// anybody would take to quieten a log turned every area back on and there was nothing on
    /// the page to suggest why. So taking the last one off turns the log off, which is what
    /// somebody doing it means, and switching it on again with nothing remembered gives them
    /// everything.
    ///
    /// Applied straight away rather than at the next start: the point of narrowing a log is
    /// usually that something is happening right now and it is too loud to read.
    /// </remarks>
    /// <param name="part">Which box was ticked, which is not read: they are all gathered.</param>
    private void LogPartChanged(LogAreaViewModel part)
    {
        var wanted = Diagnostics.Enums.LogArea.None;

        foreach (var one in LogParts)
            if (one.Writes) wanted |= one.Area;

        if (wanted == Diagnostics.Enums.LogArea.None)
        {
            WriteLog = false;

            return;
        }

        _cfg.LogAreas = (int)wanted;
        _settings.Moved();

        if (WriteLog) Diagnostics.Log.Open(new Files.AppFolder().Path(), true, Written);

        OnPropertyChanged(nameof(LogHint));
    }

    /// <summary>Where the file is, said out loud so it can be found without being hunted for.</summary>
    public string LogHint =>
        WriteLog
            ? "Writing to " + System.IO.Path.Combine(new Files.AppFolder().Path(), Diagnostics.Log.FileName) +
              ". Plugin processes write to the same file. Started again from empty when it reaches a few megabytes."
            : "Off. Nothing is written and nothing is slowed down. Turn this on before doing whatever went wrong, then look in " +
              new Files.AppFolder().Path() + ".";

    /// <summary>What is actually running, as against what has been asked for.</summary>
    public string EngineRateHint =>
        $"Running at {Tracker.EngineSampleRate} Hz. A change takes effect when the app is started again.";

    /// <summary>The rates, for the picker to show.</summary>
    public string[] EngineRateLabels => EngineRates.Select(r => r.Label).ToArray();

    /// <summary>What plugins this machine has. Scanned from SETTINGS, on demand.</summary>
    /// <remarks>
    /// It keeps the folders it was told to look in, and those live with the rest of the
    /// settings rather than beside the scan, so where somebody's plugins are is remembered
    /// across a start like anything else on the settings page.
    /// </remarks>
    public PluginLibraryViewModel Plugins { get; private set; } = new();

    /// <summary>
    /// The shortcuts page in SETTINGS: the system's keys, and a key of your own on each page.
    /// </summary>
    /// <remarks>
    /// Given the settings to write into rather than reaching for them, since what it hands back
    /// is only what differs from the defaults and this is the one object that knows where that
    /// goes.
    /// </remarks>
    public ShortcutsViewModel Shortcuts { get; }

    /// <summary>Every output the card offers, filled once while starting.</summary>
    public ObservableCollection<AudioOutput> OutputDevices { get; } = new();

    /// <summary>Why some outputs are not in that list, or nothing when they all are.</summary>
    /// <remarks>
    /// Read off the engine rather than worked out here: whether the ASIO library is beside the
    /// program is a fact about the machine, and a page that guessed it would be guessing.
    /// </remarks>
    public string OutputsMissing => _audio.OutputsMissing;

    /// <summary>True when there is a reason to show.</summary>
    public bool HasOutputsMissing => OutputsMissing.Length > 0;

    /// <summary>
    /// The pads of the open profile, in the order they are laid out.
    /// </summary>
    /// <remarks>
    /// Rebuilt rather than edited whenever the profile or the matrix changes, so anything
    /// holding one of these is holding a pad that has gone. The pages that show them bind to
    /// the collection, which is why it is replaced in place rather than swapped.
    /// </remarks>
    public ObservableCollection<PadViewModel> Pads { get; } = new();

    /// <summary>
    /// The pad the PADS page is about.
    /// </summary>
    /// <remarks>
    /// One editor and a grid to point it at, rather than every pad's settings stacked down a
    /// page you scroll. The grid is the pads as they are laid out, so picking the one to work
    /// on is the same movement as reaching for it while playing.
    /// </remarks>
    [ObservableProperty] private PadViewModel? selectedPad;

    /// <summary>
    /// The profiles there are, sorted and with default always among them, for the picker at the
    /// head of PADS.
    /// </summary>
    public ObservableCollection<string> ProfileNames { get; } = new();

    /// <summary>
    /// The themes, taken from <see cref="ThemeSwitch"/> rather than written out again.
    /// </summary>
    /// <remarks>
    /// Which themes there are is that class's to say, since it is the one that knows which file
    /// each of them is. A second list here could only drift from it.
    /// </remarks>
    public ObservableCollection<string> ThemeNames { get; } = new(ThemeSwitch.Names);

    /// <summary>
    /// The theme in force, which is applied and stored the moment it is picked.
    /// </summary>
    /// <remarks>
    /// A name the settings hold that is not one of the themes is resolved to the default rather
    /// than left standing, so a hand-edited settings file cannot leave the window unstyled.
    /// </remarks>
    [ObservableProperty] private string selectedTheme = ThemeSwitch.Default;

    /// <summary>
    /// Where the sound goes. Changing it takes everything down and brings it up on the new
    /// card, and the tracker's stream is reopened after it.
    /// </summary>
    [ObservableProperty] private AudioOutput? selectedOutputDevice;

    /// <summary>
    /// Which profile is open. Shown at the head of PADS and again on FIRE, so what is under
    /// your hands is named on the page you play from.
    /// </summary>
    /// <remarks>
    /// Whatever is put here has to be one of <see cref="ProfileNames"/> exactly, or the picker
    /// showing it has nothing to select and comes up blank. A name that is not among them is
    /// resolved to one that is, falling back to default, which always exists.
    /// </remarks>
    [ObservableProperty] private string selectedProfileName = "default";

    /// <summary>What is being typed into the box beside Add, before it is a profile.</summary>
    [ObservableProperty] private string newProfileName = "";

    /// <summary>
    /// How many rows the settings page is being typed towards, which is not yet how many there
    /// are: see <see cref="PadCount"/>.
    /// </summary>
    [ObservableProperty] private int rows = 4;

    /// <summary>And the columns, which follow the rows while the two are bracketed together.</summary>
    [ObservableProperty] private int columns = 2;

    /// <summary>
    /// How many pads there actually are, as against how many the settings page is being typed
    /// towards.
    /// </summary>
    /// <remarks>
    /// From the settings file rather than from the two number fields. Those fields are what
    /// somebody is in the middle of typing, and everything that builds pads, resizes the audio
    /// engine or fills in a profile has to work from what is in force. Reading the fields
    /// instead meant that typing 4 by 4 and not pressing the button left the app running nine
    /// pads while every other part of it believed there were sixteen.
    /// </remarks>
    public int PadCount => Math.Max(1, _cfg.Rows) * Math.Max(1, _cfg.Columns);

    /// <summary>How many columns the pads are laid out in, for the pages that show them.</summary>
    public int PadColumns => Math.Max(1, _cfg.Columns);

    /// <summary>What the settings page would give you, for the settings page to say so.</summary>
    public int WantedPadCount => Rows * Columns;

    /// <summary>
    /// Why the matrix being typed cannot be applied, in words, and empty when it can.
    /// </summary>
    /// <remarks>
    /// The message names the count as well as the limit, since a matrix is two numbers and
    /// "too many pads" leaves somebody working out which of the two to change.
    /// </remarks>
    [ObservableProperty] private string matrixSizeError = "";

    /// <summary>Whether what is being typed is a matrix this app will build.</summary>
    public bool IsMatrixSizeValid => string.IsNullOrEmpty(MatrixSizeError);

    /// <summary>
    /// The matrix changed, so the window can take its own shape from it.
    /// </summary>
    /// <remarks>
    /// The pads are square, and only the window knows what room it has: it is given the rows
    /// and columns and works out its own size from them, which is not something a view model
    /// can do for it.
    /// </remarks>
    public event Action<int, int>? MatrixSizeChanged;

    /// <summary>
    /// Makes a profile from what is typed beside it, with clean pads rather than a copy of the
    /// ones on screen, and opens it. Does nothing for an empty name or one that already exists.
    /// </summary>
    public IRelayCommand AddProfileCommand { get; }

    /// <summary>
    /// Throws away the open profile and goes back to default, which itself cannot be deleted:
    /// there has to be somewhere to land.
    /// </summary>
    public IRelayCommand DeleteProfileCommand { get; }

    /// <summary>
    /// Puts the typed matrix in force: the pads are stored, rebuilt at the new size, the engine
    /// is resized under them and the window is told to take its new shape.
    /// </summary>
    /// <remarks>
    /// Dead unless what is typed is valid and is not already what is in force, so the button
    /// says whether there is anything to apply.
    /// </remarks>
    public IRelayCommand ApplyMatrixSizeCommand { get; }

    /// <summary>
    /// Builds the window: the pages, the settings they read, and the wiring between them.
    /// </summary>
    /// <remarks>
    /// Almost all of this is wiring, and the order matters in one direction only: a page has to
    /// exist before anything can be hung off it. The pieces worth knowing about are these.
    ///
    /// One rack is made here and handed to both the tracker and the machine list, since they
    /// are two views of the same shelf and two racks would be two answers to what you own. A
    /// song takes an instrument off a machine and keeps its own copy of it, which is why the
    /// two words are not interchangeable.
    ///
    /// The recordings run through everything. An instrument pointed at a different take frees
    /// the old one and claims the new one, so the shelf is asked to work out its usage again;
    /// a take an instrument is built on cannot be thrown away, so RECORD is given somewhere to
    /// ask before it deletes, and it asks the songs as well as the rack, because a song owns
    /// its instruments and a take nothing on the rack plays can still be the sound of three
    /// songs; a packed song puts what it carried on the shelf as it opens; and trimming or
    /// renaming a take changes what its instruments sound like while the player is holding the
    /// old audio.
    ///
    /// Two things are said out loud while starting, and both are said here because this is
    /// where there is finally a bar to say them on. The rack is brought into shape while it is
    /// being built, which is before any of this exists, and moving somebody's instruments
    /// without saying so would be the one thing worth saying all session. And a run that
    /// stopped without saying goodbye leaves a file behind saying what it was in the middle of,
    /// which is said out loud because a report nobody knows about is a report nobody sends.
    /// What there is to be got back is said after it rather than before: the report is a file
    /// to send, the recovered work is work, and the second is the one worth leaving on the bar.
    ///
    /// The MIDI wiring is five routers over one dispatcher, and which of them hears a message
    /// is decided by the roles ticked in SETTINGS rather than here. The mappings are the whole
    /// application's rather than a profile's: which pad a note fires does not change when
    /// another set of pads is opened. In front of all of them is
    /// a controller's own codec, which gets first refusal on every message and can only say
    /// that these bytes mean those bytes: a device nobody has written a file for is passed
    /// straight through. Behind them, one <see cref="ControlTargets"/> shared by the lot, since
    /// two would be two caches of the same answers and two chances of them disagreeing, and a
    /// control surface asks exactly the question a knob does. Automation writes through those
    /// same targets, which is what makes the clock arriving at line 32 and a knob writing from
    /// CC 74 one act: a machine still only answers on a track that plays it, and an insert is
    /// still found by what it is rather than by where it sits, without any of that being said
    /// twice. Every value the router writes is then offered to the recorder, which does nothing
    /// at all unless somebody armed it and the song is playing. That is subscribed alongside
    /// the routers rather than beside the controller's screen, because a screen is for the one
    /// device that has one and this has to happen for every controller there is.
    ///
    /// FIRE is the pads and nothing else: the note router is skipped while that page is open.
    /// A controller with both jobs ticked sends one note to both lanes, and the same pad that
    /// fires a sample would also play the armed track's instrument, which is two sounds from
    /// one press and neither of them asked for. On the page whose whole purpose is the pads,
    /// the pads have it.
    ///
    /// Links live in two layers and the link object is handed both. The desk's are in the
    /// settings; a song keeps its own and takes it with it, so what is handed over is the list
    /// and a way of saying it moved, and where that list lives stays the tracker's business.
    /// The song's half is announced before it changes as well as after, so a layout can be
    /// taken back like anything else in a song; the desk's half is not a song's business and is
    /// not recorded. Both are then shown twice: <see cref="Links"/> in SETTINGS is everything,
    /// and the tracker's is the same links narrowed to what the open song holds. Two lists of
    /// one thing, wanted in two places for two reasons.
    ///
    /// A Mackie surface is wired in both directions, and the two halves are one piece of work
    /// rather than two. Writing to it is what makes a desk feel attached to the music rather
    /// than wired to it, and it is also what makes the reading half correct: a fader there
    /// lands on the value rather than picking up, which is only right because the motor has
    /// already driven it to where the value is. It needs no file and no learning, since the
    /// protocol says what every control on it is, and it reaches the mixer through the same
    /// targets a hand-made link does. Its transport buttons and its faders come out of one
    /// device on one port, so the transport router and the surface router divide that stream
    /// between them rather than competing for it: the five transport notes are the one place
    /// they could overlap and are refused by name in the second. The mix is drawn on it
    /// whenever the tracker says the mix moved, since the levels are under its own faders and
    /// the names are on its own display and it has no other way of hearing that either moved.
    ///
    /// A controller with a screen is told what the knob under your hand is doing, including
    /// when it has not caught up yet, which is drawn where the parameter is rather than where
    /// the knob is: what you need to know is where to turn to. Nothing asks whether a device
    /// has a screen, since one with no output is answered with a quiet false and a few bytes
    /// down a port nobody reads cost nothing. It is written only to the ports carrying the
    /// controls, not to everything with a role: a screen sits with the knobs, and the transport
    /// often arrives on a port of its own speaking Mackie Control, where Arturia's own system
    /// exclusive is a foreign language and stopped the transport answering until the device was
    /// power cycled. What it says at rest is this app's name and the song's, put there over
    /// whichever DAW the device was told about; a knob's reading lands on top of that and comes
    /// back to it. A control that has not caught up yet says so in the same place, and when the
    /// reading meets the bar it takes over: without that the knob is simply dead for half a
    /// turn and nothing anywhere says why.
    ///
    /// Two other things happen while starting that could have waited and deliberately do not.
    /// The controller profiles are read now rather than when something first asks, because a
    /// startup that says what it found is the difference between "the names are missing" and
    /// "the file is not there", and the log is the only place either of those is ever visible.
    /// And the messages are watched here for playing things, which is a second subscription:
    /// the MIDI page has its own for learning and for showing what arrived, and it deliberately
    /// sees the raw bytes rather than what a codec made of them, which is what a monitor is
    /// for. Each control change is also shown to the profiles, which work out from the numbers
    /// which of a device's programs is running, since it will not say and cannot be asked. That
    /// is a clue rather than an answer, only means anything for a device with a file, and
    /// changes nothing except what its controls are called.
    /// </remarks>
    public MainViewModel(
        IAudioEngine audio,
        Config.Interfaces.IMemoryBlocks blocks,
        IMidiService midiService,
        IRecordingService recordingService,
        IWaveformService waveformService,
        IAudioRouting routing,
        ISoundMachineProjects machines,
        SoundDevices.SoundEffects.Interfaces.ISoundEffectProjects? effects = null,
        Hints.Interfaces.IHintClock? hints = null)
    {
        _blocks = blocks;
        _settings = blocks.Settings;
        _hints = hints ?? new Hints.HintClock();

        var settings = _settings;
        var cfg = settings.Config;

        _machines = machines;
        _recording = recordingService;
        _effects = effects ?? new SoundDevices.SoundEffects.SoundEffectProjects();
        _audio = audio;
        _cfg = cfg;

        Layout = new Midi.DefaultLayout(_profiles);

        Midi = new MidiViewModel(settings, midiService, _profiles, _abletonLink);

        Plugins = new PluginLibraryViewModel(settings);

        Shortcuts = new ShortcutsViewModel(keys =>
        {
            cfg.Shortcuts = keys.Count > 0 ? keys : null;

            settings.Moved();
        });

        Record = new RecordViewModel(recordingService, new LevelMeterService(), waveformService, settings, routing, _audio.TakeBus, _audio.Recordings, setting: _blocks.Input, hints: _hints);

        // The desk is built after RECORD, since the input's own fader is the recorder's gain and
        // is read and written through the page that owns it, and before anything draws a strip.
        _desk = new Config.MixerDesk(
            settings,
            _audio.MonitorBus,
            _audio.TakeBus,
            _audio.PadBus,
            _audio.Output,
            _gain,
            () => Record.RecordGainDb,
            value => Record.RecordGainDb = value);

        _desk.Restore();

        Record.UsePlugins(Plugins, _effects, _effectInFront);

        // The recording input has two faders on two pages and one gain underneath them, so each
        // has to hear the other move. The mixer's writes reach RECORD already, since it writes
        // the recorder's own property and RECORD is bound to it; this is the way back, which was
        // missing and left the mixer showing whatever it was last dragged to.
        //
        // Nothing is created to say it: a strip that has never been looked at has no reading to
        // correct, and asking for one here would build the whole thing at startup for a page
        // nobody has opened.
        Record.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RecordViewModel.RecordGainDb)) recorderInput?.Reread();
        };

        Takes = new TakeFilter(Record.Recordings);

        Designer.Browse = Takes;

        Designer.Takes = new SoundDevices.SoundMachines.TakeLibrary(Record.Recordings, waveformService);

        Designer.Shelf = new SoundDevices.SoundMachines.TakeShelf(
            Record.Recordings, take => Designer.PutTake(take.FilePath));

        var rack = new SoundMachineRack();

        Tracker = new TrackerViewModel(
            audio, rack, Record.Recordings, _machines, settings, _hints, Plugins, waveformService, _effects,
            _effectInFront);

        Sequencer = new SequencerViewModel(Tracker);

        UseDeskChain();

        Machines = new RackViewModel(rack, Tracker, _machines, Record.Recordings, waveformService, Plugins, _effects, _hints);

        Sequencer.Offers = () => Machines.Offered;

        MachineShelf = new SoundMachineShelfViewModel(_machines);

        EffectShelf = new SoundEffectShelfViewModel(_effects);

        MachineShelf.Changed += () => Machines.Refresh();

        EffectShelf.Changed += () => Machines.Refresh();

        _clockDeck = new Midi.MidiClockDeck(midiService);

        Tracker.Player.ClockDeck = _clockDeck;
        Tracker.Player.ClockFollow = _clockFollow;
        Tracker.Player.AbletonLink = _abletonLink;

        Tracker.Player.MidiOut = new TrackMidiOut(midiService);
        Tracker.MidiInputs = () => Midi.Devices.Where(port => port.IsConnected).Select(port => port.Name).ToList();
        Tracker.MidiOutputs = () => Midi.ClockOutputs.Select(port => port.Name).ToList();
        Tracker.MidiPortsMoved = Midi.Listen;
        Tracker.ListMidiPorts();
        Midi.Devices.CollectionChanged += (_, _) => Tracker.ListMidiPorts();
        Midi.ClockOutputs.CollectionChanged += (_, _) => Tracker.ListMidiPorts();
        Midi.SongPorts = () => new TrackMidiRoutes().InputPorts(Tracker.Song.Mix);
        Midi.Listen();

        WhenTheMasterSays();
        WhenTheSessionSays();

        Midi.ClockChanged = DriveTheClock;

        DriveTheClock();

        _padDeck = new PadDeck(Pads);
        Transport = new TransportSwitch(() => DeckForPage, Record, _padDeck, Tracker);

        Machines.InstrumentChanged += (_, instrument) =>
        {
            Tracker.ApplyMachineEdit(instrument);

            Record.RefreshUsage();
        };

        Machines.RackChanged += (_, _) =>
        {
            Tracker.RefreshRack();
            Record.RefreshUsage();
        };

        Machines.Machines.CollectionChanged += (_, _) => Tracker.RefreshRack();

        Record.SampleUsage = new JingleBox2.Tracker.SampleUsers(rack, Tracker.Songs);

        Tracker.RecordingsArrived += (_, _) => Record.Rescan();

        Record.RecordingChanged += (_, path) => Tracker.ReloadSample(path);
        Record.RecordingChanged += (_, path) => Sequencer.Redraw(path);

        Tracker.Waves = Record;
        Machines.Waves = Record;
        Record.RecordingRenamed += (_, moved) => Tracker.RenameSample(moved.From, moved.To);

        Watch(Tracker, "Tracker");
        Watch(Machines, "Machines");
        Watch(Record, "Record");

        if (Machines.Status.Length > 0) Bus.Warn(Machines.Status, "Machines");

        if (Diagnostics.CrashReport.FromLastTime.Length > 0)
        {
            Bus.Warn("JingleBox stopped unexpectedly last time. What it was doing is written in " +
                     Diagnostics.CrashReport.FromLastTime, "Crash");
        }

        if (Tracker.Recovered.Length > 0) Bus.Warn(Tracker.Recovered, "Tracker");

        StatusLine = new StatusViewModel(
            Bus,
            () => Record.Level,
            () => Math.Max(_audio.GetOutputLevel(), Tracker.OutputLevel));

        Toasts = new ToastsViewModel(Bus, () => TimeSpan.FromSeconds(_cfg.ToastSeconds));

        Follow(Tracker);
        Follow(Machines);
        Follow(Record);

        Follow(this);
        Pads.CollectionChanged += (_, _) => Retell();

        Retell();

        AddProfileCommand = new RelayCommand(AddProfile);

        if (_cfg.FooterLoad) Load.Glance();
        DeleteProfileCommand = new RelayCommand(DeleteProfile);
        ApplyMatrixSizeCommand = new RelayCommand(ApplyMatrixSize, CanApplyMatrixSize);

        foreach (var d in _audio.GetOutputDevices())
            OutputDevices.Add(d);

        SelectedOutputDevice =
            _chosen.Among(OutputDevices, _cfg.SelectedOutputDeviceName, _cfg.SelectedOutputDeviceId)
            ?? OutputDevices.FirstOrDefault();

        if (SelectedOutputDevice != null
            && !string.IsNullOrWhiteSpace(_cfg.SelectedOutputDeviceName)
            && SelectedOutputDevice.Id != _cfg.SelectedOutputDeviceId)
        {
            var moved = SelectedOutputDevice;
            int was = _cfg.SelectedOutputDeviceId;

            Diagnostics.Log.Write(Diagnostics.Enums.LogArea.Audio, () =>
                "outputs: '" + moved.Name + "' is " + moved.Id + " now and was " + was
                + ", so it was found by its name rather than by where it sat");
        }

        if (SelectedOutputDevice != null)
        {
            Record.PlayingOut = SelectedOutputDevice.Name;

            _audio.SetOutputDevice(SelectedOutputDevice.Id);
            Tracker.ReopenAudio();
        }

        Rows = _cfg.Rows;
        Columns = _cfg.Columns;

        EnsureProfilesInitialized(PadCount);
        RefreshProfilesList();

        var wanted = string.IsNullOrWhiteSpace(_cfg.SelectedProfile) ? "default" : _cfg.SelectedProfile.Trim();
        var resolved = ProfileNames.FirstOrDefault(n => string.Equals(n, wanted, StringComparison.OrdinalIgnoreCase))
                      ?? ProfileNames.FirstOrDefault()
                      ?? "default";

        _suspendSave = true;
        try
        {
            SelectedProfileName = resolved;
            _cfg.SelectedProfile = resolved;

            SelectedTheme = ThemeSwitch.Resolve(_cfg.SelectedTheme);
            _cfg.SelectedTheme = SelectedTheme;
        }
        finally
        {
            _suspendSave = false;
        }

        BuildPadsFromSelectedProfile(PadCount);

        PadHistory.Opened(PadsInProfile());

        BuildLogParts();

        var padTrigger = new PadTriggerAdapter(Pads);

        var keys = new TrackerNoteAdapter(Tracker, Machines);

        Keys = new MidiMonitor(keys, keys);

        Machines.MidiKeys = Keys;
        Tracker.MidiKeys = Keys;

        var noteRouter = new MidiNoteRouter(Keys);

        // What each control on a desk is for. One rule, shared, because what the layout points a
        // link at is exactly what the wheels must leave alone: written out in both, the two
        // called into each other and neither owned the answer.
        var jobs = new Midi.ControlJobs(_profiles);

        // What a link stores is the controller by name, which is what its own contract has always
        // said; a file written before that holds the port a message arrived on. Named here rather
        // than where the file is read, because this is the one IControllerProfiles the
        // application has. See Named below.
        Name(blocks.Links);

        ControlLink = new ControlLink(blocks.Links.Links, () => blocks.Links.Moved());

        // The write path: a hand points a control at something, that comes to a link, and the
        // block is what the links come to. Filled quietly first, since that is what was already
        // on disc, and said every time after. See Midi/ControlTemplatesFromLinks.cs.
        var templates = new Midi.ControlTemplatesFromLinks(
            blocks.Templates, () => blocks.Links.Links, _profiles);

        templates.Fill(said: false);

        ControlLink.Changed += () => templates.Fill(said: true);

        var targets = new ControlTargets(
            Tracker, _machines, Machines, new TransportPresses(Transport), _effects, _effectInFront,
            padTrigger, () => _cfg.Midi.ToggleMode,
            this);

        var layout = Layout;

        var controlRouter = new MidiControlRouter(
            () => ControlLink.Live,
            targets,
            () => ControlLink.Say(),
            Layout,
            _profiles,
            () => _cfg.Midi.InstantPickup);
        ControlLink.UseThis();

        // It asks the control router whether a link holds the control, because that is the one
        // class that knows how a mapping matches. A wheel a hand was pointed at is a knob.
        // The application's one road for what a hand does: the half the keys are going to, and
        // the monitor told in the same breath so the drawn keyboards and wheels follow it. The
        // engine is first, since what has to be right on time is the sound.
        var played = new MidiRouter(keys, Keys);

        var wheelRouter = new MidiWheelRouter(played, jobs, controlRouter.Pointed);

        Tracker.UseAutomation(targets);

        controlRouter.Moved += (mapping, target, value) => Tracker.Automation.Moved(mapping, target, value);


        Tracker.Player.StateChanged += (_, _) => Patchbay.Read();


        // Set once as the window is built, beside the song's own list: a machine's face reaches
        // its links through this object already, so the block and the ports ride with them rather
        // than being threaded through every place a face can be drawn.
        ControlLink.Templates = blocks.Templates;
        ControlLink.Ports = Ports;
        ControlLink.Connected = Connected;
        ControlLink.Called = port => _profiles.Called(port);

        Links = new ControlLinksViewModel(ControlLink, profiles: _profiles, ports: Ports, connected: Connected);
        Midi.Devices.CollectionChanged += (_, _) => Links.Replug();


        var transport = new MidiTransportRouter(new TransportAdapter(Transport), _profiles);

        var surface = new MackieSurface(
            midiService, targets, () => Tracker.TrackCount,
            track => Tracker.Strips.FirstOrDefault(one => one.Track == track)?.InstrumentName
                         is { Length: > 0 } named
                     ? named
                     : "TR-" + (track + 1).ToString("00", System.Globalization.CultureInfo.InvariantCulture));

        var mackie = new MidiMackieRouter(targets, () => Tracker.TrackCount, surface, _profiles);

        Tracker.MixShown = surface.Draw;

        // A track's own MIDI in goes down the same road the cursor's keyboard does, naming its
        // track instead of the hand: so a key played into track three lights the drawn keyboards
        // and leaves that track's MIDI out exactly as one played on the cursor's track does. The
        // road is asked for per message, since what is on it is settled after this is built.
        var trackNotes = new MidiTrackRouter(() => Tracker.Plays, () => Tracker.Song.Mix, jobs: jobs);

        var dispatcher = new MidiDispatcher(
            _cfg.Midi,
            msg =>
            {
                if (ControlLink.Handle(msg) is { } made) controlRouter.Caught(made);

                controlRouter.Pads(msg);
            },
            // The keys and the wheels beside them are one hand and one job: a wheel goes where
            // the notes from that port go. Through the monitor, like the notes, so a drawn wheel
            // is a picture of the one under the hand rather than a second wheel beside it.
            msg =>
            {
                if (SelectedTab == UseTab) return;

                noteRouter.Handle(msg);
                wheelRouter.Handle(msg);
            },
            msg =>
            {
                if (ControlLink.Handle(msg) is { } made) controlRouter.Caught(made);

                controlRouter.Handle(msg);
            },
            msg =>
            {
                transport.Handle(msg);

                mackie.Handle(msg);
            },
            follow: _clockFollow,
            deck: _clockDeck,
            tracks: trackNotes.Claim);

        var screen = new ControllerScreens(
            () => new MidiPortBindings().DevicesWith(_cfg.Midi.Devices, MidiPortBindings.EveryRole),
            _profiles,
            new ArturiaDisplay(midiService, null, _profiles),
            new MackieDisplay(midiService, _profiles, () => surface.Device));

        screen.Standing("JingleBox2", Tracker.SongName);

        SayItAgain(screen);

        Tracker.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TrackerViewModel.SongName))
                screen.Standing("JingleBox2", Tracker.SongName);
        };

        controlRouter.Moved += (mapping, target, value) =>
        {
            double range = target.Max - target.Min;

            screen.Moved(
                mapping.Device,
                mapping.Kind switch
                {
                    ControlKind.Action => ScreenKind.Pad,
                    ControlKind.Mix => ScreenKind.Fader,
                    _ => ScreenKind.Knob
                },
                range > 0 ? (value - target.Min) / range : 0,
                target.Name,
                target.Reads(value));
        };

        _codecs = new ControllerCodecs(midiService, _profiles);

        _profiles.Reload();

        controlRouter.Reaching += (mapping, target, wanted) =>
        {
            double range = target.Max - target.Min;

            screen.Moved(
                mapping.Device,
                ScreenKind.Knob,
                range > 0 ? (target.Value - target.Min) / range : 0,
                target.Name,
                "pick up " + target.Reads(target.Value));
        };

        midiService.MessageReceived += (_, msg) =>
        {
            if (_codecs.Read(msg) is not { } read) return;

            if (read.Type == MidiMessageType.ControlChange)
                _profiles.Saw(read.Device, read.Channel, read.Value);

            dispatcher.Handle(read);
        };

        ThemeSwitch.Apply(SelectedTheme);

        PropertyChanged += OnMainChanged;
    }

    /// <summary>
    /// The rows were typed: the columns follow while the two are bracketed together, and the
    /// button says again whether what is now typed can be applied.
    /// </summary>
    /// <remarks>
    /// The two hooks set each other and cannot chase each other, because setting a property to
    /// what it already holds raises nothing.
    /// </remarks>
    partial void OnRowsChanged(int value)
    {
        if (LinkPadMatrix) Columns = value;

        ValidateMatrixSize();
        (ApplyMatrixSizeCommand as RelayCommand)?.NotifyCanExecuteChanged();
    }

    /// <inheritdoc cref="OnRowsChanged(int)"/>
    partial void OnColumnsChanged(int value)
    {
        if (LinkPadMatrix) Rows = value;

        ValidateMatrixSize();
        (ApplyMatrixSizeCommand as RelayCommand)?.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Whether the matrix may go past the usual sixteen pads.
    /// </summary>
    /// <remarks>
    /// Kept as a switch of its own rather than simply raising the ceiling: thirty-two pads is
    /// a different instrument from eight, wants a screen to match, and is not somewhere to end
    /// up by holding an arrow key down. Turning it off leaves a big matrix that is already in
    /// force alone; it only refuses the next one.
    /// </remarks>
    public bool ExtendedPadMatrix
    {
        get => _cfg.ExtendedPadMatrix;
        set
        {
            if (_cfg.ExtendedPadMatrix == value) return;

            _cfg.ExtendedPadMatrix = value;
            _settings.Moved();

            OnPropertyChanged();
            OnPropertyChanged(nameof(MostPads));

            ValidateMatrixSize();
            (ApplyMatrixSizeCommand as RelayCommand)?.NotifyCanExecuteChanged();
        }
    }

    /// <summary>
    /// Whether the machine editor has a page of its own in the menu along the top.
    /// </summary>
    /// <remarks>
    /// The rack lives inside the tracker, which is right when you are writing a song and wrong
    /// when the instrument is the work. Turning this on puts it in the menu beside the others,
    /// where it is one click away from wherever you are.
    /// </remarks>
    public bool ShowMachineEditor
    {
        get => _cfg.ShowMachineEditor;
        set
        {
            if (_cfg.ShowMachineEditor == value) return;

            _cfg.ShowMachineEditor = value;
            _settings.Moved();

            OnPropertyChanged();
        }
    }

    /// <summary>How many seconds a toast stands, as SETTINGS, Looks sets it.</summary>
    /// <remarks>Held inside the ends <see cref="AppConfig"/> names, since a field can be typed past them.</remarks>
    public double ToastSeconds
    {
        get => _cfg.ToastSeconds;
        set
        {
            double wanted = Math.Clamp(value, AppConfig.LeastToastSeconds, AppConfig.MostToastSeconds);

            if (_cfg.ToastSeconds == wanted) return;

            _cfg.ToastSeconds = wanted;
            _settings.Moved();

            OnPropertyChanged();
        }
    }

    /// <summary>The shortest a toast may be set to stand, for the field's own end.</summary>
    public double LeastToastSeconds => AppConfig.LeastToastSeconds;

    /// <summary>The longest a toast may be set to stand.</summary>
    public double MostToastSeconds => AppConfig.MostToastSeconds;

    /// <summary>Whether a newer release is looked for as the application starts.</summary>
    public bool CheckForReleases
    {
        get => _cfg.CheckForReleases;
        set
        {
            if (_cfg.CheckForReleases == value) return;

            _cfg.CheckForReleases = value;
            _settings.Moved();

            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Looks for a newer release and says so as a toast, where the setting allows it.
    /// </summary>
    /// <remarks>
    /// Off the drawing thread from the first line, since the asking is a trip across the network
    /// and a start that waits on it is a start that hangs on a bad connection. What it finds is
    /// said through the bus, which is safe from any thread. Nothing is said where nothing is
    /// known or nothing is new: see <see cref="Releases.Interfaces.IReleaseCheck"/>.
    /// </remarks>
    /// <param name="running">The version this build carries.</param>
    /// <param name="check">How the release is looked for, or the real one.</param>
    public Task CheckReleases(string running, Releases.Interfaces.IReleaseCheck? check = null)
    {
        if (!CheckForReleases) return Task.CompletedTask;

        var asking = check ?? new Releases.ReleaseCheck();

        return Task.Run(async () =>
        {
            if (await asking.Check(running).ConfigureAwait(false) is { } news)
                Bus.Toast(news.Text, news.Kind, "Releases", news.Link);
        });
    }

    /// <summary>The most pads the settings page will let you ask for as things stand.</summary>
    public int MostPads => ExtendedPadMatrix ? PadMatrix.Most : PadMatrix.Usual;

    /// <summary>
    /// Whether a playing pad walks through the colours either side of its own.
    /// </summary>
    /// <remarks>
    /// Read by the pads themselves through the page they are drawn on, so switching it off takes
    /// the drawing away rather than leaving it running behind a pad that no longer shows it.
    /// </remarks>
    public bool PulseWhilePlaying
    {
        get => _cfg.PulseWhilePlaying;
        set
        {
            if (_cfg.PulseWhilePlaying == value) return;

            _cfg.PulseWhilePlaying = value;
            _settings.Moved();

            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Whether rows and columns move together, as the bracket between them shows.
    /// </summary>
    /// <remarks>
    /// A square grid is what most people want and the fiddliest to type, since it means
    /// getting two numbers to agree. Closed, either field sets both. Nothing happens at the
    /// moment it is closed: a drawing program does not resize the page when you close its
    /// lock either, it waits until you type.
    /// </remarks>
    public bool LinkPadMatrix
    {
        get => _cfg.LinkPadMatrix;
        set
        {
            if (_cfg.LinkPadMatrix == value) return;

            _cfg.LinkPadMatrix = value;
            _settings.Moved();

            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Works out whether what is typed is a matrix this app will build, and says why not.
    /// </summary>
    /// <remarks>
    /// Four pads at least, since fewer is not a matrix, and sixteen at most unless the extended
    /// matrix has been turned on. The message names both the limit and what is currently typed:
    /// a matrix is two numbers, and "too many pads" alone leaves somebody working out which of
    /// the two to change.
    /// </remarks>
    private void ValidateMatrixSize()
    {
        int total = Rows * Columns;
        if (Rows < 1 || Columns < 1)
            MatrixSizeError = "Rows and columns must be at least 1";
        else if (total < PadMatrix.Least)
            MatrixSizeError = $"Minimum {PadMatrix.Least} pads required (current: {total})";
        else if (total > MostPads)
            MatrixSizeError = ExtendedPadMatrix
                ? $"Maximum {PadMatrix.Most} pads allowed (current: {total})"
                : $"Maximum {PadMatrix.Usual} pads without the extended matrix (current: {total})";
        else
            MatrixSizeError = "";

        OnPropertyChanged(nameof(WantedPadCount));
        OnPropertyChanged(nameof(IsMatrixSizeValid));
    }

    /// <summary>
    /// Whether there is anything to apply: a valid matrix that is not already the one in force.
    /// </summary>
    private bool CanApplyMatrixSize() => IsMatrixSizeValid && (Rows != _cfg.Rows || Columns != _cfg.Columns);

    /// <summary>
    /// Puts the typed matrix in force, everywhere that counts pads.
    /// </summary>
    /// <remarks>
    /// The order is the point. What is on the pads now is stored into the open profile first,
    /// or it would be thrown away with the pads it is on; then the settings, since everything
    /// below reads the count from them; then the engine, which stops everything and empties every
    /// pad it has; then the pads themselves and the MIDI router, which is what puts back on them
    /// whatever the profile just kept.
    ///
    /// The pages that show pads are told about the count and the columns by hand, because both
    /// are worked out from the settings rather than held, so nothing else would ever say they
    /// had changed. The window is told last, since the pads are square and only it can work out
    /// what room that needs.
    /// </remarks>
    private void ApplyMatrixSize()
    {
        if (!IsMatrixSizeValid) return;

        SavePadsIntoProfile(_cfg.SelectedProfile);

        _cfg.Rows = Rows;
        _cfg.Columns = Columns;

        _audio.Resize(PadCount);

        EnsureProfilesInitialized(PadCount);
        BuildPadsFromSelectedProfile(PadCount);

        _settings.Moved();

        OnPropertyChanged(nameof(PadCount));
        OnPropertyChanged(nameof(PadColumns));

        MatrixSizeChanged?.Invoke(Rows, Columns);

        (ApplyMatrixSizeCommand as RelayCommand)?.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Another profile was picked: the pads on screen are stored into the one being left, and
    /// the new one is poured into them.
    /// </summary>
    /// <remarks>
    /// Stored before switching, or the edits made since the profile was opened would go with
    /// it. The name is then resolved against the list and put back, because the picker showing
    /// it can only show a name that is really in the list.
    ///
    /// The history is opened afresh at the end. A different profile is a different set of pads,
    /// and what was done to the last one is not something to undo onto this one.
    /// </remarks>
    partial void OnSelectedProfileNameChanged(string value)
    {
        if (_suspendSave) return;

        var name = (value ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name)) return;

        EnsureProfilesInitialized(PadCount);

        SavePadsIntoProfile(_cfg.SelectedProfile);

        _cfg.SelectedProfile = EnsureProfileExistsAndReturnResolved(name, padCount: PadCount);

        _settings.Moved();

        _suspendSave = true;
        try
        {
            RefreshProfilesList();

            SelectedProfileName =
                ProfileNames.FirstOrDefault(n => string.Equals(n, _cfg.SelectedProfile, StringComparison.OrdinalIgnoreCase))
                ?? "default";

            ApplySelectedProfileToPads();
        }
        finally
        {
            _suspendSave = false;
        }

        PadHistory.Opened(PadsInProfile());
    }

    /// <summary>
    /// A theme was picked: resolved against the ones there are, applied at once, stored and said
    /// as a toast.
    /// </summary>
    /// <remarks>
    /// Said after it is applied, so the toast is drawn in the theme it names. The theme the
    /// settings open with is set with saving suspended and returns before this, so starting the
    /// application says nothing.
    /// </remarks>
    partial void OnSelectedThemeChanged(string value)
    {
        if (_suspendSave) return;

        var resolved = ThemeSwitch.Resolve(value);

        _cfg.SelectedTheme = resolved;
        ThemeSwitch.Apply(resolved);

        Bus.Toast("The theme is " + resolved + " now.", UI.Enums.StatusKind.Done, "Looks");

        _settings.Moved();
    }

    /// <summary>
    /// Watches this object's own properties for the one that has to reach the sound: the output
    /// device.
    /// </summary>
    /// <remarks>
    /// Changing the device closes the old one, which takes every stream on it with it, so the two
    /// that are held elsewhere are asked for again straight afterwards: the tracker's, or nothing
    /// would notice until the next note, and the path the input is heard through, or Hear it goes
    /// on saying it is on and nothing comes out for the rest of the session.
    /// </remarks>
    private void OnMainChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_suspendSave) return;

        if (e.PropertyName == nameof(SelectedOutputDevice))
        {
            if (SelectedOutputDevice != null)
            {
                _audio.SetOutputDevice(SelectedOutputDevice.Id);

                Tracker.ReopenAudio();

                _recording.ReopenMonitor();

                SaySoloable();

                Record.PlayingOut = SelectedOutputDevice.Name;

                Record.OutputMoved();

                OnPropertyChanged(nameof(DrivenHint));
                OnPropertyChanged(nameof(OutputSizesHint));
            }

            SaveNow();
        }
    }

    /// <summary>
    /// Anything on any pad moved: the settings are written, and the history is told.
    /// </summary>
    /// <remarks>
    /// The one place every pad edit already ended, which is why the history is hooked here
    /// rather than at each thing that edits a pad.
    ///
    /// Told after the settings have been written, so what the history reads back is what was
    /// stored. What it is told is which pad and which setting, so a step gathers by both: a
    /// level is a fader and a fader is a stream, and dragging one is one thing somebody did.
    /// </remarks>
    private void OnPadChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_suspendSave) return;

        SaveNow();

        PadsMoved(sender is PadViewModel pad
            ? Pads.IndexOf(pad) + "." + e.PropertyName
            : e.PropertyName ?? "");
    }

    /// <summary>Tells the history what the pads look like now, if it is listening.</summary>
    /// <remarks>
    /// Reads them out of the settings rather than off the view models, because the settings are
    /// what a step has to put back and reading them twice is a chance for the two to disagree.
    /// </remarks>
    private void PadsMoved(string about)
    {
        if (PadHistory.Walking) return;

        PadHistory.Did(PadsInProfile(), about);
    }

    /// <summary>The pads of the profile that is open, as they are stored.</summary>
    private System.Collections.Generic.List<Config.PadConfig>? PadsInProfile()
    {
        string name = string.IsNullOrWhiteSpace(SelectedProfileName) ? "default" : SelectedProfileName.Trim();

        return GetProfileByName(name)?.Pads;
    }

    /// <summary>
    /// Puts a kept set of pads back, and has the ones on screen read themselves again.
    /// </summary>
    /// <remarks>
    /// Into the profile rather than instead of it, so anything holding the profile is still
    /// holding the one that is open. The view models are rebuilt from it afterwards, which is
    /// the same path opening a profile takes.
    /// </remarks>
    private void PadsBack(System.Collections.Generic.List<Config.PadConfig>? wanted)
    {
        if (wanted is null) return;

        string name = string.IsNullOrWhiteSpace(SelectedProfileName) ? "default" : SelectedProfileName.Trim();

        var profile = GetProfileByName(name);
        if (profile is null) return;

        PadHistory.Walking = true;

        try
        {
            profile.Pads.Clear();
            profile.Pads.AddRange(wanted);

            BuildPadsFromSelectedProfile(wanted.Count);

            _settings.Moved();
        }
        finally
        {
            PadHistory.Walking = false;
        }
    }

    /// <summary>
    /// Makes a profile out of the name typed beside the button and opens it.
    /// </summary>
    /// <remarks>
    /// The new one starts on clean pads rather than on a copy of what is on screen: somebody
    /// making a second profile is starting again, and a copy of the first is the one thing they
    /// can already get by not making one. What is on the pads now is stored into the profile
    /// being left first, as everywhere else here.
    ///
    /// The name is put through <see cref="NormalizeProfileName"/>, and a name that is already
    /// taken is refused quietly: two profiles with one name would be two files nobody could
    /// tell apart in the picker.
    /// </remarks>
    private void AddProfile()
    {
        var raw = (NewProfileName ?? "").Trim();
        if (string.IsNullOrWhiteSpace(raw)) return;

        var name = NormalizeProfileName(raw);
        if (string.IsNullOrWhiteSpace(name)) return;

        EnsureProfilesInitialized(padCount: PadCount);

        if (_cfg.Profiles.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            return;

        SavePadsIntoProfile(_cfg.SelectedProfile);

        var padCount = PadCount;
        var newProfile = new ConfigProfile
        {
            Name = name,
            Pads = CreateDefaultPads(padCount)
        };

        _cfg.Profiles.Add(newProfile);
        _cfg.SelectedProfile = name;

        _settings.Moved();

        _suspendSave = true;
        try
        {
            RefreshProfilesList();
            SelectedProfileName = ProfileNames.FirstOrDefault(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) ?? name;

            ApplySelectedProfileToPads();
            NewProfileName = "";
        }
        finally
        {
            _suspendSave = false;
        }
    }

    /// <summary>
    /// Throws away the open profile and lands on default.
    /// </summary>
    /// <remarks>
    /// Default cannot be deleted, since there has to be somewhere to land, and the pads are
    /// stored into the profile on the way out even though it is about to go: a delete that is
    /// interrupted part way through should not also have lost the last edit.
    /// </remarks>
    private void DeleteProfile()
    {
        var cur = (_cfg.SelectedProfile ?? "default").Trim();
        if (string.IsNullOrWhiteSpace(cur)) return;
        if (string.Equals(cur, "default", StringComparison.OrdinalIgnoreCase)) return;

        EnsureProfilesInitialized(padCount: PadCount);

        SavePadsIntoProfile(cur);

        var idx = _cfg.Profiles.FindIndex(p => string.Equals(p.Name, cur, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return;

        _cfg.Profiles.RemoveAt(idx);
        _cfg.SelectedProfile = "default";

        _settings.Moved();

        _suspendSave = true;
        try
        {
            RefreshProfilesList();
            SelectedProfileName =
                ProfileNames.FirstOrDefault(n => string.Equals(n, "default", StringComparison.OrdinalIgnoreCase))
                ?? "default";

            ApplySelectedProfileToPads();
        }
        finally
        {
            _suspendSave = false;
        }
    }

    /// <summary>
    /// Writes the window's own settings out: the device, the pads of the open profile, which
    /// profile that is, and the theme.
    /// </summary>
    /// <remarks>
    /// The theme has already been stored by the hook that applied it. It is written again here
    /// so that one save is the whole of what this object holds, rather than most of it plus
    /// whatever another path happened to have got round to.
    /// </remarks>
    private void SaveNow()
    {
        EnsureProfilesInitialized(padCount: PadCount);

        _cfg.SelectedOutputDeviceId = SelectedOutputDevice?.Id ?? -1;
        _cfg.SelectedOutputDeviceName = SelectedOutputDevice?.Name;

        SavePadsIntoProfile(_cfg.SelectedProfile);

        _cfg.SelectedProfile = string.IsNullOrWhiteSpace(SelectedProfileName) ? "default" : SelectedProfileName.Trim();

        _cfg.SelectedTheme = string.IsNullOrWhiteSpace(SelectedTheme) ? "Dark" : SelectedTheme.Trim();

        _settings.Moved();
    }

    /// <summary>
    /// Throws the pads away and builds them again from the open profile.
    /// </summary>
    /// <remarks>
    /// The old ones are disposed rather than dropped, since each holds a channel and an effect
    /// chain of its own. Every new pad is given the plugin library and whatever chain the
    /// profile saved for it, so a pad comes back with its effects on it and pointed at itself.
    ///
    /// A pad is always selected afterwards, because whatever the PADS page was showing belonged
    /// to the pads that have just gone.
    /// </remarks>
    private void BuildPadsFromSelectedProfile(int padCount)
    {
        EnsureProfilesInitialized(padCount);

        var profile = GetProfileByName(_cfg.SelectedProfile);

        foreach (var old in Pads)
            old.Dispose();
        Pads.Clear();
        for (int i = 0; i < profile.Pads.Count; i++)
        {
            var padCfg = profile.Pads[i];

            var pad = new PadViewModel(i, _audio, _hints)
            {
                Name = padCfg.Name,
                FilePath = padCfg.Source,
                Volume = (float)padCfg.Volume,
                SourceKind = PadViewModel.KindFor(padCfg.Kind),
                Loop = padCfg.Loop,
                FadeIn = padCfg.FadeIn,
                FadeOut = padCfg.FadeOut,
                PadColor = padCfg.Color
            };

            pad.UsePlugins(Plugins, _effects, _effectInFront);
            pad.RestoreEffects(padCfg.Plugins);

            pad.PropertyChanged += OnPadChanged;
            Pads.Add(pad);
        }

        SelectedPad = Pads.Count > 0 ? Pads[0] : null;
    }

    /// <summary>
    /// Pours the open profile into the pads that already exist, without rebuilding them.
    /// </summary>
    /// <remarks>
    /// For switching profiles, where the matrix has not changed and the view models can stay.
    /// If the two counts have drifted apart it fills what it can and leaves the rest, since the
    /// pads on screen are what the audio engine was sized for and quietly growing the list here
    /// would leave the two disagreeing.
    ///
    /// Saving is suspended throughout: every one of these writes is this object pouring, not
    /// somebody editing, and each would otherwise save the settings and post an undo step.
    /// </remarks>
    private void ApplySelectedProfileToPads()
    {
        EnsureProfilesInitialized(padCount: PadCount);

        var profile = GetProfileByName(_cfg.SelectedProfile);

        _suspendSave = true;
        try
        {
            var n = Math.Min(Pads.Count, profile.Pads.Count);
            for (int i = 0; i < n; i++)
            {
                var pc = profile.Pads[i];
                var vm = Pads[i];

                vm.Name = pc.Name;
                vm.FilePath = pc.Source;
                vm.Volume = (float)pc.Volume;
                vm.SourceKind = pc.Kind;
                vm.Loop = pc.Loop;
                vm.FadeIn = pc.FadeIn;
                vm.FadeOut = pc.FadeOut;
                vm.PadColor = pc.Color;
            }
        }
        finally
        {
            _suspendSave = false;
        }
    }

    /// <summary>
    /// Writes what is on the pads into a profile, including what their plugins are holding.
    /// </summary>
    /// <remarks>
    /// The chain is read off the audio engine rather than off the pad, so what is stored is
    /// what is loaded right now rather than what the pad was opened with. The patches are not
    /// read here: this runs on every property a pad has, and a level dragged is a hundred of
    /// those, while asking a plugin for its patch is a round trip to another process and a
    /// third of a megabyte. The pad reads its own patches when its chain settles, on the same
    /// 600ms tick that makes it save at all, and what it read is what is written in here.
    /// </remarks>
    private void SavePadsIntoProfile(string? profileName)
    {
        EnsureProfilesInitialized(padCount: PadCount);

        var name = string.IsNullOrWhiteSpace(profileName) ? "default" : profileName.Trim();
        var profile = GetProfileByName(name);

        for (int i = 0; i < Pads.Count && i < profile.Pads.Count; i++)
        {
            var vm = Pads[i];
            var pc = profile.Pads[i];

            pc.Name = vm.Name ?? $"Pad {i + 1}";
            pc.Source = vm.FilePath ?? "";
            pc.Volume = vm.Volume;
            pc.Kind = vm.SourceKind;
            pc.Loop = vm.Loop;
            pc.FadeIn = vm.FadeIn;
            pc.FadeOut = vm.FadeOut;
            pc.Color = vm.PadColor;

            var captured = _chains.Capture(
                _audio.GetPadInsert(i) as JingleBox2.Audio.Plugins.PluginChain);

            for (int device = 0; device < captured.Devices.Count && device < vm.Patches.Count; device++)
                captured.Devices[device].State = vm.Patches[device];

            pc.Plugins = captured.IsEmpty ? null : captured;
        }
    }

    /// <summary>
    /// Rebuilds the list the picker shows: the profiles there are, sorted, without duplicates
    /// and with default among them whatever happens.
    /// </summary>
    /// <remarks>
    /// Names are compared without regard to case throughout, here and everywhere else that
    /// looks a profile up, because they are typed and a profile found by one path and missed by
    /// another is how a profile comes to be created twice. The stored selection is brought back
    /// to default if it names something that is not there, so a hand-edited settings file
    /// cannot leave the app pointed at a profile it does not have.
    /// </remarks>
    private void RefreshProfilesList()
    {
        EnsureProfilesInitialized(padCount: PadCount);

        ProfileNames.Clear();

        foreach (var n in _cfg.Profiles
                     .Select(p => (p.Name ?? "").Trim())
                     .Where(s => !string.IsNullOrWhiteSpace(s))
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
        {
            ProfileNames.Add(n);
        }

        if (!ProfileNames.Any(n => string.Equals(n, "default", StringComparison.OrdinalIgnoreCase)))
            ProfileNames.Insert(0, "default");

        if (string.IsNullOrWhiteSpace(_cfg.SelectedProfile) ||
            !_cfg.Profiles.Any(p => string.Equals(p.Name, _cfg.SelectedProfile, StringComparison.OrdinalIgnoreCase)))
        {
            _cfg.SelectedProfile = "default";
        }
    }

    /// <summary>
    /// Brings the stored profiles into a shape the rest of this class can rely on, and is
    /// called before anything reads them.
    /// </summary>
    /// <remarks>
    /// There is always at least one profile, it is always called something, there is always one
    /// called default, and every one of them holds exactly as many pads as the matrix says.
    /// Profiles that are short are filled with empty pads and ones that are long are cut from
    /// the end, which is what makes a matrix change something a profile written for another
    /// size survives.
    ///
    /// A settings file from before profiles existed kept its pads in one flat list. Those are
    /// carried into a profile called default rather than dropped, which is the only reason that
    /// list is still read at all.
    /// </remarks>
    private void EnsureProfilesInitialized(int padCount)
    {
        _cfg.Profiles ??= new System.Collections.Generic.List<ConfigProfile>();

        if (_cfg.Profiles.Count == 0)
        {
            var pads = (_cfg.Pads != null && _cfg.Pads.Count > 0)
                ? _cfg.Pads.Select(ClonePad).ToList()
                : CreateDefaultPads(padCount);

            _cfg.Profiles.Add(new ConfigProfile { Name = "default", Pads = pads });
        }

        if (!_cfg.Profiles.Any(p => string.Equals(p.Name, "default", StringComparison.OrdinalIgnoreCase)))
            _cfg.Profiles.Add(new ConfigProfile { Name = "default", Pads = CreateDefaultPads(padCount) });

        foreach (var pr in _cfg.Profiles)
        {
            pr.Name = (pr.Name ?? "").Trim();
            if (string.IsNullOrWhiteSpace(pr.Name))
                pr.Name = "default";

            pr.Pads ??= new System.Collections.Generic.List<PadConfig>();

            while (pr.Pads.Count < padCount)
                pr.Pads.Add(new PadConfig { Name = $"Pad {pr.Pads.Count + 1}", Kind = PadSourceKind.Recording, Source = "", Volume = 1.0 });

            while (pr.Pads.Count > padCount)
                pr.Pads.RemoveAt(pr.Pads.Count - 1);
        }

        if (string.IsNullOrWhiteSpace(_cfg.SelectedProfile))
            _cfg.SelectedProfile = "default";

        if (!_cfg.Profiles.Any(p => string.Equals(p.Name, _cfg.SelectedProfile, StringComparison.OrdinalIgnoreCase)))
            _cfg.SelectedProfile = "default";
    }

    /// <summary>
    /// Finds a profile by name, making it if there is none, and answers the name as it is
    /// really stored.
    /// </summary>
    /// <remarks>
    /// The stored spelling rather than the asked-for one, because the picker matches on the
    /// exact string: handing back what somebody typed would leave the list showing nothing
    /// selected while the right profile was open.
    /// </remarks>
    private string EnsureProfileExistsAndReturnResolved(string requested, int padCount)
    {
        EnsureProfilesInitialized(padCount);

        var name = NormalizeProfileName(requested);
        if (string.IsNullOrWhiteSpace(name))
            name = "default";

        if (!_cfg.Profiles.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            _cfg.Profiles.Add(new ConfigProfile
            {
                Name = name,
                Pads = CreateDefaultPads(padCount)
            });
        }

        return _cfg.Profiles.First(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Name;
    }

    /// <summary>
    /// The profile of that name, or default, which is guaranteed to exist by then.
    /// </summary>
    /// <remarks>
    /// Answers a profile rather than null on purpose. Every caller here is about to read or
    /// write pads and has nothing sensible to do with nothing, and default is the one profile
    /// that cannot be missing.
    /// </remarks>
    private ConfigProfile GetProfileByName(string? name)
    {
        EnsureProfilesInitialized(padCount: PadCount);

        var n = string.IsNullOrWhiteSpace(name) ? "default" : name.Trim();

        var p = _cfg.Profiles.FirstOrDefault(x => string.Equals(x.Name, n, StringComparison.OrdinalIgnoreCase));
        if (p != null) return p;

        return _cfg.Profiles.First(x => string.Equals(x.Name, "default", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Empty pads, named Pad 1 upwards, at full level and playing nothing.</summary>
    private static System.Collections.Generic.List<PadConfig> CreateDefaultPads(int padCount)
    {
        var pads = new System.Collections.Generic.List<PadConfig>(padCount);
        for (int i = 0; i < padCount; i++)
        {
            pads.Add(new PadConfig
            {
                Name = $"Pad {i + 1}",
                Kind = PadSourceKind.Recording,
                Source = "",
                Volume = 1.0
            });
        }
        return pads;
    }

    /// <summary>
    /// A copy of a stored pad, effect chain included.
    /// </summary>
    /// <remarks>
    /// The chain is copied rather than shared, or two profiles would be holding one chain and
    /// editing either would edit both.
    /// </remarks>
    private static PadConfig ClonePad(PadConfig p) => new()
    {
        Name = p.Name,
        Kind = p.Kind,
        Source = p.Source,
        Volume = p.Volume,
        Loop = p.Loop,
        FadeIn = p.FadeIn,
        FadeOut = p.FadeOut,
        Color = p.Color,
        Plugins = p.Plugins?.Clone()
    };

    /// <summary>
    /// Turns a typed name into one that can be a key: lower case, letters, digits, hyphen and
    /// underscore, with runs of hyphens collapsed and the ends trimmed.
    /// </summary>
    /// <remarks>
    /// Answers an empty string for a name with nothing usable left in it, which every caller
    /// reads as "not a name" and refuses rather than storing a profile called "-".
    /// </remarks>
    private static string NormalizeProfileName(string name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0) return "";

        var lower = name.ToLowerInvariant();
        var chars = lower.Select(c =>
            (c >= 'a' && c <= 'z') ||
            (c >= '0' && c <= '9') ||
            c == '-' || c == '_'
                ? c
                : '-').ToArray();

        var cleaned = new string(chars);
        while (cleaned.Contains("--"))
            cleaned = cleaned.Replace("--", "-");

        cleaned = cleaned.Trim('-', '_');
        return cleaned.Length == 0 ? "" : cleaned;
    }

    /// <summary>
    /// Says the greeting a second and third time, a few seconds after the application starts.
    /// </summary>
    /// <remarks>
    /// A controller is not ready the instant the operating system lists it. A KeyLab mkII powered
    /// on a moment before this starts is on the bus, opens for writing, takes the message without
    /// complaint and shows nothing, while the identical bytes sent by hand a minute later appear at
    /// once. There is no message that asks a device whether it is ready, so the only answer is to
    /// say it again.
    ///
    /// Two repeats and then it stops, because this is about a device settling rather than about
    /// keeping a screen up to date: anything that changes afterwards says so itself. A timer rather
    /// than a wait, so nothing about starting up is held back for it, and it disposes itself.
    /// </remarks>
    /// <param name="screen">The screens to greet again.</param>
    private static void SayItAgain(IControllerScreen screen)
    {
        int said = 0;

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };

        timer.Tick += (_, _) =>
        {
            screen.Again();

            if (++said >= 2) timer.Stop();
        };

        timer.Start();
    }

}
