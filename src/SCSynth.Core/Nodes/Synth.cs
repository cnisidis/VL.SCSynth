using SCSynth.SynthDefs;

namespace SCSynth.Nodes;

/// <summary>A synth: one sounding copy of a <see cref="SynthDef"/>.</summary>
public sealed class Synth : Node
{
    readonly Slot? _slot;
    readonly int _target;
    // Kept until the server has confirmed the synth, in case its slot has to send it again.
    List<(string Control, float[] Values)>? _settings = [];
    bool _release;

    internal Synth(Server server, Group? parent, Slot? slot, SynthDef def, ReadOnlySpan<(string Control, float Value)> values)
        : base(server, parent)
    {
        if (!server.IsLoaded(def))
        {
            server.Unregister(this);
            throw new InvalidOperationException($"SynthDef '{def.Name}' is not on the server. Load it first.");
        }
        Def = def;
        _slot = slot;
        _target = slot?.Id ?? parent!.Id;
        foreach (var (control, value) in values)
            _settings.Add((control, [value]));
        Send();
    }

    /// <summary>What it was made from.</summary>
    public SynthDef Def { get; }

    /// <summary>Sets a control.</summary>
    public float this[string control]
    {
        set => Set(control, value);
    }

    internal int Attempt { get; private set; }

    /// <inheritdoc/>
    public override void Set(string control, float value)
    {
        lock (Server.Gate)
        {
            if (State == NodeState.Starting)
                _settings?.Add((control, [value]));
            base.Set(control, value);
        }
    }

    /// <inheritdoc/>
    public override void Set(string control, ReadOnlySpan<float> values)
    {
        lock (Server.Gate)
        {
            if (State == NodeState.Starting)
                _settings?.Add((control, values.ToArray()));
            base.Set(control, values);
        }
    }

    /// <summary>
    /// Lets it end: sets its control "gate" to 0, so that its envelope can fade it out. Without such a control it is freed at once.
    /// </summary>
    public void Release()
    {
        lock (Server.Gate)
        {
            // An envelope whose gate closes before it has opened never ends. So this waits until the synth runs.
            if (State == NodeState.Starting)
                _release = true;
            // An envelope stands still while the synth is paused.
            else if (State != NodeState.Paused && Def.FindControl("gate") is not null)
                Set("gate", 0);
            else
                Free();
        }
    }

    // The slot was gone when this synth arrived there. The slot exists again now.
    internal Action? SendAgain()
    {
        if (IsFreed)
            return End();
        Send();
        return null;
    }

    internal override Action? Handle(string message)
    {
        var raise = base.Handle(message);
        if (message == "/n_go")
        {
            _settings = null;
            if (_release)
                Release();
        }
        return raise;
    }

    internal override Action? End()
    {
        _slot?.Remove(this);
        return base.End();
    }

    void Send()
    {
        Attempt++;
        using var together = Server.Bundle();
        const int toTail = 1;
        var command = Server.Command("/s_new").Add(Def.Name).Add(Id).Add(toTail).Add(_target);
        foreach (var (control, values) in _settings!)
            if (values.Length == 1)
                command.Add(control).Add(values[0]);
        Server.EndCommand();
        foreach (var (control, values) in _settings)
            if (values.Length != 1)
                base.Set(control, values);
    }
}
