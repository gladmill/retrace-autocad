namespace Retrace.Core;

// NO AutoCAD references in this file (linked into the engine test project).

/// <summary>Reading what AutoCAD's command line shows, for a regression test.</summary>
public static class CommandLineText
{
    /// <summary>The lines after the last one that holds <paramref name="marker"/>; all of them when none does (more was written since than was read).</summary>
    public static string Since(string? text, string marker)
    {
        var lines = (text ?? "").Replace("\r\n", "\n").Split('\n');
        var at = Array.FindLastIndex(lines, l => l.IndexOf(marker, StringComparison.Ordinal) >= 0);
        return string.Join("\n", lines.Skip(at + 1)).Trim('\n');
    }

    /// <summary>The text of the first AutoLISP error (<c>; error: divide by zero</c>), null when there is none. Only at the start of a line or right after a prompt
    /// (<c>Command: ; error: ...</c>): a program that echoes the words in a sentence is no error.</summary>
    public static string? LispError(string? text)
    {
        const string start = "; error:";
        foreach (var line in (text ?? "").Split('\n'))
        {
            var at = line.IndexOf(start, StringComparison.OrdinalIgnoreCase);
            if (at >= 0 && line.Substring(0, at).Trim() is var before && (before.Length == 0 || before.EndsWith(":", StringComparison.Ordinal))) return line.Substring(at + start.Length).Trim();
        }
        return null;
    }
}
