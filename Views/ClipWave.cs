using System;
using Avalonia;
using Avalonia.Media;
using JingleBox2.Rack.Controls;
using JingleBox2.Rack.Controls.Records;
using JingleBox2.ViewModels.Records;

namespace JingleBox2.Views;

/// <summary>One audio block from end to end, over the width there is: its waveform, with the beats behind it.</summary>
public sealed class ClipWave : ThemedControl
{
    /// <summary>The block, or nothing.</summary>
    public static readonly StyledProperty<LaneBlock?> BlockProperty =
        AvaloniaProperty.Register<ClipWave, LaneBlock?>(nameof(Block));

    /// <summary>How many lines a bar is.</summary>
    public static readonly StyledProperty<int> BarProperty =
        AvaloniaProperty.Register<ClipWave, int>(nameof(Bar), 16);

    /// <summary>How wide a line of the song comes out, for what is laid over it.</summary>
    public static readonly DirectProperty<ClipWave, double> LineWidthProperty =
        AvaloniaProperty.RegisterDirect<ClipWave, double>(nameof(LineWidth), wave => wave.LineWidth);

    /// <summary>What repaints it.</summary>
    static ClipWave() => AffectsRender<ClipWave>(BlockProperty, BarProperty);

    /// <inheritdoc cref="BlockProperty"/>
    public LaneBlock? Block { get => GetValue(BlockProperty); set => SetValue(BlockProperty, value); }

    /// <inheritdoc cref="BarProperty"/>
    public int Bar { get => GetValue(BarProperty); set => SetValue(BarProperty, value); }

    /// <inheritdoc cref="LineWidthProperty"/>
    public double LineWidth { get => _lineWidth; private set => SetAndRaise(LineWidthProperty, ref _lineWidth, value); }

    /// <inheritdoc cref="LineWidthProperty"/>
    private double _lineWidth = 1;

    /// <summary>Which track is which colour.</summary>
    private readonly TrackColours _colours = new();

    /// <summary>What draws the waveform.</summary>
    private readonly WavePainter _waves = new();

    /// <inheritdoc/>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == BlockProperty || change.Property == BoundsProperty)
            LineWidth = Block is { } block && Bounds.Width > 0 ? Bounds.Width / block.Block.Length : 1;
    }

    /// <summary>The beats, counted from the bars of the song, and the waveform.</summary>
    /// <param name="context">Where to draw.</param>
    public override void Render(DrawingContext context)
    {
        if (Block is not { Audio: { } audio } block || Bounds.Width <= 0) return;

        var palette = ThemePalette.From(this);
        int bar = Math.Max(1, Bar), beat = Math.Max(1, bar / 4);
        int step = LineWidth * beat >= 6 ? beat : bar;

        if (LineWidth * bar >= 6)
            for (int line = 0; line < block.Block.Length; line++)
            {
                int inSong = block.Block.Start + line;
                if (inSong % step != 0) continue;

                double x = Math.Round(line * LineWidth) + 0.5;
                context.DrawLine(new Pen(palette.RowShade(inSong % bar == 0 ? (byte)60 : (byte)24), 1), new Point(x, 0), new Point(x, Bounds.Height));
            }

        _waves.Draw(context, new SolidColorBrush(_colours.Of(block.Block.Track)), new Rect(Bounds.Size).Deflate(new Thickness(0, 4)),
            audio, 0, block.Block.Length, LineWidth);
    }
}
