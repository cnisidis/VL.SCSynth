# SCSynth.VL

The vvvv nodes on top of [SCSynth.Core](../SCSynth.Core/README.md). **In development: tested without vvvv only, and not
part of the VL.SCSynth package yet.**

## Try it

1. Build it: `dotnet build src/SCSynth.VL`
2. In a **new** patch, reference `src/SCSynth.VL/bin/Debug/net8.0/SCSynth.VL.dll` as a file dependency. Don't reference VL.SCSynth in
   the same patch.
3. Save the patch, and put compiled SynthDefs into a folder `synthdefs` next to it. Each one becomes a node in the category
   SCSynth.SynthDefs.
4. Connect `Server` to `Root`, and the SynthDef nodes to `Root`.

## Nodes

| Node | What it does |
| --- | --- |
| Server | Starts scsynth, and starts it again if it ends by itself |
| Root | Plays what is connected to it, in the order of its pins. **Free All** frees all synths at once; held ones start again. With **Enabled** off, nothing plays |
| Group | Puts synths and groups into a group |
| *each SynthDef* | **Play** starts a new synth each time. **Hold** keeps one running that follows the pins. **Release** (only with a gate) lets played synths fade out. **Max Synths** limits how many sound at once |
| AudioBus, ControlBus | Take free channels. Connect Index to a pin such as Out |
| WriteBus, ReadBus | Values from the patch to a control bus, and back |
| SoundFile, EmptyBuffer | Buffers. Connect Number to a pin such as Bufnum |
| Status | Load of the server |

A node can only be at one place: connected to one group, or to Root.
