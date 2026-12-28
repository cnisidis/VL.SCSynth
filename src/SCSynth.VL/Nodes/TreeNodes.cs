using SCSynth.Trees;
using VL.Core.Import;
using VL.Lib.Collections;
using VL.Model;

namespace SCSynth.Vvvv.Nodes;

/// <summary>Puts synths and groups into a group. They are calculated in the order of the pins.</summary>
[ProcessNode(Name = "Group")]
public sealed class GroupNode
{
    readonly List<TreeItem> _items = [];
    readonly TreeGroup _group = new();

    /// <summary>Makes a group.</summary>
    public GroupNode() => _group.Items = _items;

    /// <param name="input">Synths and groups. A sound comes before the effect that changes it.</param>
    public TreeItem Update([Pin(PinGroupKind = PinGroupKind.Collection, PinGroupDefaultCount = 2)] Spread<TreeItem>? input)
    {
        RootNode.Copy(input, _items);
        return _group;
    }
}

/// <summary>
/// Plays synths and groups on a server. In each frame, only what has changed is sent. Everything that stays goes on playing.
/// </summary>
[ProcessNode(Name = "Root")]
public sealed class RootNode : IDisposable
{
    readonly List<TreeItem> _items = [];
    NodeTree? _tree;

    /// <param name="server">The server to play on.</param>
    /// <param name="input">Synths and groups, in the order in which they are calculated.</param>
    /// <param name="freeAll">Frees all synths at once, without a fade. Held ones start again.</param>
    /// <param name="enabled">When switched off, all synths are freed and nothing plays. When switched on, held ones start again.</param>
    public void Update(Server? server, [Pin(PinGroupKind = PinGroupKind.Collection, PinGroupDefaultCount = 2)] Spread<TreeItem>? input,
        bool freeAll = false, bool enabled = true)
    {
        if (_tree?.Server != server)
        {
            _tree?.Update([]);
            _tree = server is null ? null : new(server);
        }
        if (freeAll)
            _tree?.FreeAll();
        Copy(enabled ? input : null, _items);
        _tree?.Update(_items);
    }

    // Leaves out pins without a link.
    internal static void Copy(Spread<TreeItem>? from, List<TreeItem> to)
    {
        to.Clear();
        for (int i = 0; i < (from?.Count ?? 0); i++)
            if (from![i] is { } item)
                to.Add(item);
    }

    /// <summary>Frees everything that it plays.</summary>
    public void Dispose() => _tree?.Update([]);
}
