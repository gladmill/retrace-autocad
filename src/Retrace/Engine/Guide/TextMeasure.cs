// Text widths for the layout, from the repo's font metrics (FontMetricsData, made by tools/gen_font_metrics.py). The pictures use a sans-serif face; Arial's table stands for it.
using Retrace.Engine.Util;

namespace Retrace.Engine.Guide;

public static class TextMeasure
{
    static readonly Dictionary<int, TextFont> Fonts = new();

    static TextFont FontFor(double px)
    {
        int key = (int)Math.Round(px);
        lock (Fonts)
        {
            if (!Fonts.TryGetValue(key, out var f)) Fonts[key] = f = FontMetrics.Make("Arial", key * 72.0 / 96.0);
            return f;
        }
    }

    /// <summary>The width in scene units of <paramref name="text"/> at font size <paramref name="px"/>; bold is a little wider.</summary>
    public static double Width(string? text, double px, bool bold = false) => string.IsNullOrEmpty(text) ? 0 : FontFor(px).Width(text) * (bold ? 1.08 : 1.0);

    /// <summary>The text cut to <paramref name="maxWidth"/>, with an ellipsis; unchanged when it fits.</summary>
    public static string Fit(string? text, double px, bool bold, double maxWidth)
    {
        text ??= "";
        if (Width(text, px, bold) <= maxWidth) return text;
        const string dots = "…";
        for (int n = text.Length - 1; n > 0; n--)
        {
            var t = text[..n].TrimEnd() + dots;
            if (Width(t, px, bold) <= maxWidth) return t;
        }
        return dots;
    }
}
