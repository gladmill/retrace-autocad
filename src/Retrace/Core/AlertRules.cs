using System.Text;

namespace Retrace.Core;

// NO AutoCAD, Win32 or WPF references in this file (linked into the engine test project). What a regression test (Retrace.Testing.RegressionTest) knows about the message boxes its commands show.

/// <summary>A message box that is open: only texts and buttons (a LISP <c>alert</c>, a <c>MessageBox</c>).</summary>
public sealed class AlertInfo
{
    public AlertInfo(string title, string text, IReadOnlyList<string> buttons) { Title = title ?? ""; Text = text ?? ""; Buttons = buttons ?? Array.Empty<string>(); }
    public string Title { get; }
    /// <summary>The texts of the box, one per line.</summary>
    public string Text { get; }
    /// <summary><see cref="Text"/> as a recording holds it (long texts are cut); null = the same.</summary>
    internal string? AsRecorded { get; init; }
    /// <summary>The captions of the buttons that can be pressed, without the ampersand.</summary>
    public IReadOnlyList<string> Buttons { get; }

    public override string ToString() => $"\"{(Title.Length == 0 ? "(untitled)" : Title)}\": {AlertRules.OneLine(Text)}";
}

/// <summary>What a test does with a message box no rule names: <see cref="Fail"/> (the default) or <see cref="Press"/>.</summary>
public sealed class AlertAction
{
    AlertAction(string? button) { Button = button; }
    /// <summary>The button to press; null = the test fails.</summary>
    public string? Button { get; }
    public static readonly AlertAction Fail = new(null);
    public static AlertAction Press(string button) => string.IsNullOrWhiteSpace(button) ? throw new ArgumentException("A button is needed.", nameof(button)) : new(button);
}

public enum AlertRuleKind { Expect, Allow, Fail }

/// <summary>One rule: a pattern (<c>*</c> any text, <c>?</c> one character, upper and lower case are the same) for the whole text or the whole title of a message box.</summary>
public sealed record AlertRule(AlertRuleKind Kind, string Pattern, string Button);

/// <summary>The message boxes a test knows. <see cref="Fail"/> wins over the other two; of those the rule added first wins.</summary>
public sealed class AlertRules
{
    readonly List<AlertRule> _rules = new();
    public IReadOnlyList<AlertRule> All => _rules;

    /// <summary>The box must come up at least once, else the test fails. <paramref name="press"/> is pressed.</summary>
    public AlertRules Expect(string pattern, string press = "OK") => Add(AlertRuleKind.Expect, pattern, press);
    /// <summary>The box may come up. <paramref name="press"/> is pressed.</summary>
    public AlertRules Allow(string pattern, string press = "OK") => Add(AlertRuleKind.Allow, pattern, press);
    /// <summary>The test fails when the box comes up, also when the recording has it.</summary>
    public AlertRules Fail(string pattern) => Add(AlertRuleKind.Fail, pattern, "");

    AlertRules Add(AlertRuleKind kind, string pattern, string press)
    {
        if (string.IsNullOrWhiteSpace(pattern)) throw new ArgumentException("A pattern is needed.", nameof(pattern));
        if (kind != AlertRuleKind.Fail && string.IsNullOrWhiteSpace(press)) throw new ArgumentException("A button is needed.", nameof(press));
        _rules.Add(new AlertRule(kind, pattern, press));
        return this;
    }

    public AlertRule? Find(AlertInfo alert) =>
        _rules.FirstOrDefault(r => r.Kind == AlertRuleKind.Fail && Matches(r.Pattern, alert)) ?? _rules.FirstOrDefault(r => r.Kind != AlertRuleKind.Fail && Matches(r.Pattern, alert));

    /// <summary>Is the open box the one a recorded dialog holds? The title must be the same, and the text; another text counts as the same box only when <paramref name="rule"/>, the rule that names the open box, names the recorded one too
    /// ("Part * saved"). A recording without texts (an old one) is told by its title.</summary>
    internal bool IsRecorded(Step dialog, AlertInfo open, AlertRule? rule) =>
        FillMatcher.TitleMatches(dialog.DialogTitle, open.Title)
        && (dialog.Texts == null || SameText(dialog.Texts, open.AsRecorded ?? open.Text) || (rule != null && Find(new AlertInfo(dialog.DialogTitle ?? "", dialog.Texts, Array.Empty<string>())) == rule));

    static bool Matches(string pattern, AlertInfo alert) => Like(OneLine(alert.Text), OneLine(pattern)) || Like(OneLine(alert.Title), OneLine(pattern));

    /// <summary>Runs of white space (a box breaks its lines where it likes) become one space.</summary>
    public static string OneLine(string? s)
    {
        var sb = new StringBuilder();
        foreach (var c in s ?? "")
            if (!char.IsWhiteSpace(c)) sb.Append(c);
            else if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
        return sb.ToString().Trim();
    }

    public static bool SameText(string? a, string? b) => string.Equals(OneLine(a), OneLine(b), StringComparison.Ordinal);

    /// <summary>Whole-text wildcard match (<c>*</c>, <c>?</c>), any case. Linear in practice: only the last <c>*</c> is ever tried again.</summary>
    public static bool Like(string text, string pattern)
    {
        int t = 0, p = 0, star = -1, mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && pattern[p] == '*') { star = p++; mark = t; }
            else if (p < pattern.Length && (pattern[p] == '?' || char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(text[t]))) { p++; t++; }
            else if (star >= 0) { p = star + 1; t = ++mark; }
            else return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }

    /// <summary>Index of the button with the caption <paramref name="name"/> (any case), -1 when there is none.</summary>
    public static int IndexOfButton(IReadOnlyList<string> buttons, string name)
    {
        for (var i = 0; i < buttons.Count; i++) if (string.Equals(buttons[i].Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    /// <summary>The button that puts a box away after the test has failed, without agreeing to anything: Cancel, else Close, else the only button. -1 when every button could be a decision (Yes / No).</summary>
    public static int SafeToClose(IReadOnlyList<string> buttons)
    {
        var i = IndexOfButton(buttons, "Cancel");
        if (i < 0) i = IndexOfButton(buttons, "Close");
        return i >= 0 ? i : buttons.Count == 1 ? 0 : -1;
    }
}
