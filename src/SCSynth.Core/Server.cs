using System.Net;
using System.Net.Sockets;
using SCSynth.Nodes;
using SCSynth.Osc;
using SCSynth.SynthDefs;

namespace SCSynth;

/// <summary>What scsynth reports about itself.</summary>
/// <param name="UGens">Running unit generators.</param>
/// <param name="Synths">Synths.</param>
/// <param name="Groups">Groups.</param>
/// <param name="SynthDefs">Loaded SynthDefs.</param>
/// <param name="AverageCpu">Average load in percent.</param>
/// <param name="PeakCpu">Peak load in percent.</param>
/// <param name="NominalSampleRate">The sample rate asked for, in Hz.</param>
/// <param name="ActualSampleRate">The sample rate measured, in Hz.</param>
public sealed record ServerStatus(int UGens, int Synths, int Groups, int SynthDefs,
    float AverageCpu, float PeakCpu, double NominalSampleRate, double ActualSampleRate);

/// <summary>
/// A running scsynth: started by this program with <see cref="StartAsync"/>, or somebody else's joined with
/// <see cref="ConnectAsync"/>.
/// </summary>
/// <remarks>
/// All members can be used from any thread. Events are raised on a background thread and must return quickly: until they do,
/// nothing else arrives from the server.
/// </remarks>
public sealed class Server : IAsyncDisposable
{
    // A bundle that gets longer is sent in several packets.
    const int LongestBundle = 8192;
    const int LongestPacket = 60000;
    static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(5);

    readonly Socket _socket;
    readonly ServerProcess? _process;
    readonly bool _isLocal;
    readonly OscWriter _writer = new();
    readonly Dictionary<int, Node> _nodes = [];
    readonly HashSet<string> _synthDefs = [];
    readonly List<Request> _requests = [];
    readonly SemaphoreSlim _loading = new(1);
    int _bundleDepth;
    int _firstNodeId, _nextNodeId;
    int _nextSync;
    Group? _root;
    volatile bool _closed;

