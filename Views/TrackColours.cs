using System;
using Avalonia.Media;

namespace JingleBox2.Views;

/// <summary>
/// The colour each track has on the sequencer: its header, its blocks and its notes.
/// </summary>
/// <remarks>
/// By place and nothing stored, so a song looks the same wherever it is opened. Ten, chosen to be
/// told apart next to each other on a dark page and a light one, and coming round after that.
/// </remarks>
public sealed class TrackColours
{
    /// <summary>The colours, by track.</summary>
    private static readonly Color[] Colours =
    {
        Color.FromRgb(0x4F, 0x9D, 0xF7), Color.FromRgb(0xF2, 0x8B, 0x3C), Color.FromRgb(0x4C, 0xC3, 0x8A),
        Color.FromRgb(0xE4, 0x5F, 0x7B), Color.FromRgb(0xA9, 0x7B, 0xF0), Color.FromRgb(0xE3, 0xBE, 0x3F),
        Color.FromRgb(0x3F, 0xBF, 0xCB), Color.FromRgb(0xD8, 0x6F, 0xCF), Color.FromRgb(0x9C, 0xC2, 0x45),
        Color.FromRgb(0xC9, 0x93, 0x6B)
    };

    /// <summary>The colour of a track.</summary>
    /// <param name="track">The track, counted from nought.</param>
    public Color Of(int track) => Colours[Math.Max(0, track) % Colours.Length];
}
