# VL.SCSynth

Plays [SuperCollider](https://supercollider.github.io/) synths from vvvv gamma and from plain C#. It starts scsynth,
SuperCollider's audio server, or joins one that already runs, and keeps it in step with your patch: only what changes is sent,
and everything that stays goes on playing.

⚠️ In development. Nodes and names can still change.

## Quick start

1. Install [SuperCollider](https://supercollider.github.io/downloads).
2. Put compiled SynthDefs (`.scsyndef`) into a folder `synthdefs` next to your patch. Each one becomes a node in the category
   SCSynth.SynthDefs.
3. Connect a `Server` node and your synths to a `Root` node.
4. Bang **Play** on a synth.

**Mode** says how a synth behaves. In *Live*, the last one follows the pins in real time. In *OneShot*, each one keeps the values it
started with. In *Hold*, one synth runs while Play is on.

## Documentation

- [Synths](SYNTHS.md): pins, modes, how synths end, order, buses and samples
- [Server](SERVER.md): settings, several programs on one server, what is sent when
- [All vvvv nodes](src/SCSynth.VL/README.md)
- [C# without vvvv](src/SCSynth.Core/README.md)

The help patches still show the nodes of version 0.0.5 and don't work with this one.

## Several programs

- One scsynth each: give every `Server` its own port.
- One scsynth for all: one patch has the `Server`, the others use `JoinServer`. Up to 4 programs can share it. SynthDef names are
  shared too, so two different ones can't have the same name.

## Building it yourself

`dotnet build src/SCSynth.VL` writes the libraries to `lib/net8.0`, where `VL.SCSynth.vl` expects them.

## Making SynthDefs

Write them in the SuperCollider IDE and save them to the `synthdefs` folder of your patch. Use `/` in the path, also on Windows:

```supercollider
(
SynthDef(\ping, { |out=0, freq=440, amp=0.1|
    var env = EnvGen.kr(Env.perc, doneAction: 2);
    Out.ar(out, SinOsc.ar(freq) * env * amp ! 2);
}).writeDefFile("C:/yourproject/synthdefs");
)
```

The node appears by itself, and is updated when you save again. Without a folder, `writeDefFile` writes to SuperCollider's own
folder, where no node is made.

## Troubleshooting

### scsynth doesn't start

Look at **Error** on the `Server` node. It shows what scsynth said.

- **The port is in use:** another scsynth runs on it. The one of the SuperCollider IDE uses 57110 too. Set another **Port**, or use
  `JoinServer`.
- **scsynth is not found:** set **Executable** to its path.

### Unable to bind the UDP port on Windows

If no program uses the port and it still fails, Windows may have reserved it. In a command prompt as administrator:

1. `net stop winnat`
2. `net start winnat`

If that doesn't help, restart the computer. More in [this thread](https://scsynth.org/t/win10-primitive-netaddr-sendmsg-failed-and-primitive-getlangport-failed/2085/4)
of the SuperCollider forum.

## Releasing

Pushing to `main` builds and packs, but does not publish. To publish to nuget.org:

1. Set the new version in `deployment/VL.SCSynth.nuspec` and merge it to `main`.
2. Tag that commit with the same version and push the tag:

```sh
git tag v0.0.6-alpha
git push origin v0.0.6-alpha
```

If the tag and the version differ, nothing is published.

## Sponsoring

The development of this library was mainly sponsored by:

 - [<b>3e8.studio</b>](https://www.3e8.studio) 
<!-- ![](/img/3e8_logo_dark.png) -->
