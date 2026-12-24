// A GuideDoc -> steps.docx: the test as an assembly guide (US Letter landscape, picture first). DocumentFormat.OpenXml 2.16.0 only; no image codec (crops are a:srcRect), no fields, no page numbers.
// NO AutoCAD or WPF references in this file (linked into the engine test project).
using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Retrace.Core;
using Retrace.Engine.Recordings;
using Retrace.Engine.Util;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;
using Table = DocumentFormat.OpenXml.Wordprocessing.Table;
using TableRow = DocumentFormat.OpenXml.Wordprocessing.TableRow;
using TableCell = DocumentFormat.OpenXml.Wordprocessing.TableCell;

namespace Retrace.Engine.Guide;

public static class GuideDocx
{
    // ---- the page, in twips (1/1440 inch): US Letter, landscape, half-inch margins --------------------------------------------
    public const int PageW = 15840, PageH = 12240, Margin = 720, W = PageW - 2 * Margin, H = PageH - 2 * Margin;
    const int Gap = 400, ColW = (W - Gap) / 2;          // a step page: two columns with a gap
    const int HeaderH = 640, NumRowH = 1050, Safety = 300, LegendH = 560, EndBoxH = 1250;
    /// <summary>A page is filled to this part of the printable height at most (the rest is a reserve for Word's own line heights).</summary>
    public const double Fill = 0.95;
    static int Limit => (int)(H * Fill);
    const int MinPic = 600;
    const int MinPicture = 1900;
    const int ChecksFullPage = 5;                        // up to this many checks in a test: one per page; more: two per page
    const int MaxDots = 12;                              // more steps than this: "Step 14 of 120"
    const long EmuPerTwip = 635;
    const double Up = 2.0;                               // a composed picture may be drawn up to twice its pixel size to fill the column
    const string Ink = "1F2328", Grey = "6B7280", Rule = "2B2F36", LightFill = "EEF3FA", BoxLine = "9FB3CF", DotOff = "DDE1E6";

    /// <summary>Writes the .docx; returns how many pictures were embedded (a picture used twice counts twice).</summary>
    public static int Write(GuideDoc g, string path, GuideOptions? options = null, List<(string Kind, int Height)>? heights = null)
    {
        options ??= new GuideOptions();
        using var pkg = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = pkg.AddMainDocumentPart();
        AddStyles(main);
        var body = new Body();
        main.Document = new Document(body);
        var w = new Writer(g, options, main, body);
        w.Run();
        heights?.AddRange(w.Heights);
        body.Append(new SectionProperties(
            new PageSize { Width = PageW, Height = PageH, Orient = PageOrientationValues.Landscape },
            new PageMargin { Top = Margin, Right = Margin, Bottom = Margin, Left = Margin, Header = 360, Footer = 360, Gutter = 0 }));
        main.Document.Save();
        pkg.PackageProperties.Title = Clean(g.Title);
        return w.Pictures;
    }

    /// <summary>The kinds of page <see cref="Write"/> makes, in order ("overview", "steps 1,2", "check 3", "list 7", "pictures 7"), for the tests.</summary>
    public static List<string> PageKinds(GuideDoc g, GuideOptions? options = null) => new Writer(g, options ?? new GuideOptions(), null, null).Plan().Select(p => p.Kind).ToList();

    // ---- text and styles ---------------------------------------------------------------------------------------------------------

    /// <summary>Text a document may hold: control characters XML cannot carry are dropped.</summary>
    internal static string Clean(string? s) => Cap(ExportDocx.TextOf(DocText.Guard(s, "guide document")).Text, 400);

    /// <summary>A text cut to <paramref name="max"/> characters with an ellipsis: a very long caption or name must not break the page.</summary>
    internal static string Cap(string? s, int max) => s == null ? "" : s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "\u2026";

    static void AddStyles(MainDocumentPart main)
    {
        var sp = main.AddNewPart<StyleDefinitionsPart>();
        var normal = new Style(new StyleName { Val = "Normal" }, new PrimaryStyle(),
            new StyleParagraphProperties(new SpacingBetweenLines { After = "0", Line = "240", LineRule = LineSpacingRuleValues.Auto }),
            new StyleRunProperties(new RunFonts { Ascii = "Arial", HighAnsi = "Arial", ComplexScript = "Arial" }, new Color { Val = Ink }, new FontSize { Val = "20" }, new FontSizeComplexScript { Val = "20" }))
        { Type = StyleValues.Paragraph, StyleId = "Normal", Default = true };
        var tableNormal = new Style(new StyleName { Val = "Normal Table" }, new UIPriority { Val = 99 }, new SemiHidden(), new UnhideWhenUsed(),
            new StyleTableProperties(new TableIndentation { Width = 0, Type = TableWidthUnitValues.Dxa },
                new TableCellMarginDefault(new TopMargin { Width = "0", Type = TableWidthUnitValues.Dxa }, new TableCellLeftMargin { Width = 0, Type = TableWidthValues.Dxa },
                    new BottomMargin { Width = "0", Type = TableWidthUnitValues.Dxa }, new TableCellRightMargin { Width = 0, Type = TableWidthValues.Dxa })))
        { Type = StyleValues.Table, StyleId = "TableNormal", Default = true };
        // the contents links: the same dark text as the rest, no blue, no underline
        var link = new Style(new StyleName { Val = "Guide link" }, new BasedOn { Val = "DefaultParagraphFont" }, new StyleRunProperties(new Color { Val = Ink }))
        { Type = StyleValues.Character, StyleId = "GuideLink" };
        var defaultChar = new Style(new StyleName { Val = "Default Paragraph Font" }, new UIPriority { Val = 1 }, new SemiHidden(), new UnhideWhenUsed())
        { Type = StyleValues.Character, StyleId = "DefaultParagraphFont", Default = true };
        sp.Styles = new Styles(normal, defaultChar, tableNormal, link);
        sp.Styles.Save();
    }

    // ---- small builders, with the children of every properties element in schema order -------------------------------------------

    sealed record Fmt(int Size = 20, bool Bold = false, string? Color = null, string? Fill = null, string? Line = null, bool Italic = false, string? Font = null, string? Style = null);

