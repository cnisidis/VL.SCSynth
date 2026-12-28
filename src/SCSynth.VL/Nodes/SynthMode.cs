namespace SCSynth.Vvvv.Nodes;

/// <summary>How the synths of a node behave.</summary>
public enum SynthMode
{
    /// <summary>Each Play starts a new synth, which keeps the values it started with.</summary>
    OneShot,
    /// <summary>Each Play starts a new synth. The last one follows the pins, older ones keep their values.</summary>
    Live,
    /// <summary>One synth runs for as long as Play is on, and follows the pins.</summary>
    Hold,
}
