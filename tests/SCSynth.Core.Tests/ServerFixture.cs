using System.Net.Sockets;
using SCSynth.Osc;
using SCSynth.SynthDefs;
using SCSynth.Tests;

[assembly: CollectionBehavior(DisableTestParallelization = true)]
[assembly: AssemblyFixture(typeof(ServerFixture))]

namespace SCSynth.Tests;

/// <summary>
/// One scsynth for all tests. Tests are skipped if it is not installed. On Linux it needs a running JACK:
/// jackd -r -d dummy
/// </summary>
public sealed class ServerFixture : IAsyncLifetime
{
    public const int Port = 57190;
    Server? _server;

    public Server Server
    {
        get
        {
            Assert.SkipWhen(_server is null, "scsynth is not installed.");
            return _server!;
        }
    }

    public Dictionary<string, SynthDef> Defs { get; } = [];

    public async ValueTask InitializeAsync()
    {
        if (ServerProcess.Find() is null)
            return;
        _server = await Server.StartAsync(new ServerOptions { Port = Port });
        foreach (var name in new[] { "ping1", "ping2", "ping14", "held", "drone", "mixed", "relay", "relay2", "count" })
            Defs[name] = await _server.LoadSynthDefAsync(SynthDefTests.PathOf(name));
    }

    public async ValueTask DisposeAsync()
    {
        if (_server is not null)
            await _server.DisposeAsync();
    }

    /// <summary>Asks scsynth itself what is in a group, over a connection of its own.</summary>
    public Task<ServerNode> TreeOf(int group) => TreeOf(Server, group);

    public static async Task<ServerNode> TreeOf(Server server, int group, int port = Port)
    {
        await server.SyncAsync();
        var reply = Ask(port, "/g_queryTree", group, 1);
        int at = 1;
        return Read(ref at);

        ServerNode Read(ref int i)
        {
            var id = reply.Int(i++);
            var count = reply.Int(i++);
            if (count >= 0)
            {
                var children = new List<ServerNode>();
                for (int n = 0; n < count; n++)
                    children.Add(Read(ref i));
                return new(id, null, children, []);
            }
            var def = reply.Text(i++);
            var controls = new Dictionary<string, double>();
            for (int n = reply.Int(i++); n > 0; n--)
            {
                var name = reply.Text(i++);
                controls[name] = reply.Number(i++);
            }
            return new(id, def, [], controls);
        }
    }

    public static OscMessage Ask(int port, string address, params int[] arguments)
    {
        using var client = new UdpClient();
        client.Client.ReceiveTimeout = 2000;
        client.Connect("127.0.0.1", port);
        var writer = new OscWriter();
        writer.Begin(address);
        foreach (var argument in arguments)
            writer.Add(argument);
        writer.End();
        client.Send(writer.Written.Span);
        System.Net.IPEndPoint? from = null;
        var messages = new List<OscMessage>();
        OscMessage.TryRead(client.Receive(ref from), messages);
        return messages.Single();
    }

    public static async Task Until(Func<bool> condition)
    {
        for (int i = 0; i < 300 && !condition(); i++)
            await Task.Delay(10);
        Assert.True(condition(), "It did not happen within 3 s.");
    }
}

public sealed record ServerNode(int Id, string? Def, List<ServerNode> Children, Dictionary<string, double> Controls)
{
    public int[] ChildIds => Children.Select(c => c.Id).ToArray();
}