    static Run R(string text, Fmt f)
    {
        var rp = new RunProperties();
        if (f.Style != null) rp.Append(new RunStyle { Val = f.Style });
        if (f.Font != null) rp.Append(new RunFonts { Ascii = f.Font, HighAnsi = f.Font });
        if (f.Bold) rp.Append(new Bold());
        if (f.Italic) rp.Append(new Italic());
        if (f.Color != null) rp.Append(new Color { Val = f.Color });
        rp.Append(new FontSize { Val = f.Size.ToString(CultureInfo.InvariantCulture) });
        if (f.Line != null) rp.Append(new Border { Val = BorderValues.Single, Size = 6, Space = 0, Color = f.Line });
        if (f.Fill != null) rp.Append(new Shading { Val = ShadingPatternValues.Clear, Color = "auto", Fill = f.Fill });
        return new Run(rp, new Text(Clean(text)) { Space = SpaceProcessingModeValues.Preserve });
    }

    /// <summary>The bubble of a marker: its label white and bold on the marker's colour (the letter stays visible in black and white).</summary>
    static Run Bubble(char marker, string label, int size = 18) => R(" " + label + " ", new Fmt(size, true, "FFFFFF", Markers.Color(marker)));

    /// <summary>The value of an action: bold, in a box of the marker's colour.</summary>
    static Run ValueRun(char marker, string value, int size = 18) => R(" " + value + " ", new Fmt(size, true, Ink, "FFFFFF", Markers.Color(marker)));

    sealed record PFmt(string? Jc = null, int Before = 0, int After = 0, bool KeepNext = false, bool KeepLines = false, bool PageBreak = false, int Indent = 0, string? BottomRule = null, int RightTab = 0, int Line = 0);

    static Paragraph P(PFmt? f, params OpenXmlElement[] content)
    {
        f ??= new PFmt();
        var pp = new ParagraphProperties();
        if (f.KeepNext) pp.Append(new KeepNext());
        if (f.KeepLines) pp.Append(new KeepLines());
        if (f.PageBreak) pp.Append(new PageBreakBefore());
        if (f.BottomRule != null) pp.Append(new ParagraphBorders(new BottomBorder { Val = BorderValues.Single, Size = 18, Space = 4, Color = f.BottomRule }));
        if (f.RightTab > 0) pp.Append(new Tabs(new TabStop { Val = TabStopValues.Right, Position = f.RightTab }));
        var sp = new SpacingBetweenLines { Before = f.Before.ToString(CultureInfo.InvariantCulture), After = f.After.ToString(CultureInfo.InvariantCulture) };
        if (f.Line > 0) { sp.Line = f.Line.ToString(CultureInfo.InvariantCulture); sp.LineRule = LineSpacingRuleValues.Exact; }
        pp.Append(sp);
        if (f.Indent > 0) pp.Append(new Indentation { Left = f.Indent.ToString(CultureInfo.InvariantCulture) });
        if (f.Jc != null) pp.Append(new Justification { Val = f.Jc == "right" ? JustificationValues.Right : f.Jc == "center" ? JustificationValues.Center : JustificationValues.Left });
        var p = new Paragraph(pp);
        foreach (var c in content) p.Append(c);
        return p;
    }

    static Paragraph Tiny() => P(new PFmt(Line: 20), R("", new Fmt(2)));

    sealed record CFmt(int Width, string? Fill = null, string? Line = null, int Pad = 0, int PadV = 0, string? VAlign = null, string? BottomRule = null);

    static TableCell C(CFmt f, params OpenXmlElement[] content)
    {
        var pr = new TableCellProperties(new TableCellWidth { Width = f.Width.ToString(CultureInfo.InvariantCulture), Type = TableWidthUnitValues.Dxa });
        if (f.Line != null)
            pr.Append(new TableCellBorders(
                new TopBorder { Val = BorderValues.Single, Size = 6, Color = f.Line }, new LeftBorder { Val = BorderValues.Single, Size = 6, Color = f.Line },
                new BottomBorder { Val = BorderValues.Single, Size = 6, Color = f.Line }, new RightBorder { Val = BorderValues.Single, Size = 6, Color = f.Line }));
        if (f.BottomRule != null) pr.Append(new TableCellBorders(new BottomBorder { Val = BorderValues.Single, Size = 18, Space = 0, Color = f.BottomRule }));
        if (f.Fill != null) pr.Append(new Shading { Val = ShadingPatternValues.Clear, Color = "auto", Fill = f.Fill });
        if (f.Pad > 0 || f.PadV > 0)
            pr.Append(new TableCellMargin(new TopMargin { Width = f.PadV.ToString(CultureInfo.InvariantCulture), Type = TableWidthUnitValues.Dxa }, new LeftMargin { Width = f.Pad.ToString(CultureInfo.InvariantCulture), Type = TableWidthUnitValues.Dxa },
                new BottomMargin { Width = f.PadV.ToString(CultureInfo.InvariantCulture), Type = TableWidthUnitValues.Dxa }, new RightMargin { Width = f.Pad.ToString(CultureInfo.InvariantCulture), Type = TableWidthUnitValues.Dxa }));
        if (f.VAlign != null) pr.Append(new TableCellVerticalAlignment { Val = f.VAlign == "center" ? TableVerticalAlignmentValues.Center : f.VAlign == "bottom" ? TableVerticalAlignmentValues.Bottom : TableVerticalAlignmentValues.Top });
        var tc = new TableCell(pr);
        foreach (var c in content) tc.Append(c);
        if (tc.ChildElements.LastOrDefault() is not Paragraph) tc.Append(Tiny());   // a cell ends with a paragraph
        return tc;
    }

    static TableCell C(CFmt f, string? fill, string? line, int pad, int padV, string? vAlign, params OpenXmlElement[] content) => C(f with { Fill = fill ?? f.Fill, Line = line ?? f.Line, Pad = pad > 0 ? pad : f.Pad, PadV = padV > 0 ? padV : f.PadV, VAlign = vAlign ?? f.VAlign }, content);

    static Table T(int[] widths, bool cantSplit, params TableRow[] rows)
    {
        var tbl = new Table(new TableProperties(
            new TableWidth { Width = widths.Sum().ToString(CultureInfo.InvariantCulture), Type = TableWidthUnitValues.Dxa },
            new TableLayout { Type = TableLayoutValues.Fixed },
            new TableLook { Val = "0000" }));
        var grid = new TableGrid();
        foreach (var w in widths) grid.Append(new GridColumn { Width = w.ToString(CultureInfo.InvariantCulture) });
        tbl.Append(grid);
        foreach (var r in rows)
        {
            if (cantSplit) r.PrependChild(new TableRowProperties(new CantSplit()));
            tbl.Append(r);
        }
        return tbl;
    }

