using SCSynth.Nodes;
using SCSynth.SynthDefs;

namespace SCSynth.Tests;

public class ServerTests(ServerFixture fixture)
{
    [Fact]
    public async Task ReportsItsStatus()
    {
        var status = await fixture.Server.GetStatusAsync();
        Assert.True(status.SynthDefs >= 6);
        Assert.True(status.NominalSampleRate > 0);
    }

    [Fact]
    public async Task StartingOnATakenPortFails()
    {
        _ = fixture.Server;
        var e = await Assert.ThrowsAsync<ScException>(() => Server.StartAsync(new() { Port = ServerFixture.Port }));
        Assert.Contains("taken", e.Message);
    }

    [Fact]
    public async Task AStartThatFailsSaysWhy()
    {
        _ = fixture.Server;
        var e = await Assert.ThrowsAsync<ScException>(() => Server.StartAsync(new() { Port = 57195, MoreArguments = ["-nonsense"] }));
        Assert.Contains("ended while starting", e.Message);
        Assert.Contains("nonsense", e.Message);
        await Assert.ThrowsAsync<ScException>(() => Server.StartAsync(new() { Port = 57195, Executable = "/no/such/scsynth" }));
    }

    [Fact]
    public Task ConnectingToNothingFails() =>
        Assert.ThrowsAsync<ScException>(() => Server.ConnectAsync(port: 57196));

    [Fact]
    public async Task TwoProgramsShareAServerAndLeaveItClean()
    {
        var first = fixture.Server;
        var second = await Server.ConnectAsync(port: ServerFixture.Port);
        Assert.NotEqual(first.Root.Id, second.Root.Id);
        await second.LoadSynthDefAsync(SynthDefTests.PathOf("drone"));
        var mine = first.Root.AddSynth(fixture.Defs["drone"]);
        var theirs = second.Root.AddSynth(fixture.Defs["drone"]);
        await ServerFixture.Until(() => mine.State == NodeState.Running && theirs.State == NodeState.Running);
        await second.DisposeAsync();
        Assert.False(second.IsRunning);
        Assert.Equal(NodeState.Ended, theirs.State);
        Assert.DoesNotContain(second.Root.Id, (await fixture.TreeOf(0)).ChildIds);
        Assert.Equal(NodeState.Running, mine.State);
        mine.Free();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => second.GetStatusAsync());
    }

    [Fact]
    public async Task ARefusedSynthEndsAndIsReported()
    {
        var server = fixture.Server;
        var errors = new List<string>();
        void Add(string e) { lock (errors) errors.Add(e); }
        server.Error += Add;
        // scsynth accepts a SynthDef with an unknown unit generator, and refuses its synths later.
        var broken = new SynthDef("broken", [], [], [], [new("NoSuchUGen", Rate.Audio, 0, [], [Rate.Audio])]);
        await server.LoadSynthDefsAsync([broken]);
        var good = server.Root.AddSynth(fixture.Defs["drone"]);
        var bad = server.Root.AddSynth(broken);
        await ServerFixture.Until(() => { lock (errors) return errors.Count > 0; });
        server.Error -= Add;
        Assert.Equal(NodeState.Ended, bad.State);
        Assert.Equal(NodeState.Running, good.State);
        Assert.Contains("broken", Assert.Single(errors));
        good.Free();
    }

    [Fact]
    public async Task ASlotThatWasLostOnTheWayIsMadeAgain()
    {
        _ = fixture.Server;
        // Passes packets on in both directions, but one.
        using var inside = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
        using var outside = new System.Net.Sockets.UdpClient();
        outside.Connect("127.0.0.1", ServerFixture.Port);
        System.Net.IPEndPoint? program = null;
        bool drop = false;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                var packet = await inside.ReceiveAsync();
                program = packet.RemoteEndPoint;
                if (drop)
                    drop = false;
                else
                    await outside.SendAsync(packet.Buffer);
            }
        });
        _ = Task.Run(async () =>
        {
            while (true)
                await inside.SendAsync((await outside.ReceiveAsync()).Buffer, program!);
        });

        await using var server = await Server.ConnectAsync(port: ((System.Net.IPEndPoint)inside.Client.LocalEndPoint!).Port);
        var def = await server.LoadSynthDefAsync(SynthDefTests.PathOf("drone"));
        drop = true;
        var slot = server.Root.AddSlot();
        await ServerFixture.Until(() => !drop);
        var synth = slot.Play(def);
        await ServerFixture.Until(() => synth.State == NodeState.Running);
        Assert.Equal(NodeState.Running, slot.State);
    }

    [Fact]
    public void ASynthDefHasToBeLoadedFirst()
    {
        var def = SynthDefFile.Load(SynthDefTests.PathOf("two"))[0];
        Assert.Throws<InvalidOperationException>(() => fixture.Server.Root.AddSynth(def));
    }

    [Fact]
    public async Task LargeSynthDefsAreLoadedToo()
    {
        var constants = Enumerable.Range(0, 20000).Select(i => (float)i).ToArray();
        var ugens = new[] { new UGen("DC", Rate.Audio, 0, [new(-1, 19999)], [Rate.Audio]) };
        var def = new SynthDef("large", constants, [], [], ugens);
        await fixture.Server.LoadSynthDefsAsync([def]);
        var synth = fixture.Server.Root.AddSynth(def);
        await ServerFixture.Until(() => synth.State == NodeState.Running);
        synth.Free();
    }

    [Fact]
    public async Task LatencyDelaysCommands()
    {
        _ = fixture.Server;
        await using var server = await Server.ConnectAsync(port: ServerFixture.Port, latency: TimeSpan.FromMilliseconds(200));
        var def = await server.LoadSynthDefAsync(SynthDefTests.PathOf("drone"));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var synth = server.Root.AddSynth(def);
        await ServerFixture.Until(() => synth.State == NodeState.Running);
        Assert.InRange(clock.ElapsedMilliseconds, 150, 400);
    }

    [Fact]
    public async Task ACrashIsReportedAndEndsAllNodes()
    {
        _ = fixture.Server;
        // Only this scsynth is told to quit, as if by another program.
        await using var server = await Server.StartAsync(new() { Port = 57197 });
        var exited = new TaskCompletionSource<int>();
        server.Exited += code => exited.TrySetResult(code);
        var slot = server.Root.AddSlot();
        using (var other = new System.Net.Sockets.UdpClient())
        {
            var writer = new Osc.OscWriter();
            writer.Begin("/quit").End();
            other.Connect("127.0.0.1", 57197);
            other.Send(writer.Written.Span);
        }
        await exited.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(server.IsRunning);
        Assert.Equal(NodeState.Ended, slot.State);
        slot.Free();
    }
}
