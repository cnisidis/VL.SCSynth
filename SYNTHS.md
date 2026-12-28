# Synths

## From a SynthDef to a node

Each SynthDef in a folder `synthdefs` next to your patch becomes a node in the category SCSynth.SynthDefs. When you save it again
from SuperCollider, the node is updated.

- Each argument becomes a pin with its default value. `freq` becomes Freq.
- An array argument becomes a pin for several values.
- `t_trig` becomes a bang, Trig. It goes to the synth that follows the pins.
- `i_bus` becomes Bus. It is only read when a synth starts.
- `gate` has no pin. Release and Hold close it.
- Two SynthDefs can't have the same name, also if they are in different patches on one server.
- Variants have no pins yet.

## Pins of every node

| Pin | What it does |
| --- | --- |
| Play | Starts a synth each time it is switched on. In the mode Hold, the synth runs for as long as Play is on |
| Mode | How the synths behave, see below |
| Release | Lets all played synths fade out. Only there if the SynthDef has a `gate` |
| Max Synths | How many can sound at the same time. The oldest gives way to a new one |

| Output | What it tells |
| --- | --- |
| Output | Connect it to one `Root` or `Group` |
| Count | How many of its synths exist now, with those that are fading out |
| Has Ended | The held synth has ended by itself. Switch Play off and on to start it again |

## Mode

| Mode | Play | The pins change |
| --- | --- | --- |
| OneShot | A new synth each time | Synths keep the values they started with |
| Live (default) | A new synth each time | The last one follows, older ones keep their values |
| Hold | One synth, while Play is on | It follows |

OneShot suits drums and grains, Live notes that you shape while they sound, Hold effects and drones.

After Release, a synth no longer follows the pins while it fades out.

## How a synth ends

A node in your patch is a place, not a synth: synths come and go in it. A played synth ends by the `doneAction` of its SynthDef.
Use `doneAction: 2`, so that it frees itself:

- **With a `gate`**, it sounds until Release.
- **With an envelope that ends by itself**, such as `Env.perc`, nothing else is needed.
- **Without either**, it never ends. Use the mode Hold, or it goes on until Max Synths is reached.

`doneAction` 13 and 14 only reach the synths of the same node.

## Order

Synths are calculated in the order of the links on `Root` and `Group`. A sound comes before the effect that changes it:

1. Connect Index of an `AudioBus` to the output pin of the sound, such as Out, and to the input pin of the effect.
2. Connect the sound to `Root` before the effect.
3. Set the effect to Hold and switch Play on.

## Samples and values

- `SoundFile` loads a file into a buffer. Connect Number to a pin such as Bufnum.
- `EmptyBuffer` makes room for recordings and delays.
- `ControlBus` with `ReadBus` brings values from a synth into the patch, `WriteBus` sends values to all synths that read the bus.
