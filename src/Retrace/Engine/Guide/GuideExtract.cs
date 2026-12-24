// Turns one recorded step into actions, pictures and notes. Wording is short and plain; the existing helpers (StepWording, PickWording) give the same facts as steps.md.
using System.Globalization;
using System.Text.Json;
using Retrace.Core;
using Retrace.Engine.Emit;
using Retrace.Engine.Recordings;

namespace Retrace.Engine.Guide;

/// <summary>What the pictures and event numbers of a session are (shared by all steps).</summary>
public sealed class GuideContext
{
    public RecordingSession S { get; init; } = null!;
    public EventIndex Ix { get; init; } = null!;
    public Dictionary<string, (long N, long T, long For, ShotInfo? Info)> Shots { get; } = new();

    public static GuideContext Of(RecordingSession s)
    {
        var cx = new GuideContext { S = s, Ix = new EventIndex(s) };
        var dir = Path.GetDirectoryName(s.File) ?? "";
        foreach (var e in s.Events.Where(x => x.Type == "shot"))
        {
            var file = e.Str("file");
            if (string.IsNullOrWhiteSpace(file)) continue;
            var abs = Path.Combine(dir, file.Replace('\\', '/').Replace('/', Path.DirectorySeparatorChar));
            long forN = e.Raw.TryGetProperty("for", out var f) && f.ValueKind == JsonValueKind.Number && f.TryGetInt64(out var fl) ? fl : 0;
            ShotInfo? info = null;
            try { info = ShotMarkExtras.Apply(ShotMarksJson.Read(e.Raw), e.Raw); } catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or OverflowException) { }
            cx.Shots[abs] = (e.N ?? 0, e.T, forN, info);
        }
        return cx;
    }

    public StepPic Pic(RecordingShot sh, string where)
    {
        Shots.TryGetValue(sh.Abs, out var r);
        return new StepPic(sh.Abs, sh.What, r.N, r.T, r.For, r.Info, where);
    }
}

public static class GuideExtract
{
    public static StepData Extract(GuideContext cx, RecordingStep st)
    {
        var sd = new StepData { Step = st };
        sd.Command = st.Command ?? st.Commands.FirstOrDefault() ?? "";
        AddPics(cx, sd, st.Shots, "start");
        switch (st.Kind)
        {
            case "ribbon":
                sd.Actions.Add(new ActionData { Marker = Markers.Click, Text = "Click " + GuideWords.Plain(StepWording.RibbonItem(st)), Ns = cx.Ix.Ns("ribbon", st.T), OfRibbon = true, PhraseKind = "lead", Phrase = "Click " + GuideWords.Plain(StepWording.RibbonItem(st)) });
                CommandBody(cx, sd, st);
                break;
            case "command":
            {
                var cmd = (st.Command ?? "?").ToUpperInvariant();
                sd.Actions.Add(new ActionData { Marker = Markers.Input, Text = "Command", Value = cmd, Ns = cx.Ix.Ns("cmd_start", st.T).Concat(cx.Ix.Ns("cmd_unknown", st.T)).ToArray(), PhraseKind = "lead", Phrase = "Type " + cmd });
                CommandBody(cx, sd, st);
                break;
            }
            case "lisp":
            {
                var l = GuideWords.Plain(st.Lisp);
                sd.Actions.Add(new ActionData { Marker = Markers.Input, Text = "LISP expression", Value = l, Ns = cx.Ix.Ns("lisp_start", st.T), PhraseKind = "lead", Phrase = "Run " + l });
                CommandBody(cx, sd, st);
                break;
            }
            case "dialog":
                DialogActions(cx, sd, st, standalone: true);
                break;
            case "statusbar":
                if (st.StatusBar != null)
                {
                    var p = Upper(StatusBarWording.Phrase(st.StatusBar, x => x));
                    sd.Actions.Add(new ActionData { Marker = Markers.Click, Text = p, Ns = cx.Ix.Ns("statusbar_click", st.T), PhraseKind = "lead", Phrase = GuideWords.Lower(p) });
                }
                if (st.Command != null) CommandBody(cx, sd, st);
                break;
            case "palette":
                PaletteActions(cx, sd, st);
                if (st.Command != null) CommandBody(cx, sd, st);
                break;
        }
        return sd;
    }