    static TableRow Row(params TableCell[] cells) => new(cells);

    static int Lines(string? text, double charsPerLine) => string.IsNullOrEmpty(text) ? 0 : text.Split('\n').Sum(l => Math.Max(1, (int)Math.Ceiling(l.Length / charsPerLine)));

    // ---- the plan: which pages, in order -------------------------------------------------------------------------------------------

    abstract record Page(GuideStage? Stage) { public abstract string Kind { get; } }
    sealed record OverviewPage() : Page((GuideStage?)null) { public override string Kind => "overview"; }
    sealed record StepsPage(GuideStage? Stage0, GuideStep A, GuideStep? B) : Page(Stage0) { public override string Kind => "steps " + A.Number + (B != null ? "," + B.Number : ""); }
    sealed record CheckPage(GuideStage? Stage0, GuideStep[] Steps, bool Full) : Page(Stage0) { public override string Kind => "check " + string.Join(",", Steps.Select(s => s.Number)); }
    /// <summary>A step whose list of actions does not fit under its picture: its own page, the picture on the left and the list on the right, then pages of list only.</summary>
    sealed record ListPage(GuideStage? Stage0, GuideStep S, int Index, List<GuideAction> Left, List<GuideAction> Right) : Page(Stage0) { public override string Kind => "list " + S.Number + (Index > 0 ? "." + Index : ""); }
    sealed record PicturesPage(GuideStage? Stage0, GuideStep S, int Index, List<(string File, string Caption)> Items) : Page(Stage0) { public override string Kind => "pictures " + S.Number + (Index > 0 ? "." + Index : ""); }

    sealed class Writer(GuideDoc g, GuideOptions opt, MainDocumentPart? main, Body? body)
    {
        public int Pictures;
        /// <summary>The estimated height of every page written, in twips (see <see cref="GuideMeter"/>).</summary>
        public readonly List<(string Kind, int Height)> Heights = new();
        uint _docPr = 1;
        int _bookmark = 1;
        readonly Dictionary<string, string> _parts = new(StringComparer.Ordinal);   // picture file -> relationship id (one part per file, however many crops)
        readonly int _stepCount = g.Steps.Count();
        readonly int _lastNumber = g.Steps.Select(s => s.Number).DefaultIfEmpty(0).Max();
        readonly int _checks = g.Steps.Count(s => s.IsCheck);
        bool _first = true;
        List<OpenXmlElement> _page = new();
        /// <summary>The height of what may flow on to the next page (the stage cards of the overview); it is not counted against the page.</summary>
        int _flow;

        // ---- planning ------------------------------------------------------------------------------------------------------------

        public List<Page> Plan()
        {
            var pages = new List<Page>();
            if (opt.Overview) pages.Add(new OverviewPage());
            bool full = _checks <= ChecksFullPage;
            foreach (var stage in g.Stages)
            {
                StepsPage? open = null;
                void Flush() { if (open != null) { pages.Add(open); AddExtras(pages, open.A); if (open.B != null) AddExtras(pages, open.B); open = null; } }
                var pendingChecks = new List<GuideStep>();
                void FlushChecks() { foreach (var chunk in pendingChecks.Slices(full ? 1 : 2)) { pages.Add(new CheckPage(stage, chunk, full || chunk.Length == 1)); foreach (var c in chunk) AddExtras(pages, c); } pendingChecks.Clear(); }
                foreach (var s in stage.Steps)
                {
                    if (s.IsCheck) { Flush(); pendingChecks.Add(s); continue; }
                    FlushChecks();
                    if (NeedsListPage(s))
                    {
                        Flush();
                        var all = s.Actions.ToList();
                        var first = Take(all, 0, FirstListCap);
                        int idx = 0;
                        pages.Add(new ListPage(stage, s, idx++, new List<GuideAction>(), first));
                        int at = first.Count;
                        while (at < all.Count)
                        {
                            var a = Take(all, at, ContinueCap); at += a.Count;
                            var b = at < all.Count ? Take(all, at, ContinueCap) : new List<GuideAction>(); at += b.Count;
                            pages.Add(new ListPage(stage, s, idx++, a, b));
                        }
                        AddExtras(pages, s);
                        continue;
                    }
                    if (open == null) open = new StepsPage(stage, s, null);
                    else { open = open with { B = s }; Flush(); }
                }
                Flush();
                FlushChecks();
            }
            return pages;
        }

        void AddExtras(List<Page> pages, GuideStep s)
        {
            if (!opt.AllPictures) return;
            var shown = new HashSet<string>(StringComparer.Ordinal);
            if (s.Composed == null) foreach (var r in s.Raw) shown.Add(r);
            var rest = s.All.Where(a => !shown.Contains(a.File)).ToList();
            if (rest.Count == 0) return;
            var stage = g.Stages.First(x => x.Steps.Contains(s));
            int idx = 0;
            foreach (var chunk in rest.Slices(6)) pages.Add(new PicturesPage(stage, s, idx++, chunk.ToList()));
        }

        static int M(params OpenXmlElement[] e) => GuideMeter.Height(e, ColW);

        bool ShowActionList(GuideStep s) => s.ListActions || s.Composed == null;

        int ListHeight(IEnumerable<GuideAction> actions) => actions.Any() ? M(ActionTable(actions, ColW)) : 0;

        int TextHeight(GuideStep s) => M(CaptionPara(s)) + (s.Detail.Length > 0 ? M(DetailPara(s)) : 0);

        static int FirstListCap => Limit - HeaderH - 300 - EndBoxH;
        static int ContinueCap => Limit - HeaderH - 800 - EndBoxH;

        bool NeedsListPage(GuideStep s)
        {
            if (!ShowActionList(s) || s.Actions.Count == 0) return false;
            int room = Limit - HeaderH - NumRowH - Safety - LegendH - EndBoxH - TextHeight(s) - ListHeight(s.Actions);
            return room < MinPicture;
        }