    Server(IPEndPoint address, ServerProcess? process)
    {
        _process = process;
        _isLocal = IPAddress.IsLoopback(address.Address);
        _socket = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp)
        {
            // macOS sends packets above 9 KB only with a larger buffer.
            SendBufferSize = 1 << 18,
            ReceiveBufferSize = 1 << 20,
        };
        _socket.Connect(address);
        new Thread(Receive) { IsBackground = true, Name = "scsynth replies" }.Start();
    }

    /// <summary>Everything this program makes on the server is inside this group.</summary>
    public Group Root => _root!;

    /// <summary>
    /// How far ahead of time commands are sent. With 0 they happen when they arrive, at the start of the next block. With a
    /// few milliseconds more than the longest delay on the way, their timing becomes exact.
    /// </summary>
    public TimeSpan Latency { get; init; }

    /// <summary>A line that scsynth printed. Only for a server started by this program.</summary>
    public event Action<string>? Output;

    /// <summary>scsynth refused a command, such as a synth of an unknown SynthDef.</summary>
    public event Action<string>? Error;

    /// <summary>A server started by this program has ended without being asked to. All nodes are gone.</summary>
    public event Action<int>? Exited;

    /// <summary>Whether the connection was closed or scsynth has ended.</summary>
    public bool IsClosed => _closed;

    internal object Gate { get; } = new();

    /// <summary>Starts scsynth and returns once it is ready.</summary>
    /// <param name="options">How to start it. Null uses the defaults.</param>
    /// <param name="latency">See <see cref="Latency"/>.</param>
    /// <param name="cancel">Stops waiting and ends scsynth.</param>
    /// <exception cref="ScException">scsynth is not installed, the port is taken, or it does not become ready.</exception>
    public static async Task<Server> StartAsync(ServerOptions? options = null, TimeSpan latency = default, CancellationToken cancel = default)
    {
        options ??= new();
        var address = new IPEndPoint(IPAddress.TryParse(options.BindAddress, out var bind) && !bind.Equals(IPAddress.Any) ? bind : IPAddress.Loopback, options.Port);
        if (!IsFree(address))
            throw new ScException($"UDP port {options.Port} is taken, perhaps by another scsynth. Connect to it, or choose another port.");

        var process = ServerProcess.Start(options);
        var server = new Server(address, process) { Latency = latency };
        process.Output += line => server.Output?.Invoke(line);
        process.Exited += server.OnProcessExited;
        try
        {
            var stop = DateTime.UtcNow + options.StartTimeout;
            while (!await server.AnswersAsync(cancel).ConfigureAwait(false))
            {
                if (process.HasExited)
                    throw new ScException($"scsynth ended while starting:{Environment.NewLine}{process.LastOutput}");
                if (DateTime.UtcNow > stop)
                    throw new ScException($"scsynth did not become ready within {options.StartTimeout.TotalSeconds:0} s:{Environment.NewLine}{process.LastOutput}");
            }
            await server.JoinAsync(cancel).ConfigureAwait(false);
            return server;
        }
        catch
        {
            server.Close();
            process.Dispose();
            throw;
        }
    }

    /// <summary>Joins an scsynth that already runs, here or on another computer. Others can use it at the same time.</summary>
    /// <param name="host">Name or address of its computer.</param>
    /// <param name="port">Its UDP port.</param>
    /// <param name="latency">See <see cref="Latency"/>.</param>
    /// <param name="cancel">Stops waiting.</param>
    /// <exception cref="ScException">Nothing answers there.</exception>
    public static async Task<Server> ConnectAsync(string host = "127.0.0.1", int port = 57110, TimeSpan latency = default, CancellationToken cancel = default)
    {
        IPAddress address;
        try
        {
            address = (await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, cancel).ConfigureAwait(false)).First();
        }
        catch (Exception e) when (e is SocketException or InvalidOperationException)
        {
            throw new ScException($"The address of '{host}' was not found.", e);
        }
        var server = new Server(new(address, port), null) { Latency = latency };
        try
        {
            for (int attempt = 0; !await server.AnswersAsync(cancel).ConfigureAwait(false); attempt++)
                if (attempt == 10)
                    throw new ScException($"No scsynth answers at {host}, UDP port {port}.");
            await server.JoinAsync(cancel).ConfigureAwait(false);
            return server;
        }
        catch
        {
            server.Close();
            throw;
        }
    }

    /// <summary>Asks scsynth for its load and counts.</summary>
    public async Task<ServerStatus> GetStatusAsync(CancellationToken cancel = default)
    {
        var m = await AskAsync("/status", null, r => r.Address == "/status.reply", ReplyTimeout, cancel).ConfigureAwait(false);
        return new(m.Int(1), m.Int(2), m.Int(3), m.Int(4), (float)m.Number(5), (float)m.Number(6), m.Number(7), m.Number(8));
    }

    /// <summary>Returns once scsynth has carried out everything sent before.</summary>
    public async Task SyncAsync(CancellationToken cancel = default)
    {
        if (Latency > TimeSpan.Zero)
            await Task.Delay(Latency, cancel).ConfigureAwait(false);
        var id = Interlocked.Increment(ref _nextSync);
        await AskAsync("/sync", w => w.Add(id), r => r.Address == "/synced" && r.Int(0) == id, ReplyTimeout, cancel).ConfigureAwait(false);
    }

    /// <summary>Loads the first SynthDef of a compiled file (.scsyndef).</summary>
    public async Task<SynthDef> LoadSynthDefAsync(string path, CancellationToken cancel = default)
    {
        var defs = SynthDefFile.Load(path);
        if (defs.Count == 0)
            throw new InvalidDataException($"{path} has no SynthDef.");
        await LoadSynthDefsAsync(defs, cancel).ConfigureAwait(false);
        return defs[0];
    }

    /// <summary>Sends SynthDefs to scsynth and returns once they can be used. One with the same name is replaced.</summary>
    public async Task LoadSynthDefsAsync(IReadOnlyList<SynthDef> defs, CancellationToken cancel = default)
    {
        // scsynth doesn't say which one an answer is for, so there is only one at a time.
        await _loading.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            foreach (var def in defs)
            {
                var bytes = SynthDefFile.Write(def);
                if (bytes.Length <= LongestPacket)
                    await AskAsync("/d_recv", w => w.Add(bytes), IsDone("/d_recv"), ReplyTimeout, cancel).ConfigureAwait(false);
                else
                    await LoadThroughFileAsync(def, bytes, cancel).ConfigureAwait(false);
                lock (Gate)
                    _synthDefs.Add(def.Name);
            }
        }
        finally
        {
            _loading.Release();
        }
    }

    /// <summary>
    /// Sends all commands until it is disposed together, so that they happen in the same block. Other threads wait meanwhile:
    /// keep it short, and don't use await inside.
    /// </summary>
    /// <example><code>using (server.Bundle()) { a["freq"] = 440; b["freq"] = 660; }</code></example>
    public BundleScope Bundle()
    {
        Monitor.Enter(Gate);
        _bundleDepth++;
        return new(this);
    }

    /// <summary>Ends a bundle.</summary>
    public readonly struct BundleScope : IDisposable
    {
        readonly Server _server;
        internal BundleScope(Server server) => _server = server;

        /// <summary>Sends the bundle.</summary>
        public void Dispose()
        {
            if (--_server._bundleDepth == 0)
                _server.Flush();
            Monitor.Exit(_server.Gate);
        }
    }

    /// <summary>
    /// Frees all nodes of this program. A server started by it is asked to quit, and ended if it doesn't within two seconds.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (!_closed)
        {
            try
            {
                if (_process is not null)
                {
                    _process.Exited -= OnProcessExited;
                    await AskAsync("/quit", null, IsDone("/quit"), TimeSpan.FromSeconds(1), default).ConfigureAwait(false);
                }
                else
                {
                    Root.Free();
                    await SyncAsync().ConfigureAwait(false);
                    await AskAsync("/notify", w => w.Add(0), IsDone("/notify"), TimeSpan.FromSeconds(1), default).ConfigureAwait(false);
                }
            }
            catch (Exception e) when (e is ScException or ObjectDisposedException)
            {
                // It doesn't answer any more.
            }
            Close();
        }
        if (_process is not null)
        {
            await _process.WaitForExitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            _process.Dispose();
        }
    }

    // ---- For nodes. All of these need the lock on Gate.

    internal bool IsLoaded(SynthDef def) => _synthDefs.Contains(def.Name);

    internal int Register(Node node)
    {
        // Each client has its own range of ids, as in sclang: 26 bits below the number of the client.
        do
        {
            if (++_nextNodeId >= _firstNodeId + (1 << 26) - 1000)
                _nextNodeId = _firstNodeId;
        }
        while (_nodes.ContainsKey(_nextNodeId));
        _nodes.Add(_nextNodeId, node);
        return _nextNodeId;
    }

    internal void Unregister(Node node) => _nodes.Remove(node.Id);

    /// <summary>Starts a command. End it with <see cref="EndCommand"/>.</summary>
    internal OscWriter Command(string address)
    {
        if (_writer.Length == 0)
            _writer.BeginBundle(Latency > TimeSpan.Zero ? OscWriter.TimeTag(DateTime.UtcNow + Latency) : OscWriter.Immediately);
        return _writer.Begin(address);
    }

    internal void EndCommand()
    {
        _writer.End();
        if (_bundleDepth == 0 || _writer.Length > LongestBundle)
            Flush();
    }

    // ----

    static bool IsFree(IPEndPoint address)
    {
        using var probe = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            probe.ExclusiveAddressUse = true;
            probe.Bind(address);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    static Func<OscMessage, bool> IsDone(string command) => r => r.Address == "/done" && r.Text(0) == command;

    async Task<bool> AnswersAsync(CancellationToken cancel)
    {
        try
        {
            await AskAsync("/status", null, r => r.Address == "/status.reply", TimeSpan.FromMilliseconds(200), cancel).ConfigureAwait(false);
            return true;
        }
        catch (ScException)
        {
            return false;
        }
    }

    async Task JoinAsync(CancellationToken cancel)
    {
        var reply = await AskAsync("/notify", w => w.Add(1), IsDone("/notify"), ReplyTimeout, cancel).ConfigureAwait(false);
        lock (Gate)
        {
            _firstNodeId = _nextNodeId = (reply.Int(1) << 26) + 1000;
            _root = new Group(this, null);
        }
        await SyncAsync(cancel).ConfigureAwait(false);
    }

    async Task LoadThroughFileAsync(SynthDef def, byte[] bytes, CancellationToken cancel)
    {
        if (!_isLocal)
            throw new ScException($"SynthDef '{def.Name}' is too large to be sent to another computer ({bytes.Length} bytes).");
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.scsyndef");
        try
        {
            await File.WriteAllBytesAsync(path, bytes, cancel).ConfigureAwait(false);
            await AskAsync("/d_load", w => w.Add(path), IsDone("/d_load"), ReplyTimeout, cancel).ConfigureAwait(false);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Sends a command at once, past any bundle and latency, and returns its answer.</summary>
    async Task<OscMessage> AskAsync(string address, Action<OscWriter>? addArguments, Func<OscMessage, bool> isAnswer, TimeSpan timeout, CancellationToken cancel)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        var writer = new OscWriter();
        writer.Begin(address);
        addArguments?.Invoke(writer);
        writer.End();

        var request = new Request(address, isAnswer);
        lock (_requests)
            _requests.Add(request);
        try
        {
            Send(writer.Written.Span);
            return await request.Answer.Task.WaitAsync(timeout, cancel).ConfigureAwait(false);
        }
        catch (TimeoutException e)
        {
            throw new ScException($"scsynth did not answer {address}.", e);
        }
        finally
        {
            lock (_requests)
                _requests.Remove(request);
        }
    }

    void Flush()
    {
        if (_writer.Length == 0)
            return;
        Send(_writer.Written.Span);
        _writer.Clear();
    }

    void Send(ReadOnlySpan<byte> packet)
    {
        if (_closed)
            return;
        try
        {
            _socket.Send(packet);
        }
        catch (Exception e) when (e is SocketException { SocketErrorCode: SocketError.ConnectionRefused or SocketError.ConnectionReset } or ObjectDisposedException)
        {
            // Nobody listens (yet, or any more). Whoever waits for an answer finds out by the timeout.
        }
    }

    void Receive()
    {
        var buffer = new byte[65536];
        var messages = new List<OscMessage>();
        while (!_closed)
        {
            int length;
            try
            {
                length = _socket.Receive(buffer);
            }
            catch (SocketException) when (!_closed)
            {
                Thread.Sleep(1); // nobody listens yet
                continue;
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                return;
            }
            messages.Clear();
            OscMessage.TryRead(buffer.AsSpan(0, length), messages);
            foreach (var message in messages)
                Handle(message);
        }
    }

    void Handle(OscMessage message)
    {
        if (message.Address.StartsWith("/n_", StringComparison.Ordinal))
        {
            Action? raise = null;
            lock (Gate)
                if (_nodes.TryGetValue(message.Int(0), out var node))
                    raise = node.Handle(message.Address);
            raise?.Invoke();
            return;
        }

        var failed = message.Address == "/fail";
        Request? request;
        lock (_requests)
            request = _requests.Find(r => failed ? r.Address == message.Text(0) : r.IsAnswer(message));
        if (request is not null)
        {
            if (failed)
                request.Answer.TrySetException(new ScException($"scsynth refused {message.Text(0)}: {message.Text(1).Trim()}"));
            else
                request.Answer.TrySetResult(message);
            return;
        }
        if (!failed)
            return;

        var command = message.Text(0);
        if (command == "/s_new")
        {
            _ = FindFailedSynthsAsync(message.Text(1).Trim());
            return;
        }
        // A synth can end by itself just before a command for it arrives, and another program can free the group around a slot.
        // That is no error.
        if (!((command.StartsWith("/n_", StringComparison.Ordinal) || command == "/g_new") && message.Text(1).EndsWith("not found", StringComparison.Ordinal)))
            Error?.Invoke($"{command}: {message.Text(1).Trim()}");
    }

    // scsynth doesn't say which synth it refused. Those that were sent before now and still have not started after a
    // round trip are the ones. A synth that its slot has sent again in the meantime is not.
    async Task FindFailedSynthsAsync(string reason)
    {
        (Synth Synth, int Attempt)[] waiting;
        lock (Gate)
            waiting = _nodes.Values.OfType<Synth>().Where(s => s.State == NodeState.Starting).Select(s => (s, s.Attempt)).ToArray();
        try
        {
            await SyncAsync().ConfigureAwait(false);
        }
        catch (Exception e) when (e is ScException or ObjectDisposedException)
        {
            return;
        }
        foreach (var (synth, attempt) in waiting)
        {
            Action? raise = null;
            lock (Gate)
                if (synth.State == NodeState.Starting && synth.Attempt == attempt)
                    raise = synth.End();
            if (raise is null)
                continue;
            raise();
            if (!synth.IsFreed)
                Error?.Invoke($"/s_new: synth {synth.Id} of '{synth.Def.Name}' was refused: {reason}");
        }
    }

    void OnProcessExited(int exitCode)
    {
        if (_closed)
            return;
        Close();
        Exited?.Invoke(exitCode);
    }

    void Close()
    {
        Action? raise = null;
        lock (Gate)
        {
            if (_closed)
                return;
            _closed = true;
            foreach (var node in _nodes.Values.ToArray())
                raise += node.End();
        }
        _socket.Dispose();
        lock (_requests)
            foreach (var request in _requests)
                request.Answer.TrySetException(new ScException("The connection to scsynth was closed."));
        raise?.Invoke();
    }

    sealed record Request(string Address, Func<OscMessage, bool> IsAnswer)
    {
        public TaskCompletionSource<OscMessage> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
