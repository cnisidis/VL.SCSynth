namespace SCSynth.Vvvv;

/// <summary>Keeps a server running for as long as its settings stay the same, and brings it back when it was lost.</summary>
internal sealed class ServerHolder : IDisposable
{
    static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(3);
    static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(1);

    object? _settings;
    Task<Server>? _starting;
    Task? _restarting;
    Task<bool>? _checking;
    DateTime _retryAt, _checkAt;
    Server? _listening;
    string? _error, _refused;

    /// <param name="settings">What the server depends on. With other settings, the old server is left and a new one is started.</param>
    /// <param name="enabled">Whether there is to be a server.</param>
    /// <param name="start">Starts or joins it.</param>
    /// <param name="check">Asks regularly whether it is still there. Needed for a server that somebody else started.</param>
    /// <param name="restart">Restarts or joins it again.</param>
    /// <param name="isRunning">Whether it is ready.</param>
    /// <param name="error">Why it isn't, or what it refused last.</param>
    public Server? Update<T>(T settings, bool enabled, Func<Task<Server>> start, bool check, bool restart, out bool isRunning, out string error)
        where T : struct, IEquatable<T>
    {
        if (_settings is not T last || !last.Equals(settings))
        {
            End();
            (_settings, _retryAt, _error, _refused) = (settings, default, null, null);
        }

        if (enabled && _starting is null && DateTime.UtcNow >= _retryAt)
            _starting = Task.Run(start);
        if (_starting is { IsFaulted: true })
        {
            Failed(_starting.Exception!);
            _starting = null;
        }

        var server = _starting is { IsCompletedSuccessfully: true } ? _starting.Result : null;
        if (server is not null)
        {
            if (_listening != server)
            {
                _listening = server;
                _error = null;
                server.Error += e => _refused = e;
            }
            if (_restarting is { IsCompleted: true })
            {
                if (_restarting.IsFaulted)
                    Failed(_restarting.Exception!);
                else
                    _error = null;
                _restarting = null;
            }
            if (_restarting is null)
            {
                var isLost = check && IsLost(server);
                if ((restart || isLost || !server.IsRunning) && DateTime.UtcNow >= _retryAt)
                    _restarting = Task.Run(() => server.RestartAsync());
            }
            _error = Interlocked.Exchange(ref _refused, null) ?? _error;
        }
        isRunning = server is { IsRunning: true };
        error = _error ?? "";
        return server;
    }

    public void Dispose() => End();

    bool IsLost(Server server)
    {
        if (_checking is { IsCompleted: true })
        {
            var isLost = !_checking.Result;
            _checking = null;
            _checkAt = DateTime.UtcNow + CheckEvery;
            return isLost;
        }
        if (_checking is null && server.IsRunning && DateTime.UtcNow >= _checkAt)
            _checking = server.IsAliveAsync();
        return false;
    }

    void Failed(AggregateException e)
    {
        _error = e.InnerException!.Message;
        _retryAt = DateTime.UtcNow + RetryAfter;
    }

    void End()
    {
        var starting = _starting;
        var restarting = _restarting;
        (_starting, _restarting, _checking) = (null, null, null);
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
}
