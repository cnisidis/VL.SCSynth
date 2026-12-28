namespace SCSynth;

/// <summary>Sample memory on the server, for sound files, tables and recordings.</summary>
/// <remarks>It can be used as the value of a control: <c>AddSynth(def, ("bufnum", buffer))</c>.</remarks>
public sealed class SampleBuffer
{
    // What fits into one packet.
    const int LongestRun = 4096;

    readonly Func<SampleBuffer, CancellationToken, Task> _fill;
    bool _freed;

    internal SampleBuffer(Server server, int number, Func<SampleBuffer, CancellationToken, Task> fill)
    {
        Server = server;
        Number = number;
        _fill = fill;
    }

    /// <summary>The server it is on.</summary>
    public Server Server { get; }

    /// <summary>Its number on the server.</summary>
    public int Number { get; }

    /// <summary>Its length in samples per channel.</summary>
    public int Frames { get; private set; }

    /// <summary>How many channels it has.</summary>
    public int Channels { get; private set; }

    /// <summary>Its sample rate in Hz.</summary>
    public double SampleRate { get; private set; }

    /// <summary>Its number, as the value of a control.</summary>
    public static implicit operator float(SampleBuffer buffer) => buffer.Number;

    /// <summary>Changes its samples, the channels interleaved. After a restart of the server this change is lost.</summary>
    /// <param name="samples">The new samples.</param>
    /// <param name="start">Where to start, counted in samples of all channels.</param>
    /// <param name="cancel">Stops between two packets.</param>
    public async Task SetAsync(ReadOnlyMemory<float> samples, int start = 0, CancellationToken cancel = default)
    {
        ThrowIfFreed();
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(start + (long)samples.Length, (long)Frames * Channels, nameof(samples));
        await SendAsync(samples, start, cancel).ConfigureAwait(false);
    }

    /// <summary>Reads samples, the channels interleaved.</summary>
    /// <param name="start">Where to start, counted in samples of all channels.</param>
    /// <param name="count">How many samples of all channels. Null reads to the end.</param>
    /// <param name="cancel">Stops between two packets.</param>
    public async Task<float[]> GetAsync(int start = 0, int? count = null, CancellationToken cancel = default)
    {
        ThrowIfFreed();
        var all = Frames * Channels;
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(start, all);
        var samples = new float[count ?? all - start];
        ArgumentOutOfRangeException.ThrowIfGreaterThan(start + (long)samples.Length, all, nameof(count));
        for (int done = 0; done < samples.Length;)
        {
            int from = start + done, run = Math.Min(LongestRun, samples.Length - done);
            var reply = await Server.AskAsync("/b_getn", w => w.Add(Number).Add(from).Add(run),
                r => r.Address == "/b_setn" && r.Int(0) == Number && r.Int(1) == from && r.Int(2) == run, cancel).ConfigureAwait(false);
            for (int i = 0; i < run; i++)
                samples[done + i] = (float)reply.Number(3 + i);
            done += run;
        }
        return samples;
    }

    /// <summary>Writes it to a sound file (32 bit float) on the computer of the server.</summary>
    /// <param name="path">Where to. The extension decides the format: wav, aiff, flac (24 bit).</param>
    /// <param name="cancel">Stops waiting.</param>
    /// <exception cref="ScException">The file can't be written.</exception>
    public Task WriteAsync(string path, CancellationToken cancel = default)
    {
        ThrowIfFreed();
        var type = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        if (type == "aif")
            type = "aiff";
        return DoAsync("/b_write", w => w.Add(Number).Add(Server.PathOnServer(path)).Add(type).Add(type == "flac" ? "int24" : "float").Add(-1).Add(0).Add(0), cancel);
    }

    /// <summary>Sets all samples to 0.</summary>
    public Task ClearAsync(CancellationToken cancel = default)
    {
        ThrowIfFreed();
        return DoAsync("/b_zero", w => w.Add(Number), cancel);
    }

    /// <summary>Frees its memory. Stop the synths that use it before.</summary>
    public void Free()
    {
        lock (Server.Gate)
        {
            if (_freed)
                return;
            _freed = true;
            Server.Command("/b_free").Add(Number);
            Server.EndCommand();
        }
        Server.Buffers.Remove(this);
    }

    /// <inheritdoc/>
    public override string ToString() => $"SampleBuffer {Number} ({Frames} x {Channels}, {SampleRate} Hz)";

    internal async Task FillAsync(CancellationToken cancel)
    {
        await _fill(this, cancel).ConfigureAwait(false);
        var info = await Server.AskAsync("/b_query", w => w.Add(Number), r => r.Address == "/b_info" && r.Int(0) == Number, cancel).ConfigureAwait(false);
        (Frames, Channels, SampleRate) = (info.Int(1), info.Int(2), info.Number(3));
    }

