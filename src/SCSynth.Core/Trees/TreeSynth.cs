using SCSynth.Nodes;
using SCSynth.SynthDefs;

namespace SCSynth.Trees;

/// <summary>
/// A place for synths of one SynthDef in a tree. <see cref="Play"/> starts a new synth each time; <see cref="Hold"/> keeps one
/// running.
/// </summary>
public sealed class TreeSynth : TreeItem
{
    readonly List<Value> _values = [];
    readonly List<string> _triggers = [];
    SynthDef _def;
    // The last played one is live too, like a voice under the fingers. Older ones ring out as they are.
    Synth? _held, _newest;
    bool _hold, _defChanged, _valuesChanged, _release;
    int _maxSynths;
    int _plays;

    /// <summary>Makes an item that plays nothing yet.</summary>
    /// <param name="def">What to play. The tree loads it if needed.</param>
    /// <param name="maxSynths">How many synths can sound at the same time; the oldest gives way to a new one.</param>
    public TreeSynth(SynthDef def, int maxSynths = 32)
    {
        _def = def;
        MaxSynths = maxSynths;
    }

    /// <summary>How many synths can sound at the same time; the oldest gives way to a new one.</summary>
    public int MaxSynths
    {
        get => _maxSynths;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            _maxSynths = value;
        }
    }

    /// <summary>What to play. With another one, a held synth is released and started again; played ones go on.</summary>
    public SynthDef Def
    {
        get => _def;
        set
        {
            _defChanged |= _def != value;
            _def = value;
        }
    }

    /// <summary>
    /// Keeps one synth running, for effects and drones. Switched off, the synth is released: its gate closes if it has one,
    /// otherwise it is freed.
    /// </summary>
    public bool Hold
    {
        get => _hold;
        set
        {
            _hold = value;
            if (!value)
                HasEnded = false;
        }
    }

    /// <summary>The last played synth follows the values. If off, played synths keep those they started with.</summary>
    public bool LastFollows { get; set; } = true;

    /// <summary>The held synth has ended by itself. It starts again when <see cref="Hold"/> is switched off and on.</summary>
    public bool HasEnded { get; private set; }

    /// <summary>
    /// Starts a new synth in the next update, with the values set until then. It ends by itself, by the done action of its
    /// SynthDef. A synth asked for while the server doesn't run or the SynthDef is not loaded yet is left out.
    /// </summary>
    public void Play() => _plays++;

    /// <summary>
    /// Lets all played synths end in the next update, before new ones start. Needed for SynthDefs with a gate, whose synths
    /// sound until then.
    /// </summary>
    public void Release() => _release = true;

    /// <summary>Sends 1 to a trigger control (a t_ argument) of the synths that follow, see <see cref="Set(string, float)"/>. It falls back to 0 by itself.</summary>
    public void Trigger(string control)
    {
        if (!_triggers.Contains(control))
            _triggers.Add(control);
    }

    /// <summary>
    /// Sets a control. The held synth follows, and so does the last played one if <see cref="LastFollows"/> is on. Older ones
    /// keep their values, and new ones start with this one.
    /// </summary>
    public void Set(string control, float value) => Set(control, [value]);

    /// <summary>Sets the values of an array control, see <see cref="Set(string, float)"/>.</summary>
    public void Set(string control, ReadOnlySpan<float> values)
    {
        var entry = EntryOf(control);
        if (entry.Bus is null && values.SequenceEqual(entry.Values))
            return;
        if (entry.Values.Length != values.Length)
            entry.Values = new float[values.Length];
        values.CopyTo(entry.Values);
        entry.MappedBefore |= entry.Bus is not null;
        entry.Bus = null;
        entry.Changed = _valuesChanged = true;
    }

    /// <summary>Lets a control follow a bus, until it is set to a value again.</summary>
    public void Map(string control, Bus bus)
    {
        var entry = EntryOf(control);
        if (entry.Bus == bus)
            return;
        entry.Bus = bus;
        entry.Changed = _valuesChanged = true;
    }

    /// <summary>How many of its synths exist now, with those that are fading out.</summary>
    public int Count => Node is Slot slot ? slot.Count : 0;

    internal override Node Make(Group parent)
    {
        // The place itself was gone: the server has ended, or everything was freed. That is not the end of the synth by itself.
        _held = _newest = null;
        HasEnded = false;
        return parent.AddSlot(_maxSynths);
    }

    internal override void Carry(NodeTree tree)
    {
        var slot = (Slot)Node!;
        slot.MaxSynths = _maxSynths;
        var canPlay = tree.Load(_def);

        if (_held is { State: NodeState.Ended })
        {
            _held = null;
            HasEnded = _hold && !_defChanged;
        }
        // The old synth goes on until the new SynthDef has arrived.
        if (_held is not null && (!_hold || (_defChanged && canPlay)))
        {
            _held.Release();
            _held = null;
        }
        _defChanged &= !canPlay;

        // Values that change together with Play are for the new synth. Released ones fade out as they are.
        if (!LastFollows || _release || (canPlay && _plays > 0) || _newest is { State: NodeState.Ended })
            _newest = null;

        if (_valuesChanged)
            foreach (var value in _values)
                if (value.Changed)
                {
                    if (_held is not null)
                        value.SendTo(_held);
                    if (_newest is not null)
                        value.SendTo(_newest);
                }
        if (_valuesChanged)
        {
            foreach (var value in _values)
                value.Changed = value.MappedBefore = false;
            _valuesChanged = false;
        }

        foreach (var trigger in _triggers)
        {
            _held?.Set(trigger, 1);
            _newest?.Set(trigger, 1);
        }
        if (_release)
            slot.ReleaseAllBut(_held);

        if (canPlay)
        {
            if (_hold && _held is null && !HasEnded)
                _held = slot.Play(_def, Settings());
            for (; _plays > 0; _plays--)
                _newest = slot.Play(_def, Settings());
        }
        DropEvents();
    }

    internal void Forget()
    {
        _held = _newest = null;
        DropEvents();
    }

    internal void DropEvents()
    {
        _plays = 0;
        _release = false;
        _triggers.Clear();
    }

    List<Setting> Settings()
    {
        var settings = new List<Setting>(_values.Count);
        // Single values first: they go along with the start of the synth.
        foreach (var value in _values)
            if (value.Bus is null && value.Values.Length == 1)
                settings.Add(new(value.Control, [value.Values[0]]));
        foreach (var value in _values)
            if (value.Bus is not null || value.Values.Length != 1)
                settings.Add(new(value.Control, [.. value.Values], value.Bus));
        return settings;
    }

    Value EntryOf(string control)
    {
        foreach (var value in _values)
            if (value.Control == control)
                return value;
        var entry = new Value(control);
        _values.Add(entry);
        return entry;
    }

    sealed class Value(string control)
    {
        public readonly string Control = control;
        public float[] Values = [];
        public Bus? Bus;
        public bool Changed, MappedBefore;

        public void SendTo(Synth synth)
        {
            if (Bus is not null)
            {
                synth.Map(Control, Bus);
                return;
            }
            if (MappedBefore)
                synth.Unmap(Control, Values.Length);
            if (Values.Length == 1)
                synth.Set(Control, Values[0]);
            else
                synth.Set(Control, Values);
        }
    }
}
