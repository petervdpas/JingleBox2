using System;
using Avalonia;
using Avalonia.Media;
using JingleBox2.Rack.Controls;
using JingleBox2.Rack.Controls.Records;

namespace JingleBox2.Views;

/// <summary>
/// One upright line over the sequencer: where the song has got to, or where it starts from.
/// </summary>
/// <remarks>
/// A layer of its own, taking no clicks, since it moves many times a second and what is under it is
/// dear to draw.
/// </remarks>
public sealed class TimeMark : ThemedControl
{
    /// <summary>The line it stands on, or below nought for nowhere.</summary>
    public static readonly StyledProperty<int> LineProperty =
        AvaloniaProperty.Register<TimeMark, int>(nameof(Line), -1);

    /// <summary>How wide a line is drawn.</summary>
    public static readonly StyledProperty<double> LineWidthProperty =
        AvaloniaProperty.Register<TimeMark, double>(nameof(LineWidth), 1);

    /// <summary>How far what it stands over has been scrolled sideways, for one outside the scroll area.</summary>
    public static readonly StyledProperty<double> ScrollOffsetProperty =
        AvaloniaProperty.Register<TimeMark, double>(nameof(ScrollOffset));

    /// <summary>Whether it is where the song starts from rather than where it is.</summary>
    public static readonly StyledProperty<bool> IsMarkerProperty =
        AvaloniaProperty.Register<TimeMark, bool>(nameof(IsMarker));

    /// <summary>What repaints it, and that it takes no clicks.</summary>
    static TimeMark()
    {
        AffectsRender<TimeMark>(LineProperty, LineWidthProperty, ScrollOffsetProperty, IsMarkerProperty);
        IsHitTestVisibleProperty.OverrideDefaultValue<TimeMark>(false);
        ClipToBoundsProperty.OverrideDefaultValue<TimeMark>(true);
    }

    /// <inheritdoc cref="LineProperty"/>
    public int Line { get => GetValue(LineProperty); set => SetValue(LineProperty, value); }

    /// <inheritdoc cref="LineWidthProperty"/>
    public double LineWidth { get => GetValue(LineWidthProperty); set => SetValue(LineWidthProperty, value); }

    /// <inheritdoc cref="ScrollOffsetProperty"/>
    public double ScrollOffset { get => GetValue(ScrollOffsetProperty); set => SetValue(ScrollOffsetProperty, value); }

    /// <inheritdoc cref="IsMarkerProperty"/>
    public bool IsMarker { get => GetValue(IsMarkerProperty); set => SetValue(IsMarkerProperty, value); }

    /// <summary>The line: the theme's accent for where it starts, its lettering for where it is.</summary>
    /// <param name="context">Where to draw.</param>
    public override void Render(DrawingContext context)
    {
        if (Line < 0) return;

        var palette = ThemePalette.From(this);
        double x = Math.Round(Line * LineWidth - ScrollOffset) + 0.5;

        context.DrawLine(new Pen(IsMarker ? palette.AccentBrush : palette.TextBrush, IsMarker ? 1 : 1.5),
            new Point(x, 0), new Point(x, Bounds.Height));
    }
}
