# Server

`Server` starts scsynth and ends it with the patch. `JoinServer` uses one that already runs. Both give a server that you connect to
`Root` and to the nodes for buses and buffers. `Is Running` tells when it is ready, `Error` what is wrong.

## Server

| Pin | What it does |
| --- | --- |
| Executable | Path of scsynth. Empty looks for an installed SuperCollider |
| Device | Audio device, as scsynth names it. On Windows the name starts with the driver, such as `ASIO : ...`. Empty uses the default |
| Outputs, Inputs | Number of audio channels |
| Sample Rate | In Hz. 0 uses that of the device |
| Latency | How many seconds ahead commands are sent. 0 is the fastest. A little more than the time of a frame makes the timing even |
| Port | UDP port. Each scsynth on a computer needs its own |
| Allow Network | Lets other computers join. Only use it in a network you trust: scsynth has no password |
| Restart | Ends scsynth and starts it again |
| Enabled | When switched off, scsynth is ended |

If scsynth ends by itself, it is started again. SynthDefs, buffers and the tree of your patch come back by themselves.

`Status` shows its load, the number of synths and the sample rate.

## JoinServer

Joins an scsynth of another vvvv, of sclang or on another computer, by **Host** and **Port**. If it is restarted, it is joined again.

- Set **Outputs** and **Inputs** to what scsynth was started with. They decide which buses are free.
- Each program has a group of its own. `Root` only frees what its own patch plays.
- `Server` lets up to 4 programs share it. An scsynth started by something else has its own limit (`-l`; in sclang
  `s.options.maxLogins`).

## What is sent when

There are no nodes for single commands. `Root` compares your patch with the server in every frame and sends what differs:

| You want to | Do this |
| --- | --- |
| Start a synth | Bang Play |
| Change a value | Change the pin. **Mode** says which synths follow, see [SYNTHS.md](SYNTHS.md) |
| Change the order | Change the order of the links on `Root` or `Group`. What plays goes on playing |
| Let a synth fade out | Bang Release, or switch Play off in the mode Hold. This needs a `gate` in the SynthDef |
| Free all synths | Free All on `Root` |
| Free all and stay silent | Switch Enabled off on `Root` |
| Load a SynthDef | Nothing: it is sent when its node is first used |

In C#, there are methods for single nodes, buses and buffers, see [SCSynth.Core](src/SCSynth.Core/README.md).
