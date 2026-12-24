namespace SCSynth.SynthDefs;

/// <summary>How often something is calculated.</summary>
public enum Rate : byte
{
    /// <summary>Once, when the synth starts (.ir).</summary>
    Scalar = 0,
    /// <summary>Once per block (.kr).</summary>
    Control = 1,
    /// <summary>For every sample (.ar).</summary>
    Audio = 2,
    /// <summary>When something asks for it (.dr).</summary>
    Demand = 3,
}

/// <summary>What a control of a SynthDef does with the values it is set to.</summary>
public enum ControlKind
{
    /// <summary>Keeps the value it was set to.</summary>
    Value,
    /// <summary>Holds a value for one block and falls back to 0 (t_ arguments, .tr).</summary>
    Trigger,
    /// <summary>Is read only when the synth starts (i_ arguments, .ir).</summary>
    Initial,
    /// <summary>Can follow an audio bus (a_ arguments, .ar).</summary>
    Audio,
}

/// <summary>A named control of a SynthDef: one value, or several for an array argument.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Index">Where its values start among all values of the SynthDef.</param>
/// <param name="Defaults">The values it starts with. More than one for an array argument.</param>
/// <param name="Kind">What it does with the values it is set to.</param>
public sealed record Control(string Name, int Index, IReadOnlyList<float> Defaults, ControlKind Kind)
{
    /// <summary>The first, and usually only, value it starts with.</summary>
    public float Default => Defaults[0];
}

/// <summary>An input of a unit generator.</summary>
/// <param name="Source">Index of the unit generator it comes from, or -1 for a constant.</param>
/// <param name="Index">Which output of the source, or which constant.</param>
public readonly record struct UGenInput(int Source, int Index)
{
    /// <summary>Whether it is a constant.</summary>
    public bool IsConstant => Source < 0;
}

/// <summary>A unit generator of a SynthDef.</summary>
/// <param name="Name">Its class name, such as "SinOsc".</param>
/// <param name="Rate">How often it is calculated.</param>
/// <param name="SpecialIndex">The operator of BinaryOpUGen and UnaryOpUGen, or the first value of a control unit.</param>
/// <param name="Inputs">Its inputs.</param>
/// <param name="Outputs">The rates of its outputs.</param>
public sealed record UGen(string Name, Rate Rate, short SpecialIndex, IReadOnlyList<UGenInput> Inputs, IReadOnlyList<Rate> Outputs);

/// <summary>A preset of a SynthDef. Started with the name "synthdef.variant".</summary>
/// <param name="Name">Its full name, as in the file, such as "bell.low".</param>
/// <param name="Values">A value for each entry of <see cref="SynthDef.Values"/>.</param>
public sealed record Variant(string Name, IReadOnlyList<float> Values);

/// <summary>A SynthDef: the plan that synths are made from. Files are read and written by <see cref="SynthDefFile"/>.</summary>
public sealed class SynthDef
{
    /// <summary>Makes a SynthDef from its parts.</summary>
    /// <param name="name">Its name on the server.</param>
    /// <param name="constants">The constants that unit generators refer to.</param>
    /// <param name="values">The starting values of all controls, one after the other.</param>
    /// <param name="names">The names of the controls and where their values start.</param>
    /// <param name="ugens">The unit generators, each after those it depends on.</param>
    /// <param name="variants">The presets.</param>
    public SynthDef(string name, IReadOnlyList<float> constants, IReadOnlyList<float> values,
        IReadOnlyList<(string Name, int Index)> names, IReadOnlyList<UGen> ugens, IReadOnlyList<Variant>? variants = null)
    {
        Name = name;
        Constants = constants;
        Values = values;
        Names = names;
        UGens = ugens;
        Variants = variants ?? [];
        Controls = MakeControls();
    }

    /// <summary>Its name on the server.</summary>
    public string Name { get; }

    /// <summary>The constants that unit generators refer to.</summary>
    public IReadOnlyList<float> Constants { get; }

    /// <summary>The starting values of all controls, one after the other.</summary>
    public IReadOnlyList<float> Values { get; }

    /// <summary>The names of the controls and where their values start, in the order of the arguments.</summary>
    public IReadOnlyList<(string Name, int Index)> Names { get; }

    /// <summary>The unit generators, each after those it depends on.</summary>
    public IReadOnlyList<UGen> UGens { get; }

    /// <summary>The presets.</summary>
    public IReadOnlyList<Variant> Variants { get; }

    /// <summary>The controls, in the order of the arguments.</summary>
    public IReadOnlyList<Control> Controls { get; }

    /// <summary>The control with a name, or null.</summary>
    public Control? FindControl(string name)
    {
        foreach (var control in Controls)
            if (control.Name == name)
                return control;
        return null;
    }

    /// <inheritdoc/>
    public override string ToString() => $"{Name}({string.Join(", ", Controls.Select(c => c.Name))})";

    Control[] MakeControls()
    {
        // A name says where its values start, and they reach up to the next name. Names are not in the order of the values:
        // sclang moves i_ and t_ arguments to the front of the values only.
        var starts = Names.Select(n => n.Index).Append(Values.Count).Distinct().Order().ToArray();
        return Names.Select(n =>
        {
            if (n.Index < 0 || n.Index >= Values.Count)
                throw new InvalidDataException($"Control '{n.Name}' of SynthDef '{Name}' points outside of its values.");
            var end = starts[Array.IndexOf(starts, n.Index) + 1];
            return new Control(n.Name, n.Index, Values.Skip(n.Index).Take(end - n.Index).ToArray(), KindAt(n.Index));
        }).ToArray();
    }

    ControlKind KindAt(int index)
    {
        foreach (var ugen in UGens)
        {
            if (index < ugen.SpecialIndex || index >= ugen.SpecialIndex + ugen.Outputs.Count)
                continue;
            switch (ugen.Name)
            {
                case "TrigControl": return ControlKind.Trigger;
                case "AudioControl": return ControlKind.Audio;
                case "Control": return ugen.Rate == Rate.Scalar ? ControlKind.Initial : ControlKind.Value;
                case "LagControl": return ControlKind.Value;
            }
        }
        return ControlKind.Value;
    }
}
