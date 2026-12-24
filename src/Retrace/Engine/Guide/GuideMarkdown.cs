// The assembly-guide parts of steps.md: the "## Overview" section, the marker in front of each action line and the step's composed picture.
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Retrace.Core;
using Retrace.Engine.Util;

namespace Retrace.Engine.Guide;

public static class GuideMarkdown
{
    static string Cell(string s) => (s ?? "").Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");

    /// <summary>The "## Overview" section: what is needed, what the test makes, the markers and the stages with their steps. No line of it starts with a number and a dot (the replay counts step lines).</summary>
    public static string Overview(GuideDoc g)
    {
        var sb = new StringBuilder("## Overview\n\n");
        if (g.Needs.Count > 0)
        {
            sb.Append("**You need**\n\n");
            foreach (var n in g.Needs) sb.Append("- ").Append(Cell(n)).Append('\n');
            sb.Append('\n');
        }
        if (g.Products.Count > 0)
        {
            sb.Append(g.MakesNothing ? "**You get**\n\n" : "**You get**\n\n");
            sb.Append("| Qty | Object | Layer | Step |\n|---|---|---|---|\n");
            foreach (var p in g.Products)
            {
                var layer = p.Layer + (p.Change == "new" && g.NewLayers.Contains(p.Layer) ? " (new)" : p.Change == "changed" ? " (changed)" : p.Change == "erased" ? " (erased)" : "");
                sb.Append($"| {p.Count.ToString(CultureInfo.InvariantCulture)}\u00D7 | {Cell(p.Object)} | {Cell(layer)} | {string.Join(", ", p.Steps)} |\n");
            }
            sb.Append('\n');
        }
        var ks = Markers.Clean(g.UsedMarkers);
        if (ks.Length > 0)
        {
            sb.Append("**Markers**\n\n");
            foreach (var k in ks) sb.Append($"- [{k}] {Markers.Legend(k)}\n");
            sb.Append("\nFollow the numbers: c1, p2, i3. New things are bright, older things are faded.\n\n");
        }
        if (g.Stages.Count > 0)
        {
            sb.Append("**Stages**\n\n");
            foreach (var st in g.Stages)
            {
                sb.Append("- ").Append(st.Title.Length > 0 ? Cell($"Stage {st.Number}: {st.Title}") : $"Stage {st.Number}").Append('\n');
                foreach (var s in st.Steps) sb.Append($"  - Step {s.Number.ToString(CultureInfo.InvariantCulture)}: {Cell(s.Title)}\n");
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    static readonly Regex ListLine = Rx.Create(@"^(\d+\.|\s+-)\s+", RegexOptions.CultureInvariant);
    static readonly Regex Skip = Rx.Create(@"^(Fill in |Cancel the |A dialog opens|A nested dialog|\*\*Check:|Check:|The |Run the LISP|In the )", RegexOptions.CultureInvariant);

    static readonly Regex ClickRx = Rx.Create(@"^(Double-click|Right-click|Click|Expand|Collapse|Press)\b", RegexOptions.CultureInvariant);
    static readonly Regex PressEnterRx = Rx.Create(@"^Press Enter", RegexOptions.CultureInvariant);
    static readonly Regex PickRx = Rx.Create(@"^Pick\b", RegexOptions.CultureInvariant);
    static readonly Regex SelectRx = Rx.Create(@"^Select\b", RegexOptions.CultureInvariant);
    static readonly Regex InputRx = Rx.Create(@"^(Type|Enter|Set|Answer|Check|Tick|Untick|Change|Give|Press Enter)\b", RegexOptions.CultureInvariant);
    static readonly Regex WhereRx = Rx.Create(@"^\s+\*[^*].*\*\s*$", RegexOptions.CultureInvariant);

    // a line of the step says one or more actions: "Set **Name** to `A`, click **Add**" is an input and a click
    static readonly Regex PieceSplit = Rx.Create(@",\s+(?=(?:set|type|enter|tick|untick|choose|click|press|select|double-click|right-click|clear|change|give|pick)\b)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    static readonly Regex TabPrefix = Rx.Create(@"^On the \*\*.*?\*\* tab:\s*", RegexOptions.CultureInvariant);
    static readonly Regex InWhere = Rx.Create(@"\bin (the (tree|list)|\*\*)", RegexOptions.CultureInvariant);

    static bool Fits(char marker, char kind) => kind == '*' ? marker is Markers.Point or Markers.Input : marker == kind;

    /// <summary>The markers of the actions a line of the step says, in order; empty when it says none.</summary>
    static List<char> Kinds(string text)
    {
        var kinds = new List<char>();
        text = TabPrefix.Replace(text, "");
        if (Regex.IsMatch(text, @"^Cancel the .* dialog$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))) return new List<char> { Markers.Click };   // a dialog closed with Cancel: its click
        if (text.StartsWith("Run the LISP expression", StringComparison.Ordinal)) return new List<char> { Markers.Input };
        if (Skip.IsMatch(text)) return kinds;
        if (Regex.IsMatch(text, @"^\([A-Za-z ]+\)$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))) return new List<char> { Markers.Input };   // an answer the recording does not word: "(Error)"
        if (text.StartsWith("Open the ", StringComparison.Ordinal) && text.EndsWith(" tab", StringComparison.Ordinal)) return new List<char> { Markers.Click };
        // the points that gave a distance or an angle: "Pick two points for the spacing (distance 540; picked at ...)" is one line for two actions
        var pts = Regex.Match(text, @"^(Pick|Type|Give) (a point|two points|(\d+) points)\b", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        if (pts.Success)
        {
            int n = pts.Groups[2].Value == "a point" ? 1 : pts.Groups[2].Value == "two points" ? 2 : int.Parse(pts.Groups[3].Value, CultureInfo.InvariantCulture);
            char kind = pts.Groups[1].Value == "Pick" ? Markers.Point : pts.Groups[1].Value == "Type" ? Markers.Input : '*';
            return Enumerable.Repeat(kind, Math.Min(n, 12)).ToList();
        }
        // the pieces of a dialog line carry bold names; commas in a prompt's own words are no pieces
        if (!text.Contains("**", StringComparison.Ordinal)) return Class(text) is { } one ? new List<char> { one } : kinds;
        string? prev = null;
        foreach (var piece in PieceSplit.Split(text))
        {
            // "right-click X, choose Y" is one click on a menu entry
            bool menuChoice = prev != null && piece.StartsWith("choose", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(prev, @"^(Right-click|Double-click)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            prev = piece;
            if (menuChoice) continue;
            if (Class(piece) is { } k) kinds.Add(k);
        }
        return kinds;
    }

    static char? Class(string text)
    {
        if (text.Length > 0 && char.IsLower(text[0])) text = char.ToUpperInvariant(text[0]) + text[1..];   // a piece after a comma starts small
        if (Skip.IsMatch(text)) return null;
        // choosing a value (a list entry, a radio, an option) is an input; choosing from a menu is a click
        if (text.StartsWith("Choose", StringComparison.Ordinal)) return Regex.IsMatch(text, @"\bfrom\b", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)) ? Markers.Click : Markers.Input;
        if (Regex.IsMatch(text, @"^Press Esc\b", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))) return Markers.Input;
        if (ClickRx.IsMatch(text) && !PressEnterRx.IsMatch(text)) return Markers.Click;
        if (PickRx.IsMatch(text)) return text.Contains(" in the drop-down list", StringComparison.Ordinal) ? Markers.Click : Markers.Point;
        // a tree or list item chosen in a dialog is a click on a control, not a selected object
        if (SelectRx.IsMatch(text)) return InWhere.IsMatch(text) ? Markers.Click : Markers.Entity;
        if (InputRx.IsMatch(text)) return Markers.Input;
        return null;
    }

    /// <summary>One step's markdown with a marker in front of each action line (`**[c1]** Click **Rectangle**`) and its composed picture under the first line. Lines that are no action get none; an action with no line is not marked.</summary>
    public static string Step(string text, GuideStep gs, string scriptDir)
    {
        var lines = text.Split('\n').ToList();
        int cursor = 0;
        for (int i = 0; i < lines.Count; i++)
        {
            var m = ListLine.Match(lines[i]);
            if (!m.Success) continue;
            var rest = lines[i][m.Length..];
            if (rest.StartsWith("![", StringComparison.Ordinal)) continue;
            var kinds = Kinds(rest);
            if (kinds.Count == 0) continue;
            // the next actions in the order of the step, the kinds in the order of the line; a line that does not fit leaves the cursor and gets no marker
            int at = -1;
            for (int a = cursor; a < gs.Actions.Count && at < 0; a++)
            {
                if (!Fits(gs.Actions[a].Marker, kinds[0])) continue;
                bool fits = true;
                for (int j = 1; j < kinds.Count; j++) if (a + j >= gs.Actions.Count || !Fits(gs.Actions[a + j].Marker, kinds[j])) { fits = false; break; }
                if (fits) at = a;
            }
            if (at < 0) continue;
            cursor = at + kinds.Count;
            lines[i] = lines[i][..m.Length] + string.Join(" ", Enumerable.Range(at, kinds.Count).Select(x => "**[" + gs.Actions[x].Label + "]**")) + " " + rest;
        }
        if (gs.Composed is { } c)
        {
            int at = 1;
            // after the location line (`   *Ribbon › Home*`) when there is one
            for (int j = 1; j < Math.Min(lines.Count, 4); j++)
                if (WhereRx.IsMatch(lines[j])) { at = j + 1; break; }
            var rel = Path.GetRelativePath(scriptDir, c.File).Replace('\\', '/').Replace(" ", "%20");
            var alt = Md.Inline(gs.Caption.Length > 0 ? gs.Caption : gs.Title);
            lines.InsertRange(Math.Min(at, lines.Count), ["", $"   ![{alt}]({rel})", ""]);
        }
        return string.Join("\n", lines);
    }
}