    static string Upper(string s) => GuideWords.Upper(GuideWords.Plain(s));

    static void AddPics(GuideContext cx, StepData sd, IEnumerable<RecordingShot> shots, string where, DialogData? dd = null)
    {
        foreach (var sh in shots)
        {
            var p = cx.Pic(sh, where);
            sd.Pics.Add(p);
            dd?.Pics.Add(p);
        }
    }

    // ---------------------------------------------------------------- commands and their answers

    static void CommandBody(GuideContext cx, StepData sd, RecordingStep st)
    {
        int d = 0, ic = 0;
        bool afterSel = false;
        var answers = st.Answers;
        void InlineUpTo(long t)
        {
            while (ic < st.InlineStatusClicks.Count && st.InlineStatusClicks[ic].T <= t)
            {
                var txt = GuideWords.Plain(st.InlineStatusClicks[ic++].Text);
                sd.Actions.Add(new ActionData { Marker = Markers.Click, Text = GuideWords.Upper(txt), PhraseKind = "click", Phrase = GuideWords.Lower(txt) });
            }
        }
        foreach (var a in answers)
        {
            InlineUpTo(a.T);
            while (d < st.InnerDialogs.Count && st.InnerDialogs[d].T <= a.T) DialogActions(cx, sd, st.InnerDialogs[d++], standalone: false);
            if (a.Kind == "selection" && a.Status == "OK" && afterSel) { afterSel = false; continue; }
            if (a.Kind == "selection" && a.Status == "Error" && a.Input != true) continue;
            afterSel = a.Kind == "corner" || (a.Kind == "point" && a.Message is { } pm && (pm.Contains("select", StringComparison.OrdinalIgnoreCase) || pm.Contains("corner", StringComparison.OrdinalIgnoreCase)));
            Answer(cx, sd, st, a);
            AddPics(cx, sd, a.Shots, "answer");
        }
        while (d < st.InnerDialogs.Count) DialogActions(cx, sd, st.InnerDialogs[d++], standalone: false);
        InlineUpTo(long.MaxValue);
        AddPics(cx, sd, st.EndShots, "end");
    }

    static long[] PromptNs(GuideContext cx, RecordingAnswer a) => cx.Ix.Ns("prompt", a.T);

