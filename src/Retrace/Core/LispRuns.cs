using System.Text.Json;
using Retrace.Engine.Recordings;

namespace Retrace.Core;

// NO AutoCAD references in this file (linked into the engine test project).

/// <summary>
/// Where a LISP run that never wrote its <c>lisp_end</c> is over. Both step builders (<see cref="Plan.Build"/> and the document's RecordingSession) let what a LISP does until its end belong to the step
/// that started it, so a run that never ends would swallow the rest of the recording. This is the one rule they share: <see cref="EndsBefore"/> lists the events before which a LISP run is closed.
/// <para><b>A run whose <c>lisp_end</c> (or <c>lisp_cancel</c>) arrives later in the recording is closed by that end and by nothing else</b>, whatever happens inside it (a click, a drawing switch, a long wait): the builders look ahead.
/// Only a run with no end in the recording is closed by the evidence below. The live count cannot look ahead; it follows the recorder's real start and end events and never uses this class.</para>
/// <list type="number">
/// <item>The new recorder writes <c>active</c> (CMDACTIVE as the command starts) on every <c>cmd_start</c>. Bit 32 is AutoLISP: a command that starts with it clear is not run by a LISP, so the open run is over there (a transparent
/// command, bit 2, proves nothing: a person typed it at the LISP's prompt). Where the field is there, it decides for that command, and a click before it does not close the run when the next command of the recording that
/// carries `active` says a LISP runs it (no new LISP started in between).</item>
/// <item>A click the person made somewhere else: a ribbon button (not Retrace's own), a click in a palette (`palette_click`, `native_click`, `native_select`). A tab click is not one.</item>
/// <item>A document change: the run's drawing is closing, or another drawing became active with no drawing opened since the run started.</item>
/// <item>For a command or LISP start with no `active` field: a quiet gap of <see cref="QuietGapMs"/> or more since the event before it, with no command open.</item>
/// <item>The end of the recording closes what is open (nothing to do here: the builders stop).</item>
/// </list>
/// What it gets wrong, for a run that never ends: in a recording without `active`, a command typed less than <see cref="QuietGapMs"/> after the run's last event stays part of the run; a LISP that waits that long with no event of its
/// own and then runs a command makes the command a step of its own; a late `lisp_end` of a run closed here ends a run opened since.
/// </summary>
public static class LispRuns
{
    /// <summary>Quiet time (ms) before a command or LISP that starts with nothing between is taken for the person's, in a recording whose commands carry no `active`.</summary>
    public const long QuietGapMs = 30000;

    /// <summary>CMDACTIVE bit: AutoLISP (or ActiveX) is active.</summary>
    public const int LispBit = 32;

    /// <summary>CMDACTIVE bit: a transparent command is active.</summary>
    public const int TransparentBit = 2;

    /// <summary>The `active` field of a `cmd_start` (CMDACTIVE when it started), null in a recording made before it or when it could not be read.</summary>
    public static int? Active(JsonElement e) => e.TryGetProperty("active", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var a) ? a : null;

