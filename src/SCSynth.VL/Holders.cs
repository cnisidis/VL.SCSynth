namespace SCSynth.Vvvv;

/// <summary>Keeps a bus for as long as server and size stay the same.</summary>
internal sealed class BusHolder<T>(Func<Server, int, T> allocate) : IDisposable where T : Bus
{
    T? _bus;
    Server? _server;
    int _channels;

    public T? Update(Server? server, int channels)
    {
        channels = Math.Max(1, channels);
        if (server != _server || channels != _channels)
        {
            Dispose();
            // Remembered first: if there is no room, this throws once and not in every frame.
            (_server, _channels) = (server, channels);
            _bus = server is null ? null : allocate(server, channels);
        }
        return _bus;
    }

    public void Dispose()
    {
        _bus?.Free();
        _bus = null;
    }
}

/// <summary>Loads a buffer in the background, and again when its source changes. The old one is used until the new one is there.</summary>
internal sealed class BufferHolder<TSource>(Func<Server, TSource, Task<SampleBuffer>> load) : IDisposable
{
    SampleBuffer? _buffer;
    Task<SampleBuffer>? _loading;
    Server? _server;
    TSource? _source;
    bool _hasSource;
    string _error = "";

    public SampleBuffer? Update(Server? server, TSource source, bool hasSource, bool reload, out float number, out bool isLoaded, out string error)
    {
        if (server != _server)
            Dispose();
        if (server != _server || reload || hasSource != _hasSource || !EqualityComparer<TSource>.Default.Equals(source, _source))
        {
            Forget(_loading);
            (_server, _source, _hasSource, _error) = (server, source, hasSource, "");
            _loading = server is not null && hasSource ? load(server, source) : null;
            if (!hasSource)
                Dispose();
        }
        if (_loading is { IsCompleted: true })
        {
            if (_loading.IsCompletedSuccessfully)
            {
                _buffer?.Free();
                _buffer = _loading.Result;
            }
            else
                _error = _loading.Exception?.InnerException?.Message ?? "";
            _loading = null;
        }
        number = _buffer?.Number ?? 0;
        isLoaded = _buffer is not null && _loading is null && server is { IsRunning: true };
        error = _error;
        return _buffer;
    }

    public void Dispose()
    {
        _buffer?.Free();
        _buffer = null;
        Forget(_loading);
        _loading = null;
    }

    // One that is still loading is freed when it arrives.
    static void Forget(Task<SampleBuffer>? loading) =>
        loading?.ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully)
                t.Result.Free();
            else
                _ = t.Exception;
        }, TaskScheduler.Default);
}
