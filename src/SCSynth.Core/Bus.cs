namespace SCSynth;

/// <summary>One or more neighbouring channels on the server that carry signals between synths.</summary>
/// <remarks>It can be used as the value of a control: <c>AddSynth(def, ("out", bus))</c>.</remarks>
public abstract class Bus
{
    NumberPool? _pool;

    private protected Bus(Server server, NumberPool? pool, int index, int channels)
    {
        Server = server;
        Index = index;
        Channels = channels;
        _pool = pool;
    }

    /// <summary>The server it is on.</summary>
    public Server Server { get; }

    /// <summary>The number of its first channel.</summary>
    public int Index { get; }

    /// <summary>How many channels it has.</summary>
    public int Channels { get; }

    /// <summary>Gives its channels back, so that they can be allocated again. Stop the synths that use them before.</summary>
    public void Free() => Interlocked.Exchange(ref _pool, null)?.Return(Index);

    /// <summary>The number of its first channel, as the value of a control.</summary>
    public static implicit operator float(Bus bus) => bus.Index;

    /// <inheritdoc/>
    public override string ToString() => $"{GetType().Name} {Index} ({Channels} channels)";
}

/// <summary>A bus with audio signals.</summary>
public sealed class AudioBus : Bus
{
    internal AudioBus(Server server, NumberPool? pool, int index, int channels) : base(server, pool, index, channels) { }
}

/// <summary>A bus with control signals: one value per block. Its values can also be set and read from here.</summary>
public sealed class ControlBus : Bus
{
    internal ControlBus(Server server, NumberPool pool, int index, int channels) : base(server, pool, index, channels) { }

    /// <summary>Sets the value of a channel.</summary>
    public void Set(float value, int channel = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(channel);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(channel, Channels);
        lock (Server.Gate)
        {
            Server.Command("/c_set").Add(Index + channel).Add(value);
            Server.EndCommand();
        }
    }

    /// <summary>Sets the values of the first channels.</summary>
    public void Set(ReadOnlySpan<float> values)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(values.Length, Channels);
        lock (Server.Gate)
        {
            var command = Server.Command("/c_setn").Add(Index).Add(values.Length);
            foreach (var value in values)
                command.Add(value);
            Server.EndCommand();
        }
    }

    /// <summary>Reads the current values of all channels.</summary>
    public async Task<float[]> GetAsync(CancellationToken cancel = default)
    {
        var reply = await Server.AskAsync("/c_getn", w => w.Add(Index).Add(Channels),
            r => r.Address == "/c_setn" && r.Int(0) == Index && r.Int(1) == Channels, cancel).ConfigureAwait(false);
        return Enumerable.Range(0, Channels).Select(i => (float)reply.Number(2 + i)).ToArray();
    }
}