        /// <summary>The actions from <paramref name="from"/> on that fit in <paramref name="cap"/> twips (at least one).</summary>
        List<GuideAction> Take(List<GuideAction> all, int from, int cap)
        {
            var list = new List<GuideAction>();
            int used = 0;
            for (int i = from; i < all.Count; i++)
            {
                int h = M(ActionTable([all[i]], ColW));
                if (used + h > cap && list.Count > 0) break;
                list.Add(all[i]); used += h;
            }
            return list;
        }

        // ---- writing ---------------------------------------------------------------------------------------------------------------

        public void Run()
        {
            var pages = Plan();
            if (pages.Count == 0) pages.Add(new OverviewPage());   // a test with no steps still gets its overview
            bool legendDone = false;
            for (int i = 0; i < pages.Count; i++)
            {
                bool last = i == pages.Count - 1;
                bool legend = !opt.Overview && !legendDone && pages[i] is not OverviewPage;
                legendDone |= legend;
                var pg = pages[i];
                Emit(pg.Kind, cut =>
                {
                    switch (pg)
                    {
                        case OverviewPage: Overview(last, cut); break;
                        case StepsPage sp: StepsPageOut(sp, legend, last, cut); break;
                        case CheckPage cp: CheckPageOut(cp, legend, last, cut); break;
                        case ListPage lp: ListPageOut(lp, legend, last, cut); break;
                        case PicturesPage pp: PicturesPageOut(pp, last, cut); break;
                    }
                });
            }
        }

        /// <summary>Writes one page: built, measured, and built again with smaller pictures until it is under the limit (or the pictures are as small as they get).</summary>
        void Emit(string kind, Action<int> build)
        {
            int cut = 0, h = 0;
            var (docPr, bookmark, pictures) = (_docPr, _bookmark, Pictures);
            for (int attempt = 0; attempt < 8; attempt++)
            {
                _page = new List<OpenXmlElement>();
                _flow = 0;
                if (!_first) _page.Add(P(new PFmt(PageBreak: true, Line: 20), R("", new Fmt(2))));   // the page break, on a paragraph 1 pt high
                build(cut);
                h = GuideMeter.Height(_page, W) - _flow;
                if (h <= Limit || attempt == 7) break;
                (_docPr, _bookmark, Pictures) = (docPr, bookmark, pictures);
                cut += h - Limit + 60;
            }
            _first = false;
            Heights.Add((kind, h));
            foreach (var e in _page) body!.Append(e);
        }

        void Add(OpenXmlElement e) => _page.Add(e);

        static int RightWidth(IEnumerable<(string Text, int Size, bool Bold)> parts, int min) =>
            Math.Max(min, (int)(parts.Sum(p => TextMeasure.Width(p.Text, p.Size * 96 / 144.0, p.Bold) * 15) * 1.1) + 300);

        /// <summary>The line at the top of a page: the stage name (or the test's) on the left, the progress dots on the right (current steps dark); more than 12 steps: "Step 14 of 120". A two-cell table with a rule under it.</summary>
        Table HeaderTable(string left, IReadOnlyCollection<int> current, string? rightText = null, string? bookmark = null)
        {
            var right = P(new PFmt(Jc: "right", After: 80));
            int rw;
            if (rightText != null) { right.Append(R(rightText, new Fmt(20, true))); rw = RightWidth([(rightText, 20, true)], 1500); }
            else if (_stepCount > MaxDots)
            {
                var nums = current.OrderBy(n => n).ToList();
                var t = nums.Count == 0 ? "" : nums.Count == 1 ? $"Step {nums[0]} of {_lastNumber}" : $"Steps {nums[0]}–{nums[^1]} of {_lastNumber}";
                right.Append(R(t, new Fmt(20, true))); rw = RightWidth([(t, 20, true)], 1500);
            }
            else
            {
                bool firstDot = true;
                foreach (var s in g.Steps)
                {
                    if (!firstDot) right.Append(R(" ", new Fmt(14)));
                    firstDot = false;
                    bool on = current.Contains(s.Number);
                    right.Append(R(" " + s.Number.ToString(CultureInfo.InvariantCulture) + " ", on ? new Fmt(16, true, "FFFFFF", "111111") : new Fmt(16, false, "555555", DotOff)));
                }
                rw = RightWidth(g.Steps.Select(s => (" " + s.Number + "  ", 16, true)), 1500);
            }
            var lp = P(new PFmt(After: 80, KeepNext: true), R(Cap(left, 90), new Fmt(20, true)));
            if (bookmark != null) lp = BookmarkPara(bookmark, lp);
            return T([W - rw, rw], true, Row(C(new CFmt(W - rw, BottomRule: Rule, VAlign: "bottom"), lp), C(new CFmt(rw, BottomRule: Rule, VAlign: "bottom"), right)));
        }

        void Header(string left, IReadOnlyCollection<int> current)
        {
            Add(HeaderTable(left, current));
            Add(P(new PFmt(Line: 160), R("", new Fmt(2))));   // a little air under the rule
        }

        string StageHeading(GuideStage? st) => st == null || st.Title.Length == 0 ? g.Title : $"Stage {st.Number}: {st.Title}";

        // ---- overview ----------------------------------------------------------------------------------------------------------------

