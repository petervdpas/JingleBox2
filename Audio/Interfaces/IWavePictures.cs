using System;
using JingleBox2.Audio.Records;

namespace JingleBox2.Audio.Interfaces;

/// <summary>Pictures of recordings, read once and away from the thread that draws.</summary>
public interface IWavePictures
{
    /// <summary>A recording's picture, or nothing while it is being read or where it cannot be.</summary>
    /// <param name="filePath">The recording.</param>
    WavePicture? Of(string filePath);

    /// <summary>Forgets a recording that was edited, so it is read again.</summary>
    /// <param name="filePath">The recording.</param>
    void Forget(string filePath);

    /// <summary>A picture that was asked for is there. Raised on whichever thread read it.</summary>
    event Action? Ready;
}
