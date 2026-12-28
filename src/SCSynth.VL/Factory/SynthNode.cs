using SCSynth.Trees;
using SCSynth.Vvvv.Nodes;
using VL.Core;
using VL.Lib.Collections;

namespace SCSynth.Vvvv.Factory;

/// <summary>One node in a patch.</summary>
internal sealed class SynthNode(SynthDescription description, NodeContext context) : FactoryBasedVLNode(context), IVLNode
{
    readonly SynthPins _pins = new(description);

    public IVLNodeDescription NodeDescription => description;
    public IVLPin[] Inputs => _pins.Inputs;
    public IVLPin[] Outputs => _pins.Outputs;
    public void Update() => _pins.Update();

    // Root notices that the item is gone and frees it.
    public void Dispose() { }
}

/// <summary>What the node does, without vvvv around it: passes its pins on to a <see cref="TreeSynth"/>.</summary>
internal sealed class SynthPins
{
    readonly TreeSynth _synth;
    readonly Pin<bool> _play;
    readonly Pin<SynthMode> _mode;
    readonly Pin<bool>? _release;
    readonly Pin<int> _maxSynths, _count = new(0);
    readonly Pin<bool> _hasEnded = new(false);
    readonly (string Control, Pin<float> Pin)[] _values;
    readonly (string Control, int Length, Pin<Spread<float>> Pin)[] _arrays;
    readonly (string Control, Pin<bool> Pin)[] _triggers;
    readonly float[] _array;
    bool _wasOn;

    public SynthPins(SynthDescription description)
    {
        _synth = new(description.Def);
        Inputs = description.Inputs.Select(Make).ToArray();
        Outputs = [new Pin<TreeItem>(_synth), _count, _hasEnded];

        var pins = description.Inputs.Zip(Inputs, (d, p) => (d.Name, d.Control, Pin: p)).ToArray();
        _play = (Pin<bool>)pins.First(p => p.Name == SynthDescription.Play).Pin;
        _mode = (Pin<SynthMode>)pins.First(p => p.Name == SynthDescription.Mode).Pin;
        _release = pins.FirstOrDefault(p => p.Name == SynthDescription.Release).Pin as Pin<bool>;
        _maxSynths = (Pin<int>)pins.First(p => p.Name == SynthDescription.MaxSynths).Pin;
        _values = pins.Where(p => p.Pin is Pin<float>).Select(p => (p.Control!.Name, (Pin<float>)p.Pin)).ToArray();
        _arrays = pins.Where(p => p.Pin is Pin<Spread<float>>).Select(p => (p.Control!.Name, p.Control.Defaults.Count, (Pin<Spread<float>>)p.Pin)).ToArray();
        _triggers = pins.Where(p => p.Control is not null && p.Pin is Pin<bool>).Select(p => (p.Control!.Name, (Pin<bool>)p.Pin)).ToArray();
        _array = new float[_arrays.Select(a => a.Length).DefaultIfEmpty().Max()];
    }

    public IVLPin[] Inputs { get; }
    public IVLPin[] Outputs { get; }

    public void Update()
    {
        foreach (var (control, pin) in _values)
            _synth.Set(control, pin.Value);
        foreach (var (control, length, pin) in _arrays)
        {
            // More values would run into the next control.
            var count = Math.Min(length, pin.Value?.Count ?? 0);
            for (int i = 0; i < count; i++)
                _array[i] = pin.Value![i];
            if (count > 0)
                _synth.Set(control, _array.AsSpan(0, count));
        }
        foreach (var (control, pin) in _triggers)
            if (pin.Value)
                _synth.Trigger(control);

        _synth.MaxSynths = Math.Max(1, _maxSynths.Value);
        _synth.Hold = _mode.Value == SynthMode.Hold && _play.Value;
        _synth.LastFollows = _mode.Value == SynthMode.Live;
        if (_release is { Value: true })
            _synth.Release();
        // Only when it is switched on: left on after Hold, it would start a synth in every frame.
        if (_play.Value && !_wasOn && _mode.Value != SynthMode.Hold)
            _synth.Play();
        _wasOn = _play.Value;

        // As of the last update of Root.
        _count.Value = _synth.Count;
        _hasEnded.Value = _synth.HasEnded;
    }

    static IVLPin Make(PinDescription pin) => pin.DefaultValue switch
    {
        bool value => new Pin<bool>(value),
        int value => new Pin<int>(value),
        SynthMode value => new Pin<SynthMode>(value),
        float value => new Pin<float>(value),
        Spread<float> value => new Pin<Spread<float>>(value),
        _ => throw new NotSupportedException(pin.Type.Name),
    };

    // Typed, so that vvvv can set it without boxing.
    sealed class Pin<T>(T value) : IVLPin<T>
    {
        [System.Diagnostics.CodeAnalysis.AllowNull]
        public T Value { get; set; } = value;

        object? IVLPin.Value
        {
            get => Value;
            set => Value = value is T typed ? typed : default!;
        }
    }
}
