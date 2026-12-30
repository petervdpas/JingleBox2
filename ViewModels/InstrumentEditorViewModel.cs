using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using JingleBox2.Audio;
using JingleBox2.Audio.Records;
using JingleBox2.Tracker;
using JingleBox2.Tracker.Synth;
using JingleBox2.UI;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using JingleBox2.Rack.SoundDevices.Faces;
using JingleBox2.Tracker.Enums;
using JingleBox2.Audio.Interfaces;
using JingleBox2.Rack.SoundDevices.Faces.Interfaces;
using JingleBox2.ViewModels.Interfaces;
using JingleBox2.Rack.SoundDevices.Faces.Records;
using JingleBox2.Tracker.Records;
using JingleBox2.UI.Interfaces;
using JingleBox2.Files;
using JingleBox2.Files.Interfaces;
using JingleBox2.Tracker.Interfaces;
using JingleBox2.SoundDevices.SoundMachines;
using JingleBox2.SoundDevices.SoundMachines.Interfaces;
using JingleBox2.SoundDevices.SoundMachines.Records;

namespace JingleBox2.ViewModels;

/// <summary>
/// The instrument currently open in the editor. A sample and a synth share a name and a
/// level; the rest of the page shows whichever half applies.
/// </summary>
public sealed class InstrumentEditorViewModel : ObservableObject, Shortcuts.Interfaces.IShortcutContext
{
    /// <summary>The one door recordings come in through. Holds nothing, so one is enough.</summary>
    private readonly IRecordingImport _import = new RecordingImport();

    /// <summary>How a preset file is read and written.</summary>
    /// <remarks>Shared rather than one apiece: it holds nothing of its own.</remarks>
    private static readonly ISoundMachinePresetFile PresetFiles = new SoundMachinePresetFile();

    /// <summary>Which values adapter reads a given instrument.</summary>
    /// <remarks>Shared rather than one apiece: it holds nothing of its own.</remarks>
    private static readonly ISoundMachineValuesFor ValuesFor = new SoundMachineValuesFor();

    /// <summary>The machines this run has.</summary>
    private readonly ISoundMachineProjects _machines;

    /// <summary>What a kit and a map do identically with a chopped recording.</summary>
    /// <remarks>Shared rather than one apiece: it holds nothing of its own.</remarks>
    private static readonly ISlices Pieces = new Slices();

    /// <summary>Whether two paths are one file, by this machine's rules.</summary>
    private readonly IFilePaths _paths = new FilePaths();

    /// <summary>The fader scale, so a reading in decibels can be checked without a window.</summary>
    private readonly IGainScale _gain = new GainScale();

    /// <summary>The instrument being edited, written straight through rather than copied.</summary>
    private readonly TrackerInstrument _instrument;

    /// <summary>
    /// What has been done to this instrument, so it can be taken back.
    /// </summary>
    /// <remarks>
    /// The third history, and the only one that has to turn a stream back into a gesture: a knob
    /// dragged across its range is one thing a person did and forty messages. See
    /// <see cref="InstrumentHistory"/>.
    /// </remarks>
    public InstrumentHistory History { get; } = new();

    /// <summary>
    /// Has the history hear about every setting this panel writes.
    /// </summary>
    /// <remarks>
    /// Through the values rather than through the panel, so a setting moved by a controller or
    /// by anything else is recorded too. The panel is one of the ways a knob gets turned and
    /// increasingly not the usual one.
    /// </remarks>
    private T Watched<T>(T values) where T : Rack.SoundDevices.Faces.PanelValues
    {
        values.Said += key => History.Did(_instrument, key);

        return values;
    }

    /// <inheritdoc/>
    /// <remarks>Undo and redo only. Everything else on this page is a control rather than a key.</remarks>
    bool Shortcuts.Interfaces.IShortcutContext.Can(Shortcuts.Enums.ShortcutAction action) => action switch
    {
        Shortcuts.Enums.ShortcutAction.Undo => History.CanUndo,
        Shortcuts.Enums.ShortcutAction.Redo => History.CanRedo,
        _ => false
    };

    /// <inheritdoc/>
    /// <remarks>
    /// A step put back moves the settings under the panel without the panel writing them, which is
    /// the one case it cannot notice for itself, so it is told to read itself again. The same thing
    /// a preset landing on the instrument does.
    /// </remarks>
    void Shortcuts.Interfaces.IShortcutContext.Do(Shortcuts.Enums.ShortcutAction action)
    {
        bool walked = action switch
        {
            Shortcuts.Enums.ShortcutAction.Undo => History.Undo(_instrument),
            Shortcuts.Enums.ShortcutAction.Redo => History.Redo(_instrument),
            _ => false
        };

        if (walked) SaidAgain();
    }

    /// <summary>Told after every edit, which is how the rack knows to write the file.</summary>
    private readonly Action _changed;

    /// <summary>What the recording turned out to be, or null while it is being read.</summary>
    private WaveformData? _waveform;

    /// <inheritdoc cref="Peaks"/>
    private float[]? _peaks;

