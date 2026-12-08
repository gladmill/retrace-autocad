namespace Retrace.Core;

// NO AutoCAD references in this file (linked into the engine test project).

/// <summary>The single document interface (system variable SDI = 1): AutoCAD keeps one drawing open, and opening or adding another one
/// replaces it, asking to save it first. A test that opens its own drawing (RETRACERUN, a suite, a Tdoc run) must never let that happen to
/// a drawing with unsaved changes of a person. A drawing a test opened itself (a copy in Retrace's temp folders) is the test's own: it is
/// saved before the next one is opened (so AutoCAD asks nothing; closing it instead would end AutoCAD), and its temp files are deleted when a day old.</summary>
public static class SdiGuard
{
    /// <summary>The folder names Retrace's own test drawings live in (temp copies of the template and of recorded drawings).</summary>
    public const string OwnFolder = "retrace-sdi";
    /// <summary>A suite's copies of recorded drawings live in <c>retrace-suite-&lt;guid&gt;</c> (the one constant, used by the suite and by <see cref="IsOwnTestDrawing"/>).</summary>
    public const string SuiteCopyFolderPrefix = "retrace-suite-";

    /// <summary>A temp file or folder of a test is deleted when this old.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromDays(1);

    /// <summary>A temp file is stale when a day has passed since it was created or last written, whichever is later (a copy keeps the write time of what it was
    /// copied from, so the creation time counts too).</summary>
    public static bool IsStaleTemp(DateTime createdUtc, DateTime lastWriteUtc, DateTime nowUtc) => nowUtc - (createdUtc > lastWriteUtc ? createdUtc : lastWriteUtc) > StaleAfter;

    /// <summary>The drawing files this session created (see <see cref="SdiOwnFiles"/>); the plugin registers every copy it makes.</summary>
    public static SdiOwnFiles Own { get; set; } = new(Path.GetTempPath());

    /// <summary>Under SDI an "open" step (RETRACERUN, Tdoc, a suite, a replay) never opens the person's own file: the drawing that is open is replaced, and the test
    /// would change the file the next open meets with unsaved changes. It opens a temp copy, unless the path already is one.</summary>
    public static bool OpenStepNeedsCopy(bool single, string? path) => single && !string.IsNullOrEmpty(path) && !IsOwnTestDrawing(path);

    /// <summary>Commands that replace the open drawing under SDI by opening a file or starting a new drawing, with any prefix and case (<see cref="CommandName.Key"/>): a recorded one typed
    /// during a replay would open the person's file in place of the open one. (CLOSE is not one: a test may end by closing its drawing.) An early warning: any drawing that opens
    /// during a replay and is not Retrace's own open step stops the run anyway.</summary>
    public static bool OpensDrawingCommand(string? command) =>
        CommandName.Key(command) is "OPEN" or "QNEW" or "NEW" or "RECOVER" or "RECOVERALL" or "PARTIALOPEN" or "XOPEN" or "OPENSHEETSET";

    /// <summary>Commands that close the drawing: CLOSE, CLOSEALL, QUIT, EXIT. With SDI there is one drawing, and closing it ends AutoCAD (checked: CloseAndDiscard and COM Close end in QUIT), so a
    /// replay does not type them.</summary>
    public static bool ClosesDrawingCommand(string? command) => CommandName.Key(command) is "CLOSE" or "CLOSEALL" or "QUIT" or "EXIT";

    /// <summary>How a text is typed into a document: through a command of its own (true; the SDI way, see <c>SdiDocs.Send</c>) or with a plain send (false). Under SDI always
    /// through the command. With SDI = 0 a plain send, except for a document that was open while SDI was on (<paramref name="wasUnderSdi"/>: a plain send into it still loses text
    /// after SDI was set back to 0) while it is the active one (<paramref name="isActive"/>, asked only then: a command can be started in the active document only, and under SDI
    /// there is no other). A session that never had SDI on always gets false.</summary>
    public static bool TypesThroughCommand(bool single, bool wasUnderSdi, Func<bool> isActive) => single || (wasUnderSdi && isActive());

    /// <summary>SDI = 1 (single document interface). 2 is "disabled by the system" (a running application needs it): treated as single too.</summary>
    public static bool IsSingle(int sdi) => sdi != 0;

    /// <summary>The header field of a recording that holds the value of the system variable SDI when the recording started (0, or 1, 2 or 3 for the single document interface; written by the recorder,
    /// recordings made before it lack it). A replay's result file has the same field for the mode the run was made in.</summary>
    public const string HeaderField = "sdi";

