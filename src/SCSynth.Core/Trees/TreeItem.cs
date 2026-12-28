using SCSynth.Nodes;

namespace SCSynth.Trees;

/// <summary>
/// An entry of a <see cref="NodeTree"/>: a <see cref="TreeGroup"/> or a <see cref="TreeSynth"/>. It only says what is wanted.
/// <see cref="NodeTree.Update"/> carries it out. Keep one for as long as its counterpart, such as a node in a patch, exists.
/// </summary>
/// <remarks>Items are used from one thread, the one that calls <see cref="NodeTree.Update"/>.</remarks>
public abstract class TreeItem
{
    private protected TreeItem() { }

    // The update that saw it last, and the tree that did.
    internal int SeenIn;
    internal NodeTree? Tree;

    /// <summary>What it is on the server now. Null if it is in no tree or the server doesn't run.</summary>
    public Node? Node { get; internal set; }

    internal bool IsAlive => Node is { State: not NodeState.Ended, IsInsideFreed: false };

    internal abstract Node Make(Group parent);

    // Called in every update, after its node exists and is in its place.
    internal abstract void Carry(NodeTree tree);
}

/// <summary>A group in a tree: its items are calculated in their order.</summary>
public sealed class TreeGroup : TreeItem
{
    /// <summary>What is inside, in order. The list may be the same one with other content in each update.</summary>
    public IReadOnlyList<TreeItem> Items { get; set; } = [];

    internal override Node Make(Group parent) => parent.AddGroup();

    internal override void Carry(NodeTree tree) => tree.Arrange((Group)Node!, Items);
}