    // Loading a long file takes a while, so there is no time limit but the caller's.
    internal Task DoAsync(string command, Action<Osc.OscWriter> addArguments, CancellationToken cancel) =>
        Server.AskAsync(command, addArguments, r => r.Address == "/done" && r.Text(0) == command && r.Int(1) == Number, cancel,
            Timeout.InfiniteTimeSpan, Number);

    internal async Task SendAsync(ReadOnlyMemory<float> samples, int start, CancellationToken cancel)
    {
        for (int done = 0; done < samples.Length; done += LongestRun)
        {
            var run = samples.Slice(done, Math.Min(LongestRun, samples.Length - done));
            int from = start + done;
            // The answer to a question about the last sample shows that all arrived, before more is sent.
            Server.SendNow("/b_setn", w =>
            {
                w.Add(Number).Add(from).Add(run.Length);
                foreach (var sample in run.Span)
                    w.Add(sample);
            });
            await Server.AskAsync("/b_getn", w => w.Add(Number).Add(from + run.Length - 1).Add(1),
                r => r.Address == "/b_setn" && r.Int(0) == Number && r.Int(1) == from + run.Length - 1, cancel).ConfigureAwait(false);
        }
    }

    void ThrowIfFreed() => ObjectDisposedException.ThrowIf(_freed, this);
}

/// <summary>The sample buffers of this program on a server.</summary>
public sealed class SampleBuffers
{
    readonly Server _server;
    readonly NumberPool _numbers;
    readonly List<SampleBuffer> _buffers = [];

    internal SampleBuffers(Server server, NumberPool numbers)
    {
        _server = server;
        _numbers = numbers;
    }

    /// <summary>Loads a sound file, or a part of it.</summary>
    /// <param name="path">The file, on the computer of the server.</param>
    /// <param name="startFrame">First sample to read.</param>
    /// <param name="frames">How many samples per channel. Null reads to the end.</param>
    /// <param name="cancel">Stops waiting.</param>
    /// <exception cref="ScException">The file can't be read.</exception>
    public Task<SampleBuffer> ReadAsync(string path, int startFrame = 0, int? frames = null, CancellationToken cancel = default)
    {
        path = _server.PathOnServer(path);
        return AddAsync((buffer, c) => buffer.DoAsync("/b_allocRead", w => w.Add(buffer.Number).Add(path).Add(startFrame).Add(frames ?? 0), c), cancel);
    }

    /// <summary>Makes a buffer of silence, for recordings, delays and tables.</summary>
    public Task<SampleBuffer> AllocateAsync(int frames, int channels = 1, CancellationToken cancel = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(frames, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        return AddAsync((buffer, c) => buffer.DoAsync("/b_alloc", w => w.Add(buffer.Number).Add(frames).Add(channels), c), cancel);
    }

    /// <summary>
    /// Makes a buffer from samples in memory, the channels interleaved. Meant for tables and short sounds: files load faster
    /// with <see cref="ReadAsync"/>.
    /// </summary>
    /// <param name="samples">The samples. They are read again after a restart of the server.</param>
    /// <param name="channels">How many channels they have.</param>
    /// <param name="cancel">Stops between two packets.</param>
    public Task<SampleBuffer> FromSamplesAsync(ReadOnlyMemory<float> samples, int channels = 1, CancellationToken cancel = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        if (samples.Length == 0 || samples.Length % channels != 0)
            throw new ArgumentException("The number of samples has to be a multiple of the channels, and not 0.", nameof(samples));
        return AddAsync(async (buffer, c) =>
        {
            await buffer.DoAsync("/b_alloc", w => w.Add(buffer.Number).Add(samples.Length / channels).Add(channels), c).ConfigureAwait(false);
            await buffer.SendAsync(samples, 0, c).ConfigureAwait(false);
        }, cancel);
    }

    async Task<SampleBuffer> AddAsync(Func<SampleBuffer, CancellationToken, Task> fill, CancellationToken cancel)
    {
        var buffer = new SampleBuffer(_server, _numbers.Take(1), fill);
        try
        {
            await buffer.FillAsync(cancel).ConfigureAwait(false);
        }
        catch
        {
            buffer.Free();
            throw;
        }
        lock (_buffers)
            _buffers.Add(buffer);
        return buffer;
    }

    internal void Remove(SampleBuffer buffer)
    {
        lock (_buffers)
            _buffers.Remove(buffer);
        _numbers.Return(buffer.Number);
    }

    // After a restart. One that can't be loaded any more does not stop the others.
    internal async Task FillAgainAsync(Action<string> onError, CancellationToken cancel)
    {
        SampleBuffer[] buffers;
        lock (_buffers)
            buffers = [.. _buffers];
        foreach (var buffer in buffers)
            try
            {
                await buffer.FillAsync(cancel).ConfigureAwait(false);
            }
            catch (ScException e)
            {
                onError(e.Message);
            }
    }
}
