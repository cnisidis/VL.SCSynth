using SCSynth.Nodes;

namespace SCSynth.Tests;

public class NodeTests(ServerFixture fixture) : IDisposable
{
    readonly Server _server = fixture.Server;
    readonly Group _group = fixture.Server.Root.AddGroup();

    public void Dispose() => _group.Free();

    [Fact]
    public async Task SynthStartsWithItsValuesAndCanBeSet()
    {
        var synth = _group.AddSynth(fixture.Defs["mixed"], ("amp", 0.75f));
        Assert.Equal(NodeState.Starting, synth.State);
        await ServerFixture.Until(() => synth.State == NodeState.Running);
        var node = Assert.Single((await fixture.TreeOf(_group.Id)).Children);
        Assert.Equal(synth.Id, node.Id);
        Assert.Equal("mixed", node.Def);
        Assert.Equal(0.75, node.Controls["amp"]);
        Assert.Equal(1.5, node.Controls["rate"]);

        synth["rate"] = 2;
        synth.Set("freqs", [10, 20, 30]);
        node = Assert.Single((await fixture.TreeOf(_group.Id)).Children);
        Assert.Equal(2, node.Controls["rate"]);
        Assert.Equal(10, node.Controls["freqs"]);
        Assert.Equal(0.5 + 0.25, node.Controls["amp"]);
    }

    [Fact]
    public async Task SettingAGroupSetsAllSynthsInside()
    {
        var slot = _group.AddSlot();
        slot.Play(fixture.Defs["drone"]);
        slot.Play(fixture.Defs["drone"]);
        _group.Set("freq", 123);
        var tree = await fixture.TreeOf(_group.Id);
        Assert.Equal([123.0, 123.0], tree.Children.Single().Children.Select(s => s.Controls["freq"]));
    }

    [Fact]
    public async Task ASynthThatEndsByItselfIsReportedOnce()
    {
        int ended = 0;
        var synth = _group.AddSynth(fixture.Defs["ping2"]);
        synth.Ended += _ => Interlocked.Increment(ref ended);
        await ServerFixture.Until(() => synth.State == NodeState.Ended);
        synth["dur"] = 1; // does nothing, and is no error
        synth.Free();
        await _server.SyncAsync();
        Assert.Equal(1, ended);
        Assert.Empty((await fixture.TreeOf(_group.Id)).Children);
    }

    [Fact]
    public async Task DoneActionOnePausesTheSynth()
    {
        var synth = _group.AddSynth(fixture.Defs["ping1"]);
        await ServerFixture.Until(() => synth.State == NodeState.Paused);
        synth.Resume();
        await ServerFixture.Until(() => synth.State != NodeState.Starting);
        synth.Free();
        await ServerFixture.Until(() => synth.State == NodeState.Ended);
    }

    [Fact]
    public async Task ReleaseEndsASynthEvenBeforeItRuns()
    {
        var held = _group.AddSynth(fixture.Defs["held"]);
        held.Release(); // at once, without waiting for the server
        var drone = _group.AddSynth(fixture.Defs["drone"]); // has no gate
        drone.Release();
        await ServerFixture.Until(() => held.State == NodeState.Ended && drone.State == NodeState.Ended);
    }

    [Fact]
    public async Task ReorderingKeepsTheSynthsPlaying()
    {
        var nodes = new List<Node> { _group.AddSlot(), _group.AddGroup(), _group.AddSlot(), _group.AddSlot() };
        var synth = ((Slot)nodes[0]).Play(fixture.Defs["held"]);
        Assert.Equal(nodes.Select(n => n.Id), (await fixture.TreeOf(_group.Id)).ChildIds);
        var random = new Random(3);
        for (int i = 0; i < 20; i++)
        {
            var order = nodes.OrderBy(_ => random.Next()).ToArray();
            _group.Order(order);
            Assert.Equal(order, _group.Children);
            Assert.Equal(order.Select(n => n.Id), (await fixture.TreeOf(_group.Id)).ChildIds);
        }
        Assert.Equal(NodeState.Running, synth.State);
        Assert.Throws<ArgumentException>(() => _group.Order(nodes.Take(3).ToArray()));
        Assert.Throws<ArgumentException>(() => _group.Order([nodes[0], nodes[0], nodes[1], nodes[2]]));
    }

    [Fact]
    public async Task ASlotHoldsOverlappingSynthsAndIsEmptyAfterwards()
    {
        var slot = _group.AddSlot();
        for (int i = 0; i < 5; i++)
            slot.Play(fixture.Defs["ping2"], ("dur", 0.2f));
        Assert.Equal(5, (await fixture.TreeOf(slot.Id)).Children.Count);
        await ServerFixture.Until(() => slot.Synths.Count == 0);
        Assert.Equal([slot.Id], (await fixture.TreeOf(_group.Id)).ChildIds);
        Assert.Equal(NodeState.Running, slot.State);
    }

