using SCSynth.Nodes;
using SCSynth.SynthDefs;
using SCSynth.Trees;

namespace SCSynth.Tests;

public class TreeTests : IDisposable
{
    readonly ServerFixture _fixture;
    readonly Server _server;
    readonly NodeTree _tree;

    public TreeTests(ServerFixture fixture)
    {
        _fixture = fixture;
        _server = fixture.Server;
        _tree = new(_server);
    }

    public void Dispose() => _tree.Update([]);

    TreeSynth New(string def, bool hold = false) => new(_fixture.Defs[def]) { Hold = hold };

    async Task Same(IReadOnlyList<TreeItem> items)
    {
        var top = _server.Root.Children.Last();
        Compare(await ServerFixture.TreeOf(_server, top.Id), items);

        static void Compare(ServerNode node, IReadOnlyList<TreeItem> items)
        {
            Assert.Equal(items.Select(i => i.Node!.Id), node.ChildIds);
            for (int i = 0; i < items.Count; i++)
                if (items[i] is TreeGroup group)
                    Compare(node.Children[i], group.Items);
        }
    }

    [Fact]
    public async Task RandomChangesGiveTheWantedTreeAndSynthsThatStayGoOn()
    {
        var random = new Random(5);
        var synths = Enumerable.Range(0, 12).Select(_ => New("drone", true)).ToArray();
        var groups = Enumerable.Range(0, 5).Select(_ => new TreeGroup()).ToArray();
        var before = new Dictionary<TreeSynth, int>();
        for (int round = 0; round < 60; round++)
        {
            // Each item goes to a random place, or is left out. A group can go into one that comes earlier in a random order.
            var lists = groups.ToDictionary(g => g, _ => new List<TreeItem>());
            var top = new List<TreeItem>();
            var open = new List<List<TreeItem>> { top };
            foreach (var group in groups.OrderBy(_ => random.Next()))
                if (random.Next(5) > 0)
                {
                    open[random.Next(open.Count)].Add(group);
                    open.Add(lists[group]);
                }
            foreach (var synth in synths.OrderBy(_ => random.Next()))
                if (random.Next(5) > 0)
                    open[random.Next(open.Count)].Add(synth);
            foreach (var group in groups)
                group.Items = lists[group];

            _tree.Update(top);
            await Same(top);
            var used = open.SelectMany(l => l).OfType<TreeSynth>().ToHashSet();
            foreach (var synth in synths)
            {
                var running = (synth.Node as Slot)?.Synths.Single().Id;
                Assert.Equal(used.Contains(synth), running is not null);
                if (running is { } id)
                {
                    if (before.TryGetValue(synth, out var old))
                        Assert.Equal(old, id);
                    before[synth] = id;
                }
                else
                    before.Remove(synth);
            }
        }
    }

    [Fact]
    public async Task UpdatesDoNotAllocate()
    {
        var synth = New("drone", true);
        TreeItem[] items = [New("ping2"), new TreeGroup { Items = [synth, New("drone", true)] }];
        _tree.Update(items);
        await ServerFixture.Until(() => synth.Count == 1);
        await _server.SyncAsync();
        for (int i = 0; i < 3; i++)
            Frame(i);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
            Frame(i);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);