        void Overview(bool last, int cut)
        {
            var stepLine = _checks > 0 ? $"{_stepCount} steps · {_checks} {(_checks == 1 ? "check" : "checks")}" : $"{_stepCount} {(_stepCount == 1 ? "step" : "steps")}";
            Add(HeaderTable("Overview", [], stepLine, "overview"));
            Add(P(new PFmt(Line: 160), R("", new Fmt(2))));

            const int leftW = 7900, gap = 300, rightW = W - leftW - gap;   // the picture takes 55 % of the text width, the rest fills the other side
            var left = new List<OpenXmlElement> { P(new PFmt(After: 140), R(Cap(g.Title, 60), new Fmt(52, true))) };
            if (g.Finished != null)
            {
                var run = CropRun(g.Finished, leftW - 100, Math.Max(2400, 4900 - cut), "The drawing at the end", 1.0);
                if (run != null)
                {
                    left.Add(P(new PFmt(After: 40), run));
                    left.Add(P(new PFmt(After: 60), R(g.MakesNothing ? "How it should look at the end" : "What you will make", new Fmt(16, false, Grey))));
                }
            }
            var right = new List<OpenXmlElement>();
            // what is long gives way to the page: fewer lines of needs and of the table while the page is too full (the rest is said as "and n more")
            int shrink = cut / 1200, needsMax = Math.Max(1, 8 - shrink), productsMax = Math.Max(1, 10 - shrink);
            if (g.Needs.Count > 0)
            {
                var box = new List<OpenXmlElement> { P(new PFmt(After: 60), R("You need", new Fmt(24, true))) };
                foreach (var n in g.Needs.Take(needsMax)) box.Add(P(new PFmt(After: 20), R(Cap(n, 100), new Fmt(18))));
                if (g.Needs.Count > needsMax) box.Add(P(new PFmt(After: 20), R($"and {g.Needs.Count - needsMax} more", new Fmt(16, false, Grey))));
                right.Add(T([rightW - 100], true, Row(C(new CFmt(rightW - 100, LightFill, BoxLine, 140, 100), box.ToArray()))));
                right.Add(P(new PFmt(After: 100), R("", new Fmt(4))));
            }
            if (g.Products.Count > 0)
            {
                right.Add(P(new PFmt(After: 60, KeepNext: true), R("You get", new Fmt(24, true))));
                int[] cw = [800, 1900, 2200, 1100];
                var rows = new List<TableRow> { Row(HeadCell("Qty", cw[0]), HeadCell("Object", cw[1]), HeadCell("Layer", cw[2]), HeadCell("Step", cw[3])) };
                foreach (var pr in g.Products.Take(productsMax))
                {
                    var layer = pr.Layer + (pr.Change == "new" && pr.Layer.Length > 0 && g.NewLayers.Contains(pr.Layer) ? " (new)" : pr.Change == "changed" ? " (changed)" : pr.Change == "erased" ? " (erased)" : "");
                    rows.Add(Row(Body(pr.Count.ToString(CultureInfo.InvariantCulture) + "×", cw[0], true), Body(Cap(pr.Object, 20), cw[1]), Body(Cap(layer, 24), cw[2]), Body(Cap(string.Join(", ", pr.Steps), 12), cw[3])));
                }
                right.Add(T(cw, true, rows.ToArray()));
                if (g.Products.Count > productsMax) right.Add(P(new PFmt(Before: 20), R($"and {g.Products.Count - productsMax} more", new Fmt(16, false, Grey))));
                right.Add(P(new PFmt(After: 100), R("", new Fmt(4))));
            }
            else if (g.EndCheck != null)
            {
                right.Add(P(new PFmt(After: 60), R("At the end", new Fmt(24, true))));
                right.Add(P(new PFmt(After: 100), R(Cap(g.EndCheck, 160), new Fmt(18))));
            }
            right.AddRange(LegendBlock(true));
            Add(T([leftW, gap, rightW], false, Row(C(new CFmt(leftW, VAlign: "top"), left.ToArray()), C(new CFmt(gap)), C(new CFmt(rightW, VAlign: "top"), right.ToArray()))));
            Add(P(new PFmt(After: 80), R("", new Fmt(4))));
            int before = _page.Count;
            Stages();
            _flow = GuideMeter.Height(_page.Skip(before), W);
            if (last) EndBox();
            Add(Tiny());
        }

        static TableCell HeadCell(string text, int w) => C(new CFmt(w, null, null, 60, 40), P(new PFmt(), R(text, new Fmt(16, true, Grey))));
        static TableCell Body(string text, int w, bool bold = false) => C(new CFmt(w, null, null, 60, 50), P(new PFmt(), R(text, new Fmt(18, bold))));

        /// <summary>The legend: one line per marker that occurs, its bubble and what it means; and the note on the numbers.</summary>
        List<OpenXmlElement> LegendBlock(bool heading)
        {
            var list = new List<OpenXmlElement>();
            if (heading) list.Add(P(new PFmt(After: 70, KeepNext: true), R("Markers", new Fmt(24, true))));
            foreach (var k in Markers.Clean(g.UsedMarkers))
                list.Add(P(new PFmt(After: 60, KeepLines: true), Bubble(k, k.ToString(), 20), R("  " + Markers.Legend(k), new Fmt(19))));
            if (Markers.Clean(g.UsedMarkers).Length > 0)
                list.Add(P(new PFmt(Before: 30, After: 40), R("Follow the numbers: c1, p2, i3. New things are bright, older things are faded.", new Fmt(16, false, Grey))));
            return list;
        }

        /// <summary>The line of markers on top of the first step page when there is no overview page.</summary>
        void LegendLine()
        {
            var ks = Markers.Clean(g.UsedMarkers);
            if (ks.Length == 0) return;
            var p = P(new PFmt(After: 140));
            foreach (var k in ks) { p.Append(Bubble(k, k.ToString(), 18)); p.Append(R(" " + Markers.Legend(k) + "      ", new Fmt(17))); }
            Add(p);
        }

        void Stages()
        {
            if (g.Stages.Count == 0 || _stepCount == 0) return;
            const int thumbW = 1500, gapW = 400, cardW = (W - gapW) / 2;
            var stages = g.Stages.ToList();
            for (int i = 0; i < stages.Count;)
            {
                var a = stages[i];
                bool wide = a.Steps.Count > 14 || i + 1 >= stages.Count || stages[i + 1].Steps.Count > 14;
                if (wide)
                {
                    Add(T([thumbW, W - thumbW], !(a.Steps.Count > 14), Row(StageThumb(a, thumbW), StageText(a, W - thumbW, a.Steps.Count > 14 ? Math.Min(4, (a.Steps.Count + 13) / 14) : 1))));
                    i++;
                }
                else
                {
                    var b = stages[i + 1];
                    Add(T([thumbW, cardW - thumbW, gapW, thumbW, cardW - thumbW], true,
                        Row(StageThumb(a, thumbW), StageText(a, cardW - thumbW, 1), C(new CFmt(gapW)), StageThumb(b, thumbW), StageText(b, cardW - thumbW, 1))));
                    i += 2;
                }
                Add(P(new PFmt(After: 80), R("", new Fmt(4))));
            }
        }

        TableCell StageThumb(GuideStage st, int w)
        {
            var content = new List<OpenXmlElement>();
            if (st.Picture != null && CropRun(st.Picture, w - 140, 1000, "The drawing after " + (st.Title.Length > 0 ? st.Title : "stage " + st.Number), 1.0) is { } run) content.Add(P(new PFmt(), run));
            return C(new CFmt(w, VAlign: "top"), content.ToArray());
        }

