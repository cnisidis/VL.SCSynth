using SCSynth.SynthDefs;

namespace SCSynth.Nodes;

/// <summary>A synth: one sounding copy of a <see cref="SynthDef"/>.</summary>
public sealed class Synth : Node
{
    readonly Slot? _slot;
    readonly int _target;
    // Kept until the server has confirmed the synth, in case its slot has to send it again.
    List<Setting>? _settings;
    bool _release;

    internal Synth(Server server, Group? parent, Slot? slot, SynthDef def, List<Setting> settings)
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
        _settings = settings;
        Send();
    }

    internal static List<Setting> ToSettings(ReadOnlySpan<(string Control, float Value)> values)
    {
        var settings = new List<Setting>(values.Length);
        foreach (var (control, value) in values)
            settings.Add(new(control, [value]));
        return settings;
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
                _settings?.Add(new(control, [value]));
            base.Set(control, value);
        }
    }

    /// <inheritdoc/>
    public override void Set(string control, ReadOnlySpan<float> values)
    {
        lock (Server.Gate)
        {
            if (State == NodeState.Starting)
                _settings?.Add(new(control, values.ToArray()));
            base.Set(control, values);
        }
    }

    /// <inheritdoc/>
    public override void Map(string control, Bus bus)
    {
        lock (Server.Gate)
        {
            if (State == NodeState.Starting)
                _settings?.Add(new(control, [], bus));
            base.Map(control, bus);
        }
    }

    /// <inheritdoc/>
    public override void Unmap(string control, int channels = 1)
    {
        lock (Server.Gate)
        {
            if (State == NodeState.Starting)
                _settings?.RemoveAll(s => s.Control == control && s.Bus is not null);
            base.Unmap(control, channels);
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
        // Single values go along with the synth, up to the first setting that needs a command of its own.
        int i = 0;
        for (; i < _settings!.Count && _settings[i] is { Bus: null, Values.Length: 1 } setting; i++)
            command.Add(setting.Control).Add(setting.Values[0]);
        Server.EndCommand();
        for (; i < _settings.Count; i++)
        {
            var (control, values, bus) = _settings[i];
            if (bus is not null)
                base.Map(control, bus);
            else
                base.Set(control, values);
        }
    }
}

/// <summary>What a control is set to: its values, or a bus that it follows.</summary>
internal readonly record struct Setting(string Control, float[] Values, Bus? Bus = null);
