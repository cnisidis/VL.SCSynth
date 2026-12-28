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
/// Commands go over UDP, which can lose packets when hundreds are sent at once. Use <see cref="Bundle"/> for many commands.
/// </remarks>
public sealed class Server : IAsyncDisposable
{
    // A bundle that gets longer is sent in several packets.
    const int LongestBundle = 8192;
    const int LongestPacket = 60000;
    static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(5);

    readonly Socket _socket;
    readonly IPEndPoint _address;
    readonly ServerOptions _options;
    readonly bool _isOwn;
    ServerProcess? _process;
    readonly bool _isLocal;
    readonly OscWriter _writer = new();
    readonly Dictionary<int, Node> _nodes = [];
    readonly Dictionary<string, SynthDef> _synthDefs = [];
    readonly List<Request> _requests = [];
    readonly SemaphoreSlim _loading = new(1);
    int _bundleDepth;
    int _firstNodeId, _nextNodeId;
    int _nextSync;
    Group? _root;
    volatile bool _closed, _running;

    Server(IPEndPoint address, ServerOptions options, bool isOwn)
    {
        _address = address;
        _options = options;
        _isOwn = isOwn;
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

    /// <summary>
    /// Everything this program makes on the server is inside this group. After <see cref="RestartAsync"/> it is a new one.
    /// </summary>
    public Group Root => _root!;

    /// <summary>The outputs of the audio device.</summary>
    public AudioBus Outputs { get; private set; } = null!;

    /// <summary>The inputs of the audio device.</summary>
    public AudioBus Inputs { get; private set; } = null!;

    /// <summary>The sample buffers of this program.</summary>
    public SampleBuffers Buffers { get; private set; } = null!;

    NumberPool AudioBuses { get; set; } = null!;
    NumberPool ControlBuses { get; set; } = null!;

    /// <summary>Takes free audio channels, to send audio from one synth to another.</summary>
    /// <exception cref="ScException">Not enough channels are free.</exception>
    public AudioBus AllocateAudioBus(int channels = 1) => new(this, AudioBuses, AudioBuses.Take(channels), channels);

    /// <summary>Takes free control channels. They keep the last value of whoever used them before.</summary>
    /// <exception cref="ScException">Not enough channels are free.</exception>
    public ControlBus AllocateControlBus(int channels = 1) => new(this, ControlBuses, ControlBuses.Take(channels), channels);

    /// <summary>
    /// How far ahead of time commands are sent. With 0 they happen when they arrive, at the start of the next block. With a
    /// few milliseconds more than the longest delay on the way, their timing becomes exact.
    /// </summary>
    public TimeSpan Latency { get; init; }

    /// <summary>A line that scsynth printed. Only for a server started by this program.</summary>
    public event Action<string>? Output;

    /// <summary>scsynth refused a command, such as a synth of an unknown SynthDef.</summary>
    public event Action<string>? Error;

    /// <summary>
    /// A server started by this program has ended without being asked to, with its exit code. All nodes are gone.
    /// <see cref="RestartAsync"/> brings it back.
    /// </summary>
    public event Action<int>? Exited;

    /// <summary>The server is back after <see cref="RestartAsync"/>. Nodes have to be made again.</summary>
    public event Action? Restarted;

    /// <summary>
    /// Whether it is ready. False after scsynth has ended, during a restart, and after <see cref="DisposeAsync"/>.
    /// A joined server that ends without a word is not noticed.
    /// </summary>
    public bool IsRunning => _running;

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
        var server = new Server(address, options, true) { Latency = latency };
        try
        {
            await server.StartProcessAsync(cancel).ConfigureAwait(false);
            await server.JoinAsync(cancel).ConfigureAwait(false);
            server._running = true;
            return server;
        }
        catch
        {
            server.Close();
            server._process?.Dispose();
            throw;
        }
    }

