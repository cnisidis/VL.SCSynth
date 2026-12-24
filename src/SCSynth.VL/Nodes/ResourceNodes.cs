using VL.Core.Import;
using VL.Lib.Collections;

namespace SCSynth.Vvvv.Nodes;

/// <summary>Takes free audio channels, to send sound from one synth to another.</summary>
[ProcessNode(Name = "AudioBus")]
public sealed class AudioBusNode : IDisposable
{
    readonly BusHolder<AudioBus> _bus = new((server, channels) => server.AllocateAudioBus(channels));

    /// <param name="index">Its first channel. Connect it to the pins of synths, such as Out.</param>
    /// <param name="server">The server.</param>
    /// <param name="channels">How many channels.</param>
    public AudioBus? Update(out float index, Server? server, int channels = 2)
    {
        var bus = _bus.Update(server, channels);
        index = bus?.Index ?? 0;
        return bus;
    }

    /// <summary>Gives the channels back.</summary>
    public void Dispose() => _bus.Dispose();
}

/// <summary>Takes free control channels, for values that change once per block.</summary>
[ProcessNode(Name = "ControlBus")]
public sealed class ControlBusNode : IDisposable
{
    readonly BusHolder<ControlBus> _bus = new((server, channels) => server.AllocateControlBus(channels));

    /// <param name="index">Its first channel. Connect it to the pins of synths, such as Out.</param>
    /// <param name="server">The server.</param>
    /// <param name="channels">How many channels.</param>
    public ControlBus? Update(out float index, Server? server, int channels = 1)
    {
        var bus = _bus.Update(server, channels);
        index = bus?.Index ?? 0;
        return bus;
    }

    /// <summary>Gives the channels back.</summary>
    public void Dispose() => _bus.Dispose();
}

/// <summary>Writes values from the patch to a control bus.</summary>
[ProcessNode(Name = "WriteBus")]
public sealed class WriteBusNode
{
    ControlBus? _bus;
    Spread<float>? _values;
    bool _wasRunning;

    /// <param name="bus">The bus.</param>
    /// <param name="values">One value per channel. They are sent when they change.</param>
    public void Update(ControlBus? bus, Spread<float>? values)
    {
        var running = bus is { Server.IsRunning: true };
        if (running && values is { Count: > 0 } && (bus != _bus || !_wasRunning || !Same(values, _values)))
        {
            var count = Math.Min(values.Count, bus!.Channels);
            Span<float> copy = count <= 64 ? stackalloc float[count] : new float[count];
            for (int i = 0; i < count; i++)
                copy[i] = values[i];
            bus.Set(copy);
        }
        (_bus, _values, _wasRunning) = (bus, values, running);
    }

    static bool Same(Spread<float> a, Spread<float>? b)
    {
        if (ReferenceEquals(a, b))
            return true;
        if (a.Count != b?.Count)
            return false;
        for (int i = 0; i < a.Count; i++)
            if (a[i] != b[i])
                return false;
        return true;
    }
}

/// <summary>Reads the values of a control bus into the patch, one or two frames late.</summary>
[ProcessNode(Name = "ReadBus")]
public sealed class ReadBusNode
{
    Task<float[]>? _asking;
    Spread<float> _values = Spread<float>.Empty;

    /// <param name="bus">The bus.</param>
    /// <param name="enabled">Goes on reading. When switched off, the last values stay.</param>
    public Spread<float> Update(ControlBus? bus, bool enabled = true)
    {
        if (_asking is { IsCompleted: true })
        {
            if (_asking.IsCompletedSuccessfully)
                _values = _asking.Result.ToSpread();
            else
                _ = _asking.Exception; // the server ended meanwhile
            _asking = null;
        }
        if (enabled && _asking is null && bus is { Server.IsRunning: true })
            _asking = bus.GetAsync();
        return _values;
    }
}

/// <summary>Loads a sound file into a buffer on the server.</summary>
[ProcessNode(Name = "SoundFile")]
public sealed class SoundFileNode : IDisposable
{
    readonly BufferHolder<string> _buffer = new((server, path) => server.Buffers.ReadAsync(path));

    /// <param name="number">The number of the buffer. Connect it to the pins of synths, such as Bufnum.</param>
    /// <param name="isLoaded">The file is loaded.</param>
    /// <param name="error">Why it can't be loaded.</param>
    /// <param name="server">The server.</param>
    /// <param name="path">The file.</param>
    /// <param name="reload">Loads it again, after the file has changed.</param>
    public SampleBuffer? Update(out float number, out bool isLoaded, out string error, Server? server, VL.Lib.IO.Path? path, bool reload = false)
    {
        var file = path?.Value;
        return _buffer.Update(server, file ?? "", !string.IsNullOrEmpty(file), reload, out number, out isLoaded, out error);
    }

    /// <summary>Frees the buffer.</summary>
    public void Dispose() => _buffer.Dispose();
}

/// <summary>Makes an empty buffer on the server, for recordings and delays.</summary>
[ProcessNode(Name = "EmptyBuffer")]
public sealed class EmptyBufferNode : IDisposable
{
    readonly BufferHolder<(int Frames, int Channels)> _buffer = new((server, size) => server.Buffers.AllocateAsync(size.Frames, size.Channels));

    /// <param name="number">The number of the buffer. Connect it to the pins of synths, such as Bufnum.</param>
    /// <param name="isLoaded">It is ready.</param>
    /// <param name="error">Why it can't be made.</param>
    /// <param name="server">The server.</param>
    /// <param name="frames">Its length in samples.</param>
    /// <param name="channels">How many channels.</param>
    public SampleBuffer? Update(out float number, out bool isLoaded, out string error, Server? server, int frames = 48000, int channels = 1) =>
        _buffer.Update(server, (frames, channels), frames > 0 && channels > 0, false, out number, out isLoaded, out error);

    /// <summary>Frees the buffer.</summary>
    public void Dispose() => _buffer.Dispose();
}

/// <summary>Reports the load of the server, twice per second.</summary>
[ProcessNode(Name = "Status")]
public sealed class StatusNode
{
    Task<ServerStatus>? _asking;
    ServerStatus _status = new(0, 0, 0, 0, 0, 0, 0, 0);
    DateTime _next;

    /// <param name="averageCpu">Average load in percent.</param>
    /// <param name="peakCpu">Peak load in percent. Above 100 there are dropouts.</param>
    /// <param name="synths">How many synths there are.</param>
    /// <param name="ugens">How many unit generators run.</param>
    /// <param name="sampleRate">The measured sample rate in Hz.</param>
    /// <param name="server">The server.</param>
    public void Update(out float averageCpu, out float peakCpu, out int synths, out int ugens, out double sampleRate, Server? server)
    {
        if (_asking is { IsCompleted: true })
        {
            if (_asking.IsCompletedSuccessfully)
                _status = _asking.Result;
            else
                _ = _asking.Exception; // the server ended meanwhile
            _asking = null;
        }
        if (_asking is null && server is { IsRunning: true } && DateTime.UtcNow >= _next)
        {
            _next = DateTime.UtcNow.AddSeconds(0.5);
            _asking = server.GetStatusAsync();
        }
        (averageCpu, peakCpu, synths, ugens, sampleRate) = (_status.AverageCpu, _status.PeakCpu, _status.Synths, _status.UGens, _status.ActualSampleRate);
    }
}