    /// <summary>
    /// Opens one instrument, building whichever half of the page its machine calls for.
    /// </summary>
    /// <remarks>
    /// Both kinds run through the same voice, so both have a patch to edit: a recording has an
    /// envelope, a filter and modulation exactly as a generated wave does. Only the oscillator half
    /// is meaningless for a recording, and the page hides that. Which patch there is to edit is the
    /// machine's business: the mono synth keeps its own and every other kind of ours plays from the
    /// older one.
    ///
    /// A generated wave has no file to read the shape of, so the reading stops there. The machine's
    /// own face is asked for either way, since it has one whether or not there is a recording
    /// behind it.
    /// </remarks>
    /// <param name="index">Its place in the list, which is the number a pattern cell writes.</param>
    /// <param name="instrument">The instrument itself, edited in place.</param>
    /// <param name="changed">Told after every edit.</param>
    /// <param name="waveforms">Reads a recording down to peaks, or null where nothing draws one.</param>
    /// <param name="audition">How a note is heard, and how a plugin is reached.</param>
    /// <param name="recordings">Your takes, the same list RECORD shows.</param>
    /// <param name="play">
    /// How the panel plays a note: through it, a pad or a zone tapped here is the same note as
    /// one played on the keyboard, so the keyboard moves to it and lights it. Without one, a tap
    /// goes through the audition alone and nothing on screen moves.
    ///
    /// Either way it is the audition that decides whether anything is heard, and an instrument
    /// whose machine is not installed is refused there: it is silent whichever route the tap
    /// took.
    /// </param>
    /// <param name="keys">
    /// What is watching the notes going past, so a pad held down lights its own key on the
    /// drawn keyboard exactly as that key held down would. Without one the pads still sound and
    /// the keyboard stays dark, which is what a preview wants.
    /// </param>
    /// <param name="machines">
    /// The machines this run has, the one instance everything shares. Required rather than
    /// defaulted: a fresh one is empty, so a default would draw blank panels and report every
    /// machine missing, without an error anywhere to say why.
    /// </param>
    public InstrumentEditorViewModel(
        int index,
        TrackerInstrument instrument,
        Action changed,
        ISoundMachineProjects machines,
        IWaveformService? waveforms = null,
        IInstrumentAudition? audition = null,
        ObservableCollection<Recording>? recordings = null,
        Action<Note>? play = null,
        Midi.Interfaces.IMidiMonitor? keys = null)
    {
        _keys = keys;
        _machines = machines;
        Index = index;
        _instrument = instrument;

        History.Opened(instrument);
        _changed = changed;

        Wheel = new InstrumentWheel(instrument, () => _machines.For(MachineId), changed);

        MachineMenu = new SoundDeviceMenu(
            new Midi.ControlMenu(() => MachineId, () => MachineName),
            () => _machines.For(MachineId),
            presets: () => PresetLines,
            wheel: () => new WheelMenu(Wheel));

        Named = new InstrumentName(this);



        Action<Note> tap = play ?? (note => audition?.Audition(instrument, note, TrackerCell.NoVolume));

        Recordings = recordings ?? new ObservableCollection<Recording>();

        Takes = new TakeFilter(Recordings);

        if (instrument.IsPlugin)
        {
            OpenPlugin(audition);
            return;
        }

        if (instrument.IsMonoSynth)
        {
            instrument.MonoSynth ??= new MonoSynthPatch();
            MonoSynth = new MonoSynthPatchViewModel(instrument.MonoSynth, changed);
        }

        if (instrument.IsFm)
        {
            instrument.Fm ??= new FmPatch();
            instrument.Fm.Clamp();
        }

        if (instrument.IsSegments)
        {
            instrument.Segments ??= new SegmentPatch();
            instrument.Segments.Clamp();
        }

        if (instrument.IsSampler)
        {
            instrument.Zones ??= ZoneMap.Empty();
            instrument.Zones.Clamp();

            instrument.Sampler ??= new SamplerPatch();
            instrument.Sampler.Clamp();

            Zones = new ZoneMapViewModel(instrument.Zones, Sounded(changed), tap);

            Sampler = new SamplerPatchViewModel(instrument.Sampler, changed);

            Slices = Cutting(
                waveforms, ZoneMap.MaxZones,
                (path, points) =>
                {
                    instrument.Zones.Reslice(path, points);
                    Zones.Resliced();
                },
                at => instrument.Zones.Zones.ElementAtOrDefault(at)?.Shape,
                changed);

            Zones.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ZoneMapViewModel.Selected)) FollowSound();
            };

            FollowSound();
        }

        if (instrument.IsKit)
        {
            int declared = _machines.For(instrument.Machine.SlotId)
                is { } project
                ? PresetFiles.Buttons(project).Count
                : 0;

            instrument.Kit ??= DrumKit.Empty(declared > 0 ? declared : DrumKit.PadCount);
            instrument.Kit.Clamp(declared);

            Kit = new DrumKitViewModel(instrument.Kit, Sounded(changed), tap);

            Slices = Cutting(
                waveforms, instrument.Kit.Pads.Count,
                (path, points) =>
                {
                    instrument.Kit.Reslice(path, points);
                    NameByEar(instrument.Kit, path);
                    Kit.Resliced();
                },
                at => instrument.Kit.Pads.ElementAtOrDefault(at)?.Shape,
                changed);

            Kit.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(DrumKitViewModel.Selected)) FollowSound();
            };

            FollowSound();
        }

        Patch = new SynthPatchViewModel(instrument.Patch, changed);

        if (instrument.IsSynth)
        {
            Describe(waveforms);

            return;
        }

        instrument.EnsureShape();
        ReadWaveform(waveforms);

        Describe(waveforms);
    }

    /// <summary>
    /// Finds the machine's own face, if this installation has it and this build can drive it.
    /// </summary>
    /// <remarks>
    /// Two things have to be true. The machine has to be installed with a panel laid out, which
    /// is what <see cref="SoundDevices.Interfaces.IRackSoundDevices{T}.PanelFor"/> answers; and this build has to know how to
    /// turn that machine's parameters into an instrument's settings, which is what the values
    /// are. A machine with a face and nobody to read it draws knobs that turn nothing, so the
    /// panel written by hand is shown instead and nothing is lost.
    ///
    /// The recording machine is the only one with an adapter today. The others keep the panel
    /// they have always had until each one has been converted, which is the point of asking
    /// rather than assuming: converting a machine is finished when its knobs move an instrument,
    /// not when its file exists.
    ///
    /// How many pads a kit has is the machine's to say, declared as buttons on its panel. A machine
    /// that is not installed as a project says nothing, and the kit keeps whatever size it was read
    /// at.
    ///
    /// Which adapter reads this machine's settings is a fact about the machine and is said in one
    /// place, because a preset reader says it too and three copies of it is how three places come
    /// to disagree about one instrument. The view models are this editor's own and have to be
    /// handed over: a values adapter over a second copy of the same patch would move a sound
    /// nobody could see move.
    ///
    /// Picking a different pad or zone moves every setting the panel shows at once, since all of
    /// them are about the thing in hand. The panel is told to read itself again rather than being
    /// rebuilt: rebuilding would answer that and would also throw away the pad grid the press just
    /// landed on.
    /// </remarks>
    /// <summary>
    /// What is watching the notes going past, so a pad lights its key the way that key does.
    /// </summary>
    /// <remarks>
    /// Kept rather than passed on, because the pads are built in <see cref="Describe"/>, which
    /// runs again whenever the instrument under this changes.
    /// </remarks>
    private readonly Midi.Interfaces.IMidiMonitor? _keys;

    private void Describe(IWaveformService? waveforms)
    {
        string id = _instrument.Machine.SlotId;

        if (_machines.PanelFor(id) is not { } face) return;

        if (_machines.For(id) is not { } project) return;

        void Moved()
        {
            _changed();

            SayAgain();
        }

        var shelf = new SoundDevices.SoundMachines.TakeLibrary(Recordings, waveforms);

        if (ValuesFor.Instrument(
                _instrument, shelf, Kit, Patch, MonoSynth, Zones, Sampler) is not { } made)
            return;

        made.Changed = Moved;

        Values = Watched(made);

        if (IsKit && Kit is { } kit)
        {
            MachinePads = new SoundDevices.SoundMachines.KitPads(kit, _keys);
            MachineSlices = Slices;

            kit.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(DrumKitViewModel.Selected)) SayAgain();
            };
        }
        else if (IsSynth && Patch is { } voice)
        {
            MachineScope = new SoundDevices.SoundMachines.SynthScope(voice);
        }
        else if (IsSampler && Zones is { } zones)
        {
            MachineZones = new SoundDevices.SoundMachines.SamplerZones(zones);
            MachineSlices = Slices;

            zones.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ZoneMapViewModel.Selected)) SayAgain();
            };
        }

        Described = new Face(face, project.Parameters, project.Folder);

        MachineTakes = shelf;
    }

    /// <summary>The kit behind the pads, on a machine that has any.</summary>
    public IPanelPads? MachinePads { get; private set; }

    /// <summary>The map behind the zones, on a machine that lays recordings across the keyboard.</summary>
    public IPanelZones? MachineZones { get; private set; }

    /// <summary>The shape it is making, on a machine that generates its sound.</summary>
    public IPanelScope? MachineScope { get; private set; }

    /// <summary>The recording being cut into pieces, on a machine that fills itself from one.</summary>
    public IPanelSlices? MachineSlices { get; private set; }

    /// <summary>
    /// What this instrument is called, as the badge on a machine's face reads and writes it.
    /// </summary>
    /// <remarks>
    /// Beside <see cref="Name"/> rather than instead of it: that is the name itself and this is
    /// the two questions a panel asks about it, which are what it says and whether it may be
    /// changed here. One per editor and never rebuilt, since it holds nothing and reads the
    /// instrument every time, so an instrument renamed anywhere else says so here without being
    /// told.
    /// </remarks>
    public IInstrumentName Named { get; }

    /// <summary>
    /// What the hardware on this desk does to this machine, for the Links part on its face.
    /// </summary>
    /// <remarks>
    /// One per editor and never rebuilt, unlike the pads and the map: it holds nothing about the
    /// machine and asks which one every time it is worked, so an instrument pointed at another
    /// machine needs nothing done to it here.
    ///
    /// By the machine's id rather than by this instrument, which is the whole design of a link.
    /// A knob is pointed at OddSkilla's cutoff and not at track three's, so two instruments off
    /// one machine are one answer here, as they are everywhere else.
    /// </remarks>
    public IPanelMenu MachineMenu { get; }

    /// <summary>
    /// The Menu's lines that keep a preset of your own, or nothing where there is no picker.
    /// </summary>
    /// <remarks>
    /// Set by whoever makes the picker, which is made after the editor: the picker is the page's
    /// and the Menu is the editor's, and keeping a preset needs both.
    /// </remarks>
    public IPanelMenu? PresetLines { get; set; }

    /// <summary>
    /// Bumped when everything the described panel shows may have moved.
    /// </summary>
    /// <remarks>
    /// A count rather than an event, because the panel takes it as a plain binding and there is
    /// nothing to wire up or take down. What it means is "read yourself again", which is the
    /// answer to a setting being written where the panel could not see it happen.
    /// </remarks>
    public int PanelReread { get; private set; }

    /// <summary>
    /// Everything the described panel shows may have moved, so it should read itself again.
    /// </summary>
    /// <remarks>
    /// Public because the page can move a setting the panel could not: putting a recording on
    /// the machine happens in a dialog, and the panel has no way of knowing the dialog closed.
    /// </remarks>
    public void SaidAgain() => SayAgain();

    /// <inheritdoc cref="SaidAgain"/>
    private void SayAgain()
    {
        PanelReread++;

        OnPropertyChanged(nameof(PanelReread));

        Moved();
    }

    /// <summary>The machine's own face, or nothing when it is drawn by hand.</summary>
    /// <remarks>
    /// Replaced rather than edited when the sound underneath changes, since the panel redraws on
    /// being handed a different machine and the machine itself has not changed: the same face,
    /// with a different recording behind it.
    /// </remarks>
    public Face? Described { get; private set; }

    /// <summary>Where that face reads and writes, which is this instrument.</summary>
    public IPanelValues? Values { get; private set; }

    /// <summary>Where it looks up the recording it names.</summary>
    public IPanelTakes? MachineTakes { get; private set; }

    /// <summary>True when the panel comes off the machine rather than out of this program.</summary>
    public bool IsDescribed => Described != null;

    /// <summary>
    /// True when the keyboard at the foot of the panel is the one to show, which is only where
    /// there is no described panel at all.
    /// </summary>
    /// <remarks>
    /// A machine's face is what the machine says it is, keyboard included. The page used to add
    /// one wherever the description did not, which meant a machine that had never asked for a
    /// keyboard grew one, and the only way to be rid of it was to draw a second keyboard so the
    /// first would stand down. Where there is a design, the design decides.
    ///
    /// What is left is the panel this program draws itself, which is what a plugin instrument
    /// gets: there is no description there to decide anything, so the keyboard is part of the
    /// panel rather than an addition to somebody's.
    /// </remarks>
    public bool ShowsSharedKeys => !IsDescribed;

    /// <summary>Everything the page reads off the instrument, after a described panel moved one.</summary>
    /// <remarks>
    /// A described panel writes straight to the instrument, so the properties this class hands
    /// out are all suspect at once and there is no telling which. The header alone reads four of
    /// them, and the source line is the one somebody notices.
    /// </remarks>
    private void Moved()
    {
        OnPropertyChanged(nameof(SourceText));
        OnPropertyChanged(nameof(SampleText));
        OnPropertyChanged(nameof(BaseNoteText));
        OnPropertyChanged(nameof(Playhead));
    }

    /// <summary>Its place in the list, which is the number a pattern cell writes to reach it.</summary>
    public int Index { get; }

    /// <summary>The instrument itself, for anything that wants the data rather than the controls.</summary>
    public TrackerInstrument Instrument => _instrument;

    /// <summary>The machine's own theme: its colour and how far it is carried.</summary>
    public PanelTheme Theme => _instrument.Machine.Theme;

    /// <summary>Its colour on its own, for the band across the top of the panel.</summary>
    public string Colour => Theme.Accent;

    /// <summary>The voice settings, which both kinds of instrument have.</summary>
    public SynthPatchViewModel? Patch { get; }

    /// <summary>The mono synth's own patch, when that is the machine. Null on every other.</summary>
    public MonoSynthPatchViewModel? MonoSynth { get; }

    /// <summary>BongaBong's kit, when that is the machine. Null on every other.</summary>
    public DrumKitViewModel? Kit { get; }

    /// <summary>True on the machine that holds a kit of drums.</summary>
    public bool IsKit => _instrument.IsKit;

    /// <summary>
    /// Your own takes, offered to the machines that put recordings on things.
    /// </summary>
    /// <remarks>
    /// The RECORD tab is the sampler's input. On the machine Zampler is named for, sampling and
    /// playing were one box: you sampled into it and put the result on the keyboard, and there
    /// was no step in between called finding the file. This is that step removed.
    ///
    /// It is the same list the RECORD tab shows, live, so a take made a moment ago is on a pad
    /// without anything being refreshed.
    /// </remarks>
    public ObservableCollection<Recording> Recordings { get; }

    /// <summary>The same shelf, narrowed to a category. What the take pickers actually show.</summary>
    public TakeFilter Takes { get; }

    /// <summary>
    /// Brings recordings in from the disc and puts them on the shelf of takes.
    /// </summary>
    /// <remarks>
    /// Copied in rather than pointed at, so a song never depends on a folder somebody else is
    /// free to tidy. What comes back are the paths as they now are, ready to go straight onto
    /// pads or zones.
    /// </remarks>
    public IReadOnlyList<string> Import(IEnumerable<string> paths)
    {
        var taken = _import.Take(paths);

        foreach (var recording in taken) Recordings.Add(recording);

        return taken.Select(r => r.FilePath).ToList();
    }

    /// <summary>The sampler's map, when that is the machine. Null on every other.</summary>
    public ZoneMapViewModel? Zones { get; }

    /// <summary>
    /// The take being cut into pieces, on the machines that hold pieces. Null on every other.
    /// </summary>
    /// <remarks>
    /// Both machines get the same one. What differs is how many pieces it will cut and what
    /// happens to them afterwards, and both of those are settled where it is made.
    /// </remarks>
    public SliceEditorViewModel? Slices { get; }

    /// <summary>True on a machine that can be filled by cutting one recording up.</summary>
    public bool IsSlicing => Slices != null;

    /// <summary>
    /// False for a machine's own slot on the shelf, which keeps the machine's name.
    /// </summary>
    /// <remarks>
    /// A rack's boxes are called what they are called. To have a Zampler called something else,
    /// duplicate it: the copy is yours and is named by you.
    ///
    /// A plugin is the same, for a different reason: it is called whatever the VST3 or CLAP
    /// says it is called. Naming it something else would mean two names for one plugin, and the
    /// one that matters is the plugin's, since that is what has to be found again when a song is
    /// opened on another machine.
    /// </remarks>
    public bool CanRename => !SoundMachine.IsSlot(_instrument.Id) && !_instrument.IsPlugin;

    /// <summary>
    /// Wraps a machine's change callback so the chop editor hears about it too.
    /// </summary>
    /// <remarks>
    /// A recording arrives on a machine in several ways: one take onto one zone, a folder of
    /// them at once, a preset landing. All of them end in the same callback, so following it is
    /// following all of them, and there is no list of entry points to keep up to date.
    /// </remarks>
    private Action Sounded(Action changed) => () =>
    {
        changed();
        FollowSound();
    };

    /// <summary>
    /// Points the chop editor at the recording the machine is holding, or failing that at the
    /// one on the piece in hand.
    /// </summary>
    /// <remarks>
    /// One recording shared by every piece is what a chopped machine is, and it is also what a
    /// machine with a single sample on it looks like before it has been chopped. Which is why
    /// there is no second place to load a take: chopping divides what is already there.
    ///
    /// When the pieces do not agree on one recording there is nothing whole to read cuts back
    /// off, but there is still something to chop: whatever is on the zone or pad you have
    /// picked. Showing that is the difference between a machine that says "put a recording on
    /// me" at somebody who has just put a recording on it, and one that shows them the
    /// recording they put there. The cuts stay hidden until the machine really is one file cut
    /// up, since a map of different recordings has no cuts to read.
    /// </remarks>
    private void FollowSound()
    {
        if (Slices == null) return;

        if (Zones != null)
        {
            string whole = Zones.Map.SlicedFile;

            Slices.Follow(
                whole.Length > 0 ? whole : Zones.Selected?.Zone.FilePath ?? "",
                Points(Zones.Map.IsSliced, Zones.Map.SlicePoints()));
        }
        else if (Kit != null)
        {
            string whole = Kit.Kit.SlicedFile;

            Slices.Follow(
                whole.Length > 0 ? whole : Kit.Selected?.Pad.FilePath ?? "",
                Points(Kit.Kit.IsSliced, Kit.Kit.SlicePoints()));
        }
    }

    /// <summary>The cuts, or nothing at all where the machine is not one file cut up.</summary>
    /// <remarks>
    /// Nothing rather than an empty list, because the two mean different things to the picture: no
    /// cuts to show, against a recording cut into nought pieces.
    /// </remarks>
    private static IReadOnlyList<double>? Points(bool sliced, IReadOnlyList<double> points) =>
        sliced ? points : null;

    /// <summary>
    /// Makes the slice editor and keeps the picture and the settings pointing at the same
    /// piece, whichever of the two was used to choose it.
    /// </summary>
    /// <remarks>
    /// Both ways about. The map and the picture are two views of the same pieces, and two views
    /// that disagree about which piece is in hand are worse than one view.
    /// </remarks>
    /// <summary>Listens to recordings and says which drum each piece of one is.</summary>
    private readonly IDrumListener _listener = new DrumListener();

    /// <summary>Decodes a recording to be listened to, and holds it no longer than that takes.</summary>
    private readonly ISampleStore _heardFrom = new SampleStore();

    /// <summary>What was heard in the last recording listened to, kept for the next drag of a cut on it.</summary>
    private (string Path, IReadOnlyList<DrumHit> Hits)? _heard;

    /// <summary>
    /// Names each piece of a chopped kit for the drum it starts with, rather than for the file.
    /// </summary>
    /// <remarks>
    /// The recording is listened to once and what was heard is kept, so dragging a cut names the
    /// pieces again from what is already known rather than listening to the whole recording on
    /// every movement of the hand. The decoded audio itself is let go of once it has been heard,
    /// since only the hits are asked for again. Only the pieces are named: a pad past the last piece is empty
    /// and keeps no name.
    /// </remarks>
    /// <param name="kit">The kit that has just been cut.</param>
    /// <param name="path">The recording it was cut from.</param>
    private void NameByEar(DrumKit kit, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;

        if (_heard is not { } heard || heard.Path != path)
        {
            heard = (path, _listener.Listen(_heardFrom.Load(path)));
            _heard = heard;

            _heardFrom.Invalidate(path);
        }

        var pieces = kit.Pads.Where(pad => pad.FilePath == path && pad.Shape is not null).ToList();

        var names = _listener.Names(heard.Hits, pieces.Select(pad => (pad.Shape!.Start, pad.Shape!.End)).ToList());

        for (int at = 0; at < pieces.Count && at < names.Count; at++) pieces[at].Name = names[at];
    }

    private SliceEditorViewModel Cutting(
        IWaveformService? waveforms,
        int maxSlices,
        Action<string, IReadOnlyList<double>> apply,
        Func<int, SampleShape?> windowFor,
        Action changed)
    {
        var slices = new SliceEditorViewModel(waveforms, maxSlices, apply, windowFor, changed);

        slices.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(SliceEditorViewModel.SelectedSlice)) return;
            if (slices.SelectedSlice < 0) return;

            Zones?.SelectAt(slices.SelectedSlice);
            Kit?.SelectAt(slices.SelectedSlice);
        };

        if (Zones != null)
        {
            Zones.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(ZoneMapViewModel.Selected)) return;
                if (Zones.Selected == null) return;

                int at = Zones.Zones.IndexOf(Zones.Selected);

                if (at >= 0) slices.SelectedSlice = at;
            };
        }

        if (Kit != null)
        {
            Kit.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(DrumKitViewModel.Selected)) return;
                if (Kit.Selected == null) return;

                int at = Kit.Pads.IndexOf(Kit.Selected);

                if (at >= 0) slices.SelectedSlice = at;
            };
        }

        return slices;
    }

    /// <summary>The sampler's filter and envelopes, when that is the machine.</summary>
    public SamplerPatchViewModel? Sampler { get; }

    /// <summary>True on the machine that lays recordings across the keyboard.</summary>
    public bool IsSampler => _instrument.IsSampler;

    /// <summary>
    /// A preset has landed on the instrument: everything the panel shows may have moved.
    /// </summary>
    /// <remarks>
    /// The patches were written into rather than replaced, so the panel is still bound to the
    /// right objects and only has to be told to read them again.
    ///
    /// A take landing on the Recording machine is a different file, and the picture was read once
    /// when this was built, so it is read again or it goes on saying the old one is missing.
    ///
    /// A panel drawn from the machine's own description was built from the settings as they were.
    /// Nothing about the machine has changed, so nothing tells it to draw again: the same face has
    /// to be handed over as a new one for the picture to catch up with the recording that has just
    /// landed on it, and said by name as well as in the sweep at the end, because a compiled
    /// binding is told which property to watch and the panel is the one thing on this page that
    /// redraws from scratch.
    ///
    /// The whole sound has been replaced, which is a different recording as surely as dropping one
    /// on a zone is. The change callbacks the machines carry do not fire for this, because nothing
    /// went through them: the instrument was written into from outside.
    /// </remarks>
    public void Reloaded()
    {
        Patch?.RefreshAll();
        MonoSynth?.RefreshAll();
        Kit?.Refresh();
        Zones?.Refresh();
        Sampler?.RefreshAll();

        Reread();

        if (Described is { } face)
        {
            Described = face.Again();

            OnPropertyChanged(nameof(Described));
        }

        FollowSound();

        OnPropertyChanged(string.Empty);

        _changed();
    }

    /// <summary>What the machine is called, so the panel can say which one this is.</summary>
    public string MachineName => _instrument.Machine.Name;

    /// <summary>
    /// Which machine this is, by the id its settings are stored under.
    /// </summary>
    /// <remarks>
    /// For anything pointing at one of its parameters. A hardware knob is pointed at Zampler's
    /// cutoff rather than at this instrument's, so the machine is what the mapping names and
    /// the name on the front is not it: that can be reworded, and the id never is.
    /// </remarks>
    public string MachineId => _instrument.Machine.SlotId;

    /// <summary>
    /// What this instrument's modulation wheel may turn, and what it does turn.
    /// </summary>
    /// <remarks>
    /// Made once and kept, since it holds nothing of its own: it reads the instrument and the
    /// machine each time it is asked, so a machine edited between two openings offers what it
    /// has now. The edit is announced the way every other edit to this instrument is, so a song
    /// whose wheel has been moved says it has something unsaved in it.
    /// </remarks>
    public Interfaces.IInstrumentWheel Wheel { get; }

    /// <summary>Whether that wave is kept in a preset of yours on this machine, and so can be edited in place.</summary>
    /// <param name="path">The wave.</param>
    public bool OwnsWave(string path) => new SoundMachinePresets(_machines).Owns(_instrument.Machine, path);

    /// <summary>
    /// The device this is editing, as anything outside it needs it.
    /// </summary>
    /// <remarks>
    /// What remote control is pointed at: an id and a name, which a machine and an effect answer
    /// in the same words. A machine that is not installed here still answers, greyed and named
    /// for its engine, which is what a link pointed at it would name anyway.
    /// </remarks>
    public Rack.SoundDevices.Interfaces.ISoundDevice Device => _instrument.Machine;

    /// <summary>True on the machine with a single voice and its own patch.</summary>
    public bool IsMonoSynth => _instrument.IsMonoSynth;

    /// <summary>True on a machine that generates its sound rather than playing a recording.</summary>
    public bool IsSynth => _instrument.IsSynth;

    /// <summary>True when the sound is somebody else's plugin.</summary>
    public bool IsPlugin => _instrument.IsPlugin;

    /// <summary>True on the plain machine that plays one recording, which is what is left over.</summary>
    public bool IsSample => !IsSynth && !IsPlugin && !IsMonoSynth && !_instrument.IsFm && !_instrument.IsSegments && !IsKit && !IsSampler;

    /// <summary>The plugin's own knobs, when this instrument is a plugin.</summary>
    public PluginControlsViewModel? PluginPanel { get; private set; }

    /// <summary>True when there are plugin knobs to show.</summary>
    public bool HasPluginPanel => PluginPanel != null;

    /// <summary>Said plainly when the plugin named by the instrument is not here to open.</summary>
    public string PluginProblem { get; private set; } = "";

    /// <summary>True when there is a refusal to show instead of a panel.</summary>
    public bool HasPluginProblem => !string.IsNullOrWhiteSpace(PluginProblem);

    /// <summary>What plugin this instrument is, for the page to name.</summary>
    public string PluginText =>
        string.IsNullOrWhiteSpace(_instrument.PluginName) ? _instrument.PluginPath : _instrument.PluginName;

    /// <summary>
    /// Opens the plugin behind this instrument and builds its knobs.
    /// </summary>
    /// <remarks>
    /// A knob moved here changes the running plugin, and the patch is read back out of it
    /// afterwards. That is the only way round: a Serum sound is wavetables and samples as much
    /// as knob positions, and only the plugin can hand those over.
    ///
    /// The plugin's own interface is not prepared here. It is opened when its window is, because
    /// Serum wants 1190 by 740 and Vital 1400 by 820, and neither belongs inside a page.
    /// </remarks>
    private void OpenPlugin(IInstrumentAudition? audition)
    {
        if (audition == null)
        {
            PluginProblem = "No audio engine to open this plugin in.";
            return;
        }

        var plugin = audition.PluginFor(_instrument);

        if (plugin == null)
        {
            PluginProblem = string.IsNullOrWhiteSpace(PluginText)
                ? "This instrument has no plugin set."
                : $"'{PluginText}' would not open. It may not be installed on this machine.";
            return;
        }

        _plugin = plugin;

        PluginPanel = new PluginControlsViewModel(plugin, KeepPatch);
    }

    /// <summary>The plugin this editor is showing, when it is showing one.</summary>
    /// <remarks>
    /// The parameters rather than the instrument, since an effect on the rack is a plugin here
    /// too and the two things this holds it for, the knobs and the patch, are on both.
    /// </remarks>
    private Audio.Plugins.Interfaces.IPluginParameters? _plugin;

    /// <summary>Set when a knob has moved and the patch has not been read back yet.</summary>
    private bool _patchStale;

    /// <summary>
    /// A knob moved. The patch is not read out here: asking a plugin for its state means
    /// asking it to serialise everything it holds, which for Vital is a couple of hundred
    /// kilobytes, and doing that on every degree of a knob turn would make the knob stutter.
    /// It is read once the turning stops, in <see cref="SyncPluginState"/>.
    /// </summary>
    private void KeepPatch()
    {
        _patchStale = true;
        _changed();
    }

    /// <summary>
    /// Puts the plugin's interface away, for an instrument being left. The plugin itself
    /// carries on: it is still what the tracker plays.
    /// </summary>
    public void ClosePlugin()
    {
        SyncPluginState();

        Closing?.Invoke();
        PluginPanel?.Close();
    }

    /// <summary>
    /// Raised when this instrument is being left, so anything showing its plugin can put
    /// itself away. A view model reaching into a window would be worse than one event.
    /// </summary>
    public event Action? Closing;

    /// <summary>
    /// Takes the sound back out of the plugin and onto the instrument, so it is what gets
    /// written to the rack file. Called before a save rather than on every move.
    /// </summary>
    public void SyncPluginState()
    {
        if (!_patchStale || _plugin == null) return;

        _patchStale = false;
        _instrument.PluginState = _plugin.SaveState();
    }

    /// <summary>The index as the pattern prints it, two digits so the column does not jump.</summary>
    public string Number => Index.ToString("00", CultureInfo.InvariantCulture);

    /// <summary>What sort of thing it is, in one word, for the header.</summary>
    public string KindText => IsSynth ? "Synth" : IsPlugin ? "Plugin" : "Sample";

    /// <summary>
    /// The file this instrument plays, for the one kind that has one.
    /// </summary>
    /// <remarks>
    /// Empty where there is nothing to name, and the line is then not drawn at all rather than
    /// drawn saying so. A generated sound having no file is not news: the panel is covered in
    /// oscillator controls, which is the same information and better put.
    ///
    /// A plugin only, now that a machine describes its own panel. The recording behind a
    /// described machine is one of its own settings and the machine says where it wants it
    /// said, which for the Recording machine is under the picker that chose it. Said here as
    /// well it was said twice, and the host's copy was always above the whole panel, since the
    /// host hands the machine one block and cannot reach inside it. A plugin has no described
    /// panel to put it on, so that one stays.
    /// </remarks>
    public string SourceText => IsPlugin ? PluginText : "";

    /// <summary>
    /// The sample's shape, one value per pixel column, or null while it is being read. A synth
    /// never has any: there is no file to look at.
    /// </summary>
    public float[]? Peaks
    {
        get => _peaks;
        private set
        {
            _peaks = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Where the sound has got to in the whole file, as a fraction of it, or -1 for nothing
    /// playing. The same number the chop editor's cursor runs on, for the panel that shows one
    /// picture rather than pieces.
    /// </summary>
    public double Playhead
    {
        get => _playhead;
        set
        {
            if (_playhead.Equals(value)) return;

            _playhead = value;
            OnPropertyChanged();
        }
    }

    /// <inheritdoc cref="Playhead"/>
    private double _playhead = -1;

    /// <summary>What the file turned out to be, for the line under the picture.</summary>
    public string SampleText
    {
        get
        {
            if (IsSynth || IsPlugin) return "";
            if (_waveform == null) return _sampleProblem ?? "Reading the file...";

            double seconds = _waveform.SampleRate > 0
                ? (double)_waveform.TotalSamples / _waveform.SampleRate
                : 0;

            string channels = _waveform.Channels >= 2 ? "stereo" : "mono";

            return $"{seconds:0.00} s, {_waveform.SampleRate} Hz {channels}";
        }
    }

    /// <summary>Why the recording could not be read, or null while it still might be.</summary>
    private string? _sampleProblem;

    /// <summary>The service that read the picture, kept so it can be read again.</summary>
    private IWaveformService? _waveforms;

    /// <summary>Reads the picture again when the file underneath has changed.</summary>
    private void Reread()
    {
        if (_instrument.IsSynth || _instrument.IsPlugin) return;
        if (_paths.Same(_instrument.FilePath, _drawn)) return;

        _waveform = null;
        _sampleProblem = null;

        Peaks = null;

        OnPropertyChanged(nameof(SampleText));
        OnPropertyChanged(nameof(SourceText));

        ReadWaveform(_waveforms);
    }

    /// <summary>Which file the picture on show was read from.</summary>
    private string _drawn = "";

    /// <summary>
    /// Reduces the recording to peaks, off the drawing thread.
    /// </summary>
    /// <remarks>
    /// A long take takes a moment to read, and picking an instrument in the list should not wait
    /// for it, so the reading is handed off and the picture arrives when it arrives. A file that
    /// is missing or will not read says so on the line under the picture rather than throwing.
    /// </remarks>
    private void ReadWaveform(IWaveformService? waveforms)
    {
        _waveforms = waveforms;

        if (waveforms == null) return;

        string path = _instrument.FilePath;

        _drawn = path;

        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            _sampleProblem = "The file this instrument plays is missing.";
            return;
        }

        Task.Run(() =>
        {
            try
            {
                return waveforms.AnalyzeFile(path);
            }
            catch (Exception)
            {
                return null;
            }
        }).ContinueWith(read => Dispatcher.UIThread.Post(() =>
        {
            var data = read.Result;

            if (data == null)
            {
                _sampleProblem = "The file could not be read.";
                OnPropertyChanged(nameof(SampleText));
                return;
            }

            _waveform = data;
            Peaks = data.PeakData;
            OnPropertyChanged(nameof(SampleText));
        }));
    }

    /// <summary>What you have called it in this song, or on the rack.</summary>
    public string Name
    {
        get => _instrument.Name;
        set
        {
            string name = value ?? "";
            if (_instrument.Name == name) return;

            _instrument.Name = name;
            OnPropertyChanged();
            _changed();
        }
    }

    /// <summary>Past unity is makeup gain: a quiet sample or a soft patch can be pushed up.</summary>
    public const double MaxVolume = 2.0;

    /// <summary>
    /// The smallest move worth reporting on a level.
    /// </summary>
    /// <remarks>
    /// A fader dragged across its range reports hundreds of positions, and each one that got
    /// through would be an edit, a save on the clock and a step in the history. Well under what a
    /// hundredth of a decibel comes to, so nothing anybody could hear is dropped.
    /// </remarks>
    private const double SmallestLevelMove = 0.0001;

    /// <summary>How loud this instrument is before it reaches the track.</summary>
    public double Volume
    {
        get => _instrument.Volume;
        set
        {
            double clamped = Math.Clamp(double.IsNaN(value) ? 0 : value, 0, MaxVolume);
            if (Math.Abs(_instrument.Volume - clamped) < SmallestLevelMove) return;

            _instrument.Volume = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(VolumeDecibels));
            _changed();
        }
    }

    /// <summary>The same level as a fader reads it: decibels, with unity at zero.</summary>
    public double VolumeDecibels
    {
        get => _gain.ToDecibels(_instrument.Volume);
        set => Volume = _gain.ToAmplitude(value);
    }

    /// <summary>The pitch the file sounds at, which every other note is measured against.</summary>
    public double BaseNoteSemitone
    {
        get => _instrument.BaseNoteSemitone;
        set
        {
            int semitone = (int)Math.Round(Math.Clamp(value, Note.MinSemitone, Note.MaxSemitone));
            if (_instrument.BaseNoteSemitone == semitone) return;

            _instrument.BaseNoteSemitone = semitone;
            OnPropertyChanged();
            OnPropertyChanged(nameof(BaseNoteText));
            _changed();
        }
    }

    /// <summary>That pitch written the way the pattern writes it.</summary>
    public string BaseNoteText => _instrument.BaseNote.ToString();

    /// <summary>
    /// The part of the recording that plays, as fractions of the file. Fractions rather than
    /// frames so a trim or a re-record leaves the handles pointing at the same moment in the
    /// sound rather than at a stale offset.
    /// </summary>
    public double SampleStart
    {
        get => Shape.Start;
        set => SetPosition(v => Shape.Start = v, Shape.Start, value, nameof(SampleStart));
    }

    /// <inheritdoc cref="SampleStart"/>
    public double SampleEnd
    {
        get => Shape.End;
        set => SetPosition(v => Shape.End = v, Shape.End, value, nameof(SampleEnd));
    }

    /// <inheritdoc cref="SampleStart"/>
    public double LoopStart
    {
        get => Shape.LoopStart;
        set => SetPosition(v => Shape.LoopStart = v, Shape.LoopStart, value, nameof(LoopStart));
    }

    /// <inheritdoc cref="SampleStart"/>
    public double LoopEnd
    {
        get => Shape.LoopEnd;
        set => SetPosition(v => Shape.LoopEnd = v, Shape.LoopEnd, value, nameof(LoopEnd));
    }

    /// <summary>The ways a recording can loop, read off the enumeration itself.</summary>
    public SampleLoopMode[] LoopModes { get; } = Enum.GetValues<SampleLoopMode>();

    /// <summary>Which of them this instrument uses.</summary>
    /// <remarks>
    /// The old loop flag on the instrument is kept saying the same thing, so a build without loop
    /// modes still loops the instruments that should.
    /// </remarks>
    public SampleLoopMode LoopMode
    {
        get => Shape.LoopMode;
        set
        {
            if (Shape.LoopMode == value) return;

            Shape.LoopMode = value;

            _instrument.Loop = Shape.IsLooping;

            OnPropertyChanged();
            OnPropertyChanged(nameof(IsLooping));
            OnPropertyChanged(nameof(Loop));
            _changed();
        }
    }

    /// <summary>True when the loop mode is one that loops, for the picture to draw the marks.</summary>
    public bool IsLooping => Shape.IsLooping;

    /// <summary>Whether the recording plays backwards.</summary>
    public bool Reverse
    {
        get => Shape.Reverse;
        set
        {
            if (Shape.Reverse == value) return;

            Shape.Reverse = value;
            OnPropertyChanged();
            _changed();
        }
    }

    /// <summary>
    /// Whether a key played on this panel stops the note before it. Off, the notes pile up,
    /// which is what a keyboard does; on, the machine plays one thing at a time, which is what
    /// a long recording wants.
    /// </summary>
    public bool OneVoice
    {
        get => _instrument.OneVoice;
        set
        {
            if (_instrument.OneVoice == value) return;

            _instrument.OneVoice = value;
            OnPropertyChanged();
            _changed();
        }
    }

    /// <summary>The old loop flag, still on the instrument, now driven by the loop mode.</summary>
    public bool Loop => Shape.IsLooping;

    /// <summary>
    /// The window and the loop, made on first use.
    /// </summary>
    /// <remarks>
    /// Made rather than required, because an instrument written before the window existed has
    /// none, and a whole file played is the same thing as a window over the whole of it.
    /// </remarks>
    private SampleShape Shape
    {
        get
        {
            _instrument.Shape ??= new SampleShape();
            return _instrument.Shape;
        }
    }

    /// <summary>
    /// The smallest move worth reporting on one of the four handles, as a fraction of the file.
    /// </summary>
    /// <remarks>
    /// Finer than a level's, because these are fractions of a whole recording: a hundred thousandth
    /// of a five minute take is three milliseconds, which is inside what a hand can place.
    /// </remarks>
    private const double SmallestHandleMove = 0.00001;

    /// <summary>
    /// Writes one of the four positions and tells the view about all of them: moving the start
    /// past a loop point drags that point along, so the picture has to be told.
    /// </summary>
    /// <remarks>
    /// A move smaller than <see cref="SmallestHandleMove"/> is dropped, since a handle dragged
    /// across the picture reports a position per pixel and each one is an edit.
    /// </remarks>
    private void SetPosition(Action<double> assign, double current, double value, string name)
    {
        double clamped = double.IsNaN(value) ? 0 : Math.Clamp(value, 0, 1);
        if (Math.Abs(current - clamped) < SmallestHandleMove) return;

        assign(clamped);
        Shape.Clamp();

        OnPropertyChanged(name);
        OnPropertyChanged(nameof(SampleStart));
        OnPropertyChanged(nameof(SampleEnd));
        OnPropertyChanged(nameof(LoopStart));
        OnPropertyChanged(nameof(LoopEnd));

        _changed();
    }
}