    /// <summary>The commands that only change the view (what the person sees, not what is drawn or what a LISP is given): a transparent one typed at a LISP's prompt may be left out of the replay with a note. Compared by
    /// <see cref="CommandName.Key"/> (a leading `-`, `_`, `.` taken off).</summary>
    public static readonly ISet<string> ViewCommands = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "ZOOM", "PAN", "3DORBIT", "3DFORBIT", "3DCORBIT", "3DSWIVEL", "3DPAN", "3DZOOM", "3DDISTANCE", "ORBIT", "VIEW", "REDRAW", "REDRAWALL", "REGEN", "REGENALL", "NAVSWHEEL", "NAVVCUBE", "NAVBAR", "STEERINGWHEEL",
    };

    public static bool IsViewCommand(string? command) => ViewCommands.Contains(CommandName.Key(command));

    /// <summary>Whether a ribbon click only changes the view: its macro runs nothing but <see cref="ViewCommands"/> (`'_zoom _e`, `^C^C_pan`). A click with no macro (a combo, a built-in button), a macro with a LISP expression or any other command is not.</summary>
    public static bool IsViewOnlyClick(string? macro)
    {
        if (string.IsNullOrWhiteSpace(macro) || macro.Contains('(')) return false;
        var words = Plan.MacroCommands(macro).Select(m => m.Word).ToList();
        return words.Count > 0 && words.All(IsViewCommand);
    }

    /// <summary>The name of a clicked ribbon item in a note: `Tab > Panel > Text`.</summary>
    public static string ClickLabel(string? tab, string? panel, string? text) => string.Join(" > ", new[] { tab, panel, text }.Where(s => !string.IsNullOrEmpty(s)));

    /// <summary>The note on a LISP step when ribbon clicks that are not view-only were made between its answers (the plan lists the step before them, so the replay does each click after the whole LISP). <paramref name="name"/> formats a click's name; null when there is none.</summary>
    public static string? ClickedBetweenNote(IReadOnlyList<string> clicks, Func<string, string> name)
        => clicks.Count == 0 ? null : "During this step the person also clicked " + string.Join(", ", clicks.Select(name)) + " between the answers; a replay does that click after this step, so a result that depends on it may differ.";

    /// <summary>A `cmd_start` that says it is a transparent command (CMDACTIVE bit 2 at its start).</summary>
    public static bool IsTransparent(JsonElement e) => Plan.Str(e, "type") == "cmd_start" && Active(e) is { } a && (a & TransparentBit) != 0;

    /// <summary>The indexes of the events before which every LISP run that is still open is over. <paramref name="startup"/>: the `n` of the events of a drawing's start-up LISP (they are nobody's step and open no run).</summary>
    public static HashSet<int> EndsBefore(IReadOnlyList<JsonElement> list, ISet<long> startup)
    {
        var ends = new HashSet<int>();
        int lisp = 0, cmd = 0;
        string? runDoc = null;
        bool opened = false, runEnds = false;
        long prevT = -1;
        for (int k = 0; k < list.Count; k++)
        {
            var e = list[k];
            if (startup.Contains(Plan.Num(e, "n"))) continue;
            var type = Plan.Str(e, "type");
            var t = Plan.Num(e, "t");
            if (lisp > 0 && !runEnds && Closes(e, type, t, prevT, cmd, runDoc, opened) && !(IsClick(type) && StillRuns(list, k + 1, startup))) { ends.Add(k); lisp = 0; }
            switch (type)
            {
                case "lisp_start": if (lisp++ == 0) { runDoc = Plan.Str(e, "doc"); opened = false; runEnds = Ends(list, k, startup); } break;
                case "lisp_end" or "lisp_cancel": if (lisp > 0) lisp--; break;
                case "cmd_start": cmd++; break;
                case "cmd_end" or "cmd_cancel" or "cmd_fail": if (cmd > 0) cmd--; break;
                case "doc_created": opened = true; break;
            }
            prevT = t;
        }
        return ends;
    }

    /// <summary>Whether the run that starts at <paramref name="at"/> has its end (the `lisp_end` or `lisp_cancel` that brings the open runs back to none) later in the recording.</summary>
    static bool Ends(IReadOnlyList<JsonElement> list, int at, ISet<long> startup)
    {
        int depth = 0;
        for (int k = at; k < list.Count; k++)
        {
            if (startup.Contains(Plan.Num(list[k], "n"))) continue;
            var ty = Plan.Str(list[k], "type");
            if (ty == "lisp_start") depth++;
            else if (ty is "lisp_end" or "lisp_cancel" && --depth <= 0) return true;
        }
        return false;
    }

    static bool IsClick(string? type) => type is "ribbon" or "palette_click" or "native_click" or "native_select" or "doc_active" or "doc_closing";

    /// <summary>After a click or a drawing change inside a run that has no end: the next thing that says whether a LISP still runs. A command that carries `active` with the LISP bit set (and is not transparent) says it does; a new
    /// `lisp_start`, or a command with the bit clear, says it does not.</summary>
    static bool StillRuns(IReadOnlyList<JsonElement> list, int from, ISet<long> startup)
    {
        for (int k = from; k < list.Count; k++)
        {
            if (startup.Contains(Plan.Num(list[k], "n"))) continue;
            var ty = Plan.Str(list[k], "type");
            if (ty == "lisp_start" || ty is "lisp_end" or "lisp_cancel") return false;
            if (ty == "cmd_start" && !OwnCommands.IsOwnCommand(Plan.Str(list[k], "command")) && Active(list[k]) is { } a && (a & TransparentBit) == 0) return (a & LispBit) != 0;
        }
        return false;
    }

    static bool Closes(JsonElement e, string? type, long t, long prevT, int cmd, string? runDoc, bool opened)
    {
        switch (type)
        {
            case "ribbon": return !Plan.IsOwnRibbon(Plan.Str(e, "id"), Plan.Str(e, "tabId"));
            case "palette_click" or "native_click" or "native_select": return true;
            case "doc_closing": return runDoc != null && Plan.Str(e, "doc") == runDoc;
            case "doc_active": return runDoc != null && !opened && Plan.Str(e, "doc") is { } d && d != runDoc;
            case "cmd_start":
                if (OwnCommands.IsOwnCommand(Plan.Str(e, "command"))) return false;
                if (Active(e) is { } a) return (a & (LispBit | TransparentBit)) == 0;
                return cmd == 0 && prevT >= 0 && t - prevT >= QuietGapMs;
            case "lisp_start":
                return cmd == 0 && prevT >= 0 && t - prevT >= QuietGapMs;
        }
        return false;
    }
}
