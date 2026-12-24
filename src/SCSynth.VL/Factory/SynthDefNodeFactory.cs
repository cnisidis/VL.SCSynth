using System.Reactive.Linq;
using SCSynth.SynthDefs;
using VL.Core;

namespace SCSynth.Vvvv.Factory;

/// <summary>Makes a node for each SynthDef in the folder "synthdefs" next to a document.</summary>
internal static class SynthDefNodeFactory
{
    const string FolderName = "synthdefs";

    public static NodeBuilding.FactoryImpl Create(string directory, IVLNodeDescriptionFactory factory)
    {
        var folder = Path.Combine(directory, FolderName);
        var changes = NodeBuilding.WatchDir(directory)
            .Where(e => string.Equals(e.Name, FolderName, StringComparison.OrdinalIgnoreCase));
        if (Directory.Exists(folder))
            changes = changes.Merge(NodeBuilding.WatchDir(folder)
                .Where(e => string.Equals(Path.GetExtension(e.Name), ".scsyndef", StringComparison.OrdinalIgnoreCase)));
        // sclang writes a file in several steps, and often many files at once.
        return new(Load(folder).Select(d => new SynthDescription(factory, d.Path, d.Def, d.Error)), changes.Throttle(TimeSpan.FromMilliseconds(200)));
    }

    /// <summary>All SynthDefs of a folder by name. A file that can't be read gives an entry with the reason.</summary>
    public static IEnumerable<(string Path, SynthDef Def, string? Error)> Load(string folder)
    {
        if (!Directory.Exists(folder))
            return [];
        var defs = new List<(string, SynthDef, string?)>();
        foreach (var path in Directory.GetFiles(folder, "*.scsyndef").Order(StringComparer.Ordinal))
        {
            try
            {
                foreach (var def in SynthDefFile.Load(path))
                {
                    // On the server there can only be one with this name.
                    var other = defs.Find(d => d.Item2.Name == def.Name);
                    if (other.Item2 is null)
                        defs.Add((path, def, null));
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                var name = Path.GetFileNameWithoutExtension(path);
                defs.Add((path, new SynthDef(name, [], [], [], []), $"{path} can't be read: {e.Message}"));
            }
        }
        return defs;
    }
}