    static (double X, double Y)? Xy(JsonElement? v)
    {
        if (v is { ValueKind: JsonValueKind.Array } arr)
        {
            var xy = arr.EnumerateArray().Take(2).Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetDouble()).ToList();
            if (xy.Count == 2) return (xy[0], xy[1]);
        }
        return null;
    }

    static string Num(double d) => Math.Round(d, 4, MidpointRounding.AwayFromZero).ToString("0.####", CultureInfo.InvariantCulture);

    /// <summary>One answer at a prompt as actions. Never throws: an answer it cannot read becomes a text action.</summary>
    static void Answer(GuideContext cx, StepData sd, RecordingStep st, RecordingAnswer a)
    {
        var ns = PromptNs(cx, a);
        var subject = GuideWords.Subject(a.Message);
        void Add(char m, string text, string? value, string? kind, string? phrase, (double, double)? world = null, string? subj = null) =>
            sd.Actions.Add(new ActionData { Marker = m, Text = text, Value = value, Ns = ns, Subject = subj ?? subject, World = world, PhraseKind = kind, Phrase = phrase });
        string Of(string? sub) => sub == null ? "" : " for the " + GuideWords.Lower(sub);

        switch (a.Status)
        {
            case "None": Add(Markers.Input, "Press Enter", "Enter", "key", "press Enter"); return;
            case "Cancel": Add(Markers.Input, "Press Esc to cancel", "Esc", "key", "press Esc"); return;
            case "Error" when a.Kind == "selection":
                // the Enter that ended a selection is part of that action's text; on its own it is an action
                if (sd.Actions.Count > 0 && sd.Actions[^1].Marker == Markers.Entity) return;
                Add(Markers.Input, "Press Enter", "Enter", "key", "press Enter"); return;
            case "Keyword" when a.IsTypedInput:
            {
                var kw = a.Keyword ?? "";
                var val = double.TryParse(kw, NumberStyles.Float, CultureInfo.InvariantCulture, out var typed) ? Num(typed) : kw;
                Add(Markers.Input, GuideWords.Upper(subject ?? "Value"), val, "enter", "enter" + (subject != null ? " the " + Short(subject) : " the value"));
                return;
            }
            case "Keyword":
                Add(Markers.Input, "Option", a.Keyword ?? "", "choose", string.IsNullOrWhiteSpace(a.Keyword) ? "choose an option" : "choose " + a.Keyword);
                return;
            case "OK": break;
            default: Add(Markers.Input, GuideWords.Plain(a.Status), null, "other", null); return;
        }

        switch (a.Kind)
        {
            case "point" or "corner":
            {
                var what = subject != null ? "the " + GuideWords.Lower(subject) : a.Kind == "corner" ? "the opposite corner" : "a point";
                var xy = Xy(a.Value);
                if (a.By == "keys" && xy != null)
                    Add(Markers.Input, GuideWords.Upper(subject ?? "Point"), $"{Num(xy.Value.X)}, {Num(xy.Value.Y)}", "enter", "enter " + what, xy);
                else
                    Add(Markers.Point, "Pick " + what, null, a.Kind == "corner" || (subject ?? "").Contains("corner", StringComparison.OrdinalIgnoreCase) ? "corner" : "pick", "pick " + what, xy);
                return;
            }
            case "distance" or "angle" when a.Value is { ValueKind: JsonValueKind.Number } nv && nv.TryGetDouble(out var num):
            {
                var given = PickWording.Classify(a.Kind, a.By, a.Picks);
                if (given == DistanceGiven.Points && a.Picks != null)
                {
                    int k = 0;
                    foreach (var p in a.Picks)
                    {
                        k++;
                        var ord = a.Picks.Count == 2 ? (k == 1 ? "first" : "second") : "number " + k;
                        if (p.By == "keys")
                            Add(Markers.Input, GuideWords.Upper(subject ?? "Point") + " " + (a.Picks.Count == 1 ? "point" : ord + " point"), $"{Num(p.X)}, {Num(p.Y)}", "enter", "enter a point", (p.X, p.Y));
                        else
                            Add(Markers.Point, a.Picks.Count == 1 ? "Pick a point" + Of(subject) : $"Pick the {ord} point" + Of(subject), null, "pick", "pick a point", (p.X, p.Y), subject);
                    }
                    return;
                }
                var shown = a.Kind == "angle" ? Num(num * 180.0 / Math.PI) + " degrees" : Num(num);
                Add(Markers.Input, GuideWords.Upper(subject ?? (a.Kind == "angle" ? "Angle" : "Distance")), shown, "enter", "enter the " + Short(subject ?? a.Kind));
                return;
            }
            case "double" or "integer" when a.Value is { ValueKind: JsonValueKind.Number } n2 && n2.TryGetDouble(out var d2):
                Add(Markers.Input, GuideWords.Upper(subject ?? "Number"), Num(d2), "enter", "enter the " + Short(subject ?? "number"));
                return;
            case "string":
            {
                var s = a.Value is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
                if (string.IsNullOrEmpty(s)) { Add(Markers.Input, "Press Enter", "Enter", "key", "press Enter"); return; }
                Add(Markers.Input, GuideWords.Upper(subject ?? "Text"), s, "enter", "enter the " + Short(subject ?? "text"));
                return;
            }
            case "selection":
            {
                var text = GuideWords.Selection(a.Value);
                string? typed = a.Value is { ValueKind: JsonValueKind.Object } sv && sv.TryGetProperty("typed", out var tp) && tp.ValueKind == JsonValueKind.String ? tp.GetString() : null;
                if (typed != null && typed.EndsWith('\n') && typed.Split('\n').SkipLast(1).Any(x => x.Length > 0))
                {
                    // the selection was typed (a window, "w", coordinates): what the person does is typing; the objects it makes are in the note
                    var items = typed.Split('\n').SkipLast(1).Where(x => x.Length > 0).ToList();
                    Add(Markers.Input, "Selection typed", string.Join(", ", items), "enter", "select the objects by typing");
                    sd.Notes.Add(text + ". Press Enter after typing them.");
                    return;
                }
                Add(Markers.Entity, text + ", then press Enter", null, "select", GuideWords.Lower(text));
                return;
            }
            case "entity" or "nestedEntity":
            {
                var dxf = a.Value is { ValueKind: JsonValueKind.Object } ev && ev.TryGetProperty("dxf", out var dx) && dx.ValueKind == JsonValueKind.String ? dx.GetString() : null;
                var t = "Select the " + GuideWords.ObjectName(dxf);
                Add(Markers.Entity, t, null, "select", GuideWords.Lower(t));
                return;
            }
        }
        Add(Markers.Input, GuideWords.Upper(subject ?? "Answer"), GuideWords.Plain(a.Describe()), "other", subject != null ? "enter the " + Short(subject) : null);
    }

    /// <summary>"Label text" -> "text", "Text height" -> "height": a two-word subject is said by its last word in the caption; longer ones whole, without a trailing "of ..." part.</summary>
    public static string Short(string subject)
    {
        var s = GuideWords.Lower(subject.Trim());
        var words = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 2) return words[1];
        var of = s.IndexOf(" of ", StringComparison.Ordinal);
        return of > 0 ? s[..of] : s;
    }

    // ---------------------------------------------------------------- dialogs and palettes

    static (string Text, string? Value, string Kind) ValueParts(RecordingDialogValue v)
    {
        var label = v.Words != null ? GuideWords.Plain(v.Words) : GuideWords.Plain(Retrace.Core.ControlWords.Name(v.Label, v.Kind, l => GuideWords.Label(l)));
        label = GuideWords.Upper(label.Length == 0 ? "Value" : label);
        switch (v.Kind)
        {
            case "check": return v.After == "on" ? ("Tick " + label, "On", "check") : v.After == "off" ? ("Untick " + label, "Off", "check") : (label, v.After, "check");
            case "radio":
                var chosen = v.After is "on" ? v.Label : v.After is "off" or "" ? null : v.After;
                return chosen == null ? ("", null, "radio") : ("Choose " + GuideWords.Label(chosen), GuideWords.Label(chosen), "radio");
            case "edit": return v.After.Length == 0 ? ("Clear " + label, "", "edit") : (label, v.After, "edit");
            case "combo" or "list": return v.After.Length == 0 ? ("Clear " + label, "", v.Kind) : (label, v.After, v.Kind);
            default:
            {
                var sentence = StepWording.ChangeText(v, x => x ?? "", x => x ?? "", bold: false, showWas: false);
                return (sentence == null ? "" : GuideWords.Plain(sentence), v.After.Length > 0 ? v.After : null, v.Kind);
            }
        }
    }

    static string? KeyOf(JsonElement? fields, RecordingDialogValue v)
    {
        if (fields is not { ValueKind: JsonValueKind.Array } arr) return null;
        string? first = null;
        foreach (var f in arr.EnumerateArray())
        {
            if (f.ValueKind != JsonValueKind.Object) continue;
            string S(string k) => f.TryGetProperty(k, out var x) && x.ValueKind == JsonValueKind.String ? x.GetString() ?? "" : "";
            if (!string.Equals(S("label"), v.Label, StringComparison.OrdinalIgnoreCase)) continue;
            if (S("after") == v.After) return S("key");
            first ??= S("key");
        }
        return first;
    }

    static void ValueActions(GuideContext cx, StepData sd, IEnumerable<RecordingDialogValue> values, JsonElement? fields, DialogData? dd, bool palette, long[] ns, ref bool phrased, string? fillPhrase, Func<RecordingDialogValue, bool>? skip = null)
    {
        foreach (var v in values)
        {
            if (skip != null && skip(v)) continue;   // a value a picked item already set is not listed twice (the rule of steps.md)
            var (text, value, _) = ValueParts(v);
            if (text.Length == 0) continue;
            var key = KeyOf(fields, v);
            sd.Actions.Add(new ActionData
            {
                Marker = v.Kind is "tree" or "listview" ? Markers.Click : Markers.Input, Text = text, Value = value, Ns = ns, Key = key, Dialog = dd, OfPalette = palette,
                PhraseKind = phrased ? null : "fill", Phrase = phrased ? null : fillPhrase,
            });
            phrased = true;
        }
    }

    static string ClickText(string kind, string button, string path, string treeLabel, MenuChoice? menu)
    {
        if (menu != null) return GuideWords.Upper(menu.Wording(false, x => x, "the dialog"));
        if (kind == DialogClickKinds.Click) return "Click " + GuideWords.Plain(button);
        return GuideWords.Upper(DialogClickKinds.Phrase(kind, button, path, treeLabel));
    }

    static void DialogActions(GuideContext cx, StepData sd, RecordingStep dlg, bool standalone)
    {
        var dd = new DialogData { Dlg = dlg, Title = GuideWords.Plain(StepWording.DialogTitle(dlg)), Ns = cx.Ix.DialogNs(dlg.T) };
        sd.Dialogs.Add(dd);
        AddPics(cx, sd, dlg.Shots, "dialog", dd);
        foreach (var c in dlg.Clicks) AddPics(cx, sd, c.Shots, "click", dd);
        foreach (var p in dlg.Picks) AddPics(cx, sd, p.Shots, "pick", dd);
        var untitled = string.IsNullOrWhiteSpace(dlg.DialogTitle);
        var fillPhrase = standalone ? (untitled ? "fill in the dialog" : $"fill in the {dd.Title} dialog") : "fill in the dialog";
        bool phrased = false;
        int before = sd.Actions.Count;
        var closeFields = dlg.ClosedT >= 0 ? cx.Ix.FieldsAt("dialog_values", dlg.ClosedT) : null;
        int pk = 0;
        // steps.md lists the picked tree / list items only when the dialog has pictures of its clicks, and then not a second time as the value they set (StepWording.PicturedLines)
        bool pictured = StepWording.HasPictures(dlg);
        var segment = new List<RecordingDialogPick>();
        void Picks(long upTo, bool all)
        {
            segment.Clear();
            if (!pictured) return;
            while (pk < dlg.Picks.Count && (all || dlg.Picks[pk].T <= upTo))
            {
                var p = dlg.Picks[pk++];
                segment.Add(p);
                var t = p.Item.Length > 0 ? GuideWords.Plain(StepWording.ChangeText(new RecordingDialogValue(p.Label, p.Kind, "", p.Item), x => x ?? "", x => x ?? "", bold: false, showWas: false) ?? "Click " + p.Item)
                    : p.Row > 0 ? $"Select row {p.Row} in the list" : "Select an item";
                sd.Actions.Add(new ActionData { Marker = Markers.Click, Text = t, Ns = cx.Ix.Ns("dialog_pick", p.T), Dialog = dd, PhraseKind = phrased ? null : "fill", Phrase = phrased ? null : fillPhrase });
                phrased = true;
            }
        }
        foreach (var c in dlg.Clicks)
        {
            Picks(c.T, false);
            var picked = segment.ToList();
            var fields = c.Menu != null ? cx.Ix.FieldsAt("context_menu", c.T) : cx.Ix.FieldsAt("dialog_click", c.T);
            ValueActions(cx, sd, c.Values, fields, dd, false, cx.Ix.Ns("dialog_click", c.T), ref phrased, fillPhrase, v => picked.Any(p => StepWording.Explains(p, v)));
            sd.Actions.Add(new ActionData
            {
                Marker = Markers.Click, Text = ClickText(c.Kind, c.Button, c.Path, c.TreeLabel, c.Menu), Ns = cx.Ix.Ns("dialog_click", c.T).Concat(cx.Ix.Ns("context_menu", c.T)).ToArray(), Dialog = dd,
                PhraseKind = phrased ? null : "fill", Phrase = phrased ? null : fillPhrase,
            });
            phrased = true;
            foreach (var n in c.Nested) DialogActions(cx, sd, n, standalone: false);
        }
        bool cancelled = dlg.ClosedWith == "cancel";
        if (!cancelled) Picks(0, true);   // what was clicked after the last click was thrown away with a cancelled dialog
        var rest = cancelled ? new List<RecordingDialogPick>() : segment.ToList();
        if (!cancelled) ValueActions(cx, sd, dlg.Values, closeFields, dd, false, dd.Ns, ref phrased, fillPhrase, v => rest.Any(p => StepWording.Explains(p, v)));
        if (!DialogSegments.LastClickCloses(dlg.ClosedWith, dlg.Clicks.Count) && (dlg.ClosedWith != null || dlg.Clicks.Count == 0 || true))
        {
            var button = cancelled ? "Cancel" : "OK";
            sd.Actions.Add(new ActionData
            {
                Marker = Markers.Click, Text = "Click " + button, Ns = dd.Ns, Dialog = dd, Key = "close:" + button.ToLowerInvariant(),
                PhraseKind = phrased ? null : "click", Phrase = phrased ? null : "click " + button,
            });
        }
        if (dlg.StartsCommand != null) sd.Notes.Add($"The command {dlg.StartsCommand.ToUpperInvariant()} starts by itself when the dialog closes. Do not type it.");
        if (sd.Actions.Count == before) { /* a dialog nothing was done in: nothing to draw */ }
    }

    static void PaletteActions(GuideContext cx, StepData sd, RecordingStep st)
    {
        var name = string.IsNullOrWhiteSpace(st.DialogTitle) ? "palette" : st.DialogTitle!.Trim();
        var ns = st.N is { } sn ? new[] { sn } : cx.Ix.Ns("palette_click", st.T).Concat(cx.Ix.Ns("palette_values", st.T)).ToArray();
        var allNs = ns.Concat(cx.Ix.Ns("palette_click", st.T)).Concat(cx.Ix.Ns("palette_values", st.T)).Concat(cx.Ix.Ns("context_menu", st.T)).Concat(cx.Ix.Ns("native_click", st.T)).Concat(cx.Ix.Ns("native_select", st.T)).Distinct().ToArray();
        foreach (var sh in st.Shots) { var p = cx.Pic(sh, "palette"); sd.Pics.RemoveAll(x => x.File == p.File); sd.Pics.Add(p); }
        if (st.Native != null)
        {
            var t = GuideWords.Upper(st.Native.Describe());
            sd.Actions.Add(new ActionData { Marker = Markers.Click, Text = t, Ns = allNs, OfPalette = true, PhraseKind = "lead", Phrase = GuideWords.Lower(t) });
            if (st.OpensDrawing != null) sd.Notes.Add("It opens the drawing " + GuideWords.Plain(st.OpensDrawing) + ".");
            return;
        }
        bool phrased = false;
        var fields = FieldsNear(cx, st);
        var fill = $"fill in the {GuideWords.Plain(name)} palette";
        ValueActions(cx, sd, st.Values, fields, null, true, allNs, ref phrased, fill);
        string? click = null;
        if (st.Menu != null) click = GuideWords.Upper(st.Menu.Wording(false, x => x, "the palette"));
        else if (!string.IsNullOrWhiteSpace(st.Text) || PaletteClickKinds.IsIntermediate(st.ClickKind))
            click = st.ClickKind == DialogClickKinds.Click ? "Click " + GuideWords.Plain(st.Text)
                : GuideWords.Upper(PaletteClickKinds.Phrase(st.ClickKind, st.Text ?? "", st.ClickPath, st.ClickTreeLabel, st.ClickIndex, st.ClickLegacyIndex, st.Hit, x => x, x => x, capital: true, plain: x => x));
        if (click != null)
            sd.Actions.Add(new ActionData { Marker = Markers.Click, Text = click, Ns = allNs, OfPalette = true, PhraseKind = phrased ? null : "lead", Phrase = phrased ? null : GuideWords.Lower(click) });
        else if (!phrased) sd.Notes.Add("Leave the values of the " + GuideWords.Plain(name) + " palette as they are.");
    }

    static JsonElement? FieldsNear(GuideContext cx, RecordingStep st)
    {
        foreach (var e in cx.S.Events)
            if (e.Type == "palette_values" && e.T >= st.T && e.T <= st.T + 5000 && e.Raw.TryGetProperty("fields", out var f) && f.ValueKind == JsonValueKind.Array) return f;
        return null;
    }
}