        TableCell StageText(GuideStage st, int w, int cols)
        {
            var content = new List<OpenXmlElement>();
            if (g.Stages.Count > 1 || st.Title.Length > 0)
                content.Add(P(new PFmt(After: 60, KeepNext: true), R(Cap(st.Title.Length > 0 ? $"Stage {st.Number}: {st.Title}" : $"Stage {st.Number}", 70), new Fmt(22, true))));
            if (cols <= 1) foreach (var s in st.Steps) content.Add(StepLink(s));
            else
            {
                int per = (st.Steps.Count + cols - 1) / cols;
                int cw = (w - 100) / cols;
                var cells = new List<TableCell>();
                for (int c = 0; c < cols; c++)
                    cells.Add(C(new CFmt(cw), st.Steps.Skip(c * per).Take(per).Select(StepLink).ToArray<OpenXmlElement>()));
                content.Add(T(Enumerable.Repeat(cw, cols).ToArray(), false, Row(cells.ToArray())));
            }
            return C(new CFmt(w, VAlign: "top", Pad: 60), content.ToArray());
        }

        Paragraph StepLink(GuideStep s)
        {
            var link = new Hyperlink(R(s.Number.ToString(CultureInfo.InvariantCulture) + "  ", new Fmt(18, false, Grey, Style: "GuideLink")), R(Cap(s.Title, 50), new Fmt(18, Style: "GuideLink"))) { Anchor = StepBookmark(s), History = true };
            return P(new PFmt(After: 20), link);
        }

        static string StepBookmark(GuideStep s) => "step" + s.Number.ToString(CultureInfo.InvariantCulture);

        Paragraph BookmarkPara(string name, Paragraph p)
        {
            int id = _bookmark++;
            var first = p.ChildElements.FirstOrDefault(c => c is not ParagraphProperties);
            var start = new BookmarkStart { Id = id.ToString(CultureInfo.InvariantCulture), Name = name };
            if (first != null) first.InsertBeforeSelf(start); else p.Append(start);
            p.Append(new BookmarkEnd { Id = id.ToString(CultureInfo.InvariantCulture) });
            return p;
        }

        // ---- step pages --------------------------------------------------------------------------------------------------------------

        void StepsPageOut(StepsPage sp, bool legend, bool last, int cut)
        {
            Header(StageHeading(sp.Stage), sp.B == null ? [sp.A.Number] : [sp.A.Number, sp.B.Number]);
            if (legend) LegendLine();
            int budget = Limit - HeaderH - NumRowH - Safety - (legend ? LegendH : 0) - (last ? EndBoxH : 0) - cut;
            var left = StepCell(sp.A, ColW, budget, true);
            var right = sp.B != null ? StepCell(sp.B, ColW, budget, true) : new List<OpenXmlElement>();
            Add(T([ColW, Gap, ColW], false, Row(C(new CFmt(ColW, VAlign: "top"), left.ToArray()), C(new CFmt(Gap)), C(new CFmt(ColW, VAlign: "top"), right.ToArray()))));
            if (last) EndBox();
            Add(Tiny());
        }

        static Paragraph CaptionPara(GuideStep s) => P(new PFmt(Before: 80, After: 30, KeepLines: true), R(Cap(s.Caption.Length > 0 ? s.Caption : s.Title, 240), new Fmt(21, true)));
        static Paragraph DetailPara(GuideStep s) => P(new PFmt(After: 60), R(Cap(s.Detail, 320), new Fmt(17, false, Grey)));

        /// <summary>One step in a column: the big number with its Use box, the picture, the caption, the detail and (when it needs one) the list of actions.</summary>
        List<OpenXmlElement> StepCell(GuideStep s, int width, int budget, bool withList)
        {
            var list = new List<OpenXmlElement> { NumberRow(s, width) };
            bool actions = withList && ShowActionList(s) && s.Actions.Count > 0;
            int listH = actions ? ListHeight(s.Actions) : 0;
            int picH = Math.Max(MinPic, budget - TextHeight(s) - listH);
            list.AddRange(StepPictures(s, width, picH));
            list.Add(CaptionPara(s));
            if (s.Detail.Length > 0) list.Add(DetailPara(s));
            if (actions) list.Add(ActionTable(s.Actions, width));
            if (list.Last() is not Paragraph) list.Add(Tiny());
            return list;
        }

        /// <summary>The big number and, on the same line, the Use box: both centred on the line.</summary>
        Table NumberRow(GuideStep s, int width)
        {
            var num = BookmarkPara(StepBookmark(s), P(new PFmt(Line: 900), R(s.Number.ToString(CultureInfo.InvariantCulture), new Fmt(80, true))));
            var numCell = C(new CFmt(1200, VAlign: "center"), num);
            var use = Cap(string.Join(", ", s.Use.Where(u => u.Length > 0)), 100);
            if (use.Length == 0) return T([1200, width - 1200], true, Row(numCell, C(new CFmt(width - 1200))));
            int boxW = Math.Min(width - 1200 - 100, Math.Max(2200, (int)(TextMeasure.Width(use, 18 * 96 / 144.0) * 15 * 1.1) + 400));
            var boxContent = new List<OpenXmlElement> { P(new PFmt(After: 10), R("Use", new Fmt(14, true, Grey))), P(new PFmt(), R(use, new Fmt(18))) };
            var box = T([boxW], true, Row(C(new CFmt(boxW, LightFill, BoxLine, 110, 60), boxContent.ToArray())));
            return T([1200, width - 1200], true, Row(numCell, C(new CFmt(width - 1200, VAlign: "center"), box)));
        }

        Table ActionTable(IEnumerable<GuideAction> actions, int width)
        {
            int lw = 800;
            var rows = new List<TableRow>();
            foreach (var a in actions)
            {
                var p = P(new PFmt(After: 40, Before: 20), R(Cap(a.Text, 160), new Fmt(18)));
                if (a.Value != null) { p.Append(R("  ", new Fmt(18))); p.Append(ValueRun(a.Marker, Cap(a.Value, 60))); }
                rows.Add(Row(C(new CFmt(lw, VAlign: "top"), P(new PFmt(After: 40, Before: 20), Bubble(a.Marker, a.Label))), C(new CFmt(width - lw), p)));
            }
            return T([lw, width - lw], true, rows.ToArray());
        }

