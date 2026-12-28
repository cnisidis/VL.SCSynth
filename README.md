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
4. Bang **Play** on a synth for a new sound each time, or set **Mode** to Hold to keep one running while Play is on.

All nodes are listed in [src/SCSynth.VL](src/SCSynth.VL/README.md). For C# without vvvv, see [src/SCSynth.Core](src/SCSynth.Core/README.md).

### Order

Synths are calculated in the order in which they are connected to `Root` and `Group`. A sound comes before the effect that
changes it. To send sound to an effect, connect Index of an `AudioBus` to the output pin of the sound and to the input pin of the effect.

### Several programs

- One scsynth each: give every `Server` its own port.
- One scsynth for all: one patch has the `Server`, the others use `JoinServer`. Up to 4 programs can share it. SynthDef names are
  shared too, so two different ones can't have the same name.

### Building it yourself

`dotnet build src/SCSynth.VL` writes the libraries to `lib/net8.0`, where `VL.SCSynth.vl` expects them.

## Using Super Collider (IDE)
### How to save a SynthDef File

In order to use a synthdef in vvvv context, first you have to compile and store it. Grace to the sclang.exe compilations is happenning under the hood, saving a file needs just a method to write/store your newly made synth definition on your disk.

Then you can browse it and introduce it through your node browser.



### WriteDefFile

There are two options atm, both are using the .writeDefFile method.  The most straight forward is to use the it without any arguments, this will compile and save (write on your disk) a .scsyndef file at your default synthdefs folder which can be found under the file menu (Open user support directory).

```sclang
(
    SynthDef(\ASynth, { |out=0, freq=440, amp=0.1,  t_gate=1|
        var sig = SinOsc.ar(freq) * EnvGen.kr(Env.perc,t_gate, doneAction: 0);
        Out.ar(out, sig * amp);
    }).writeDefFile(); 
)
```


**Find your SynthDefs in the default User Support Directory**



<p float="left">
<img src="img/SC_FileMenu.png" alt="Open user support directory image" height="300"/> 
<img src="img/user_support_dir.png" alt="synthdef folder at user support directory image" height="300"/>
<p>


### Save it directly 
The other way is to predefine a custom folder (probably your projects' synthdef folder) before you execute the method by passing a dir argument.
<code>
.writeDefFile("C:/yourproject/synthdefs", true);
</code>

**important** 
- the path is unix like (fwd slashes)
- prefer to add true on overwrite to avoid implications.


## Troubleshooting

### SCSynth fails with Error Code
<b>Server 'localhost' exited with exit code -1073741819</b> 

 Most probably there is something in the default synthdef folder which is preventing scsynth.exe to boot properly. Discard all the files (or the last added / suspcisious ones) and try to execute scsynth.exe again.

Another reason can be the port you are trying to reserve, keep in mind that the default port is `57110` and if the IDE (sclang) is up and running it will be bind on this one.

### Unable To bind UDP port

This may happen occasionaly, a good practice is first to start SC in case you wan to use its IDE along with VL.SCSynth.
However you may find yourself several times in this terrible position where Net realted errors will appear in the SC console during its startup or when booting the Server.
Most of the times, if anything else seems to work but a hard restart try first a Networking Restart, it my becomes handy to do these steps:


1. Run Cmd prmpt as Administrator 
2. `net stop winnat`
3. `net start winnat`

Usually this fixes the problem if not then try Reboot you computer, if the problem persists then you may have a look to [this thread](https://scsynth.org/t/win10-primitive-netaddr-sendmsg-failed-and-primitive-getlangport-failed/2085/4) in SC community forum.



# Releasing

Pushing to `main` builds and packs, but does not publish. To publish to nuget.org:

1. Set the new version in `deployment/VL.SCSynth.nuspec` and merge it to `main`.
2. Tag that commit with the same version and push the tag:

```sh
git tag v0.0.6-alpha
git push origin v0.0.6-alpha
```

If the tag and the version differ, nothing is published.

# Sponsoring

The development of this library was mainly sponsored by:

 - [<b>3e8.studio</b>](https://www.3e8.studio) 
<!-- ![](/img/3e8_logo_dark.png) -->







