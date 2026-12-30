using System;
using JingleBox2.Audio.Interfaces;

namespace JingleBox2.Audio;

/// <inheritdoc/>
/// <remarks>A ring under one lock, held for the length of a copy and nothing else.</remarks>
public sealed class MonitorQueue : IMonitorQueue
{
    /// <summary>Held while samples are copied in or out.</summary>
    private readonly object _lock = new();

    /// <summary>The ring.</summary>
    private float[] _ring = Array.Empty<float>();

    /// <summary>Where the oldest sample is.</summary>
    private int _head;

    /// <summary>How many are waiting.</summary>
    private int _held;

    /// <summary>How many may wait before more is refused.</summary>
    private int _most;

    /// <inheritdoc/>
    public int Held
    {
        get { lock (_lock) return _held; }
    }

    /// <inheritdoc/>
    public void Fresh(int most)
    {
        lock (_lock)
        {
            _most = Math.Max(0, most);
            _head = _held = 0;

            if (_ring.Length < _most * 2) _ring = new float[_most * 2];
        }
    }

    /// <inheritdoc/>
    public bool Put(float[] from, int samples)
    {
        samples = Math.Min(samples, from?.Length ?? 0);

        if (samples <= 0) return true;

        lock (_lock)
        {
            if (_held > _most) return false;

            if (_held + samples > _ring.Length) Grow(_held + samples);

            int at = (_head + _held) % _ring.Length;
            int first = Math.Min(samples, _ring.Length - at);

            Array.Copy(from!, 0, _ring, at, first);
            Array.Copy(from!, first, _ring, 0, samples - first);

            _held += samples;

            return true;
        }
    }

    /// <summary>Makes room for a block longer than anything the ring was made for.</summary>
    /// <param name="samples">How many it has to hold.</param>
    private void Grow(int samples)
    {
        var larger = new float[samples];
        int first = Math.Min(_held, _ring.Length - _head);

        Array.Copy(_ring, _head, larger, 0, first);
        Array.Copy(_ring, 0, larger, first, _held - first);

        _ring = larger;
        _head = 0;
    }

    /// <inheritdoc/>
    public bool Take(Span<float> into)
    {
        lock (_lock)
        {
            if (_held < into.Length || into.Length == 0)
            {
                into.Clear();

                return false;
            }

            int first = Math.Min(into.Length, _ring.Length - _head);

            _ring.AsSpan(_head, first).CopyTo(into);
            _ring.AsSpan(0, into.Length - first).CopyTo(into[first..]);

            _head = (_head + into.Length) % _ring.Length;
            _held -= into.Length;

            return true;
        }
    }
}