        void Frame(int i)
        {
            synth.Set("freq", i); // a value that changes all the time costs nothing either
            _tree.Update(items);
        }
    }

    [Fact]
    public async Task TheLastPlayedSynthFollowsAndOlderOnesKeepTheirValues()
    {
        var synth = New("drone");
        for (int i = 1; i <= 3; i++)
        {
            synth.Set("freq", i);
            synth.Play();
            _tree.Update([synth]);
        }
        synth.Set("freq", 100);
        _tree.Update([synth]);
        Assert.Equal(3, synth.Count);
        var slot = await _fixture.TreeOf(synth.Node!.Id);
        Assert.Equal([1.0, 2, 100], slot.Children.Select(s => s.Controls["freq"]));
    }

    [Fact]
    public async Task AReleasedSynthFadesOutAsItIs()
    {
        var synth = New("held");
        synth.Set("freq", 1);
        synth.Play();
        _tree.Update([synth]);
        await _server.SyncAsync();
        synth.Release();
        _tree.Update([synth]);
        synth.Set("freq", 2);
        _tree.Update([synth]);
        Assert.Equal(1, (await _fixture.TreeOf(synth.Node!.Id)).Children.Single().Controls["freq"]);
    }

    [Fact]
    public async Task HoldFollowsItsValuesAndFadesOut()
    {
        var synth = New("held", true);
        synth.Set("freq", 100);
        _tree.Update([synth]);
        synth.Set("freq", 200);
        _tree.Update([synth]);
        Assert.Equal(200, (await _fixture.TreeOf(synth.Node!.Id)).Children.Single().Controls["freq"]);
        synth.Hold = false;
        _tree.Update([synth]);
        await _server.SyncAsync();
        Assert.Equal(1, synth.Count); // it fades
        await ServerFixture.Until(() => synth.Count == 0);
        Assert.False(synth.HasEnded);
    }

    [Fact]
    public async Task AHeldSynthThatEndsStartsAgainOnlyWhenAsked()
    {
        var synth = New("ping2", true);
        _tree.Update([synth]);
        await ServerFixture.Until(() => { _tree.Update([synth]); return synth.HasEnded; });
        _tree.Update([synth]);
        Assert.Equal(0, synth.Count);
        synth.Hold = false;
        _tree.Update([synth]);
        synth.Hold = true;
        _tree.Update([synth]);
        Assert.Equal(1, synth.Count);
    }

    [Fact]
    public async Task ReleaseEndsPlayedSynthsAndNotTheHeldOne()
    {
        var synth = New("held", true);
        for (int i = 0; i < 3; i++)
            synth.Play();
        _tree.Update([synth]);
        Assert.Equal(4, synth.Count);
        await _server.SyncAsync();
        synth.Release();
        _tree.Update([synth]);
        await ServerFixture.Until(() => synth.Count == 1);
        _tree.Update([synth]);
        Assert.False(synth.HasEnded);
        synth.MaxSynths = 2;
        for (int i = 0; i < 5; i++)
            synth.Play();
        _tree.Update([synth]);
        Assert.Equal(2, synth.Count);
    }

    [Fact]
    public async Task FreeAllStartsHeldSynthsNewAndEndsPlayedOnes()
    {
        var held = New("drone", true);
        var played = New("drone");
        TreeItem[] items = [held, new TreeGroup { Items = [played] }];
        played.Play();
        _tree.Update(items);
        await _server.SyncAsync();
        var before = ((Slot)held.Node!).Synths.Single();
        for (int i = 0; i < 2; i++) // also twice in a row
        {
            _tree.FreeAll();
            _tree.Update(items);
        }
        Assert.Equal((1, 0), (held.Count, played.Count));
        await Same(items);
        await ServerFixture.Until(() => before.State == NodeState.Ended);
        Assert.False(held.HasEnded);
    }

    [Fact]
    public async Task ATreeFreedByAnotherProgramComesBack()
    {
        await using var server = await Server.ConnectAsync(port: ServerFixture.Port);
        var tree = new NodeTree(server);
        var held = New("drone", true);
        await ServerFixture.Until(() => { tree.Update([held]); return held.Node!.State == NodeState.Running && held.Count == 1; });
        var root = server.Root;
        using (var other = new System.Net.Sockets.UdpClient())
        {
            var writer = new Osc.OscWriter();
            writer.Begin("/n_free").Add(root.Id).End();
            other.Connect("127.0.0.1", ServerFixture.Port);
            other.Send(writer.Written.Span);
        }
        // Updates go on while the nodes end one after the other.
        await ServerFixture.Until(() => { tree.Update([held]); return root.State == NodeState.Ended; });
        tree.Update([held]);
        Assert.False(held.HasEnded);
        await ServerFixture.Until(() => { tree.Update([held]); return held.Node!.State == NodeState.Running && held.Count == 1; });
    }

    [Fact]
    public async Task EachTriggerReachesTheHeldSynth()
    {
        var to = _server.AllocateControlBus();
        var synth = New("count", true);
        synth.Set("out", to);
        _tree.Update([synth]);
        for (int i = 1; i <= 3; i++)
        {
            synth.Trigger("t_trig");
            _tree.Update([synth]);
            await BusAndBufferTests.Becomes(to, [i]);
        }
        to.Free();
    }

    [Fact]
    public async Task ItemsCanMoveToAnotherServerAfterTheFirstHasGone()
    {
        var synth = New("drone", true);
        var other = await Server.ConnectAsync(port: ServerFixture.Port);
        var tree = new NodeTree(other);
        tree.Update([synth]);
        await other.DisposeAsync();
        tree.Update([]);
        _tree.Update([synth]);
        Assert.Equal(1, synth.Count);
    }

    [Fact]
    public async Task ControlsFollowBusesAndGoBackToValues()
    {
        var from = _server.AllocateControlBus();
        var to = _server.AllocateControlBus();
        from.Set(5);
        var synth = New("relay", true);
        synth.Set("out", to);
        synth.Map("value", from);
        _tree.Update([synth]);
        await BusAndBufferTests.Becomes(to, [5]);
        synth.Set("value", 3);
        _tree.Update([synth]);
        await BusAndBufferTests.Becomes(to, [3]);
        synth.Map("value", from);
        _tree.Update([synth]);
        await BusAndBufferTests.Becomes(to, [5]);
        from.Free();
        to.Free();
    }

    [Fact]
    public async Task ANewSynthDefIsLoadedAndReplacesTheHeldSynth()
    {
        var old = SynthDefFile.Load(SynthDefTests.PathOf("drone"))[0];
        SynthDef Changed(float value) => new("changing", old.Constants, [value], old.Names, old.UGens);
        var synth = new TreeSynth(Changed(1)) { Hold = true };
        await ServerFixture.Until(() => { _tree.Update([synth]); return synth.Count == 1; });
        synth.Def = Changed(2); // the same name, as after a change of the file
        _tree.Update([synth]);
        Assert.Equal(1, synth.Count); // goes on until the new one is there
        double Freq(ServerNode n) => n.Children.Single().Controls["freq"];
        for (int i = 0; i < 100 && Freq(await _fixture.TreeOf(synth.Node!.Id)) != 2; i++)
        {
            await Task.Delay(10);
            _tree.Update([synth]);
        }
        Assert.Equal(2, Freq(await _fixture.TreeOf(synth.Node!.Id)));
        Assert.False(synth.HasEnded);
    }

    [Fact]
    public async Task MistakesChangeNothing()
    {
        var synth = New("drone", true);
        var group = new TreeGroup { Items = [synth] };
        _tree.Update([group]);
        Assert.Throws<ArgumentException>(() => _tree.Update([group, synth]));
        group.Items = [synth, group];
        Assert.Throws<ArgumentException>(() => _tree.Update([group]));
        Assert.Throws<ArgumentException>(() => new NodeTree(_server).Update([synth]));
        group.Items = [synth];
        _tree.Update([group]);
        await Same([group]);
        Assert.Equal(1, synth.Count);
    }

    [Fact]
    public async Task NeighboursThatFreeTheirSlotsTogetherKeepTheirOrder()
    {
        var synths = Enumerable.Range(0, 8).Select(_ => New("ping14")).ToArray();
        for (int round = 0; round < 10; round++)
        {
            foreach (var synth in synths)
            {
                synth.Set("dur", 0.001f);
                synth.Play();
            }
            _tree.Update(synths);
            await ServerFixture.Until(() => synths.All(s => s.Count == 0 && s.Node!.State == NodeState.Running));
            await Same(synths);
        }
    }

    [Fact]
    public async Task EverythingComesBackAfterACrash()
    {
        const int port = 57198;
        await using var server = await Server.StartAsync(new() { Port = port });
        var samples = new float[] { 1, 2, 3 };
        var buffer = await server.Buffers.FromSamplesAsync(samples);
        var bus = server.AllocateControlBus();
        var tree = new NodeTree(server);
        var held = new TreeSynth(SynthDefFile.Load(SynthDefTests.PathOf("held"))[0]) { Hold = true };
        held.Set("freq", 333);
        var ping = new TreeSynth(SynthDefFile.Load(SynthDefTests.PathOf("ping2"))[0]);
        TreeItem[] items = [ping, new TreeGroup { Items = [held] }];
        await ServerFixture.Until(() => { tree.Update(items); return held.Count == 1; });

        var exited = new TaskCompletionSource();
        server.Exited += _ => exited.TrySetResult();
        ServerFixture.Ask(port, "/quit"); // as if by another program
        await exited.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(server.IsRunning);
        ping.Play(); // comes too late or too early, and is left out
        tree.Update(items);
        Assert.Throws<InvalidOperationException>(() => server.Root.AddGroup());

        for (int round = 0; round < 2; round++) // the second time while it runs
        {
            await server.RestartAsync();
            Assert.True(server.IsRunning);
            Assert.Equal(samples, await buffer.GetAsync());
            tree.Update(items);
            Assert.Equal((1, 0), (held.Count, ping.Count));
            await server.SyncAsync();
            var top = (await ServerFixture.TreeOf(server, server.Root.Id, port)).Children.Single();
            Assert.Equal(items.Select(i => i.Node!.Id), top.ChildIds);
            Assert.Equal(333, top.Children[1].Children.Single().Children.Single().Controls["freq"]);
        }
        Assert.NotEqual(bus.Index, server.AllocateControlBus().Index);
    }

    [Fact]
    public async Task AJoinedServerIsJoinedAgain()
    {
        await using var server = await Server.ConnectAsync(port: ServerFixture.Port);
        var tree = new NodeTree(server);
        var held = new TreeSynth(_fixture.Defs["held"]) { Hold = true };
        await ServerFixture.Until(() => { tree.Update([held]); return held.Count == 1; });
        await server.RestartAsync();
        tree.Update([held]);
        Assert.Equal(1, held.Count);
        await ServerFixture.Until(() => held.Node!.State == NodeState.Running);
        Assert.True(_server.IsRunning);
    }
}
