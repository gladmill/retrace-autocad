using System.Text;

namespace Retrace.Core;

/// <summary>Exports the plain-command parts of a session as an AutoCAD .scr script (one line per Enter).</summary>
public static class ScriptExport
{
    public static string Build(List<Step> steps, string sourceName)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"; Export of {sourceName}");
        sb.AppendLine("; Plain commands and typed values only. Lines starting with ; are comments (use SCRIPT to run).");
        sb.AppendLine("; A step with a space in an answer (a layout name) is one (command ...) line: a script takes a space as Enter.");
        sb.AppendLine("; Handles in (handent \"..\") belong to the drawing the session started in.");
        for (int i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            switch (s.Kind)
            {
                case "tab":
                    sb.AppendLine($"; tab: {s.Tab}");
                    break;
                case "mark":
                    sb.AppendLine($"; CHECK: {s.Note}");
                    break;
                case "dialog":
                    sb.AppendLine($"; MANUAL: dialog \"{s.DialogTitle}\" - not scriptable, fill in by hand and continue");
                    break;
                case "palette":
                    sb.AppendLine($"; MANUAL: {s.Title} - not scriptable, do it in the palette by hand and continue");
                    // it opened a drawing: a script cannot go on there (see "open")
                    if (s.Drawing != null) { sb.AppendLine("; The rest of the recording happened in the drawing it opened and is not exported."); return sb.ToString(); }
                    break;
                case "statusbar":
                    sb.AppendLine($"; MANUAL: {s.Title} - not scriptable, do it on the status bar by hand and continue" + (s.Command != null ? $"; it starts {s.Command}" + (s.Answers.Count > 0 ? $" ({s.Answers.Count} answer(s))" : "") : ""));
                    break;
                case "open":
                    // a script keeps running in the drawing it started in, so it cannot go on in the one it opens: the export ends here
                    sb.AppendLine($"; MANUAL: open the drawing {s.Drawing}. The rest of the recording happened in that drawing and is not exported.");
                    return sb.ToString();
                case "ribbon" or "command" or "lisp":
                {
                    sb.AppendLine($"; {s.Title}");
                    if (s.ChainClick && !s.LispClick)
                    {
                        // the click's LISP runs a SCRIPT file; a SCRIPT started inside a running script replaces it, so nothing of the button is exported (neither its macro nor its LISP form)
                        var button = ReplayRules.ButtonName(s);
                        sb.AppendLine($"; MANUAL: run \"{button}\" by hand: it starts a script, which would end this one. The dialogs it opens are the steps after this one; the script continues below");
                        var given = s.ChainAnswers.Where(a => a.Input != false).ToList();
                        if (given.Count > 0)
                            sb.AppendLine($"; MANUAL: then give ({given.Count}): " + string.Join("; ", given.Select(ReplayRules.GivenText)));
                        break;
                    }
                    if (s.HadDialog && s.Command == null && s.LispClick) { sb.AppendLine($"; MANUAL: the LISP {s.Lisp} opened a dialog; run \"{ReplayRules.ButtonName(s)}\" by hand"); break; }   // a LISP click has no command of its own
                    if (s.HadDialog) { sb.AppendLine($"; MANUAL: {s.Command} opened a dialog; run it by hand (use -{s.Command} for the command-line form if one exists)"); break; }
                    if (Plan.Problem(s) is { } problem) { sb.AppendLine($"; MANUAL: {problem}"); break; }
                    var text = Plan.InputText(s);
                    if (string.IsNullOrEmpty(text)) { sb.AppendLine("; (no replayable input)"); break; }
                    // .scr: each line is Enter-terminated, so the "\n"-joined text maps one to one. Scripts cannot send Esc: drop it.
                    foreach (var line in text[..^1].Split('\n'))
                    {
                        var clean = line.Replace("\u0003", "");
                        if (clean.Length == 0 && line.Length > 0) continue; // was only an Esc
                        sb.AppendLine(clean);
                    }
                    break;
                }
            }
        }
        return sb.ToString();
    }
}
