using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using JingleBox2.Rack.Controls;
using JingleBox2.Rack.Controls.Records;
using JingleBox2.ViewModels;

namespace JingleBox2.Views;

/// <summary>
/// One track at the left of the sequencer's blocks: its colour, its number, what plays it, mute,
/// solo, level and meter.
/// </summary>
/// <remarks>
/// It draws the plate and the lettering itself and lays the four working parts out on it, so it is
/// always exactly as tall as the track beside it. The parts are bound to the mixer's own strip, so
/// a mute pressed here is the mute on the mixer.
///
/// The meter is a control of its own on top, since it moves many times a second and the plate does not.
/// </remarks>
public sealed class TrackHeader : ThemedControl
{
    /// <summary>How wide the colour down the left is.</summary>
    private const double Stripe = 6;

    /// <summary>How far in the rest of it starts.</summary>
    private const double Inset = 14;

    /// <summary>How tall the row with the name is.</summary>
    private const double NameRow = 27;

    /// <summary>How wide a mute or solo cap is, and how tall.</summary>
    private const double CapWide = 24, CapTall = 18;

    /// <summary>How wide the meter is.</summary>
    private const double MeterWide = 10;

    /// <summary>Whether this is the track being worked on.</summary>
    public static readonly StyledProperty<bool> IsSelectedProperty =
        AvaloniaProperty.Register<TrackHeader, bool>(nameof(IsSelected));

    /// <summary>What plays the track, or empty.</summary>
    public static readonly StyledProperty<string?> InstrumentProperty =
        AvaloniaProperty.Register<TrackHeader, string?>(nameof(Instrument));

    /// <summary>The track's number as the mixer says it.</summary>
    public static readonly StyledProperty<string?> LabelProperty =
        AvaloniaProperty.Register<TrackHeader, string?>(nameof(Label));

    /// <summary>What repaints it, and that it draws nothing outside itself.</summary>
    static TrackHeader()
    {
        AffectsRender<TrackHeader>(IsSelectedProperty, InstrumentProperty, LabelProperty);
        ClipToBoundsProperty.OverrideDefaultValue<TrackHeader>(true);
    }

    /// <inheritdoc cref="IsSelectedProperty"/>
    public bool IsSelected { get => GetValue(IsSelectedProperty); set => SetValue(IsSelectedProperty, value); }

    /// <inheritdoc cref="InstrumentProperty"/>
    public string? Instrument { get => GetValue(InstrumentProperty); set => SetValue(InstrumentProperty, value); }

