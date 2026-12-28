using SCSynth.SynthDefs;

namespace SCSynth.Nodes;

/// <summary>
/// A group of nodes, calculated from the first to the last: a synth that makes a sound comes before the effect that changes it.
/// </summary>
/// <remarks>
/// Groups and slots have a fixed order, the one they were added in or that of <see cref="Order"/>. Synths added directly come
/// after what is there at that moment.
/// </remarks>
public sealed class Group : Node
{
    const int ToHead = 0, ToTail = 1;
    readonly List<Node> _children = [];

    internal Group(Server server, Group? parent) : base(server, parent)
    {
        server.Command("/g_new").Add(Id).Add(ToTail).Add(parent?.Id ?? 0);
        server.EndCommand();
    }

    /// <summary>The groups and slots inside, in their order.</summary>
    public IReadOnlyList<Node> Children
    {
        get
        {
            lock (Server.Gate)
                return _children.ToArray();
        }
    }

    /// <summary>Adds a group at the end.</summary>
    public Group AddGroup()
    {
        lock (Server.Gate)
        {
            ThrowIfEnded();
            var group = new Group(Server, this);
            _children.Add(group);
            return group;
        }
    }

    /// <summary>Adds a slot at the end: a permanent place for synths that come and go.</summary>
    /// <param name="maxSynths">How many synths it can hold; the oldest gives way to a new one.</param>
    public Slot AddSlot(int maxSynths = 32)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSynths, 1);
        lock (Server.Gate)
        {
            ThrowIfEnded();
            var slot = new Slot(Server, this, maxSynths);
            _children.Add(slot);
            return slot;
        }
    }

    /// <summary>Adds a synth at the end.</summary>
    /// <param name="def">What to make it from. It must be loaded.</param>
    /// <param name="values">Controls that start with another value than the default.</param>
    public Synth AddSynth(SynthDef def, params (string Control, float Value)[] values)
    {
        lock (Server.Gate)
        {
            ThrowIfEnded();
            return new Synth(Server, this, null, def, Synth.ToSettings(values));
        }
    }

    /// <summary>Puts its groups and slots in a new order. Synths inside them go on playing.</summary>
    /// <param name="children">All of <see cref="Children"/>, in the new order.</param>
    public void Order(IReadOnlyList<Node> children)
    {
        lock (Server.Gate)
        {
            ThrowIfEnded();
            if (children.SequenceEqual(_children))
                return;
            if (children.Count != _children.Count || children.Distinct().Count() != children.Count || !children.All(_children.Contains))
                throw new ArgumentException("The new order needs each group and slot of this group once.", nameof(children));
            var ordered = children.ToArray();
            _children.Clear();
            _children.AddRange(ordered);
            SendOrder();
        }
    }

    // Whether these are its first children, in this order.
    internal bool StartsWith(IReadOnlyList<Node> nodes)
    {
        if (nodes.Count > _children.Count)
            return false;
        for (int i = 0; i < nodes.Count; i++)
            if (_children[i] != nodes[i])
                return false;
        return true;
    }

    // Makes these its first children, wherever they were before. What they contain goes on playing.
    internal void Arrange(IReadOnlyList<Node> nodes)
    {
        foreach (var node in nodes)
        {
            node.Parent?.Remove(node);
            node.MoveTo(this);
        }
        _children.InsertRange(0, nodes);
        SendOrder();
    }

    internal void Remove(Node child) => _children.Remove(child);

    // Makes the group of a slot again, at the place it had. Its neighbours may be gone at this moment too, so the whole order
    // is sent. The server skips those that are missing.
    internal void MakeAgain(Slot slot)
    {
        using var together = Server.Bundle();
        Server.Command("/g_new").Add(slot.Id).Add(ToTail).Add(Id);
        Server.EndCommand();
        SendOrder();
    }

    void SendOrder()
    {
        if (_children.Count == 0)
            return;
        var command = Server.Command("/n_order").Add(ToHead).Add(Id);
        foreach (var child in _children)
            command.Add(child.Id);
        Server.EndCommand();
    }

    internal override Action? End()
    {
        // Another program can free it. Slots inside then have no place to be made again.
        var raise = base.End();
        foreach (var child in _children.ToArray())
            raise += child.End();
        Parent?.Remove(this);
        return raise;
    }

    void ThrowIfEnded()
    {
        if (State == NodeState.Ended)
            throw new InvalidOperationException("The group has ended.");
    }
}
