using System.Reactive.Linq;
using SCSynth.SynthDefs;
using SCSynth.Trees;
using SCSynth.Vvvv.Nodes;
using VL.Core;
using VL.Core.Diagnostics;
using VL.Lib.Collections;

namespace SCSynth.Vvvv.Factory;

/// <summary>The node of a SynthDef: its pins, and how it is made.</summary>
internal sealed class SynthDescription : IVLNodeDescription, IInfo
{
    public const string Play = "Play", Mode = "Mode", Release = "Release", MaxSynths = "Max Synths";

    readonly string? _error;

    public SynthDescription(IVLNodeDescriptionFactory factory, string path, SynthDef def, string? error)
    {
        Factory = factory;
        FilePath = path;
        Def = def;
        _error = error;
        Inputs = MakeInputs(def);
    }

    public SynthDef Def { get; }
    public IVLNodeDescriptionFactory Factory { get; }
    public string FilePath { get; }
    public string Name => Def.Name;
    public string Category => "SCSynth.SynthDefs";
    public bool Fragmented => false;
    public IReadOnlyList<PinDescription> Inputs { get; }
    public IReadOnlyList<PinDescription> Outputs { get; } =
    [
        new("Output", typeof(TreeItem), null, "Connect it to a Group or to Root. Their order decides which synth is calculated first."),
        new("Count", typeof(int), 0, "How many of its synths exist now, with those that are fading out."),
        new("Has Ended", typeof(bool), false, "The held synth has ended by itself. Switch Play off and on to start it again."),
    ];
    IReadOnlyList<IVLPinDescription> IVLNodeDescription.Inputs => Inputs;
    IReadOnlyList<IVLPinDescription> IVLNodeDescription.Outputs => Outputs;
    public IEnumerable<Message> Messages => _error is null ? [] : [new Message(MessageType.Error, _error)];
    public IObservable<object> Invalidated => Observable.Never<object>();
    public string Summary => $"Plays the SynthDef {Def.Name}. Mode says how its synths behave.";
    public string Remarks => "";

    public IVLNode CreateInstance(NodeContext context) => new SynthNode(this, context);

    static List<PinDescription> MakeInputs(SynthDef def)
    {
        var hasGate = def.FindControl("gate") is not null;
        var pins = new List<PinDescription>
        {
            new(Play, typeof(bool), false, "Starts a new synth each time it is switched on. " + (hasGate ? "It sounds until Release." : "It ends by its done action.") + " In the mode Hold, one synth runs for as long as this is on" + (hasGate ? ", and then fades out." : ".")),
            new(Mode, typeof(SynthMode), SynthMode.Live, "OneShot: synths keep the values they started with. Live: the last one started follows the pins. Hold: one synth runs while Play is on, and follows the pins."),
        };
        if (hasGate)
            pins.Add(new(Release, typeof(bool), false, "Lets all played synths fade out."));
        var names = new HashSet<string>(pins.Select(p => p.Name)) { Release, MaxSynths };

        foreach (var control in def.Controls)
        {
            if (control.Name == "gate")
                continue; // Hold and Release close it
            var name = PinName(control);
            while (!names.Add(name))
                name += " Control";
            pins.Add(control switch
            {
                { Kind: ControlKind.Trigger } => new(name, typeof(bool), false, "Triggers the synth that follows the pins.", control),
                { Defaults.Count: > 1 } => new(name, typeof(Spread<float>), control.Defaults.ToSpread(), $"Up to {control.Defaults.Count} values.", control),
                { Kind: ControlKind.Initial } => new(name, typeof(float), control.Default, "Only read when a synth starts.", control),
                _ => new(name, typeof(float), control.Default, "", control),
            });
        }
        pins.Add(new(MaxSynths, typeof(int), 32, "How many synths can sound at the same time. The oldest gives way to a new one."));
        return pins;
    }

    // "t_trig" becomes "Trig", "freq" becomes "Freq".
    static string PinName(Control control)
    {
        var name = control.Name;
        if (name.Length > 2 && name[1] == '_' && (name[0] is 't' or 'i' or 'a'))
            name = name[2..];
        return char.ToUpperInvariant(name[0]) + name[1..];
    }
}

internal sealed class PinDescription(string name, Type type, object? defaultValue, string summary, Control? control = null) : IVLPinDescription, IInfo
{
    public string Name { get; } = name;
    public Type Type { get; } = type;
    public object? DefaultValue { get; } = defaultValue;
    public string Summary { get; } = summary;
    public string Remarks => "";

    /// <summary>The control it sets, if any.</summary>
    public Control? Control { get; } = control;
}