    /// <inheritdoc cref="LabelProperty"/>
    public string? Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }

    /// <summary>The track was pressed, anywhere on it.</summary>
    public event EventHandler? Picked;

    /// <summary>What plays it was pressed.</summary>
    public event EventHandler? InstrumentPressed;

    /// <summary>Which track is which colour.</summary>
    private readonly TrackColours _colours = new();

    /// <summary>The mute cap.</summary>
    private readonly PushButton _mute = Cap("M", "Mute this track");

    /// <summary>The solo cap.</summary>
    private readonly PushButton _solo = Cap("S", "Solo: while any track is soloed, the others are silent");

    /// <summary>The track's level.</summary>
    private readonly LevelSlider _level = new();

    /// <summary>What it is putting out.</summary>
    private readonly LevelMeter _meter = new() { Stereo = true, ShowClip = false };

    /// <summary>Whether the pointer is over the name, which lights it.</summary>
    private bool _overName;

    /// <summary>The pointer over the name.</summary>
    private static readonly Cursor OverName = new(StandardCursorType.Hand);

    /// <summary>Puts the parts on it and binds them to the strip it is given.</summary>
    public TrackHeader()
    {
        ToolTip.SetTip(_level, "How loud this track is. Double click for 0 dB.");

        foreach (Control part in new Control[] { _mute, _solo, _level, _meter })
        {
            LogicalChildren.Add(part);
            VisualChildren.Add(part);
        }

        Bind(IsSelectedProperty, new Binding(nameof(TrackStripViewModel.IsSelected)));
        Bind(InstrumentProperty, new Binding(nameof(TrackStripViewModel.InstrumentName)));
        Bind(LabelProperty, new Binding(nameof(TrackStripViewModel.Label)));

        _mute.Bind(PushButton.IsCheckedProperty, new Binding(nameof(TrackStripViewModel.Mute)) { Mode = BindingMode.TwoWay });
        _solo.Bind(PushButton.IsCheckedProperty, new Binding(nameof(TrackStripViewModel.Solo)) { Mode = BindingMode.TwoWay });
        _level.Bind(LevelSlider.ValueProperty, new Binding(nameof(TrackStripViewModel.VolumeDecibels)) { Mode = BindingMode.TwoWay });
        _meter.Bind(LevelMeter.LeftProperty, new Binding(nameof(TrackStripViewModel.Left)));
        _meter.Bind(LevelMeter.RightProperty, new Binding(nameof(TrackStripViewModel.Right)));

        _mute.Bind(Pointable.OffersProperty, new Binding(nameof(TrackStripViewModel.MuteLink)));
        _solo.Bind(Pointable.OffersProperty, new Binding(nameof(TrackStripViewModel.SoloLink)));
        _level.Bind(Pointable.OffersProperty, new Binding(nameof(TrackStripViewModel.LevelLink)));
    }

    /// <summary>A cap that stays down.</summary>
    private static PushButton Cap(string letter, string tip)
    {
        var cap = new PushButton { CapText = letter, IsLatching = true, CapWidth = CapWide, CapHeight = CapTall, FontSize = 11 };

        ToolTip.SetTip(cap, tip);

        return cap;
    }

    /// <summary>Where the name is.</summary>
    private Rect NameArea => new(Inset + 38, 3, Math.Max(0, Bounds.Width - Inset - 38 - MeterWide - 14), NameRow - 5);

    /// <inheritdoc/>
    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var part in VisualChildren) (part as Control)?.Measure(Size.Infinity);

        return new Size(0, SongLanes.LaneHeight);
    }

    /// <inheritdoc/>
    protected override Size ArrangeOverride(Size finalSize)
    {
        double y = NameRow, right = finalSize.Width - MeterWide - 6;
        double wide = _mute.DesiredSize.Width, tall = _mute.DesiredSize.Height;

        _mute.Arrange(new Rect(Inset, y, wide, tall));
        _solo.Arrange(new Rect(Inset + wide + 4, y, wide, tall));

        double from = Inset + 2 * wide + 12;

        _level.Arrange(new Rect(from, y + (tall - CapTall) / 2, Math.Max(0, right - 8 - from), CapTall));
        _meter.Arrange(new Rect(right, 4, MeterWide, finalSize.Height - 9));

        return finalSize;
    }

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        Picked?.Invoke(this, EventArgs.Empty);

        if (NameArea.Contains(e.GetPosition(this))) InstrumentPressed?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc/>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        Over(NameArea.Contains(e.GetPosition(this)));
    }

    /// <inheritdoc/>
    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);

        Over(false);
    }

    /// <summary>Lights the name or lets it be.</summary>
    private void Over(bool name)
    {
        if (_overName == name) return;

        _overName = name;
        Cursor = name ? OverName : null;
        InvalidateVisual();
    }

    /// <summary>The plate, the colour, the number and the name with a mark that says it opens.</summary>
    /// <param name="context">Where to draw.</param>
    public override void Render(DrawingContext context)
    {
        var palette = ThemePalette.From(this);
        var all = new Rect(Bounds.Size);
        int track = (DataContext as TrackStripViewModel)?.Track ?? 0;

        context.FillRectangle(Brushes.Transparent, all);
        context.FillRectangle(IsSelected ? palette.AccentTint(40) : palette.RowShade(8), all);
        context.FillRectangle(new SolidColorBrush(_colours.Of(track)), new Rect(0, 0, Stripe, Bounds.Height - 1));
        context.DrawLine(new Pen(new SolidColorBrush(ThemePalette.Alpha(palette.Muted, 0x38)), 1),
            new Point(0, Bounds.Height - 0.5), new Point(Bounds.Width, Bounds.Height - 0.5));

        var name = NameArea;
        var number = Said(Label ?? "", 11, palette.MutedBrush, 40);

        context.DrawText(number, new Point(Inset, name.Center.Y - number.Height / 2));

        context.DrawRectangle(palette.RowShade(_overName ? (byte)40 : (byte)16), null, name, 3, 3);

        bool silent = string.IsNullOrEmpty(Instrument);
        var said = Said(silent ? "Choose an instrument" : Instrument!, 12, silent ? palette.MutedBrush : palette.TextBrush, name.Width - 24);

        context.DrawText(said, new Point(name.X + 6, name.Center.Y - said.Height / 2));

        var pen = new Pen(palette.MutedBrush, 1.5);
        var tip = new Point(name.Right - 9, name.Center.Y + 2);

        context.DrawLine(pen, tip + new Point(-4, -4), tip);
        context.DrawLine(pen, tip, tip + new Point(4, -4));
    }

    /// <summary>One line of lettering, cut off where there is no more room.</summary>
    private static FormattedText Said(string words, double size, IBrush ink, double room) =>
        new(words, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, size, ink)
        {
            MaxTextWidth = Math.Max(1, room), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis
        };
}
