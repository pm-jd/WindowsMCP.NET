using System.Text;

namespace WindowsMcpNet.Tools;

/// <summary>
/// Collects streamed output lines and keeps only the first and the last characters within a budget,
/// so memory stays bounded however long the stream runs, and the end of a long log (where the error
/// usually is) survives. Not thread-safe: one buffer per stream, fed by that stream's event.
/// </summary>
public sealed class HeadTailBuffer
{
    private readonly int _headMax;
    private readonly int _tailMax;
    private readonly StringBuilder _head = new();
    private readonly StringBuilder _tail = new();

    public HeadTailBuffer(int maxChars)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxChars, 2);
        _headMax = maxChars / 2;
        _tailMax = maxChars - _headMax;
    }

    /// <summary>Characters received so far, kept or not.</summary>
    public long TotalChars { get; private set; }

    public void AppendLine(string line)
    {
        var s = line + "\n";
        TotalChars += s.Length;

        var room = _headMax - _head.Length;
        if (room > 0)
        {
            if (s.Length <= room)
            {
                _head.Append(s);
                return;
            }
            if (char.IsHighSurrogate(s[room - 1]))
                room--; // never split a surrogate pair at the end of the head
            _head.Append(s, 0, room);
            s = s[room..];
        }

        _tail.Append(s);
        // Trim in batches: only once the tail holds twice its budget, so each character is moved O(1) times.
        if (_tail.Length > 2 * _tailMax)
            _tail.Remove(0, _tail.Length - _tailMax);
    }

    public override string ToString() => ToString(_headMax + _tailMax);

    /// <summary>The kept text cut to at most <paramref name="budget"/> characters (half head, rest tail),
    /// with <see cref="ToolHelpers.OmissionMarker"/> where characters were left out.</summary>
    public string ToString(int budget)
    {
        // Nothing dropped yet: head and tail are the whole text.
        if (TotalChars == _head.Length + _tail.Length)
            return ToolHelpers.KeepHeadAndTail(_head.ToString() + _tail, budget);

        // Characters were dropped only after the tail was trimmed, so the head is full and the tail
        // holds at least its budget.
        var headTake = Math.Min(_head.Length, budget / 2);
        if (headTake > 0 && char.IsHighSurrogate(_head[headTake - 1]))
            headTake--;
        var tailTake = Math.Min(_tail.Length, budget - headTake);
        var tailStart = _tail.Length - tailTake;
        if (tailTake > 0 && char.IsLowSurrogate(_tail[tailStart]))
        {
            tailStart++;
            tailTake--;
        }

        var omitted = TotalChars - headTake - tailTake;
        return _head.ToString(0, headTake) + ToolHelpers.OmissionMarker(omitted) + _tail.ToString(tailStart, tailTake);
    }
}