    /// <summary>Joins an scsynth that already runs, here or on another computer. Others can use it at the same time.</summary>
    /// <param name="host">Name or address of its computer.</param>
    /// <param name="port">Its UDP port.</param>
    /// <param name="latency">See <see cref="Latency"/>.</param>
    /// <param name="startedWith">
    /// How it was started, as far as it is known. Only the numbers of inputs, outputs, buses and buffers matter: without them,
    /// those that scsynth has by default are assumed.
    /// </param>
    /// <param name="cancel">Stops waiting.</param>
    /// <exception cref="ScException">Nothing answers there.</exception>
    public static async Task<Server> ConnectAsync(string host = "127.0.0.1", int port = 57110, TimeSpan latency = default,
        ServerOptions? startedWith = null, CancellationToken cancel = default)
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
        var server = new Server(new(address, port), startedWith ?? new(), false) { Latency = latency };
        try
        {
            await server.FindAsync(cancel).ConfigureAwait(false);
            await server.JoinAsync(cancel).ConfigureAwait(false);
            server._running = true;
            return server;
        }
        catch
        {
            server.Close();
            throw;
        }
    }

    /// <summary>
    /// Ends scsynth if it still runs, and starts it again in the same way. A server that was joined is not ended, only joined
    /// again. SynthDefs and buffers are loaded again; buses and buffers keep their numbers. Nodes are gone: a
    /// <see cref="Trees.NodeTree"/> makes its own again, others have to be made again on <see cref="Restarted"/>.
    /// </summary>
    /// <exception cref="ScException">It can't be started or found. It can be tried again.</exception>
    public async Task RestartAsync(CancellationToken cancel = default)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        await _loading.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            if (_running)
                await LeaveAsync().ConfigureAwait(false);
            EndAll("The server is restarting.");
            if (_isOwn)
            {
                await EndProcessAsync().ConfigureAwait(false);
                await StartProcessAsync(cancel).ConfigureAwait(false);
            }
            else
                await FindAsync(cancel).ConfigureAwait(false);
            await JoinAsync(cancel).ConfigureAwait(false);

            SynthDef[] defs;
            lock (Gate)
                defs = [.. _synthDefs.Values];
            await SendSynthDefsAsync(defs, cancel).ConfigureAwait(false);
            await Buffers.FillAgainAsync(Report, cancel).ConfigureAwait(false);
            _running = true;
        }
        finally
        {
            _loading.Release();
        }
        Restarted?.Invoke();
    }

    /// <summary>Asks scsynth for its load and counts.</summary>
    public async Task<ServerStatus> GetStatusAsync(CancellationToken cancel = default)
    {
        var m = await AskAsync("/status", null, r => r.Address == "/status.reply", cancel).ConfigureAwait(false);
        return new(m.Int(1), m.Int(2), m.Int(3), m.Int(4), (float)m.Number(5), (float)m.Number(6), m.Number(7), m.Number(8));
    }

    /// <summary>
    /// Asks whether scsynth still answers and still has the nodes of this program. False after somebody else has ended or
    /// restarted a server that was joined. <see cref="RestartAsync"/> joins it again.
    /// </summary>
    public async Task<bool> IsAliveAsync(CancellationToken cancel = default)
    {
        int root;
        lock (Gate)
        {
            if (!_running)
                return false;
            root = LiveRoot().Id;
        }
        // Three times, because a single packet can get lost.
        for (int i = 0; i < 3; i++)
            try
            {
                await AskAsync("/n_query", w => w.Add(root), r => r.Address == "/n_info" && r.Int(0) == root, cancel, TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                return true;
            }
            catch (ScException)
            {
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        return false;
    }

    /// <summary>Returns once scsynth has carried out everything sent before.</summary>
    public async Task SyncAsync(CancellationToken cancel = default)
    {
        if (Latency > TimeSpan.Zero)
            await Task.Delay(Latency, cancel).ConfigureAwait(false);
        var id = Interlocked.Increment(ref _nextSync);
        await AskAsync("/sync", w => w.Add(id), r => r.Address == "/synced" && r.Int(0) == id, cancel).ConfigureAwait(false);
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
        await _loading.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            await SendSynthDefsAsync(defs, cancel).ConfigureAwait(false);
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
        if (_closed)
            return;
        if (_running)
            await LeaveAsync().ConfigureAwait(false);
        Close();
        await EndProcessAsync().ConfigureAwait(false);
    }

    // ---- For buses, buffers and trees.

    internal string PathOnServer(string path) => _isLocal ? Path.GetFullPath(path) : path;

    /// <summary>Sends a command at once, past any bundle and latency.</summary>
    internal void SendNow(string address, Action<OscWriter>? addArguments)
    {
        var writer = new OscWriter();
        writer.Begin(address);
        addArguments?.Invoke(writer);
        writer.End();
        Send(writer.Written.Span);
    }

    internal void Report(string error) => Error?.Invoke(error);

    internal bool IsNewest(SynthDef def)
    {
        lock (Gate)
            return _synthDefs.GetValueOrDefault(def.Name) == def;
    }

    // ---- For nodes. All of these need the lock on Gate.

    internal bool IsLoaded(SynthDef def) => _synthDefs.ContainsKey(def.Name);

    // Another program can free everything, and a server that quits reports all nodes as ended shortly before it is gone.
    internal Group LiveRoot()
    {
        if (_root!.State == NodeState.Ended)
            _root = new Group(this, null);
        return _root;
    }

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
            await AskAsync("/status", null, r => r.Address == "/status.reply", cancel, TimeSpan.FromMilliseconds(200)).ConfigureAwait(false);
            return true;
        }
        catch (ScException)
        {
            return false;
        }
    }

    async Task StartProcessAsync(CancellationToken cancel)
    {
        if (!IsFree(_address))
            throw new ScException($"UDP port {_address.Port} is taken, perhaps by another scsynth. Connect to it, or choose another port.");
        var process = _process = ServerProcess.Start(_options);
        process.Output += line => Output?.Invoke(line);
        process.Exited += OnProcessExited;
        var stop = DateTime.UtcNow + _options.StartTimeout;
        while (!await AnswersAsync(cancel).ConfigureAwait(false))
        {
            if (process.HasExited)
                throw new ScException($"scsynth ended while starting:{Environment.NewLine}{process.LastOutput}");
            if (DateTime.UtcNow > stop)
                throw new ScException($"scsynth did not become ready within {_options.StartTimeout.TotalSeconds:0} s:{Environment.NewLine}{process.LastOutput}");
        }
    }

    async Task EndProcessAsync()
    {
        if (_process is null)
            return;
        _process.Exited -= OnProcessExited;
        await _process.WaitForExitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        _process.Dispose();
        _process = null;
    }

    async Task FindAsync(CancellationToken cancel)
    {
        for (int attempt = 0; !await AnswersAsync(cancel).ConfigureAwait(false); attempt++)
            if (attempt == 10)
                throw new ScException($"No scsynth answers at {_address.Address}, UDP port {_address.Port}.");
    }

    // Asks an own server to quit, and leaves another one clean.
    async Task LeaveAsync()
    {
        _running = false;
        try
        {
            if (_isOwn)
                await AskAsync("/quit", null, IsDone("/quit"), default, TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            else
            {
                Root.Free();
                await SyncAsync().ConfigureAwait(false);
                await AskAsync("/notify", w => w.Add(0), IsDone("/notify"), default, TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is ScException or ObjectDisposedException)
        {
            // It doesn't answer any more.
        }
    }

    async Task JoinAsync(CancellationToken cancel)
    {
        var reply = await AskAsync("/notify", w => w.Add(1), IsDone("/notify"), cancel).ConfigureAwait(false);
        lock (Gate)
        {
            var firstNodeId = (reply.Int(1) << 26) + 1000;
            if (firstNodeId != _firstNodeId)
                _firstNodeId = _nextNodeId = firstNodeId;
            if (Buffers is null)
                Divide(reply.Int(1), Math.Max(1, reply.Int(2)));
            _root = new Group(this, null);
        }
        await SyncAsync(cancel).ConfigureAwait(false);
    }

    // Which buses and buffers are this program's own, by the same rule for all programs.
    void Divide(int program, int programs)
    {
        // What scsynth has if it isn't told.
        int outputs = _options.Outputs ?? 8, inputs = _options.Inputs ?? 8;
        int audio = _options.AudioBuses ?? 1024, control = _options.ControlBuses ?? 16384, buffers = _options.Buffers ?? 1024;

        NumberPool Share(string what, int first, int end)
        {
            var share = Math.Max(0, end - first) / programs;
            return new(what, first + program * share, share);
        }
        Outputs = new(this, null, 0, outputs);
        Inputs = new(this, null, outputs, inputs);
        AudioBuses = Share("audio bus channels", outputs + inputs, audio);
        ControlBuses = Share("control bus channels", 0, control);
        Buffers = new(this, Share("buffers", 0, buffers));
    }

    // scsynth doesn't say which SynthDef an answer is for, so only one is on its way at a time.
    async Task SendSynthDefsAsync(IReadOnlyList<SynthDef> defs, CancellationToken cancel)
    {
        foreach (var def in defs)
        {
            var bytes = SynthDefFile.Write(def);
            if (bytes.Length <= LongestPacket)
                await AskAsync("/d_recv", w => w.Add(bytes), IsDone("/d_recv"), cancel).ConfigureAwait(false);
            else
                await LoadThroughFileAsync(def, bytes, cancel).ConfigureAwait(false);
            lock (Gate)
                _synthDefs[def.Name] = def;
        }
    }

    async Task LoadThroughFileAsync(SynthDef def, byte[] bytes, CancellationToken cancel)
    {
        if (!_isLocal)
            throw new ScException($"SynthDef '{def.Name}' is too large to be sent to another computer ({bytes.Length} bytes).");
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.scsyndef");
        try
        {
            await File.WriteAllBytesAsync(path, bytes, cancel).ConfigureAwait(false);
            await AskAsync("/d_load", w => w.Add(path), IsDone("/d_load"), cancel).ConfigureAwait(false);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Sends a command at once, past any bundle and latency, and returns its answer.</summary>
    internal async Task<OscMessage> AskAsync(string address, Action<OscWriter>? addArguments, Func<OscMessage, bool> isAnswer,
        CancellationToken cancel, TimeSpan? timeout = null, int? buffer = null)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        var request = new Request(address, isAnswer, buffer);
        lock (_requests)
            _requests.Add(request);
        try
        {
            SendNow(address, addArguments);
            return await request.Answer.Task.WaitAsync(timeout ?? ReplyTimeout, cancel).ConfigureAwait(false);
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
        if (message.Address.StartsWith("/n_", StringComparison.Ordinal) && message.Address != "/n_info")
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
            request = _requests.Find(r => failed ? r.IsRefusedBy(message) : r.IsAnswer(message));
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
        Slot[] lost;
        lock (Gate)
        {
            lost = _nodes.Values.OfType<Slot>().Where(s => s.State == NodeState.Starting).ToArray();
            waiting = _nodes.Values.OfType<Synth>().Where(s => s.State == NodeState.Starting).Select(s => (s, s.Attempt)).ToArray();
        }
        try
        {
            await SyncAsync().ConfigureAwait(false);
        }
        catch (Exception e) when (e is ScException or ObjectDisposedException)
        {
            return;
        }
        foreach (var slot in lost)
        {
            Action? raise;
            lock (Gate)
                raise = slot.MakeAgainIfLost();
            raise?.Invoke();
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
        // While it starts or quits, whoever waits for it finds out.
        if (!_running)
            return;
        EndAll("scsynth has ended.");
        Exited?.Invoke(exitCode);
    }

    void EndAll(string reason)
    {
        Action? raise = null;
        lock (Gate)
        {
            _running = false;
            foreach (var node in _nodes.Values.ToArray())
                raise += node.End();
        }
        lock (_requests)
            foreach (var request in _requests)
                request.Answer.TrySetException(new ScException(reason));
        raise?.Invoke();
    }

    void Close()
    {
        _closed = true;
        EndAll("The connection to scsynth was closed.");
        _socket.Dispose();
    }

    sealed record Request(string Address, Func<OscMessage, bool> IsAnswer, int? Buffer)
    {
        // For buffers, scsynth says which one it was about.
        public bool IsRefusedBy(OscMessage fail) =>
            fail.Text(0) == Address && (Buffer is null || fail.Arguments.Count < 3 || fail.Int(2) == Buffer);


        public TaskCompletionSource<OscMessage> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