    /// <summary>The recorded SDI of a recording's header event, or null when the header has none (older recordings) or it is no whole number.</summary>
    public static int? FromHeader(IEnumerable<System.Text.Json.JsonElement> events)
    {
        foreach (var e in events)
        {
            if (Plan.Str(e, "type") != "header") continue;
            return e.TryGetProperty(HeaderField, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;
        }
        return null;
    }

    /// <summary>The value a result file holds for a run: the variable as read, kept in step with the mode the run really used (<paramref name="single"/>, read once per run by its
    /// caller): 0 for a run with several drawings, else the value read, or 1 when the variable said 0 by then.</summary>
    public static int RunValue(bool single, int read) => !single ? 0 : read != 0 ? read : 1;

    /// <summary>A note for the result and the log when the recording was made in the other document mode than the replay runs in (every value but 0 is the same mode); null when the
    /// mode is the same or the recording does not say.</summary>
    public static string? DifferenceNote(int? recorded, int current)
    {
        if (recorded is not { } r || IsSingle(r) == IsSingle(current)) return null;
        return IsSingle(current)
            ? $"SDI: the test was made with SDI = {r} (several drawings) and is replayed with SDI = {current} (one drawing); a step that opens a drawing replaces the open one, and a typed OPEN, NEW or CLOSE stops for a person"
            : $"SDI: the test was made with SDI = {r} (one drawing) and is replayed with SDI = {current} (several drawings); a step that opens a drawing opens it beside the others";
    }

    /// <summary>True when <paramref name="path"/> is a drawing this session's tests created themselves (<see cref="SdiOwnFiles"/>): a file this process made below the
    /// temp folder. A folder name alone never qualifies.</summary>
    public static bool IsOwnTestDrawing(string? path) => Own.IsOwn(path);

    /// <summary>The setting that lets a test discard the unsaved changes of the open drawing under SDI instead of refusing (JSON key in settings.json and in a recording's <c>settings</c> object).</summary>
    public const string DiscardSetting = "sdiDiscardChanges";

    /// <summary>The drawings that hold unsaved changes of a person: not the test's own (<see cref="SdiOwnFiles.UnsavedIsOurs"/>). Full names as given.</summary>
    static List<string> PersonsUnsaved(IEnumerable<(string Name, bool Modified)> open) => open.Where(d => d.Modified && !Own.UnsavedIsOurs(d.Name)).Select(d => d.Name).ToList();

    /// <summary>Why a test must not open its own drawing now, or null when it may. With SDI 0 the new drawing opens beside the others, as always.
    /// With SDI on, the drawing that is open would be replaced: when it holds unsaved changes the test stops with this message instead.
    /// Unsaved changes in the drawing of the run that is going on, or of one that could not be saved when it ended (<see cref="SdiOwnFiles.UnsavedIsOurs"/>), are the
    /// test's own and do not count; changes a person made in a test drawing after its run ended do. The message does not mention the setting <see cref="DiscardSetting"/>
    /// (a caller of this method is one where the setting does nothing: see <see cref="Decide"/>).</summary>
    /// <param name="open">the drawings that are open: full name (or just the file name), and whether each has unsaved changes</param>
    public static string? Refusal(bool single, IEnumerable<(string Name, bool Modified)> open) => Decide(single, false, false, open).Refusal;

    /// <summary>What a test does before it opens its own drawing: <see cref="SdiDecision.Refusal"/> (it must not start) or <see cref="SdiDecision.Discard"/> (the one drawing whose
    /// unsaved changes are thrown away first, because the setting <see cref="DiscardSetting"/> is on; the caller clears it and reads the state back, and on a failure uses
    /// <see cref="DiscardFailed"/>). Nothing at all with SDI 0, and never for a drawing that is the test's own (those are saved, <see cref="SaveOwnBeforeOpen"/>).
    /// A discard needs <paramref name="allowDiscard"/> (only the start of a test: RETRACERUN, a suite's or a training run's test; never a replay's "open" step or a suite's restore at
    /// its end), the setting on, and exactly one drawing open, and that one modified: with several open drawings none is replaced and none is thrown away, the test refuses.
    /// The refusal names the setting as a way out only where turning it on would help (<paramref name="allowDiscard"/>, setting off).</summary>
    public static SdiDecision Decide(bool single, bool discardSetting, bool allowDiscard, IEnumerable<(string Name, bool Modified)> open)
    {
        if (!single) return SdiDecision.Nothing;
        var all = open.ToList();
        var modified = PersonsUnsaved(all);
        if (modified.Count == 0) return SdiDecision.Nothing;
        if (allowDiscard && discardSetting && all.Count == 1 && modified.Count == 1) return new SdiDecision(null, modified);
        var way = allowDiscard && !discardSetting ? $"Save it, reopen its file to discard the changes, set SDI to 0, or turn on the setting \"{DiscardSetting}\" in the Retrace settings, then run the test again."
                                                  : "Save it, or reopen its file to discard the changes, or set SDI to 0, then run the test again.";
        return new SdiDecision(
            $"SDI is on (single document interface) and {string.Join(", ", modified.Select(Path.GetFileName))} has unsaved changes: the test opens its own drawing, which would replace it. " + way, Array.Empty<string>());
    }

    /// <summary>The refusal when discarding failed (the call threw, the entry point is missing, or the drawing still counts as modified afterwards): the test does not start.</summary>
    public static string DiscardFailed(IEnumerable<string> names, string reason) =>
        $"SDI is on (single document interface) and {string.Join(", ", names.Select(Path.GetFileName))} has unsaved changes: the setting \"{DiscardSetting}\" is on, but they could not be discarded ({reason}), "
      + "and the test opens its own drawing, which would replace it. Save it, reopen its file to discard the changes, or set SDI to 0, then run the test again.";

    /// <summary>The line said (command line and log) and kept as a note in the result when the unsaved changes of a drawing were discarded for a test.</summary>
    public static string DiscardNote(string name) => $"SDI: the unsaved changes in {Path.GetFileName(name)} were discarded (setting \"{DiscardSetting}\" is on)";

    /// <summary>How long a test that was asked for inside another program's COM call waits for that call to return, and how old its restart may be to be put off once more.</summary>
    public static readonly TimeSpan ComCallWait = TimeSpan.FromSeconds(120);

    /// <summary>A test that is asked for inside another program's COM call (an Automation client's <c>SendCommand</c>) under SDI is started after that call has returned, not
    /// inside it (the drawing it opens would run its start-up late, in the middle of the replay). That holds for a test a person or script asked for and for one the Retrace
    /// window or an evidence run queued. A test a suite or training run named (<paramref name="namedByRun"/>) starts at once, as before. The restart itself
    /// (<paramref name="restartAge"/>: how long ago the test was first asked for; null when this is not the restart) starts at once too, unless another call is being answered
    /// just now and the restart is younger than <see cref="ComCallWait"/>: then it is put off once more, and never for longer than that. Never with SDI = 0.</summary>
    public static bool StartsAfterComCall(bool single, bool inIncomingComCall, bool namedByRun, TimeSpan? restartAge)
        => single && inIncomingComCall && !namedByRun && (restartAge == null || restartAge.Value < ComCallWait);

    /// <summary>How long the drawing a test opened under SDI must have stayed quiet (active, no command, nothing running) before the replay begins.</summary>
    public static readonly TimeSpan StartSettle = TimeSpan.FromMilliseconds(1000);

    /// <summary>The test's drawing has been quiet for <paramref name="quietFor"/>: may the replay begin? With SDI = 0 at once, as before (the new drawing is added beside the
    /// others and has run its start-up by then). Under SDI only after <see cref="StartSettle"/>: the drawing replaces the open one and runs its start-up (menu LISP,
    /// <c>S::STARTUP</c>) a moment after it first looks quiet.</summary>
    public static bool Settled(bool single, TimeSpan quietFor) => !single || quietFor >= StartSettle;

    /// <summary>The note for a test's result when AutoCAD reported unknown commands between the opening of the test's drawing under SDI and the start of the replay (null
    /// when there were none). The replay had sent nothing yet. The likely source is the drawing's own start-up (menu LISP, <c>S::STARTUP</c>): in AutoCAD 2026 the first word of
    /// a start-up command was seen dropped when another program called AutoCAD at that moment, the rest then ran as a command of its own. A person typing, or a script's next
    /// command, in that time would look the same, so the note says "most likely".</summary>
    public static string? StartupNote(IReadOnlyCollection<string> unknown)
    {
        if (unknown.Count == 0) return null;
        var names = unknown.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var what = names.Count == 0 ? "an unknown command" : (names.Count == 1 ? "the unknown command " : "the unknown commands ") + string.Join(", ", names.Select(n => "\"" + n + "\""));
        return $"SDI: after the test's drawing opened and before the replay began, AutoCAD reported {what}. The replay had sent nothing yet; most likely it came from the drawing's "
             + "own start-up (menu LISP, S::STARTUP): under SDI AutoCAD can drop the first word of a start-up command when another program calls it at that moment. The drawing may not be in its usual start state";
    }

    /// <summary>What to do with the drawing that is open before a test opens another one under SDI: <c>Save</c> a test's own drawing (it would otherwise ask
    /// to save), <c>Keep</c> any other (it is replaced as it is: it holds no unsaved changes, <see cref="Refusal"/> has checked).</summary>
    public static bool SaveOwnBeforeOpen(bool single, string? openName) => single && IsOwnTestDrawing(openName);
}

/// <summary>The outcome of <see cref="SdiGuard.Decide"/>: a refusal text (the test must not start), else the drawings whose unsaved changes are discarded first (may be empty).</summary>
public sealed record SdiDecision(string? Refusal, IReadOnlyList<string> Discard)
{
    public static readonly SdiDecision Nothing = new(null, Array.Empty<string>());
}