        /// <summary>The picture(s) of a step: the composed one; else the raw one or two (stacked), each at most <paramref name="maxH"/> / count high.</summary>
        List<OpenXmlElement> StepPictures(GuideStep s, int width, int maxH)
        {
            var list = new List<OpenXmlElement>();
            var alt = AltOf(s);
            if (s.Composed is { } c)
            {
                var run = FileRun(c.File, c.Width, c.Height, width, maxH, alt, Up);
                if (run != null) { list.Add(P(new PFmt(After: 40, KeepNext: true), run)); return list; }
            }
            list.AddRange(RawRuns(s, width, maxH, alt));
            return list;
        }

        List<OpenXmlElement> RawRuns(GuideStep s, int width, int maxH, string alt)
        {
            var list = new List<OpenXmlElement>();
            var files = s.Raw.Take(2).ToList();
            int each = files.Count > 1 ? Math.Max(MinPic, (maxH - 100) / 2) : maxH;
            foreach (var f in files)
            {
                var size = ExportDocx.PngSize(f);
                if (size == null || !File.Exists(f)) continue;
                var run = FileRun(f, size.Value.W, size.Value.H, width, each, alt, 1.0);
                if (run != null) list.Add(P(new PFmt(After: 40, KeepNext: true), run));
            }
            return list;
        }

        static string AltOf(GuideStep s) => s.IsCheck ? $"Step {s.Number}: what the drawing should look like" : $"Step {s.Number}: " + (s.Caption.Length > 0 ? s.Caption : s.Title);

        // ---- check pages ---------------------------------------------------------------------------------------------------------

        void CheckPageOut(CheckPage cp, bool legend, bool last, int cut)
        {
            Header(StageHeading(cp.Stage), cp.Steps.Select(s => s.Number).ToList());
            if (legend) LegendLine();
            int total = Limit - HeaderH - Safety - (legend ? LegendH : 0) - (last ? EndBoxH : 0) - cut;
            for (int i = 0; i < cp.Steps.Length; i++)
            {
                var s = cp.Steps[i];
                int share = cp.Full ? total : total / cp.Steps.Length;
                int picH = Math.Max(MinPic, share - 1100 - 900);
                Add(BookmarkPara(StepBookmark(s), P(new PFmt(Line: 900, KeepNext: true), R(s.Number.ToString(CultureInfo.InvariantCulture), new Fmt(80, true)), R("   It should look like this", new Fmt(44, true)))));
                var file = s.Composed?.File ?? s.Raw.FirstOrDefault();
                (int W, int H) size = s.Composed != null ? (s.Composed.Value.Width, s.Composed.Value.Height) : file != null ? ExportDocx.PngSize(file) ?? default : default;
                if (file != null && size.W > 0 && FileRun(file, size.W, size.H, W, picH, AltOf(s), s.Composed != null ? Up : 1.0) is { } run)
                    Add(P(new PFmt(Jc: "center", After: 60, KeepNext: true), run));
                var name = Cap(s.CheckName.Length > 0 ? s.CheckName : s.Caption, 140);
                var info = new List<OpenXmlElement> { P(new PFmt(After: 0), R(name.Length > 0 ? name : "Check", new Fmt(21, true))) };
                if (s.CheckState.Length > 0) info.Add(P(new PFmt(After: 0), R(Cap(s.CheckState, 200), new Fmt(18, false, Grey))));
                if (s.Detail.Length > 0) info.Add(P(new PFmt(After: 0), R(Cap(s.Detail, 240), new Fmt(17, false, Grey))));
                const int boxW = 4300;
                var pass = P(new PFmt(Jc: "right"), R("☐ Pass", new Fmt(34, true)), R("      ", new Fmt(34)), R("☐ Fail", new Fmt(34, true)));
                Add(T([W - boxW, boxW], true, Row(C(new CFmt(W - boxW, VAlign: "top"), info.ToArray()), C(new CFmt(boxW, VAlign: "top"), pass))));
                if (i < cp.Steps.Length - 1) Add(P(new PFmt(After: 200), R("", new Fmt(4))));
            }
            if (last) EndBox();
            Add(Tiny());
        }

        // ---- a step with a long list ---------------------------------------------------------------------------------------------

        void ListPageOut(ListPage lp, bool legend, bool last, int cut)
        {
            Header(StageHeading(lp.Stage), [lp.S.Number]);
            if (legend) LegendLine();
            if (lp.Index == 0)
            {
                int budget = Limit - HeaderH - NumRowH - Safety - (legend ? LegendH : 0) - (last ? EndBoxH : 0) - cut;
                var leftCell = StepCell(lp.S, ColW, budget, false);
                Add(T([ColW, Gap, ColW], false, Row(C(new CFmt(ColW, VAlign: "top"), leftCell.ToArray()), C(new CFmt(Gap)), C(new CFmt(ColW, VAlign: "top"), ActionTable(lp.Right, ColW)))));
            }
            else
            {
                Add(P(new PFmt(After: 120), R(lp.S.Number.ToString(CultureInfo.InvariantCulture), new Fmt(48, true)), R("   " + Cap(lp.S.Title, 80) + " (continued)", new Fmt(24, true))));
                Add(T([ColW, Gap, ColW], false, Row(C(new CFmt(ColW, VAlign: "top"), ActionTable(lp.Left, ColW)), C(new CFmt(Gap)),
                    C(new CFmt(ColW, VAlign: "top"), lp.Right.Count > 0 ? new OpenXmlElement[] { ActionTable(lp.Right, ColW) } : []))));
            }
            if (last) EndBox();
            Add(Tiny());
        }

        // ---- the other pictures of a step -------------------------------------------------------------------------------------------

