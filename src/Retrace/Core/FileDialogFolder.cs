using System.Text.RegularExpressions;

namespace Retrace.Core;

// NO AutoCAD references in this file (linked into the engine test project).

/// <summary>The folder of a file dialog: read from what the dialog shows, and used by the replay to give the file name with its folder.</summary>
public static class FileDialogFolder
{
    static readonly Regex Path = Rx.Create(@"([A-Za-z]:\\|\\\\[^\\]).*$", RegexOptions.CultureInvariant);
    static readonly Regex Drive = Rx.Create(@"\(([A-Za-z]:)\)\s*$", RegexOptions.CultureInvariant);

    /// <summary>"Address: C:\parts" (any language) or a plain path; null when it names no folder ("Address: This PC").</summary>
    public static string? FromAddress(string? text) => text != null && Path.Match(text) is { Success: true } m ? m.Value.TrimEnd() : null;

    /// <summary>"Desktop", "This PC", "Windows (C:)", "temp", "parts": C:\temp\parts; null when no drive is on the way (a network place, a library).</summary>
    public static string? FromWay(IReadOnlyList<string> way)
    {
        for (int i = way.Count - 1; i >= 0; i--)
            if (Drive.Match(way[i]) is { Success: true } d)
                return way.Skip(i + 1).Any(p => p.Length == 0 || p.Contains('\\')) ? null : d.Groups[1].Value + "\\" + string.Join("\\", way.Skip(i + 1));
        return null;
    }

    // the file name box: the Windows dialog (open: 1148; save: the first box, which has no id of its own), AutoCAD's own (13006), the classic one (1152)
    static bool IsNameBox(FieldChange v) => v.Kind is "combo" or "comboex" or "edit" && v.Key is "id:1148" or "id:13006" or "id:1152" or "id:1001" or "label:#0#1";

    /// <summary>The values a replay gives a file dialog: the file with its folder, and nothing for the boxes that only change the folder (the tree, the list, Look in). Any other dialog stays as it is.</summary>
    public static void Prepare(Step dialog)
    {
        var folder = dialog.Folder;
        bool isFile = folder != null || (dialog.Values ?? new()).Concat(dialog.FieldState).Any(v => v.Key == "id:1148");
        if (!isFile) return;
        // the tree of folders, the list of files, Look in: they only led to the file
        static bool Way(FieldChange v) => (v.Kind == "tree" && v.Key == "id:100") || (v.Kind == ListSelection.Kind && v.Key == "id:1") || v.Key is "id:1137" or "id:13000" or "id:13001";
        dialog.Values?.RemoveAll(v => Way(v));
        dialog.FieldState = dialog.FieldState.Where(v => !Way(v)).ToList();
        if (folder == null || dialog.Values == null) return;
        for (int i = 0; i < dialog.Values.Count; i++)
        {
            var v = dialog.Values[i];
            var name = (v.After ?? "").Trim();
            // several files are given as "a.dwg" "b.dwg": only in the folder that is showing
            if (!IsNameBox(v) || name.Length == 0 || name.IndexOfAny(new[] { '\\', '/', ':', '"' }) >= 0) continue;
            dialog.Values[i] = v with { After = folder.TrimEnd('\\') + "\\" + name };
        }
    }
}
