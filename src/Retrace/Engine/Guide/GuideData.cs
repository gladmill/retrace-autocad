// What GuideBuilder knows about a step beyond the public model: where its pictures are, which mark belongs to which action. SceneLayout reads it (GuideBuilder.DataOf); the writers need not.
using System.Runtime.CompilerServices;
using System.Text.Json;
using Retrace.Core;
using Retrace.Engine.Recordings;

namespace Retrace.Engine.Guide;

/// <summary>A picture of a step as the recording has it.</summary>
/// <param name="Where">start (the step's own pictures), end, answer, dialog, click, pick, palette</param>
public sealed record StepPic(string File, string What, long N, long T, long For, ShotInfo? Info, string Where)
{
    public bool IsWindow => What is "window" or "" or "check" or "full";
    /// <summary>A picture of a dialog or palette only (not the whole window).</summary>
    public bool IsClose => What is "dialog" or "dialog-after" or "palette" or "dialog-click";
}

/// <summary>A dialog (or a nested one) a step shows, with its pictures.</summary>
public sealed class DialogData
{
    public RecordingStep Dlg { get; init; } = null!;
    public string Title { get; init; } = "";
    public long[] Ns { get; init; } = Array.Empty<long>();
    public List<StepPic> Pics { get; } = new();
    /// <summary>The picture of the dialog to show: filled in when there is one, else the last click's, else as it opened.</summary>
    public StepPic? Shown => Pics.LastOrDefault(p => p.What == "dialog-after") ?? Pics.LastOrDefault(p => p.Where == "click" && p.Info != null) ?? Pics.FirstOrDefault(p => p.Where == "dialog") ?? Pics.FirstOrDefault();
}

/// <summary>One action with what the layout needs: its events, its subject, its world point, and the mark that gives it a place.</summary>
public sealed class ActionData
{
    public char Marker { get; set; }
    public string Text { get; set; } = "";
    public string? Value { get; set; }
    public long[] Ns { get; set; } = Array.Empty<long>();
    public string? Key { get; set; }
    public string? Subject { get; set; }
    public (double X, double Y)? World { get; set; }
    /// <summary>In a dialog or palette: the value sits beside a field of that picture, not in the row.</summary>
    public DialogData? Dialog { get; set; }
    /// <summary>A control of a palette's picture (a palette step's own values and click).</summary>
    public bool OfPalette { get; set; }
    /// <summary>A ribbon click: its place is on the click picture.</summary>
    public bool OfRibbon { get; set; }
    /// <summary>For the caption: pick | corner | fill | lead | enter | select | key | choose | click | other; null = adds no words.</summary>
    public string? PhraseKind { get; set; }
    public string? Phrase { get; set; }
    /// <summary>The marks that say where this action is, each with the picture it is in (several pictures may show it; the layout takes the one that fits its picture).</summary>
    public List<(ShotMark Mark, StepPic Pic)> Marks { get; } = new();
    public GuideAction? Action { get; set; }
}

/// <summary>What a step made or changed, for the result bubble.</summary>
public sealed class ResultData
{
    public string What { get; init; } = "new";
    public string Text { get; init; } = "";
    public ShotMark? Mark { get; init; }
    public StepPic? MarkPic { get; init; }
}

public sealed class StepData
{
    public RecordingStep Step { get; init; } = null!;
    public List<ActionData> Actions { get; } = new();
    public List<StepPic> Pics { get; } = new();
    public List<DialogData> Dialogs { get; } = new();
    public List<ResultData> Results { get; } = new();
    public List<ObjectChange> Objects { get; } = new();
    public List<string> Notes { get; } = new();
    /// <summary>Result marks (`r`) of the step's pictures.</summary>
    public List<(ShotMark Mark, StepPic Pic)> ResultMarks { get; } = new();
    /// <summary>Result marks that say a palette opened (`what` "opened"): never a change of the drawing.</summary>
    public List<(ShotMark Mark, StepPic Pic)> OpenedMarks { get; } = new();
    /// <summary>Marks of the pictures that matched no action (entity marks of a window selection, ...).</summary>
    public List<(ShotMark Mark, StepPic Pic)> LooseMarks { get; } = new();
    /// <summary>The picture before the step changed anything, null when there is none that can be compared.</summary>
    public StepPic? Before { get; set; }
    /// <summary>The previous numbered step's last picture of the window (a fallback for <see cref="Before"/>).</summary>
    public StepPic? PreviousEnd { get; set; }
    public string Command { get; set; } = "";
    /// <summary>Marks that belong to no action of the step (kept to place nothing, but known).</summary>
    public int UnplacedMarks { get; set; }
    /// <summary>A check step: the picture and its info.</summary>
    public StepPic? CheckPic { get; set; }
    /// <summary>A check step: the part of its picture worth showing (what the steps up to it made), null = the whole drawing area.</summary>
    public PxRect? CheckCrop { get; set; }
    /// <summary>The recording's zoom option chose the view on purpose: the whole area of the picture is shown, never a crop of it.</summary>
    public bool RespectZoom { get; set; }
}

/// <summary>Indexes of a session's events used to tell which event a number (`n`) or a time (`t`) is.</summary>
public sealed class EventIndex
{
    readonly Dictionary<(string, long), List<long>> byTypeT = new();
    readonly List<RecordingEvent> evs;
    public Dictionary<long, RecordingEvent> ByN { get; } = new();

    public EventIndex(RecordingSession s)
    {
        evs = s.Events;
        foreach (var e in evs)
        {
            if (e.N is not { } n) continue;
            ByN[n] = e;
            var k = (e.Type, e.T);
            if (!byTypeT.TryGetValue(k, out var l)) byTypeT[k] = l = new List<long>();
            l.Add(n);
        }
    }

    public long[] Ns(string type, long t) => byTypeT.TryGetValue((type, t), out var l) ? l.ToArray() : Array.Empty<long>();

    /// <summary>The numbers of a dialog's events: its `modal_enter` at <paramref name="enterT"/> and what follows until the next dialog opens (`modal_title`, `modal_alias`, `dialog_values`).</summary>
    public long[] DialogNs(long enterT)
    {
        var r = new List<long>();
        int i = evs.FindIndex(e => e.Type == "modal_enter" && e.T == enterT);
        if (i < 0) return r.ToArray();
        if (evs[i].N is { } n0) r.Add(n0);
        for (int k = i + 1; k < evs.Count && evs[k].Type != "modal_enter"; k++)
            if (evs[k].Type is "modal_title" or "modal_alias" or "dialog_values" && evs[k].N is { } n) r.Add(n);
        return r.ToArray();
    }

    /// <summary>The `fields` array of the first event of a type at a time (dialog_values, dialog_click, palette_values, context_menu), or null.</summary>
    public JsonElement? FieldsAt(string type, long t)
    {
        foreach (var n in Ns(type, t))
            if (ByN[n].Raw.TryGetProperty("fields", out var f) && f.ValueKind == JsonValueKind.Array) return f;
        return null;
    }
}
