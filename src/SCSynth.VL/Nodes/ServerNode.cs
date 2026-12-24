using VL.Core.Import;

namespace SCSynth.Vvvv.Nodes;

/// <summary>Starts scsynth, SuperCollider's audio server, and starts it again if it ends by itself.</summary>
[ProcessNode(Name = "Server")]
public sealed class ServerNode : IDisposable
{
    static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(3);

    ServerOptions? _options;
    (string, string, int, int, int, float, int, bool)? _settings;
    Task<Server>? _starting;
    Task? _restarting;
    DateTime _retryAt;
    string? _error, _refused;
    Server? _listening;

    /// <param name="isRunning">scsynth is ready.</param>
    /// <param name="error">Why it doesn't run, or what it refused last.</param>
    /// <param name="executable">Path of scsynth. Empty looks for an installed SuperCollider.</param>
    /// <param name="device">Audio device, as scsynth names it. Empty uses the default of the system.</param>
    /// <param name="outputs">Number of audio outputs.</param>
    /// <param name="inputs">Number of audio inputs.</param>
    /// <param name="sampleRate">Sample rate in Hz. 0 uses that of the device.</param>
    /// <param name="latency">How many seconds ahead commands are sent. With 0 they happen as soon as they arrive. A little more than the time of a frame makes their timing even.</param>
    /// <param name="port">UDP port.</param>
    /// <param name="restart">Ends it and starts it again.</param>
    /// <param name="enabled">Runs it. When switched off, it is ended.</param>
    public Server? Update(out bool isRunning, out string error, string executable = "", string device = "", int outputs = 2, int inputs = 2,
        int sampleRate = 0, float latency = 0, int port = 57110, bool restart = false, bool enabled = true)
    {
        var settings = (executable, device, outputs, inputs, sampleRate, latency, port, enabled);
        if (settings != _settings)
        {
            End();
            (_settings, _retryAt, _error) = (settings, default, null);
            _options = !enabled ? null : new()
            {
                Executable = NullIfEmpty(executable), Device = NullIfEmpty(device), Outputs = outputs, Inputs = inputs,
                SampleRate = sampleRate > 0 ? sampleRate : null, Port = port,
            };
        }

        if (_options is not null && _starting is null && DateTime.UtcNow >= _retryAt)
        {
            var options = _options;
            _starting = Task.Run(() => Server.StartAsync(options, TimeSpan.FromSeconds(Math.Max(0, latency))));
        }
        if (_starting is { IsFaulted: true })
        {
            _error = _starting.Exception!.InnerException!.Message;
            _retryAt = DateTime.UtcNow + RetryAfter;
            _starting = null;
        }

        var server = _starting is { IsCompletedSuccessfully: true } ? _starting.Result : null;
        if (server is not null)
        {
            if (_restarting is { IsCompleted: true })
            {
                if (_restarting.IsFaulted)
                {
                    _error = _restarting.Exception!.InnerException!.Message;
                    _retryAt = DateTime.UtcNow + RetryAfter;
                }
                _restarting = null;
            }
            if (_restarting is null && (restart || !server.IsRunning) && DateTime.UtcNow >= _retryAt)
                _restarting = Task.Run(() => server.RestartAsync());
            _error = server.IsRunning ? Interlocked.Exchange(ref _refused, null) ?? _error : _error;
            if (_listening != server)
            {
                _listening = server;
                _error = null;
                server.Error += e => _refused = e;
            }
        }
        isRunning = server is { IsRunning: true };
        error = _error ?? "";
        return server;
    }

    static string? NullIfEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    void End()
    {
        var starting = _starting;
        var restarting = _restarting;
        _starting = null;
        _restarting = null;
        if (starting is null)
            return;
        // Waits for scsynth to end, so that the port and the audio device are free for the next one.
        Task.Run(async () =>
        {
            try
            {
                var server = await starting.ConfigureAwait(false);
                if (restarting is not null)
                    await restarting.ContinueWith(_ => { }, TaskScheduler.Default).ConfigureAwait(false);
                await server.DisposeAsync().ConfigureAwait(false);
            }
            catch (ScException)
            {
                // It had not started.
            }
        }).Wait(TimeSpan.FromSeconds(4));
    }

    /// <summary>Ends scsynth.</summary>
    public void Dispose() => End();
}
