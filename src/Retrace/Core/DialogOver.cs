namespace Retrace.Core;

// NO Win32 and NO AutoCAD references in this file (linked into the engine test project).

/// <summary>When the dialog of a Step-mode checklist is over. A window that is gone is closed at once. A window that still exists but is not shown is either hidden for a pick in the drawing (the dialog's command waits at a prompt,
/// and the dialog comes back) or hidden at the end of its modal loop: it counts as closed only when there is no modal state and no command in progress, and it has been so for <see cref="HiddenMs"/>.
/// (The alternative, dropping the fallback, would leave a replay stuck for good on a window that is hidden and never destroyed; the wait costs 2.5 s there and nothing for a pick, whose command is at its prompt.)</summary>
public static class DialogOver
{
    public const long HiddenMs = 2500;

    /// <param name="hiddenSinceMs">when the window was first seen hidden with no modal state and no command, or -1</param>
    public static bool Decide(bool windowExists, bool visible, bool modalOpen, bool commandActive, long hiddenSinceMs, long nowMs) =>
        !windowExists || (!visible && !modalOpen && !commandActive && hiddenSinceMs >= 0 && nowMs - hiddenSinceMs >= HiddenMs);

    /// <summary>The new "hidden since": kept while that state lasts, -1 when the window is shown, a modal state is open or a command runs.</summary>
    public static long HiddenSince(bool visible, bool modalOpen, bool commandActive, long hiddenSinceMs, long nowMs) =>
        visible || modalOpen || commandActive ? -1 : hiddenSinceMs >= 0 ? hiddenSinceMs : nowMs;
}
