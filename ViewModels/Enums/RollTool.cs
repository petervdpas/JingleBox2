namespace JingleBox2.ViewModels.Enums;

/// <summary>What a press on the piano roll does.</summary>
public enum RollTool
{
    /// <summary>Picks, moves and stretches notes, and frames several over an empty place.</summary>
    Select,

    /// <summary>The same on a note, and puts a new one down on an empty place.</summary>
    Draw,

    /// <summary>Takes out every note the pointer passes over.</summary>
    Erase
}
