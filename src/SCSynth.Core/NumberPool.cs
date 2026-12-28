namespace SCSynth;

/// <summary>Hands out runs of neighbouring numbers, for buses and buffers. Always the lowest that are free.</summary>
internal sealed class NumberPool(string what, int first, int count)
{
    readonly List<(int Start, int Count)> _used = []; // in order

    public int Take(int length)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(length, 1);
        lock (_used)
        {
            int start = first, at = 0;
            while (at < _used.Count && _used[at].Start - start < length)
            {
                start = _used[at].Start + _used[at].Count;
                at++;
            }
            if (start + length > first + count)
                throw new ScException($"No {length} {what} free. This program has {count}. See ServerOptions for more.");
            _used.Insert(at, (start, length));
            return start;
        }
    }

    public void Return(int start)
    {
        lock (_used)
            _used.RemoveAll(r => r.Start == start);
    }
}
