using System.Diagnostics;

namespace SCSynth;

/// <summary>The scsynth program, run as a process of its own.</summary>
public sealed class ServerProcess : IDisposable
{
    readonly Process _process;
    readonly Queue<string> _lastLines = new();

    ServerProcess(Process process) => _process = process;

    /// <summary>A line that scsynth printed. Raised on a background thread.</summary>
    public event Action<string>? Output;

    /// <summary>scsynth has ended, with its exit code. Raised on a background thread.</summary>
    public event Action<int>? Exited;

    /// <summary>Whether it has ended.</summary>
    public bool HasExited => _process.HasExited;

    /// <summary>Starts scsynth. It is ready only once it answers, see <see cref="Server.StartAsync"/>.</summary>
    /// <exception cref="ScException">scsynth was not found or could not be started.</exception>
    public static ServerProcess Start(ServerOptions options)
    {
        var path = options.Executable ?? Find()
            ?? throw new ScException("scsynth was not found. Install SuperCollider, or set ServerOptions.Executable to its path.");
        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // On Windows, its libraries and plugins are next to it.
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(path)),
        };
        foreach (var argument in options.ToArguments())
            info.ArgumentList.Add(argument);

        var server = new ServerProcess(new Process { StartInfo = info, EnableRaisingEvents = true });
        server._process.OutputDataReceived += (_, e) => server.OnLine(e.Data);
        server._process.ErrorDataReceived += (_, e) => server.OnLine(e.Data);
        server._process.Exited += (_, _) => server.Exited?.Invoke(server._process.ExitCode);
        try
        {
            server._process.Start();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            server._process.Dispose();
            throw new ScException($"scsynth could not be started: {path}. {e.Message}", e);
        }
        server._process.BeginOutputReadLine();
        server._process.BeginErrorReadLine();
        AppDomain.CurrentDomain.ProcessExit += server.OnProgramExit;
        return server;
    }

    /// <summary>Looks for scsynth where SuperCollider installs it, the newest version first, then in the PATH.</summary>
    /// <returns>Its path, or null.</returns>
    public static string? Find()
    {
        var name = OperatingSystem.IsWindows() ? "scsynth.exe" : "scsynth";
        return InstallFolders().Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            .Where(folder => folder.Length > 0)
            .Select(folder => Path.Combine(folder, name))
            .FirstOrDefault(File.Exists);
    }

    static IEnumerable<string> InstallFolders()
    {
        if (OperatingSystem.IsWindows())
        {
            var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            return Directory.Exists(programs)
                ? Directory.GetDirectories(programs, "SuperCollider*").OrderByDescending(VersionOf)
                : [];
        }
        if (OperatingSystem.IsMacOS())
        {
            const string inside = "SuperCollider.app/Contents/Resources";
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return
            [
                $"/Applications/{inside}", $"/Applications/SuperCollider/{inside}",
                $"{home}/Applications/{inside}", $"{home}/Applications/SuperCollider/{inside}",
            ];
        }
        return [];
    }

    /// <summary>The version in a folder name such as "SuperCollider-3.14.1"; 0.0 if there is none.</summary>
    internal static Version VersionOf(string folder)
    {
        var digits = new string(Path.GetFileName(folder).SkipWhile(c => !char.IsDigit(c)).TakeWhile(c => char.IsDigit(c) || c == '.').ToArray());
        return Version.TryParse(digits.TrimEnd('.'), out var version) ? version : new Version(0, 0);
    }

    /// <summary>The last lines it printed, to explain why it failed.</summary>
    public string LastOutput
    {
        get
        {
            lock (_lastLines)
                return string.Join(Environment.NewLine, _lastLines);
        }
    }

    /// <summary>Waits until it has ended by itself.</summary>
    /// <returns>False if it still runs after the timeout.</returns>
    public async Task<bool> WaitForExitAsync(TimeSpan timeout)
    {
        using var stop = new CancellationTokenSource(timeout);
        try
        {
            await _process.WaitForExitAsync(stop.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Ends it at once if it still runs.</summary>
    public void Dispose()
    {
        AppDomain.CurrentDomain.ProcessExit -= OnProgramExit;
        Kill();
        _process.Dispose();
    }

    void OnProgramExit(object? sender, EventArgs e) => Kill();

    void Kill()
    {
        try
        {
            if (!_process.HasExited)
                _process.Kill();
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It ended in the meantime.
        }
    }

    void OnLine(string? line)
    {
        if (string.IsNullOrEmpty(line))
            return;
        lock (_lastLines)
        {
            _lastLines.Enqueue(line);
            if (_lastLines.Count > 100)
                _lastLines.Dequeue();
        }
        Output?.Invoke(line);
    }
}
