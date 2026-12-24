// How tall a block of a Word page is, in twips, worked out from the XML that is written: lines of text at the real font size (TextMeasure), spacing, picture heights, table rows.
// GuideDocx uses it to size pictures down to what is left of a page; the tests add up every page with it. No Word is needed. NO AutoCAD or WPF references in this file.
using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Wordprocessing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using Table = DocumentFormat.OpenXml.Wordprocessing.Table;
using TableRow = DocumentFormat.OpenXml.Wordprocessing.TableRow;
using TableCell = DocumentFormat.OpenXml.Wordprocessing.TableCell;

namespace Retrace.Engine.Guide;

public static class GuideMeter
{
    /// <summary>Word's line height for Arial is about 1.15 times the font size; 1.2 keeps a reserve.</summary>
    const double LineFactor = 1.2;
    /// <summary>Words wrap before the line is full: a line holds about this part of the width.</summary>
    const double WrapSlack = 1.06;

    /// <summary>The height of blocks one under the other in a column <paramref name="width"/> twips wide.</summary>
    public static int Height(IEnumerable<OpenXmlElement> blocks, int width) => blocks.Sum(b => Block(b, width));

    internal static int Block(OpenXmlElement e, int width) => e switch { Paragraph p => Para(p, width), Table t => Tbl(t), _ => 0 };

    static int Int(string? s) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;

    static int Para(Paragraph p, int width)
    {
        var pp = p.ParagraphProperties;
        var sp = pp?.SpacingBetweenLines;
        int before = Int(sp?.Before?.Value), after = Int(sp?.After?.Value);
        int exact = sp?.LineRule?.Value == LineSpacingRuleValues.Exact ? Int(sp.Line?.Value) : 0;
        int avail = Math.Max(300, width - Int(pp?.Indentation?.Left?.Value));
        double textTw = 0, maxPt = 0;
        int drawH = 0;
        bool anyText = false;
        foreach (var r in p.Descendants<Run>())
        {
            var rp = r.RunProperties;
            double pt = Int(rp?.FontSize?.Val?.Value) / 2.0;
            if (pt <= 0) pt = 10;
            bool bold = rp?.Bold != null;
            foreach (var d in r.Descendants<DW.Extent>()) drawH = Math.Max(drawH, (int)((d.Cy?.Value ?? 0) / 635));
            var text = string.Concat(r.Elements<Text>().Select(t => t.Text));
            if (text.Length > 0) { textTw += TextMeasure.Width(text, pt * 96 / 72, bold) * 15; maxPt = Math.Max(maxPt, pt); anyText = true; }
            if (r.Elements<TabChar>().Any()) textTw += 720;
        }
        if (drawH > 0) return before + after + drawH + 60;
        int lineH = exact > 0 ? exact : (int)Math.Ceiling((anyText ? maxPt : 10) * 20 * LineFactor);
        int lines = anyText ? Math.Max(1, (int)Math.Ceiling(textTw * WrapSlack / avail)) : 1;
        return before + after + lines * lineH;
    }

    static int Tbl(Table t)
    {
        var grid = t.Elements<TableGrid>().FirstOrDefault()?.Elements<GridColumn>().Select(c => Int(c.Width?.Value)).ToList() ?? [];
        int total = 0;
        foreach (var row in t.Elements<TableRow>())
        {
            int rowH = 0, col = 0;
            foreach (var cell in row.Elements<TableCell>())
            {
                var pr = cell.TableCellProperties;
                int w = Int(pr?.TableCellWidth?.Width?.Value);
                if (w == 0 && col < grid.Count) w = grid[col];
                col++;
                var m = pr?.TableCellMargin;
                int ml = Int(m?.LeftMargin?.Width?.Value), mr = Int(m?.RightMargin?.Width?.Value), mt = Int(m?.TopMargin?.Width?.Value), mb = Int(m?.BottomMargin?.Width?.Value);
                int h = cell.Elements().Where(c => c is Paragraph or Table).Sum(c => Block(c, w - ml - mr)) + mt + mb + 20;
                rowH = Math.Max(rowH, h);
            }
            total += rowH;
        }
        return total;
    }
}
