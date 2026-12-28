# SCSynth.Core

A .NET 8 library that starts and controls scsynth, SuperCollider's audio server. It doesn't need vvvv, and it is
the base of the vvvv nodes. The NuGet package VL.SCSynth contains both. **In development: everything can still change.**

SuperCollider has to be installed. The library starts scsynth as a program of its own and talks to it over OSC.

```csharp
using SCSynth;
using SCSynth.Nodes;

await using var server = await Server.StartAsync(new ServerOptions { Outputs = 2 });
var bell = await server.LoadSynthDefAsync("bell.scsyndef");
var reverb = await server.LoadSynthDefAsync("reverb.scsyndef");

// Slots are permanent and have an order. Synths come and go inside them.
var instrument = server.Root.AddSlot(maxSynths: 8);
var effect = server.Root.AddSlot();
effect.Play(reverb);

var note = instrument.Play(bell, ("freq", 440)); // a new synth each time
note["freq"] = 660;
note.Release();                                  // gate to 0, or freed if there is no gate

server.Root.Order([effect, instrument]);         // what plays goes on playing
```

- `Server.ConnectAsync` joins an scsynth that already runs, such as the one of sclang.
- `Node.State` and `Node.Ended` tell when a synth has paused or ended by itself (its done action).
- `using (server.Bundle())` sends several changes together, so that they happen in the same block.
- `SynthDefFile` reads and writes `.scsyndef` files, with array controls, variants and several SynthDefs in one file.
- `server.AllocateAudioBus(2)`, `server.AllocateControlBus()` and `server.Buffers.ReadAsync("kick.wav")` can be used as
  the value of a control: `AddSynth(def, ("out", bus))`. `synth.Map("freq", controlBus)` lets a control follow a bus.
- After `Server.Exited`, `server.RestartAsync()` starts scsynth again and loads SynthDefs and buffers again.

## A tree that somebody else decides

`NodeTree` is meant for a patch that is evaluated in every frame. It compares the wanted tree with the server and sends only
what differs. Synths go on playing when they are moved, and after a restart the whole tree is made again.

```csharp
using SCSynth.Trees;

var tree = new NodeTree(server);
var kick = new TreeSynth(kickDef);                     // a new synth for each Play
var reverb = new TreeSynth(reverbDef) { Hold = true }; // one synth, for as long as Hold is on

// in every frame
kick.Set("freq", 60);
if (beat)
    kick.Play();
tree.Update([kick, reverb]);
```

The held synth follows the values, and so does the last played one. With `LastFollows` off, played synths keep the values they
started with.

## Tests

`dotnet test tests/SCSynth.Core.Tests`. The tests with a server are skipped if scsynth is not found. On Linux they need a
running JACK server, for example `jackd -r -d dummy`.
