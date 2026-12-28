using VL.Core.Import;

namespace SCSynth.Vvvv.Nodes;

/// <summary>Starts scsynth, SuperCollider's audio server, and starts it again if it ends by itself.</summary>
[ProcessNode(Name = "Server")]
public sealed class ServerNode : IDisposable
{
    readonly ServerHolder _server = new();

    /// <param name="isRunning">scsynth is ready.</param>
    /// <param name="error">Why it doesn't run, or what it refused last.</param>
    /// <param name="executable">Path of scsynth. Empty looks for an installed SuperCollider.</param>
    /// <param name="device">Audio device, as scsynth names it. Empty uses the default of the system.</param>
    /// <param name="outputs">Number of audio outputs.</param>
    /// <param name="inputs">Number of audio inputs.</param>
    /// <param name="sampleRate">Sample rate in Hz. 0 uses that of the device.</param>
    /// <param name="latency">How many seconds ahead commands are sent. With 0 they happen as soon as they arrive. A little more than the time of a frame makes their timing even.</param>
    /// <param name="port">UDP port. Each scsynth on a computer needs its own.</param>
    /// <param name="allowNetwork">Lets other computers join. Only use it in a network you trust: scsynth has no password.</param>
    /// <param name="restart">Ends it and starts it again.</param>
    /// <param name="enabled">Runs it. When switched off, it is ended.</param>
    public Server? Update(out bool isRunning, out string error, string executable = "", string device = "", int outputs = 2, int inputs = 2,
        int sampleRate = 0, float latency = 0, int port = 57110, bool allowNetwork = false, bool restart = false, bool enabled = true) =>
        _server.Update((executable, device, outputs, inputs, sampleRate, latency, port, (allowNetwork, enabled)), enabled,
            () => Server.StartAsync(new ServerOptions
            {
                Executable = NullIfEmpty(executable), Device = NullIfEmpty(device), Outputs = outputs, Inputs = inputs,
                SampleRate = sampleRate > 0 ? sampleRate : null, Port = port, BindAddress = allowNetwork ? "0.0.0.0" : "127.0.0.1",
            }, Seconds(latency)),
            check: false, restart, out isRunning, out error);

    internal static TimeSpan Seconds(float value) => TimeSpan.FromSeconds(Math.Max(0, value));

    static string? NullIfEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    /// <summary>Ends scsynth.</summary>
    public void Dispose() => _server.Dispose();
}

/// <summary>
/// Joins an scsynth that already runs, started by another vvvv, by sclang or on another computer. If it ends or is restarted,
/// it is joined again.
/// </summary>
[ProcessNode(Name = "JoinServer")]
public sealed class JoinServerNode : IDisposable
{
    readonly ServerHolder _server = new();

    /// <param name="isRunning">It was joined.</param>
    /// <param name="error">Why it can't be joined, or what it refused last.</param>
    /// <param name="host">Name or address of its computer.</param>
    /// <param name="port">Its UDP port.</param>
    /// <param name="outputs">How many audio outputs it was started with. This decides which buses are free.</param>
    /// <param name="inputs">How many audio inputs it was started with. This decides which buses are free.</param>
    /// <param name="latency">How many seconds ahead commands are sent. With 0 they happen as soon as they arrive. The clocks of both computers have to agree.</param>
    /// <param name="enabled">Joins it. When switched off, everything of this patch is freed and scsynth goes on.</param>
    public Server? Update(out bool isRunning, out string error, string host = "127.0.0.1", int port = 57110, int outputs = 2, int inputs = 2,
        float latency = 0, bool enabled = true) =>
        _server.Update((host, port, outputs, inputs, latency, enabled), enabled,
            () => Server.ConnectAsync(host, port, ServerNode.Seconds(latency), new ServerOptions { Outputs = outputs, Inputs = inputs }),
            check: true, restart: false, out isRunning, out error);

    /// <summary>Leaves it, and frees everything of this patch there.</summary>
    public void Dispose() => _server.Dispose();
}
