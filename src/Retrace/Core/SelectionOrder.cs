namespace Retrace.Core;

// NO Win32 and NO AutoCAD references in this file (linked into the engine test project).
// The order of one replay segment as far as the `state` selections are concerned: look at them (and put them back) BEFORE the recorded changes are applied, apply the recorded changes, look again right before
// the press. DialogAutoFiller asks this driver at every tick of its Seek phase and does what it says, so the order is one tested rule, not a sequence written twice.

/// <summary>
/// The first look of a segment: which selections to look at at this tick (those not looked at yet whose control is on the page showing, never a page shown for `state`; again, to read back, the ones that were set), and whether
/// the recorded changes may be applied at this tick (not while something was set: the dialog may react to the selection, or set its own remembered selection a moment after it shows, so the next tick reads it back first).
/// </summary>
public sealed class SelectionOrder
{
    /// <summary>A selection that was set is read back at most this many times before the replay goes on (the last look before the press decides then).</summary>
    public const int MaxReadBacks = 3;

    readonly IReadOnlyList<FieldChange> _selections;
    readonly bool[] _allowed, _settled;
    readonly int[] _sets;

    public SelectionOrder(IReadOnlyList<FieldChange> selections, IReadOnlyList<FieldChange> changes)
    {
        _selections = selections;
        _allowed = selections.Select(s => DialogState.FirstLookAllowed(s, changes)).ToArray();
        _settled = new bool[selections.Count];
        _sets = new int[selections.Count];
    }

    /// <summary>Indexes of the selections to look at now: allowed in the first look, not settled, and <paramref name="lookable"/> (their control is on the page showing). In order (trees first, as <see cref="DialogState.Selections"/> sorted them).</summary>
    public List<int> LookNow(IEnumerable<int> lookable) => lookable.Distinct().Where(i => i >= 0 && i < _selections.Count && _allowed[i] && !_settled[i]).OrderBy(i => i).ToList();

    /// <summary>The look is made: <paramref name="looked"/> were looked at, <paramref name="set"/> of them had to be set or could not be set yet (their item was not there). One of
    /// <paramref name="set"/> is looked at again at the next tick, up to <see cref="MaxReadBacks"/> times. A selection that was right is settled only at a tick at which nothing was set: when
    /// another one was set at the same tick, the dialog may still be reacting to it (a list that refills a moment after its tree changed still shows the old rows, and an old row can have
    /// the recorded text), so it is looked at again as well. Returns true when the recorded changes may be applied at this tick: only when nothing was set.</summary>
    public bool Looked(IReadOnlyCollection<int> looked, IReadOnlyCollection<int> set)
    {
        foreach (var i in looked)
        {
            if (set.Contains(i)) { if (++_sets[i] >= MaxReadBacks) _settled[i] = true; }
            else if (set.Count == 0) _settled[i] = true;
        }
        return set.Count == 0;
    }

    /// <summary>Everything that can be looked at before the changes has been looked at and read back (the rest is looked at before the press).</summary>
    public bool FirstLookComplete(IEnumerable<int> lookable) => LookNow(lookable).Count == 0;
}
