namespace SCSynth;

/// <summary>How scsynth is started. What is null or empty is left to scsynth's own defaults.</summary>
public sealed record ServerOptions
{
    /// <summary>Path of the scsynth program. Null looks for an installed SuperCollider, see <see cref="ServerProcess.Find"/>.</summary>
    public string? Executable { get; init; }

    /// <summary>UDP port. sclang uses 57110 for its own server.</summary>
    public int Port { get; init; } = 57110;

    /// <summary>Network address scsynth listens on. "0.0.0.0" lets other computers in.</summary>
    public string BindAddress { get; init; } = "127.0.0.1";

    /// <summary>Audio device, as scsynth names it. On Windows the name starts with the driver, such as "ASIO : ...".</summary>
    public string? Device { get; init; }

    /// <summary>Number of audio inputs.</summary>
    public int? Inputs { get; init; }

    /// <summary>Number of audio outputs.</summary>
    public int? Outputs { get; init; }

    /// <summary>
    /// How many programs can use the server at the same time, this one included. Buses and buffers are divided evenly between them.
    /// </summary>
    public int MaxPrograms { get; init; } = 4;

    /// <summary>Sample rate in Hz.</summary>
    public int? SampleRate { get; init; }

    /// <summary>Buffer size of the audio device in samples.</summary>
    public int? HardwareBufferSize { get; init; }

    /// <summary>Samples per control block.</summary>
    public int? BlockSize { get; init; }

    /// <summary>Number of audio buses, inputs and outputs included.</summary>
    public int? AudioBuses { get; init; }

    /// <summary>Number of control buses.</summary>
    public int? ControlBuses { get; init; }

    /// <summary>Number of sample buffers.</summary>
    public int? Buffers { get; init; }

    /// <summary>Highest number of nodes at the same time.</summary>
    public int? MaxNodes { get; init; }

    /// <summary>Highest number of SynthDefs.</summary>
    public int? MaxSynthDefs { get; init; }

    /// <summary>Memory for delay lines and synths, in kilobytes.</summary>
    public int? RealTimeMemory { get; init; }

    /// <summary>Folders of UGen plugins, in place of the default ones.</summary>
    public IReadOnlyList<string> PluginFolders { get; init; } = [];

    /// <summary>Whether scsynth loads the SynthDefs from SuperCollider's user folder when it starts.</summary>
    public bool LoadUserSynthDefs { get; init; }

    /// <summary>Further command line arguments, passed on as they are.</summary>
    public IReadOnlyList<string> MoreArguments { get; init; } = [];

    /// <summary>How long to wait until scsynth answers. Opening an audio device can take several seconds.</summary>
    public TimeSpan StartTimeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>The command line arguments for scsynth.</summary>
    public IReadOnlyList<string> ToArguments()
    {
        var arguments = new List<string>();
        void Add(string flag, object? value)
        {
            if (value is not null && Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) is { Length: > 0 } text)
                arguments.AddRange([flag, text]);
        }

        Add("-u", Port);
        Add("-B", BindAddress);
        Add("-H", Device);
        Add("-i", Inputs);
        Add("-o", Outputs);
        Add("-l", MaxPrograms);
        Add("-S", SampleRate);
        Add("-Z", HardwareBufferSize);
        Add("-z", BlockSize);
        Add("-a", AudioBuses);
        Add("-c", ControlBuses);
        Add("-b", Buffers);
        Add("-n", MaxNodes);
        Add("-d", MaxSynthDefs);
        Add("-m", RealTimeMemory);
        Add("-U", string.Join(Path.PathSeparator, PluginFolders));
        Add("-D", LoadUserSynthDefs ? 1 : 0);
        Add("-R", 0); // don't announce the server on the network
        arguments.AddRange(MoreArguments);
        return arguments;
    }
}
