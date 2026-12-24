using SCSynth.SynthDefs;

namespace SCSynth.Nodes;

/// <summary>
/// A permanent place in the order of a group, for synths that come and go. It can be empty, hold one synth, or several that
/// overlap. Synths that end by themselves never change it.
/// </summary>
/// <remarks>
/// On the server it is a small group. Done actions that affect neighbours or the enclosing group reach only this group; if one
/// frees it, it is made again at the same place.
/// </remarks>
public sealed class Slot : Node
{
    readonly List<Synth> _synths = [];
    bool _triedAgain;

    internal Slot(Server server, Group parent, int maxSynths) : base(server, parent)
    {
        MaxSynths = maxSynths;
        const int toTail = 1;
        server.Command("/g_new").Add(Id).Add(toTail).Add(parent.Id);
        server.EndCommand();
    }

    /// <summary>How many synths it can hold.</summary>
    public int MaxSynths { get; internal set; }

    /// <summary>The synths it holds now, the oldest first.</summary>
    public IReadOnlyList<Synth> Synths
    {
        get
        {
            lock (Server.Gate)
                return _synths.ToArray();
        }
    }

    internal int Count => _synths.Count;

    /// <summary>Starts a synth. If the slot is full, the oldest one is freed.</summary>
    /// <param name="def">What to make it from. It must be loaded.</param>
    /// <param name="values">Controls that start with another value than the default.</param>
    public Synth Play(SynthDef def, params (string Control, float Value)[] values) =>
        Play(def, Synth.ToSettings(values));

    internal Synth Play(SynthDef def, List<Setting> settings)
    {
        lock (Server.Gate)
        {
            if (State == NodeState.Ended || IsInsideFreed)
                throw new InvalidOperationException("The slot was freed.");
            var synth = new Synth(Server, null, this, def, settings);
            while (_synths.Count >= MaxSynths)
            {
                var oldest = _synths[0];
                _synths.RemoveAt(0);
                oldest.Free();
            }
            _synths.Add(synth);
            return synth;
        }
    }

    /// <summary>Lets all its synths end, see <see cref="Synth.Release"/>.</summary>
    public void Release()
    {
        lock (Server.Gate)
            foreach (var synth in _synths)
                synth.Release();
    }

    internal void ReleaseAllBut(Synth? kept)
    {
        lock (Server.Gate)
            for (int i = _synths.Count - 1; i >= 0; i--)
                if (_synths[i] != kept)
                    _synths[i].Release();
    }

    internal void Remove(Synth synth) => _synths.Remove(synth);

    internal override Action? Handle(string message)
    {
        if (message != "/n_end" || IsInsideFreed || Parent!.State == NodeState.Ended)
            return base.Handle(message);

        // One of its synths freed the group (done action 14). Synths that were on their way have been refused: the server
        // confirms or refuses in the order it was asked, so those that have not started yet are sent again.
        return MakeAgain();
    }

    // The network can lose the command that makes the slot. Without this it would stay silent for good. Only one more try, in
    // case its parent is what is missing.
    internal Action? MakeAgainIfLost()
    {
        if (State != NodeState.Starting || _triedAgain || IsInsideFreed)
            return null;
        _triedAgain = true;
        return MakeAgain();
    }

    Action? MakeAgain()
    {
        Parent!.MakeAgain(this);
        State = NodeState.Starting;
        Action? raise = null;
        foreach (var synth in _synths.Where(s => s.State == NodeState.Starting).ToArray())
            raise += synth.SendAgain();
        return raise;
    }

    internal override Action? End()
    {
        Parent?.Remove(this);
        return base.End();
    }
}