    [Fact]
    public async Task AFullSlotFreesItsOldestSynth()
    {
        var slot = _group.AddSlot(2);
        var synths = Enumerable.Range(0, 5).Select(_ => slot.Play(fixture.Defs["drone"])).ToArray();
        Assert.Equal(synths[3..], slot.Synths);
        Assert.Equal(synths[3..].Select(s => s.Id), (await fixture.TreeOf(slot.Id)).ChildIds);
        await ServerFixture.Until(() => synths[..3].All(s => s.State == NodeState.Ended));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ASlotFreedByItsSynthIsMadeAgainAtItsPlace(int place)
    {
        var slots = Enumerable.Range(0, 3).Select(_ => _group.AddSlot()).ToArray();
        int slotEnded = 0;
        slots[place].Ended += _ => slotEnded++;
        var drone = slots[place].Play(fixture.Defs["drone"]);
        var ping = slots[place].Play(fixture.Defs["ping14"], ("dur", 0.05f));
        await ServerFixture.Until(() => ping.State == NodeState.Ended && drone.State == NodeState.Ended);
        await ServerFixture.Until(() => slots[place].State == NodeState.Running);
        Assert.Equal(slots.Select(s => s.Id), (await fixture.TreeOf(_group.Id)).ChildIds);
        var next = slots[place].Play(fixture.Defs["drone"]);
        await ServerFixture.Until(() => next.State == NodeState.Running);
        Assert.Equal([next.Id], (await fixture.TreeOf(slots[place].Id)).ChildIds);
        Assert.Equal(0, slotEnded);
    }

    [Fact]
    public async Task NoSynthIsLostWhileItsSlotIsMadeAgain()
    {
        // Synths are started all the time while others free the slot, so that some arrive just when it is gone.
        var slot = _group.AddSlot(1000);
        var synths = new List<Synth>();
        var errors = new System.Collections.Concurrent.ConcurrentQueue<string>();
        _server.Error += errors.Enqueue;
        for (int i = 0; i < 300; i++)
        {
            synths.Add(slot.Play(fixture.Defs[i % 10 == 0 ? "ping14" : "drone"], i % 10 == 0 ? [("dur", 0.001f)] : [("freq", i)]));
            if (i % 3 == 0)
                await Task.Delay(1);
        }
        // All have started: they are running, or ended because they were in the slot when it was freed.
        await ServerFixture.Until(() => synths.All(s => s.State != NodeState.Starting));
        await Task.Delay(100);
        var last = slot.Play(fixture.Defs["drone"], ("freq", 1000));
        await ServerFixture.Until(() => last.State == NodeState.Running);
        _server.Error -= errors.Enqueue;
        Assert.Empty(errors);
        var tree = await fixture.TreeOf(slot.Id);
        Assert.Equal(slot.Synths.Select(s => s.Id).Order(), tree.ChildIds.Order());
        Assert.Equal([slot.Id], (await fixture.TreeOf(_group.Id)).ChildIds);
    }

    [Fact]
    public async Task AGroupFreedByAnotherProgramEndsWithAllItsContent()
    {
        var group = _group.AddGroup();
        var slot = group.AddSlot();
        var synth = slot.Play(fixture.Defs["drone"]);
        await ServerFixture.Until(() => synth.State == NodeState.Running);
        using (var other = new System.Net.Sockets.UdpClient())
        {
            var writer = new Osc.OscWriter();
            writer.Begin("/n_free").Add(group.Id).End();
            other.Connect("127.0.0.1", ServerFixture.Port);
            other.Send(writer.Written.Span);
        }
        await ServerFixture.Until(() => group.State == NodeState.Ended && slot.State == NodeState.Ended && synth.State == NodeState.Ended);
        Assert.Empty((await fixture.TreeOf(_group.Id)).Children);
        Assert.Empty(_group.Children);
        Assert.Throws<InvalidOperationException>(() => slot.Play(fixture.Defs["drone"]));
    }

    [Fact]
    public async Task ABundleChangesAllSynthsTogether()
    {
        Synth[] synths;
        using (_server.Bundle())
            synths = Enumerable.Range(0, 1000).Select(_ => _group.AddSynth(fixture.Defs["drone"])).ToArray();
        await ServerFixture.Until(() => synths.All(s => s.State == NodeState.Running));
        using (_server.Bundle())
            foreach (var synth in synths)
                synth["freq"] = synth.Id;
        // The answer with all controls would be too long for one packet, so only the last one is looked at.
        await _server.SyncAsync();
        var reply = Ask(synths[^1].Id);
        Assert.Equal(synths[^1].Id, reply);

        static double Ask(int id)
        {
            using var client = new System.Net.Sockets.UdpClient();
            client.Client.ReceiveTimeout = 2000;
            client.Connect("127.0.0.1", ServerFixture.Port);
            var writer = new Osc.OscWriter();
            writer.Begin("/s_get").Add(id).Add("freq").End();
            client.Send(writer.Written.Span);
            System.Net.IPEndPoint? from = null;
            var messages = new List<Osc.OscMessage>();
            Osc.OscMessage.TryRead(client.Receive(ref from), messages);
            return messages.Single().Number(2);
        }
    }

    [Fact]
    public async Task SettingAValueDoesNotAllocate()
    {
        var synth = _group.AddSynth(fixture.Defs["drone"]);
        await ServerFixture.Until(() => synth.State == NodeState.Running);
        synth["freq"] = 1;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
            synth["freq"] = i;
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
