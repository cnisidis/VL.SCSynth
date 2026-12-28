# SCSynth.VL

The vvvv nodes on top of [SCSynth.Core](../SCSynth.Core/README.md). `VL.SCSynth.vl` references this library, so use the package
VL.SCSynth in a patch. After a checkout, build it once: `dotnet build src/SCSynth.VL`.

## Nodes

| Node | What it does |
| --- | --- |
| Server | Starts scsynth, and starts it again if it ends by itself |
| JoinServer | Uses an scsynth that already runs: of another vvvv, of sclang, or on another computer |
| Root | Plays what is connected to it, in the order of its pins. **Free All** frees all synths at once; held ones start again. With **Enabled** off, nothing plays |
| Group | Puts synths and groups into a group |
| *each SynthDef* | **Play** starts a new synth. **Mode** says how it behaves. *OneShot*: it keeps the values it started with. *Live*: the last one follows the pins, older ones keep their values. *Hold*: one synth runs while Play is on, and follows the pins. **Release** (only with a gate) lets played synths fade out. **Max Synths** limits how many sound at once |
| AudioBus, ControlBus | Take free channels. Connect Index to a pin such as Out |
| WriteBus, ReadBus | Values from the patch to a control bus, and back |
| SoundFile, EmptyBuffer | Buffers. Connect Number to a pin such as Bufnum |
| Status | Load of the server |

More in [SYNTHS.md](../../SYNTHS.md) and [SERVER.md](../../SERVER.md).

A node can only be at one place: connected to one group, or to Root.
