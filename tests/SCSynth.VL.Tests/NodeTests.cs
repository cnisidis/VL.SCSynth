using System.Net.Sockets;
using SCSynth.Osc;
using SCSynth.SynthDefs;
using SCSynth.Trees;
using SCSynth.Vvvv.Factory;
using SCSynth.Vvvv.Nodes;
using VL.Core;
using VL.Lib.Collections;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace SCSynth.Vvvv.Tests;

/// <summary>The nodes, driven frame by frame as vvvv would.</summary>
public sealed class NodeTests : IDisposable
{
    const int Port = 57191;
    static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "SynthDefs");
    readonly ServerNode _serverNode = new();
    readonly RootNode _root = new();
    Server? _server;
    string _error = "";
    bool _isRunning;

    public void Dispose()
    {
        _root.Dispose();
        _serverNode.Dispose();
    }

    static SynthPins New(string def) => New(def, out _);

    static SynthPins New(string def, out SynthDescription description)
    {
        var (path, loaded, error) = SynthDefNodeFactory.Load(Folder).First(d => d.Def.Name == def);
        description = new(null!, path, loaded, error);
        return new(description);
    }

    static IVLPin PinOf(SynthPins node, SynthDescription description, string name) =>
        node.Inputs[description.Inputs.ToList().FindIndex(p => p.Name == name)];

    static void Hold(SynthPins node, SynthDescription description)
    {
        PinOf(node, description, "Mode").Value = SynthMode.Hold;
        PinOf(node, description, "Play").Value = true;
    }

    static TreeItem ItemOf(SynthPins node) => (TreeItem)node.Outputs[0].Value!;

    async Task Frames(Func<bool> until, Action frame, int port = Port)
    {
        for (int i = 0; i < 1000 && !until(); i++)
        {
            _server = _serverNode.Update(out _isRunning, out _error, port: port);
            frame();
            await Task.Delay(10);
        }
        Assert.True(until(), $"It did not happen within 10 s. {_error}");
    }

    [Fact]
    public void ANodeHasThePinsOfItsSynthDef()
    {
        New("mixed", out var mixed);
        Assert.Equal(["Play", "Mode", "Amp", "Freqs", "Trig", "Bus", "Rate", "Max Synths"], mixed.Inputs.Select(p => p.Name));
        Assert.Equal([false, SynthMode.Live, 0.5f, null, false, 7f, 1.5f, 32], mixed.Inputs.Select(p => p.Name == "Freqs" ? null : p.DefaultValue));
        Assert.Equal([100f, 200, 300], (Spread<float>)mixed.Inputs[3].DefaultValue!);
        New("held", out var held);
        Assert.Equal(["Play", "Mode", "Release", "Freq", "Amp", "Max Synths"], held.Inputs.Select(p => p.Name));
    }

    [Fact]
    public void PinsWithTheSameNameAreKeptApart()
    {
        UGen control = new("Control", Rate.Control, 0, [], [Rate.Control, Rate.Control, Rate.Control]);
        var def = new SynthDef("names", [], [1, 2, 3], [("mode", 0), ("rate", 1), ("t_rate", 2)], [control]);
        var names = new SynthDescription(null!, "", def, null).Inputs.Select(p => p.Name).ToArray();
        Assert.Equal(["Play", "Mode", "Mode Control", "Rate", "Rate Control", "Max Synths"], names);
    }

    [Fact]
    public void ADamagedFileGivesANodeWithAnError()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            File.Copy(Path.Combine(Folder, "two.scsyndef"), Path.Combine(folder, "two.scsyndef"));
            File.WriteAllBytes(Path.Combine(folder, "broken.scsyndef"), [1, 2, 3]);
            var defs = SynthDefNodeFactory.Load(folder).ToArray();
            Assert.Equal(["broken", "first", "second"], defs.Select(d => d.Def.Name));
            var broken = new SynthDescription(null!, defs[0].Path, defs[0].Def, defs[0].Error);
            Assert.Contains("broken.scsyndef", Assert.Single(broken.Messages).ToString() + defs[0].Error);
            Assert.Empty(SynthDefNodeFactory.Load(Path.Combine(folder, "nothing")));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task APatchPlaysHoldsAndSurvivesACrash()
    {
        Assert.SkipWhen(ServerProcess.Find() is null, "scsynth is not installed.");
        var ping = New("ping2", out var pingPins);
        var relay = New("relay", out var relayPins);
        var group = new GroupNode();
        using var busNode = new ControlBusNode();
        var read = new ReadBusNode();
        ControlBus? bus = null;
        var enabled = true;
        var values = Spread<float>.Empty;
        Hold(relay, relayPins);
        PinOf(relay, relayPins, "Value").Value = 5f;

        void Frame()
        {
            bus = busNode.Update(out var index, _server);
            PinOf(relay, relayPins, "Out").Value = index;
            ping.Update();
            relay.Update();
            var items = group.Update(Spread.Create(ItemOf(relay), null!));
            _root.Update(_server, Spread.Create(ItemOf(ping), items), enabled: enabled);
            values = read.Update(bus);
        }

        await Frames(() => values.Count == 1 && values[0] == 5, Frame);
        PinOf(relay, relayPins, "Value").Value = 6f;
        await Frames(() => values[0] == 6, Frame);

        PinOf(ping, pingPins, "Play").Value = true;
        Frame();
        PinOf(ping, pingPins, "Play").Value = false;
        Frame();
        Assert.Equal(1, ping.Outputs[1].Value);
        await Frames(() => (int)ping.Outputs[1].Value! == 0, Frame);

        enabled = false;
        await Frames(() => (int)relay.Outputs[1].Value! == 0, Frame);
        enabled = true;
        await Frames(() => (int)relay.Outputs[1].Value! == 1, Frame);

        // Ended by another program. The node starts it again, and the patch goes on.
        var before = _server;
        using (var other = new UdpClient())
        {
            var writer = new OscWriter();
            writer.Begin("/quit").End();
            other.Connect("127.0.0.1", Port);
            other.Send(writer.Written.Span);
        }
        await Frames(() => !_isRunning, Frame);
        values = Spread<float>.Empty;
        PinOf(relay, relayPins, "Value").Value = 7f;
        await Frames(() => _isRunning && values.Count == 1 && values[0] == 7, Frame);
        Assert.Same(before, _server);

        // Another port is another server. The same nodes play on it.
        await Frames(() => _isRunning && _server != before && (int)relay.Outputs[1].Value! == 1 && values[0] == 7, Frame, Port + 1);
        Assert.Equal("", _error);
    }

    [Theory]
    [InlineData(SynthMode.OneShot, 5)]
    [InlineData(SynthMode.Live, 6)]
    public async Task TheModeSaysWhetherAPlayedSynthFollows(SynthMode mode, float expected)
    {
        Assert.SkipWhen(ServerProcess.Find() is null, "scsynth is not installed.");
        var relay = New("relay", out var pins);
        using var busNode = new ControlBusNode();
        var read = new ReadBusNode();
        var values = Spread<float>.Empty;
        PinOf(relay, pins, "Mode").Value = mode;
        PinOf(relay, pins, "Value").Value = 5f;

        void Frame()
        {
            var bus = busNode.Update(out var index, _server);
            PinOf(relay, pins, "Out").Value = index;
            relay.Update();
            _root.Update(_server, Spread.Create(ItemOf(relay)));
            values = read.Update(bus);
        }

        // A synth asked for before its SynthDef has arrived is left out, so it is asked for again.
        await Frames(() => values.Count == 1 && values[0] == 5, () =>
        {
            var play = PinOf(relay, pins, "Play");
            play.Value = (int)relay.Outputs[1].Value! == 0 && !(bool)play.Value!;
            Frame();
        });
        PinOf(relay, pins, "Play").Value = false;
        Frame();
        PinOf(relay, pins, "Value").Value = 6f;
        int frames = 0;
        await Frames(() => frames == 20, () => { Frame(); frames++; });
        Assert.Equal(expected, values[0]);

        // Play left on after Hold does not start more.
        Hold(relay, pins);
        Frame();
        var count = (int)relay.Outputs[1].Value!;
        PinOf(relay, pins, "Mode").Value = mode;
        frames = 0;
        await Frames(() => frames == 20, () => { Frame(); frames++; });
        Assert.InRange((int)relay.Outputs[1].Value!, 1, count + 1);
    }

    [Fact]
    public async Task ASecondPatchJoinsAndFindsTheServerAgain()
    {
        Assert.SkipWhen(ServerProcess.Find() is null, "scsynth is not installed.");
        var mine = New("drone", out var minePins);
        var theirs = New("drone", out var theirsPins);
        Hold(mine, minePins);
        Hold(theirs, theirsPins);
        using var join = new JoinServerNode();
        using var root = new RootNode();
        Server? joined = null;
        bool isJoined = false, restart = false;

        void Frame()
        {
            if (restart)
                _serverNode.Update(out _, out _, port: Port, restart: true);
            restart = false;
            mine.Update();
            _root.Update(_server, Spread.Create(ItemOf(mine)));
            joined = join.Update(out isJoined, out _, port: Port);
            theirs.Update();
            root.Update(joined, Spread.Create(ItemOf(theirs)));
        }
        bool Plays() => TreeRuns(mine) && TreeRuns(theirs);
        static bool TreeRuns(SynthPins pins) => ItemOf(pins).Node is SCSynth.Nodes.Slot { State: SCSynth.Nodes.NodeState.Running } slot
            && slot.Synths is [{ State: SCSynth.Nodes.NodeState.Running }];

        await Frames(Plays, Frame);
        Assert.Equal(2, (await _server!.GetStatusAsync()).Synths);
        Assert.NotEqual(_server.Root.Id, joined!.Root.Id);

        // The patch that owns it restarts it. The other one is not told.
        var before = ItemOf(theirs).Node;
        restart = true;
        await Frames(() => Plays() && ItemOf(theirs).Node != before, Frame);
        Assert.Equal(2, (await _server.GetStatusAsync()).Synths);

        // Leaving frees only what is one's own.
        join.Dispose();
        Assert.Equal(1, (await _server.GetStatusAsync()).Synths);
        Assert.True(TreeRuns(mine));
    }

    [Fact]
    public async Task ResourcesFollowTheServer()
    {
        Assert.SkipWhen(ServerProcess.Find() is null, "scsynth is not installed.");
        using var audio = new AudioBusNode();
        using var control = new ControlBusNode();
        using var empty = new EmptyBufferNode();
        using var file = new SoundFileNode();
        var write = new WriteBusNode();
        var read = new ReadBusNode();
        var status = new StatusNode();
        AudioBus? audioBus = null;
        SampleBuffer? buffer = null, sound = null;
        var values = Spread<float>.Empty;
        double sampleRate = 0;
        string soundError = "";
        global::VL.Lib.IO.Path path = new(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".wav"));

        void Frame()
        {
            audioBus = audio.Update(out _, _server);
            var bus = control.Update(out _, _server, 2);
            write.Update(bus, Spread.Create(3f, 4f, 5f));
            values = read.Update(bus);
            buffer = empty.Update(out _, out _, out _, _server, 100, 2);
            sound = file.Update(out _, out _, out soundError, _server, path);
            status.Update(out _, out _, out _, out _, out sampleRate, _server);
        }

        await Frames(() => audioBus is not null && buffer is not null && values.Count == 2 && values[1] == 4 && sampleRate > 0 && soundError != "", Frame);
        Assert.Equal((2, 100, 2), (audioBus!.Channels, buffer!.Frames, buffer.Channels));
        Assert.Contains("could not be opened", soundError);
        try
        {
            await buffer.WriteAsync(path.Value);
            sound = file.Update(out _, out _, out soundError, _server, path, reload: true);
            await Frames(() => sound is not null, Frame);
            Assert.Equal((100, 2, ""), (sound!.Frames, sound.Channels, soundError));
        }
        finally
        {
            File.Delete(path.Value);
        }
    }

    [Fact]
    public async Task AServerThatCannotStartSaysWhy()
    {
        using var node = new ServerNode();
        string error = "";
        for (int i = 0; i < 200 && error == ""; i++)
        {
            Assert.Null(node.Update(out _, out error, executable: "/no/such/scsynth"));
            await Task.Delay(10);
        }
        Assert.Contains("could not be started", error);
    }
}
