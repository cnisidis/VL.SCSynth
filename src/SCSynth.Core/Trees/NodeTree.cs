using System.Runtime.CompilerServices;
using SCSynth.Nodes;
using SCSynth.SynthDefs;

namespace SCSynth.Trees;

/// <summary>
/// Keeps the nodes on the server equal to a tree that somebody else decides, such as a patch in vvvv. Each update compares the
/// two and sends only what differs. Everything that stays goes on playing, also when it is moved.
/// </summary>
/// <remarks>
/// After <see cref="Server.RestartAsync"/>, the next update makes the whole tree again. All members are used from one thread.
/// An update without changes sends nothing, and setting values does not allocate.
/// </remarks>
/// <example><code>
/// var tree = new NodeTree(server);
/// var kick = new TreeSynth(kickDef);
/// var reverb = new TreeSynth(reverbDef) { Hold = true };
/// // in every frame
/// if (beat) kick.Play();
/// tree.Update([kick, reverb]);
/// </code></example>
public sealed class NodeTree(Server server)
{
    // What the last update has seen.
    readonly List<TreeItem> _items = [];
    // One list per level of groups, used again in each update.
    readonly List<List<Node>> _lists = [];
    readonly ConditionalWeakTable<SynthDef, object> _asked = [];
    Group? _group;
    int _update, _depth;

    /// <summary>The server the tree is on.</summary>
    public Server Server { get; } = server;

    /// <summary>Makes the server follow. Call it once per frame, after all items have their new values.</summary>
    /// <param name="items">The items of the first level, in order.</param>
    /// <exception cref="ArgumentException">An item is in the tree twice, contains itself, or is in another tree. Nothing was changed.</exception>
    public void Update(IReadOnlyList<TreeItem> items)
    {
        _update++;
        Check(items);
        using var together = Server.Bundle();
        if (!Server.IsRunning)
        {
            DropEvents(items);
            Clean();
            return;
        }

        if (_group is not { State: not NodeState.Ended })
            _group = Server.LiveRoot().AddGroup();
        Arrange(_group, items);

        // This comes last, when everything that stays has left the groups that go.
        Clean();
    }

    // Lets go of what is no longer wanted.
    void Clean()
    {
        int kept = 0;
        for (int i = 0; i < _items.Count; i++)
        {
            var item = _items[i];
            if (item.SeenIn == _update)
                _items[kept++] = item;
            else
            {
                if (item.IsAlive)
                    item.Node!.Free();
                item.Node = null;
                item.Tree = null;
                (item as TreeSynth)?.Forget();
            }
        }
        _items.RemoveRange(kept, _items.Count - kept);
    }

    /// <summary>
    /// Frees all synths at once, without a fade. The next update makes the tree again: held synths start new, played ones are gone.
    /// </summary>
    public void FreeAll()
    {
        if (_group is { State: not NodeState.Ended })
            _group.Free();
        _group = null;
    }

    // Marks all items, so that a mistake is found before anything is changed.
    void Check(IReadOnlyList<TreeItem> items)
    {
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.Tree is not null && item.Tree != this)
                throw new ArgumentException("An item is in another tree already.", nameof(items));
            if (item.SeenIn == _update && item.Tree == this)
                throw new ArgumentException("An item is in the tree twice. A synth or group can only be at one place.", nameof(items));
            if (item.Tree is null)
            {
                item.Tree = this;
                _items.Add(item);
            }
            item.SeenIn = _update;
            if (item is TreeGroup group)
                Check(group.Items);
        }
    }

    // Makes what is missing in a group and brings everything into order. From the outside in, so that a group is never moved
    // into itself.
    internal void Arrange(Group group, IReadOnlyList<TreeItem> items)
    {
        if (_lists.Count == _depth)
            _lists.Add([]);
        var nodes = _lists[_depth++];
        nodes.Clear();
        for (int i = 0; i < items.Count; i++)
        {
            if (!items[i].IsAlive)
                items[i].Node = items[i].Make(group);
            nodes.Add(items[i].Node!);
        }
        if (!group.StartsWith(nodes))
            group.Arrange(nodes);
        for (int i = 0; i < items.Count; i++)
            items[i].Carry(this);
        nodes.Clear();
        _depth--;
    }

    // Returns whether synths of it can be made now, and sends it to the server the first time it is seen.
    internal bool Load(SynthDef def)
    {
        if (!_asked.TryGetValue(def, out _))
        {
            _asked.Add(def, this);
            if (!Server.IsNewest(def))
                _ = LoadAsync(def);
        }
        return Server.IsNewest(def);
    }

    async Task LoadAsync(SynthDef def)
    {
        try
        {
            await Server.LoadSynthDefsAsync([def]).ConfigureAwait(false);
        }
        catch (Exception e) when (e is ScException or ObjectDisposedException or IOException)
        {
            Server.Report($"SynthDef '{def.Name}' was not loaded: {e.Message}");
            _asked.Remove(def);
        }
    }

    static void DropEvents(IReadOnlyList<TreeItem> items)
    {
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i] is TreeGroup group)
                DropEvents(group.Items);
            (items[i] as TreeSynth)?.DropEvents();
        }
    }
}
