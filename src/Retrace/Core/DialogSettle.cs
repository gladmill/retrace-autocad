namespace Retrace.Core;

// NO Win32 and NO AutoCAD references in this file (linked into the engine test project).
// A dialog that changes its own controls while the replay fills it (a combo that destroys and creates the boxes under it): the rules for when a scan is stale, when a box was made or destroyed, when a value is set
// once more, and how long the replay waits for the dialog to be quiet. The window reading is in AutoCad/DialogReader (`ControlSetKey`, the field handles); the filler (DialogAutoFiller) only asks.

public static class DialogSettle
{
    /// <summary>How many ticks the read-back waits for the controls to stop changing before it reads the dialog as it is (a dialog that never keeps still).</summary>
    public const int MaxSettleWaits = 10;

    /// <summary>Did the dialog change its set of visible windows? <paramref name="before"/> and <paramref name="now"/> are the keys of two looks (<c>ControlSetKey</c>); 0 = not known, which is never a change.</summary>
    public static bool Changed(long before, long now) => before != 0 && now != 0 && before != now;
}

/// <summary>What the filler knows about the dialog changing under it, for one part of a dialog. Two things are told apart: the set of visible windows changed (a page shown or hidden, a panel, a z-order change: the scan of this
/// tick is stale and the rest of the values wait for the next tick, a read-back waits a tick; no value is set again for it), and a box was made or destroyed (the handle of a field is new, or the window of a known field is
/// gone: a value set before that may have been put back or its box replaced, so it is set once more when it does not hold; places decide strictly from then on). A tab the filler shows itself is no change of the dialog.</summary>
public sealed class FillSettle
{
    readonly HashSet<long> _known = new();
    long _lastKey;
    bool _looked, _quiet, _quietFirst;

    /// <summary>How often boxes were made or destroyed since the part began.</summary>
    public int Boxes { get; private set; }
    /// <summary>How often the set of visible windows changed (own tab switches not counted).</summary>
    public int Changes { get; private set; }
    /// <summary>Ticks the read-back has waited for a quiet dialog.</summary>
    public int Waited;

    /// <summary>What a look found.</summary>
    public readonly record struct Seen(bool SetChanged, bool BoxesChanged);

    /// <summary>A look at the dialog: its set key and the handles of its fields. The first look only remembers.</summary>
    public Seen Look(long setKey, IEnumerable<long> fieldHandles, Func<long, bool> alive)
    {
        var handles = fieldHandles.Where(h => h != 0).ToList();
        bool setChanged = false, boxes = false;
        if (_looked)
        {
            setChanged = DialogSettle.Changed(_lastKey, setKey);
            if (!_quiet && handles.Any(h => !_known.Contains(h))) boxes = true;   // a handle never seen: made (a page the filler just showed is taken in quietly)
            if (_known.Any(h => !alive(h))) boxes = true;
        }
        _looked = true;
        // after a tab the filler showed itself the boxes of that page are taken in quietly for as long as the dialog is still making them: the first look after the switch and every look while the set of windows changes
        if (_quiet && !_quietFirst && !setChanged) _quiet = false;
        _quietFirst = false;
        if (setKey != 0) _lastKey = setKey;
        _known.RemoveWhere(h => !alive(h));
        foreach (var h in handles) _known.Add(h);
        if (setChanged) Changes++;
        if (boxes) Boxes++;
        return new Seen(setChanged, boxes);
    }

    /// <summary>The filler showed a tab itself: the next look takes in the windows of that page without counting them as made, and its set key is the new one.</summary>
    public void TabShown() { _quiet = true; _quietFirst = true; _lastKey = 0; }

    /// <summary>The filler applied a value on the page it showed: the quiet after its own tab switch is over, so a value that only creates boxes is counted as a box made.</summary>
    public void Applied() { _quiet = false; _quietFirst = false; }

    /// <summary>Does the read-back wait a tick? When the set of windows changed and the wait has not used up <see cref="DialogSettle.MaxSettleWaits"/> ticks.</summary>
    public bool WaitForQuiet(bool setChanged) => setChanged && Waited++ < DialogSettle.MaxSettleWaits;

    /// <summary>Is a value that did not hold set once more? Only when a box was made or destroyed after it went in (<paramref name="boxesAtApply"/> is <see cref="Boxes"/> then) and only once.</summary>
    public bool SetAgain(int boxesAtApply, bool alreadyAgain) => Boxes > boxesAtApply && !alreadyAgain;
}
