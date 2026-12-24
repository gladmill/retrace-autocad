// A recording as an assembly guide: stages, numbered steps with markers, the overview. Pure data; SceneLayout draws it, the writers print it.
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Retrace.Core;
using Retrace.Engine.Emit;
using Retrace.Engine.Recordings;
using Retrace.Engine.Util;

namespace Retrace.Engine.Guide;

public static class GuideBuilder
{
    static readonly ConditionalWeakTable<GuideStep, StepData> Side = new();

    /// <summary>What the layout needs to know about a step built by <see cref="Build"/>; null for a step made some other way.</summary>
    public static StepData? DataOf(GuideStep step) => Side.TryGetValue(step, out var d) ? d : null;

    /// <summary>The guide of a loaded recording (<see cref="RecordingReader.Load"/>, ideally after <see cref="RecordingAnalysis.Run"/>). Step numbers are those of the test script (ScriptWriter). Never throws for odd data: what it cannot read becomes a text action.</summary>
    public static GuideDoc Build(RecordingSession s, GuideOptions o)
    {
        var cx = GuideContext.Of(s);
        var title = HumanTitle(StepWording.SessionName(s));
        var doc = new GuideDoc { Title = title, Meta = StepWording.MetaLine(s) };

        // numbered steps, exactly as the script numbers them
        var wctx = new WordingContext();
        var numbered = new List<(RecordingStep St, int N, string Line)>();
        foreach (var st in s.Steps)
        {
            string? line;
            try { line = StepWording.Render(st, numbered.Count + 1, wctx); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { line = st.Kind == "dialog" && st.OpenedIn != null ? null : $"{numbered.Count + 1}. {st.Kind}\n"; }
            if (line == null) continue;
            numbered.Add((st, numbered.Count + 1, line));
        }

        // which checkpoint names a person gave
        var autoByN = s.Events.Where(e => e.Type == "mark" && e.N != null).ToDictionary(e => e.N!.Value, e => e.Str("autoName"));

        // the steps' events: the `objects` of each outermost command's end
        var datas = new List<StepData>();
        for (int i = 0; i < numbered.Count; i++)
        {
            var (st, n, line) = numbered[i];
            StepData sd;
            try { sd = GuideExtract.Extract(cx, st); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                sd = new StepData { Step = st };
                sd.Actions.Add(new ActionData { Marker = Markers.Input, Text = FirstLine(line), PhraseKind = "other", Phrase = GuideWords.Lower(FirstLine(line)) });
            }
            datas.Add(sd);
            long end = i + 1 < numbered.Count ? numbered[i + 1].St.T : long.MaxValue;
            foreach (var e in s.Events.Where(x => x.T >= st.T && x.T < end && x.Type is "cmd_end" or "cmd_cancel" or "cmd_fail" or "lisp_end" or "lisp_cancel"))
                sd.Objects.AddRange(ObjectsOf(e.Raw));
        }

        // before pictures: the previous numbered step's last picture of the window
        StepPic? prevEnd = null;
        foreach (var sd in datas)
        {
            sd.PreviousEnd = prevEnd;
            var last = LastWindowPic(sd);
            if (last != null) prevEnd = last;
        }

        // stages: the steps up to and including a checkpoint
        int stageNo = 0;
        Checkpoints.CheckpointContext? lastCtx = null;
        int checkIndex = 0;
        bool anyCheck = numbered.Any(x => x.St.Kind == "mark");
        var pending = new List<(GuideStep Step, StepData Data)>();
        var finished = new List<(List<(GuideStep Step, StepData Data)> Steps, StepData? Check, RecordingStep? Mark)>();

        for (int i = 0; i < numbered.Count; i++)
        {
            var (st, n, line) = numbered[i];
            var sd = datas[i];
            GuideStep gs;
            try
            {
                if (st.Kind == "mark")
                {
                    checkIndex++;
                    var given = GivenName(st, autoByN, checkIndex, lastCtx);
                    gs = BuildCheck(cx, st, n, sd, given);
                }
                else
                {
                    gs = BuildStep(cx, st, n, sd, line);
                    lastCtx = Checkpoints.ContextOf(st) ?? lastCtx;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                gs = new GuideStep { Number = n, IsCheck = st.Kind == "mark", Title = Plain1(FirstLine(line)), Caption = Plain1(FirstLine(line)) + "." };
                sd.Actions.Clear();
                gs.Actions.Add(new GuideAction(Markers.Input, 1, Plain1(FirstLine(line))));
                gs.ListActions = true;
            }
            Side.Add(gs, sd);
            pending.Add((gs, sd));
            if (st.Kind == "mark") { finished.Add((pending.ToList(), sd, st)); pending.Clear(); }
        }
        if (pending.Count > 0) finished.Add((pending.ToList(), null, null));

        bool zoomChosen = ZoomChosen(s);   // the person chose the view (recordZoom): the whole area of every picture is shown
        foreach (var sdz in datas) sdz.RespectZoom = zoomChosen;
        bool startHasContent = s.InitialState is { Count: > 0 } || zoomChosen;   // what the test starts with is not known where: the whole area stays
        var cum = new List<StepData>();
        foreach (var (steps, check, mark) in finished)
        {
            cum.AddRange(steps.Select(x => x.Data));
            var g = new GuideStage { Number = ++stageNo, Title = anyCheck ? StageTitle(steps, mark, check, autoByN) : "" };
            foreach (var (gs, _) in steps) g.Steps.Add(gs);
            g.Picture = StagePicture(steps.Select(x => x.Data).ToList(), check, cum, startHasContent);
            if (check?.CheckPic is { } cp && cp.Info?.Area is { } ca && !startHasContent) check.CheckCrop = SceneLayout.ContentCrop(ca, SceneLayout.KnownContent(cum, cp));
            doc.Stages.Add(g);
        }
        if (doc.Stages.Count == 0) doc.Stages.Add(new GuideStage { Number = 1 });

        Overview(s, doc, numbered, datas);
        var used = new StringBuilder();
        foreach (var gs in doc.Steps) foreach (var a in gs.Actions) used.Append(a.Marker);
        doc.UsedMarkers = Markers.Clean(used.ToString());
        return doc;
    }

    /// <summary>True when the header's `recordZoom` (top level or in `settings`) is set and not "none": the view of the pictures was chosen on purpose.</summary>
    public static bool ZoomChosen(RecordingSession s)
    {
        string? z = s.HeaderStr("recordZoom");
        if (z == null && s.Header.TryGetValue("settings", out var st) && st.ValueKind == JsonValueKind.Object && st.TryGetProperty("recordZoom", out var zv) && zv.ValueKind == JsonValueKind.String) z = zv.GetString();
        return !string.IsNullOrWhiteSpace(z) && !string.Equals(z.Trim(), "none", StringComparison.OrdinalIgnoreCase);
    }

    static string FirstLine(string line)
    {
        var t = line.Split('\n')[0];
        t = Regex.Replace(t, @"^\d+\.\s*", "", RegexOptions.None, TimeSpan.FromSeconds(1));
        return t;
    }

    static string Plain1(string s) => GuideWords.Plain(s);

    static string HumanTitle(string name)
    {
        var t = (name ?? "").Trim();
        if (t.Length == 0) return "Test";
        if (!t.Contains(' ') && Regex.IsMatch(t, @"[-_]", RegexOptions.None, TimeSpan.FromSeconds(1)) && !Regex.IsMatch(t, @"^\d", RegexOptions.None, TimeSpan.FromSeconds(1)))
            t = Regex.Replace(t, @"[-_]+", " ", RegexOptions.None, TimeSpan.FromSeconds(1)).Trim();
        return GuideWords.Upper(t);
    }

    static IEnumerable<ObjectChange> ObjectsOf(JsonElement e)
    {
        if (!e.TryGetProperty("objects", out var arr) || arr.ValueKind != JsonValueKind.Array) yield break;
        foreach (var o in arr.EnumerateArray())
        {
            if (o.ValueKind != JsonValueKind.Object) continue;
            string S(string k) => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            int c = o.TryGetProperty("count", out var cv) && cv.ValueKind == JsonValueKind.Number && cv.TryGetInt32(out var ci) ? ci : 1;
            var what = S("what");
            if (what is not ("new" or "changed" or "erased") || c <= 0) continue;
            yield return new ObjectChange(what, S("type"), S("layer"), c);
        }
    }

    static StepPic? LastWindowPic(StepData sd) =>
        sd.Pics.Where(p => p.IsWindow && p.Info?.Area != null).OrderBy(p => p.N).LastOrDefault();

    // ---------------------------------------------------------------- checks and stages

    static readonly Regex AutoLike = Rx.Create(@"^checkpoint\d*(_.*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>The checkpoint's name when a person gave it, else "".</summary>
    static string GivenName(RecordingStep st, Dictionary<long, string?> autoByN, int index, Checkpoints.CheckpointContext? last)
    {
        var note = Checkpoints.Clean(st.Note);
        if (note.Length == 0) return "";
        var auto = st.N is { } n && autoByN.TryGetValue(n, out var a) && !string.IsNullOrWhiteSpace(a) ? Checkpoints.Clean(a) : Checkpoints.AutoName(index, last);
        if (string.Equals(note, auto, StringComparison.Ordinal) || AutoLike.IsMatch(note)) return "";
        return note;
    }

    static GuideStep BuildCheck(GuideContext cx, RecordingStep st, int n, StepData sd, string given)
    {
        var pic = st.Shots.Select(x => cx.Pic(x, "start")).FirstOrDefault(p => p.IsWindow) ?? st.Shots.Select(x => cx.Pic(x, "start")).FirstOrDefault();
        sd.CheckPic = pic;
        foreach (var sh in st.Shots) sd.Pics.Add(cx.Pic(sh, "start"));
        var gs = new GuideStep
        {
            Number = n, IsCheck = true, Title = "Check", CheckName = given,
            CheckState = st.State == null ? "" : GuideWords.StateSentence(st.State),
            Caption = given.Length > 0 ? given : "It should look like this",
            Detail = string.IsNullOrWhiteSpace(st.Description) ? "" : GuideWords.Plain(st.Description) + ".",
        };
        FillPictures(gs, sd);
        gs.ListActions = false;
        return gs;
    }

    static string StageTitle(List<(GuideStep Step, StepData Data)> steps, RecordingStep? mark, StepData? check, Dictionary<long, string?> autoByN)
    {
        var closing = steps.LastOrDefault().Step;
        if (closing is { IsCheck: true, CheckName.Length: > 0 }) return closing.CheckName;
        var names = new List<string>();
        foreach (var (gs, sd) in steps)
        {
            if (gs.IsCheck) continue;
            var st = sd.Step;
            switch (st.Kind)
            {
                case "ribbon": names.Add(GuideWords.Plain(StepWording.RibbonItem(st))); break;
                case "command": names.Add((st.Command ?? "?").ToUpperInvariant()); break;
                case "lisp": names.Add(GuideWords.Plain(st.Lisp ?? "LISP")); break;
                case "dialog": names.Add(GuideWords.Plain(StepWording.DialogTitle(st))); break;
                case "palette": names.Add(GuideWords.Plain(string.IsNullOrWhiteSpace(st.Text) ? st.DialogTitle ?? "Palette" : st.Text)); break;
                case "statusbar": names.Add(GuideWords.Plain(st.Text ?? "Status bar")); break;
            }
        }
        var t = GuideWords.JoinNames(names);
        return t.Length == 0 ? "Check" : t;
    }

    static GuidePicture? StagePicture(List<StepData> datas, StepData? check, List<StepData> upTo, bool startHasContent)
    {
        var p = check?.CheckPic ?? datas.Select(LastWindowPic).LastOrDefault(x => x != null);
        return p == null ? null : ToGuidePicture(p, upTo, startHasContent);
    }

    static GuidePicture? ToGuidePicture(StepPic p, List<StepData>? upTo = null, bool startHasContent = true)
    {
        if (p.Info?.Area is { } a)
            return new GuidePicture(p.File, upTo != null && !startHasContent && p.Info.View != null ? SceneLayout.ContentCrop(a, SceneLayout.KnownContent(upTo, p)) : a);
        if (p.Info is { Width: > 0, Height: > 0 } i) return new GuidePicture(p.File, new PxRect(0, 0, i.Width, i.Height));
        var (w, h) = PngSize(p.File);
        return w > 0 ? new GuidePicture(p.File, new PxRect(0, 0, w, h)) : null;
    }

    /// <summary>The pixel size of a PNG file from its header; (0, 0) when it cannot be read.</summary>
    public static (int W, int H) PngSize(string file)
    {
        try
        {
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var b = new byte[24];
            if (fs.Read(b, 0, 24) < 24 || b[1] != 'P' || b[2] != 'N' || b[3] != 'G') return (0, 0);
            return ((b[16] << 24) | (b[17] << 16) | (b[18] << 8) | b[19], (b[20] << 24) | (b[21] << 16) | (b[22] << 8) | b[23]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return (0, 0); }
    }

    // ---------------------------------------------------------------- one step

    static GuideStep BuildStep(GuideContext cx, RecordingStep st, int n, StepData sd, string line)
    {
        MatchMarks(sd);
        var title = TitleOf(st, line);
        // results from what the command did to the drawing, else from the marks
        var results = ResultActions(sd);
        int order = 0;
        var actions = new List<GuideAction>();
        foreach (var a in sd.Actions)
        {
            var ga = new GuideAction(a.Marker, ++order, a.Text, a.Value, a.Ns.Length > 0 ? a.Ns[0] : null, a.Key is { } k && !k.StartsWith("close:", StringComparison.Ordinal) ? k : null);
            a.Action = ga;
            actions.Add(ga);
        }
        actions.AddRange(results);
        var gs = new GuideStep
        {
            Number = n, Title = title, Caption = Caption(sd, title), Detail = Detail(st, sd),
        };
        foreach (var a in actions) gs.Actions.Add(a);
        foreach (var u in UseOf(sd)) gs.Use.Add(u);
        FillPictures(gs, sd);
        gs.ListActions = !sd.Pics.Any(p => p.Info != null && (p.Info.Area != null || p.Info.Marks.Count > 0));
        return gs;
    }

    static string TitleOf(RecordingStep st, string line)
    {
        switch (st.Kind)
        {
            case "ribbon": return "Click " + GuideWords.Plain(StepWording.RibbonItem(st));
            case "command": return "Type " + (st.Command ?? "?").ToUpperInvariant();
            case "lisp": return "Run " + GuideWords.Plain(st.Lisp);
            case "dialog": return st.ClosedWith == "cancel" && st.Clicks.Count == 0 ? $"Cancel the {GuideWords.Plain(StepWording.DialogTitle(st))} dialog" : $"Fill in the {GuideWords.Plain(StepWording.DialogTitle(st))} dialog";
            case "statusbar" when st.StatusBar != null: return GuideWords.Upper(StatusBarWording.Phrase(st.StatusBar, x => x));
            case "palette":
                var name = string.IsNullOrWhiteSpace(st.DialogTitle) ? "palette" : GuideWords.Plain(st.DialogTitle);
                return st.Native != null ? GuideWords.Upper(st.Native.Describe()) : !string.IsNullOrWhiteSpace(st.Text) && st.Values.Count == 0 ? $"Click {GuideWords.Plain(st.Text)} in the {name} palette" : $"Use the {name} palette";
            case "doc": return GuideWords.Plain(st.Note);
        }
        return GuideWords.Plain(FirstLine(line));
    }

    static IEnumerable<GuideAction> ResultActions(StepData sd)
    {
        var verb = GuideWords.ChangedVerb(sd.Command);
        var news = sd.Objects.Where(o => o.What == "new").GroupBy(o => GuideWords.ObjectName(o.Type)).Select(g => (Name: g.Key, N: g.Sum(o => o.Count))).ToList();
        foreach (var g in news)
        {
            var t = $"{g.N} {(g.N == 1 ? g.Name : GuideWords.Plural(g.Name))}";
            yield return new GuideAction(Markers.Result, null, "New: " + t, t);
        }
        var changed = sd.Objects.Where(o => o.What == "changed").GroupBy(o => GuideWords.ObjectName(o.Type)).Select(g => (Name: g.Key, N: g.Sum(o => o.Count))).ToList();
        foreach (var g in changed)
            yield return new GuideAction(Markers.Result, null, $"Changed: {g.N} {(g.N == 1 ? g.Name : GuideWords.Plural(g.Name))} ({verb})", verb);
        var erased = sd.Objects.Where(o => o.What == "erased").GroupBy(o => GuideWords.ObjectName(o.Type)).Select(g => (Name: g.Key, N: g.Sum(o => o.Count))).ToList();
        foreach (var g in erased)
            yield return new GuideAction(Markers.Result, null, $"Erased: {g.N} {(g.N == 1 ? g.Name : GuideWords.Plural(g.Name))}", "erased");
        if (sd.Objects.Count == 0 && sd.ResultMarks.Count > 0)
        {
            var anyNew = sd.ResultMarks.Any(m => m.Mark.What != "changed");
            var anyChanged = sd.ResultMarks.Any(m => m.Mark.What == "changed");
            if (anyNew) yield return new GuideAction(Markers.Result, null, "New: what this step made", "new");
            if (anyChanged) yield return new GuideAction(Markers.Result, null, $"Changed: what this step changed ({verb})", verb);
        }
    }

    // ---------------------------------------------------------------- marks

    static string KeyTail(string? k) { if (string.IsNullOrEmpty(k)) return ""; var i = k.LastIndexOf(':'); return (i >= 0 ? k[(i + 1)..] : k).Trim(); }

    /// <summary>Gives every action the marks that say where it is.</summary>
    static void MatchMarks(StepData sd)
    {
        var seen = new HashSet<(string, int, int, int, int, char)>();
        foreach (var pic in sd.Pics.OrderBy(p => p.N))
        {
            if (pic.Info == null) continue;
            foreach (var m in pic.Info.Marks)
            {
                if (m.Kind == Markers.Result) { (m.What == "opened" ? sd.OpenedMarks : sd.ResultMarks).Add((m, pic)); continue; }
                long n = m.For ?? pic.For;
                ActionData? hit = null;
                var ofKind = sd.Actions.Where(a => a.Marker == m.Kind).ToList();
                if (m.Key != null && m.Kind == Markers.Input)
                    hit = ofKind.FirstOrDefault(a => a.Key != null && KeyTail(a.Key) == KeyTail(m.Key) && a.Ns.Contains(n)) ?? ofKind.FirstOrDefault(a => a.Key != null && KeyTail(a.Key) == KeyTail(m.Key));
                if (hit == null)
                {
                    var cands = ofKind.Where(a => a.Ns.Contains(n) && !(m.Key != null && a.Key != null && KeyTail(a.Key) != KeyTail(m.Key))).ToList();
                    // several actions of one event (the points of a distance): in the order the marks come
                    hit = cands.FirstOrDefault(a => a.Marks.Count == 0 || !a.Marks.Any(x => x.Pic.File == pic.File)) ?? cands.FirstOrDefault();
                    if (cands.Count > 1 && cands.Any(a => a.Marks.Any(x => x.Pic.File == pic.File)))
                        hit = cands.FirstOrDefault(a => !a.Marks.Any(x => x.Pic.File == pic.File)) ?? hit;
                }
                if (hit == null) { sd.LooseMarks.Add((m, pic)); sd.UnplacedMarks++; continue; }
                hit.Marks.Add((m, pic));
            }
        }
    }

    // ---------------------------------------------------------------- caption, detail, use

    static string Caption(StepData sd, string title)
    {
        var parts = new List<string>();
        var seq = sd.Actions.Where(a => a.PhraseKind != null && a.Phrase != null).ToList();
        for (int i = 0; i < seq.Count; i++)
        {
            var a = seq[i];
            if (a.PhraseKind is "pick" or "corner")
            {
                var group = new List<ActionData> { a };
                while (i + 1 < seq.Count && seq[i + 1].PhraseKind is "pick" or "corner") group.Add(seq[++i]);
                parts.Add(PickPhrase(group));
            }
            else parts.Add(a.Phrase!);
        }
        if (parts.Count == 0) return GuideWords.Upper(title) + ".";
        string text;
        if (parts.Count >= 2 && parts.Count <= 3) text = string.Join(", ", parts.Take(parts.Count - 1)) + ", then " + parts[^1];
        else text = string.Join(", ", parts);
        return GuideWords.Upper(text) + ".";
    }

    static string PickPhrase(List<ActionData> g)
    {
        if (g.Count == 1)
        {
            var a = g[0];
            if (a.Subject == null) return "pick a point";
            var s = GuideExtract.Short(a.Subject);
            // "Insertion point" is said by its whole name; a two-word subject keeps both words here
            var words = a.Subject.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return "pick the " + (words.Length <= 2 ? GuideWords.Lower(a.Subject.Trim()) : s);
        }
        bool corners = g.All(a => a.PhraseKind == "corner");
        return $"pick {(g.Count == 2 ? "two" : g.Count == 3 ? "three" : g.Count.ToString(CultureInfo.InvariantCulture))} {(corners ? "corners" : "points")}";
    }

    static string Detail(RecordingStep st, StepData sd)
    {
        var sb = new List<string>();
        switch (st.Kind)
        {
            case "ribbon":
                var where = st.Bar == "appmenu" ? "Application menu" : st.Bar == "qat" ? "Quick Access Toolbar" : string.Join(" › ", new[] { "Ribbon", st.Tab, st.Panel }.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()));
                sb.Add(where + ".");
                break;
            case "statusbar": sb.Add("Status bar."); break;
            case "palette":
                if (!string.IsNullOrWhiteSpace(st.DialogTitle)) sb.Add($"{GuideWords.Plain(st.DialogTitle)} palette.");
                break;
        }
        // exact coordinates by marker label
        foreach (var a in sd.Actions)
            if (a.World is { } w && a.Action != null && a.Marker is Markers.Point or Markers.Input) sb.Add($"{a.Action.Label} at {GuideWords.Num2(w.X)}, {GuideWords.Num2(w.Y)}.");
        // keyboard notes
        int typed = sd.Actions.Count(a => a.Marker == Markers.Input && a.PhraseKind is "enter");
        if (typed >= 2) sb.Insert(sb.Count > 0 && st.Kind is "ribbon" or "statusbar" or "palette" ? 1 : 0, "Press Enter after each value.");
        else if (typed == 1) sb.Insert(st.Kind is "ribbon" or "statusbar" or "palette" && sb.Count > 0 ? 1 : 0, "Press Enter after the value.");
        var sel = sd.Actions.FirstOrDefault(a => a.Marker == Markers.Entity);
        if (sel != null) sb.Insert(st.Kind is "ribbon" or "statusbar" or "palette" && sb.Count > 0 ? 1 : 0, sel.Text.Contains("objects") || sel.Text.Contains("s,") || Regex.IsMatch(sel.Text, @"Select \d", RegexOptions.None, TimeSpan.FromSeconds(1)) ? "Press Enter after you select them." : "Press Enter after you select it.");
        foreach (var note in sd.Notes) sb.Add(note);
        if (st.Kind is "ribbon" or "lisp" && st.LispClick && !string.IsNullOrWhiteSpace(st.Lisp)) sb.Add("The button runs the LISP expression " + GuideWords.Plain(st.Lisp) + ".");
        if (st.Kind is "ribbon" or "lisp")
        {
            if (st.TransparentOther.Count > 0) sb.Add("At the prompt of the LISP the transparent command " + string.Join(", ", st.TransparentOther.Select(c => "'" + c.ToUpperInvariant())) + " was typed. It can change what the LISP draws, so a person does it there.");
            if (st.ClickedBetween.Count > 0) sb.Add("While the LISP waited, " + string.Join(", ", st.ClickedBetween.Select(GuideWords.Plain)) + " was also clicked; do that click after this step.");
            if (st.TransparentCommands.Count > 0) sb.Add("While the LISP waited, a transparent command was typed (" + string.Join(", ", st.TransparentCommands.Select(c => c.ToUpperInvariant())) + "). It only changes the view.");
        }
        if (st.Outcome == "cancelled") sb.Add("The command is cancelled.");
        else if (st.Outcome == "failed") sb.Add("The command fails.");
        else if (st.Outcome == "unknown") sb.Add("AutoCAD does not know this command; load it first.");
        if (st.Kind == "doc") { }
        return string.Join(" ", sb);
    }

    static IEnumerable<string> UseOf(StepData sd)
    {
        int points = 0;
        foreach (var a in sd.Actions)
        {
            switch (a.Marker)
            {
                case Markers.Input when !string.IsNullOrEmpty(a.Value): yield return a.Value!; break;
                case Markers.Click when a.OfRibbon || a.OfPalette: yield return a.Text.StartsWith("Click ", StringComparison.Ordinal) ? a.Text[6..] : a.Text; break;
                case Markers.Entity: yield return a.Text.Contains("the ") ? Regex.Match(a.Text, @"Select (the [^,]+)", RegexOptions.None, TimeSpan.FromSeconds(1)).Groups[1].Value is { Length: > 0 } m ? m : "the objects" : "the objects"; break;
                case Markers.Point: points++; break;
            }
        }
        if (points > 0) yield return points == 1 ? "1 point" : $"{points} points";
    }

    // ---------------------------------------------------------------- pictures

    static void FillPictures(GuideStep gs, StepData sd)
    {
        var seen = new HashSet<string>();
        foreach (var p in sd.Pics.OrderBy(p => p.N == 0 ? long.MaxValue : p.N).ThenBy(p => p.T))
            if (seen.Add(p.File) && File.Exists(p.File)) gs.All.Add((p.File, PicCaption(gs, sd, p)));
        foreach (var f in RawFiles(gs, sd)) gs.Raw.Add(f);
    }

    static string PicCaption(GuideStep gs, StepData sd, StepPic p)
    {
        if (gs.IsCheck) return "The drawing should look like this";
        switch (p.Where)
        {
            case "start": return sd.Step.Kind is "ribbon" or "statusbar" && p.File == sd.Pics.First(x => x.Where == "start").File ? gs.Title : "The command starts";
            case "end": return "The result";
            case "dialog": return p.What == "dialog-after" ? "The dialog filled in" : "The dialog as it opens";
            case "click": return p.What == "dialog-after" ? "The dialog filled in" : "The dialog after the click";
            case "pick": return "The dialog after choosing the item";
            case "palette": return "The palette";
            default:
                var a = sd.Actions.FirstOrDefault(x => p.For != 0 && x.Ns.Contains(p.For));
                return a?.Action != null ? a.Action.Text : "After this answer";
        }
    }

    /// <summary>The pictures to show when no composed picture is: the dialog filled in or the click, and the end picture. At most two, only files that exist.</summary>
    static IEnumerable<string> RawFiles(GuideStep gs, StepData sd)
    {
        var list = new List<string>();
        void Add(StepPic? p) { if (p != null && File.Exists(p.File) && !list.Contains(p.File)) list.Add(p.File); }
        if (gs.IsCheck) { Add(sd.CheckPic); return list; }
        StepPic? first = null;
        var dlg = sd.Dialogs.FirstOrDefault(d => d.Pics.Any(p => File.Exists(p.File)) && sd.Actions.Any(a => a.Dialog == d && a.Marker == Markers.Input)) ?? sd.Dialogs.FirstOrDefault(d => d.Pics.Any(p => File.Exists(p.File)));
        if (dlg != null) first = dlg.Shown;
        else if (sd.Step.Kind is "ribbon" or "statusbar" or "palette") first = sd.Pics.FirstOrDefault(p => p.Where is "start" or "palette");
        var end = sd.Pics.Where(p => p.Where == "end" && p.IsWindow).OrderBy(p => p.N).LastOrDefault()
                  ?? sd.Pics.Where(p => p.Where == "answer" && p.IsWindow).OrderBy(p => p.N).LastOrDefault()
                  ?? sd.Pics.Where(p => p.Where == "start" && p.IsWindow).OrderBy(p => p.N).LastOrDefault();
        Add(first);
        if (list.Count == 0 || end?.File != first?.File) Add(end);
        return list.Take(2);
    }

    // ---------------------------------------------------------------- the overview

    static void Overview(RecordingSession s, GuideDoc doc, List<(RecordingStep St, int N, string Line)> numbered, List<StepData> datas)
    {
        // needs
        doc.Needs.Add(GuideWords.Release(s.HeaderStr("product"), s.HeaderStr("autocad")));
        try { doc.Needs.Add(GuideWords.Upper(GuideWords.Plain(StartWording.Describe(s)))); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
        var custom = new List<string>();
        foreach (var (st, _, _) in numbered)
            if (st.Kind == "command" && GuideWords.IsCustomCommand(st.Command) && !custom.Contains((st.Command ?? "").ToUpperInvariant())) custom.Add(st.Command!.ToUpperInvariant());
        if (custom.Count > 0)
            doc.Needs.Add((custom.Count == 1 ? "The command " : "The commands ") + (custom.Count == 1 ? custom[0] : string.Join(", ", custom.Take(custom.Count - 1)) + " and " + custom[^1]));
        foreach (var (st, _, _) in numbered)
            if (st.Kind == "doc" && !string.IsNullOrWhiteSpace(st.Text)) doc.Needs.Add("The drawing " + GuideWords.Plain(st.Text));

        // products
        var rows = new List<(string Type, string Layer, int Count, string Change, SortedSet<int> Steps)>();
        bool anyObjects = datas.Any(d => d.Objects.Count > 0);
        if (anyObjects)
        {
            for (int i = 0; i < datas.Count; i++)
            {
                int stepNo = numbered[i].N;
                foreach (var o in datas[i].Objects)
                {
                    int ri = rows.FindIndex(r => r.Type == o.Type && r.Layer == o.Layer && r.Change == "new");
                    if (o.What == "new")
                    {
                        if (ri >= 0) { var r = rows[ri]; r.Steps.Add(stepNo); rows[ri] = r with { Count = r.Count + o.Count }; }
                        else rows.Add((o.Type, o.Layer, o.Count, "new", new SortedSet<int> { stepNo }));
                    }
                    else if (o.What == "erased" && ri >= 0)
                    {
                        var r = rows[ri]; r.Steps.Add(stepNo);
                        rows[ri] = r with { Count = Math.Max(0, r.Count - o.Count) };
                    }
                    else
                    {
                        if (o.What == "changed" && ri >= 0) { rows[ri].Steps.Add(stepNo); continue; }
                        int ci = rows.FindIndex(r => r.Type == o.Type && r.Layer == o.Layer && r.Change == o.What);
                        if (ci >= 0) { var r = rows[ci]; r.Steps.Add(stepNo); rows[ci] = r with { Count = r.Count + o.Count }; }
                        else rows.Add((o.Type, o.Layer, o.Count, o.What, new SortedSet<int> { stepNo }));
                    }
                }
            }
            rows.RemoveAll(r => r.Count == 0 && r.Change == "new" && false);
        }
        else if (s.InitialState != null && LastState(numbered) is { } last)
            rows.AddRange(StateRows(s.InitialState, last));
        foreach (var r in rows.Where(r => r.Count > 0).OrderBy(r => r.Steps.Count > 0 ? r.Steps.Min : int.MaxValue).ThenBy(r => r.Type, StringComparer.Ordinal))
            doc.Products.Add(new GuideProduct(r.Count, GuideWords.Upper(GuideWords.ObjectName(r.Type)), r.Layer, r.Change, r.Steps.ToList()));
        doc.MakesNothing = doc.Products.Count == 0;

        // new layers
        if (s.InitialState != null && LastState(numbered) is { } fin)
            foreach (var l in fin.Layers)
                if (!s.InitialState.Layers.Contains(l, StringComparer.OrdinalIgnoreCase) && !l.Equals("Defpoints", StringComparison.OrdinalIgnoreCase)) doc.NewLayers.Add(l);

        // finished picture: the last checkpoint, else the last end picture
        var lastCheck = datas.LastOrDefault(d => d.Step.Kind == "mark" && d.CheckPic != null);
        StepPic? fp = lastCheck?.CheckPic;
        if (fp == null)
            fp = datas.SelectMany(d => d.Pics).Where(p => p.Where == "end" && p.IsWindow).OrderBy(p => p.N).LastOrDefault() ?? datas.Select(LastWindowPic).LastOrDefault(p => p != null);
        if (fp != null) doc.Finished = ToGuidePicture(fp, datas, s.InitialState is { Count: > 0 } || ZoomChosen(s));
        doc.EndCheck = ScriptWriter.EndCheck(s);
    }

    static RecordingState? LastState(List<(RecordingStep St, int N, string Line)> numbered) =>
        numbered.Select(x => x.St).LastOrDefault(x => x.Kind == "mark" && x.State != null)?.State;

    /// <summary>With no `objects` in the recording: what the drawing gained between the first and the last known state. The layer of each type is found by matching the counts by layer to the counts by type.</summary>
    static IEnumerable<(string Type, string Layer, int Count, string Change, SortedSet<int> Steps)> StateRows(RecordingState first, RecordingState last)
    {
        var types = new List<(string Type, int N)>();
        foreach (var t in last.ByType) { var d = t.Value - (first.ByType.TryGetValue(t.Key, out var f) ? f : 0); if (d > 0) types.Add((t.Key, d)); }
        var layers = new List<(string Layer, int N)>();
        foreach (var l in last.ByLayer) { var d = l.Value - (first.ByLayer.TryGetValue(l.Key, out var f) ? f : 0); if (d > 0) layers.Add((l.Key, d)); }
        var assign = Assign(types, layers);
        foreach (var t in types.OrderBy(t => t.Type, StringComparer.Ordinal))
            yield return (t.Type, assign.TryGetValue(t.Type, out var layer) ? layer : "", t.N, "new", new SortedSet<int>());
    }

    /// <summary>Which layer each type is on, when the layers' counts are sums of the types' counts (a small search, the first solution in a fixed order); empty when none fits.</summary>
    static Dictionary<string, string> Assign(List<(string Type, int N)> types, List<(string Layer, int N)> layers)
    {
        types = types.OrderBy(t => t.Type, StringComparer.Ordinal).ToList();
        layers = layers.OrderBy(l => l.Layer, StringComparer.Ordinal).ToList();
        if (layers.Count == 0 || types.Count > 12) return new();
        if (layers.Count == 1) return types.ToDictionary(t => t.Type, _ => layers[0].Layer);
        var left = layers.Select(l => l.N).ToArray();
        var pick = new int[types.Count];
        bool Go(int i)
        {
            if (i == types.Count) return left.All(x => x == 0);
            for (int k = 0; k < layers.Count; k++)
            {
                if (left[k] < types[i].N) continue;
                left[k] -= types[i].N; pick[i] = k;
                if (Go(i + 1)) return true;
                left[k] += types[i].N;
            }
            return false;
        }
        if (!Go(0)) return new();
        var r = new Dictionary<string, string>();
        for (int i = 0; i < types.Count; i++) r[types[i].Type] = layers[pick[i]].Layer;
        return r;
    }
}
