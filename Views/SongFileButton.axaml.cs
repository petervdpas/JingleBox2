using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using JingleBox2.ViewModels;

namespace JingleBox2.Views;

/// <summary>
/// The one button that holds what is done with the song as a file: new, open, save and the rest.
/// </summary>
/// <remarks>
/// On the TRACKER page and on the SEQUENCER page, over the one <see cref="TrackerViewModel"/>
/// both of them are about, so the two cannot come to offer different things.
/// </remarks>
public partial class SongFileButton : UserControl
{
    /// <summary>Backing property for <see cref="Opens"/>.</summary>
    public static readonly StyledProperty<PlacementMode> OpensProperty =
        AvaloniaProperty.Register<SongFileButton, PlacementMode>(nameof(Opens), PlacementMode.BottomEdgeAlignedRight);

    /// <summary>Which side of the button the menu opens on, since one bar is at the top of its page and one at the foot.</summary>
    public PlacementMode Opens
    {
        get => GetValue(OpensProperty);
        set => SetValue(OpensProperty, value);
    }

    /// <summary>Builds the button.</summary>
    public SongFileButton()
    {
        InitializeComponent();

        Place();
    }

    /// <summary>Tells the menu which side to open on.</summary>
    private void Place()
    {
        if (Cap.Flyout is MenuFlyout menu) menu.Placement = Opens;
    }

    /// <inheritdoc/>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == OpensProperty) Place();
    }

    /// <summary>
    /// Writes the open song somewhere of the user's choosing, with its recordings inside it.
    /// </summary>
    /// <remarks>
    /// Somewhere of their choosing, and never the songs folder, because this is not a save. It
    /// is the copy that leaves: an archive, or a file going to somebody who has none of your
    /// takes. The song being worked on is untouched by it.
    /// </remarks>
    private async void Pack_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not TrackerViewModel tracker) return;

        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage == null) return;

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Pack song",
            SuggestedFileName = tracker.SongName,
            DefaultExtension = "jibx",
            FileTypeChoices = new[] { PackedSong }
        });

        string? path = file?.TryGetLocalPath();

        if (path != null) tracker.Pack(path);
    }

    /// <summary>What a song looks like on disc once it has left here.</summary>
    private static readonly FilePickerFileType PackedSong = new("Song")
    {
        Patterns = new[] { "*.jibx" }
    };
}
