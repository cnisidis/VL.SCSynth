namespace SCSynth.Nodes;

/// <summary>Where a node is in its life.</summary>
public enum NodeState
{
    /// <summary>Sent to the server, which has not confirmed it yet.</summary>
    Starting,
    /// <summary>Running.</summary>
    Running,
    /// <summary>Paused, by <see cref="Node.Pause"/> or by the synth itself (done action 1).</summary>
    Paused,
    /// <summary>Gone: freed, ended by itself, or refused by the server.</summary>
    Ended,
}

/// <summary>A node on the server: a <see cref="Synth"/>, a <see cref="Group"/> or a <see cref="Slot"/>.</summary>
/// <remarks>Commands for a node that has ended do nothing, because a synth can end by itself at any moment.</remarks>
public abstract class Node
{
    private protected Node(Server server, Group? parent)
    {
        Server = server;
        Parent = parent;
        Id = server.Register(this);
    }

    /// <summary>The server it runs on.</summary>
    public Server Server { get; }

    /// <summary>Its number on the server. It never changes.</summary>
    public int Id { get; }

    /// <summary>The group it is in. Null for <see cref="Server.Root"/>, and for a synth that is in a slot.</summary>
    public Group? Parent { get; private set; }

    internal void MoveTo(Group parent) => Parent = parent;

    /// <summary>Where it is in its life.</summary>
    public NodeState State { get; private protected set; }

    /// <summary>It has ended. Raised once, on a background thread.</summary>
    public event Action<Node>? Ended;

    /// <summary>It was paused. Raised on a background thread.</summary>
    public event Action<Node>? Paused;

    /// <summary>Sets a control. For a group or slot, of all synths inside.</summary>
    public virtual void Set(string control, float value)
    {
        lock (Server.Gate)
        {
            if (State == NodeState.Ended)
                return;
            Server.Command("/n_set").Add(Id).Add(control).Add(value);
            Server.EndCommand();
        }
    }

    /// <summary>Sets the values of an array control. For a group or slot, of all synths inside.</summary>
    public virtual void Set(string control, ReadOnlySpan<float> values)
    {
        lock (Server.Gate)
        {
            if (State == NodeState.Ended)
                return;
            var command = Server.Command("/n_setn").Add(Id).Add(control).Add(values.Length);
            foreach (var value in values)
                command.Add(value);
            Server.EndCommand();
        }
    }

    /// <summary>
    /// Lets a control follow a bus. An array control follows as many channels as the bus has. For a group or slot, of all
    /// synths inside.
    /// </summary>
    /// <param name="control">The control.</param>
    /// <param name="bus">The bus. An <see cref="AudioBus"/> needs a control for audio (an a_ argument) to be exact to the sample.</param>
    public virtual void Map(string control, Bus bus)
    {
        lock (Server.Gate)
        {
            if (State == NodeState.Ended)
                return;
            Server.Command(bus is AudioBus ? "/n_mapan" : "/n_mapn").Add(Id).Add(control).Add(bus.Index).Add(bus.Channels);
            Server.EndCommand();
        }
    }

    /// <summary>Ends <see cref="Map"/>. The control keeps the last value it had been set to.</summary>
    /// <param name="control">The control.</param>
    /// <param name="channels">How many values of an array control.</param>
    public virtual void Unmap(string control, int channels = 1)
    {
        lock (Server.Gate)
        {
            if (State == NodeState.Ended)
                return;
            Server.Command("/n_mapn").Add(Id).Add(control).Add(-1).Add(channels);
            Server.EndCommand();
        }
    }

    /// <summary>Stops calculating it, and keeps it.</summary>
    public void Pause() => Run(false);

    /// <summary>Goes on after a pause.</summary>
    public void Resume() => Run(true);

    /// <summary>Removes it at once, with everything inside. This can click; see <see cref="Synth.Release"/>.</summary>
    public void Free()
    {
        lock (Server.Gate)
        {
            IsFreed = true;
            Parent?.Remove(this);
            if (State == NodeState.Ended)
                return;
            Server.Command("/n_free").Add(Id);
            Server.EndCommand();
        }
    }

    void Run(bool run)
    {
        lock (Server.Gate)
        {
            if (State == NodeState.Ended)
                return;
            Server.Command("/n_run").Add(Id).Add(run ? 1 : 0);
            Server.EndCommand();
        }
    }

    // Whether it, or a group around it, was freed by this program.
    internal bool IsFreed { get; private set; }

    internal bool IsInsideFreed => IsFreed || Parent is { IsInsideFreed: true };

    // Both are called with the lock held, and return what to raise once it is released.

    internal virtual Action? Handle(string message)
    {
        switch (message)
        {
            case "/n_go" or "/n_on":
                State = NodeState.Running;
                return null;
            case "/n_off":
                State = NodeState.Paused;
                return () => Paused?.Invoke(this);
            case "/n_end":
                return End();
            default:
                return null;
        }
    }

    internal virtual Action? End()
    {
        if (State == NodeState.Ended)
            return null;
        State = NodeState.Ended;
        Server.Unregister(this);
        return () => Ended?.Invoke(this);
    }

    /// <inheritdoc/>
    public override string ToString() => $"{GetType().Name} {Id} ({State})";
}