        void PicturesPageOut(PicturesPage pp, bool last, int cut)
        {
            Header(StageHeading(pp.Stage), [pp.S.Number]);
            Add(P(new PFmt(After: 100), R(pp.S.Number.ToString(CultureInfo.InvariantCulture), new Fmt(48, true)), R("   " + Cap(pp.S.Title, 80) + (pp.Index > 0 ? " (more pictures)" : ": all pictures"), new Fmt(24, true))));
            const int cw = (W - 2 * 300) / 3;
            int picH = Math.Max(MinPic, 2500 - cut / 2);
            var rows = new List<TableRow>();
            foreach (var chunk in pp.Items.Slices(3))
            {
                var cells = new List<TableCell>();
                int k = 0;
                foreach (var (file, caption) in chunk)
                {
                    var content = new List<OpenXmlElement>();
                    var size = ExportDocx.PngSize(file);
                    if (size != null && File.Exists(file) && FileRun(file, size.Value.W, size.Value.H, cw - 100, picH, "Step " + pp.S.Number + ": " + caption, 1.0) is { } run) content.Add(P(new PFmt(After: 40), run));
                    content.Add(P(new PFmt(After: 140), R(Cap(caption, 100), new Fmt(16, false, Grey))));
                    if (k++ > 0) cells.Add(C(new CFmt(300)));
                    cells.Add(C(new CFmt(cw, VAlign: "top"), content.ToArray()));
                }
                while (cells.Count < 5) cells.Add(C(new CFmt(cells.Count % 2 == 1 ? 300 : cw)));   // pad to three pictures so every row has the same grid
                rows.Add(Row(cells.ToArray()));
            }
            Add(T([cw, 300, cw, 300, cw], true, rows.ToArray()));
            if (last) EndBox();
            Add(Tiny());
        }

        // ---- the end ----------------------------------------------------------------------------------------------------------------

        void EndBox()
        {
            var content = new List<OpenXmlElement>();
            if (g.EndCheck != null) content.Add(P(new PFmt(After: 60), R("At the end: ", new Fmt(18, true)), R(Cap(g.EndCheck, 160), new Fmt(18))));
            content.Add(P(new PFmt(),
                R("Done.", new Fmt(20, true)), R("   Overall: ☐ pass  ☐ fail", new Fmt(20)), R("      Tester: ____________________", new Fmt(20)), R("      Date: ______________", new Fmt(20))));
            Add(P(new PFmt(After: 80), R("", new Fmt(4))));
            Add(T([W], true, Row(C(new CFmt(W, LightFill, BoxLine, 160, 100), content.ToArray()))));
        }

        // ---- pictures -----------------------------------------------------------------------------------------------------------------

        /// <summary>The picture file as a run, drawn at most <paramref name="maxW"/> by <paramref name="maxH"/> twips, never more than <paramref name="up"/> times its pixel size. Null when the file is missing or not a PNG.</summary>
        Run? FileRun(string file, int w, int h, int maxW, int maxH, string alt, double up)
        {
            if (main == null || w <= 0 || h <= 0 || !File.Exists(file) || ExportDocx.PngSize(file) == null) return null;
            var (cx, cy) = Fit(w, h, maxW, maxH, up);
            return Picture(file, cx, cy, alt, null);
        }

        /// <summary>A crop of a picture file (the finished drawing, a thumbnail): a:srcRect, nothing is cut on disk.</summary>
        Run? CropRun(GuidePicture pic, int maxW, int maxH, string alt, double up)
        {
            if (main == null || !File.Exists(pic.File)) return null;
            var size = ExportDocx.PngSize(pic.File);
            if (size == null) return null;
            var c = pic.Crop;
            int l = Math.Clamp(c.Left, 0, size.Value.W - 1), t = Math.Clamp(c.Top, 0, size.Value.H - 1);
            int r = Math.Clamp(c.Right, l + 1, size.Value.W), b = Math.Clamp(c.Bottom, t + 1, size.Value.H);
            var (cx, cy) = Fit(r - l, b - t, maxW, maxH, up);
            var rect = new A.SourceRectangle
            {
                Left = Pm(l, size.Value.W), Top = Pm(t, size.Value.H), Right = Pm(size.Value.W - r, size.Value.W), Bottom = Pm(size.Value.H - b, size.Value.H),
            };
            return Picture(pic.File, cx, cy, alt, rect);
        }

        static int Pm(int part, int whole) => (int)Math.Round(part * 100000.0 / whole);

        static (long Cx, long Cy) Fit(int w, int h, int maxWTw, int maxHTw, double up)
        {
            double wt = w * 15.0, ht = h * 15.0;   // 96 dpi: 15 twips per pixel
            double k = Math.Min(Math.Min(maxWTw / wt, maxHTw / ht), up);
            k = Math.Max(k, 0.005);
            return (Math.Max(1, (long)(wt * k * EmuPerTwip)), Math.Max(1, (long)(ht * k * EmuPerTwip)));
        }

        Run Picture(string file, long cx, long cy, string alt, A.SourceRectangle? crop)
        {
            if (!_parts.TryGetValue(file, out var rid))
            {
                var part = main!.AddImagePart(ImagePartType.Png);
                using (var fs = File.OpenRead(file)) part.FeedData(fs);
                _parts[file] = rid = main.GetIdOfPart(part);
            }
            Pictures++;
            uint id = _docPr++;
            var blipFill = new PIC.BlipFill(new A.Blip { Embed = rid });
            if (crop != null) blipFill.Append(crop);
            blipFill.Append(new A.Stretch(new A.FillRectangle()));
            var drawing = new Drawing(
                new DW.Inline(
                    new DW.Extent { Cx = cx, Cy = cy },
                    new DW.EffectExtent { LeftEdge = 0, TopEdge = 0, RightEdge = 0, BottomEdge = 0 },
                    new DW.DocProperties { Id = id, Name = $"Picture {id}", Description = Clean(alt) },
                    new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
                    new A.Graphic(new A.GraphicData(
                        new PIC.Picture(
                            new PIC.NonVisualPictureProperties(new PIC.NonVisualDrawingProperties { Id = 0U, Name = $"Picture {id}", Description = Clean(alt) }, new PIC.NonVisualPictureDrawingProperties()),
                            blipFill,
                            new PIC.ShapeProperties(new A.Transform2D(new A.Offset { X = 0, Y = 0 }, new A.Extents { Cx = cx, Cy = cy }),
                                new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle })))
                    { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" }))
                { DistanceFromTop = 0U, DistanceFromBottom = 0U, DistanceFromLeft = 0U, DistanceFromRight = 0U });
            return new Run(drawing);
        }
    }

    static T Also<T>(this T x, Action<T> f) { f(x); return x; }

    /// <summary>Pieces of at most <paramref name="size"/> items (Enumerable.Chunk is not in .NET Framework).</summary>
    static IEnumerable<T[]> Slices<T>(this IEnumerable<T> items, int size)
    {
        var buf = new List<T>(size);
        foreach (var i in items) { buf.Add(i); if (buf.Count == size) { yield return buf.ToArray(); buf = new List<T>(size); } }
        if (buf.Count > 0) yield return buf.ToArray();
    }
}
