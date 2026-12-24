// The test document as an assembly guide: what the writers (Word, steps.md, Excel) print and what the picture composer draws. Pure data, built from a recording by GuideBuilder.
using Retrace.Core;

namespace Retrace.Engine.Guide;

/// <summary>How the documents are written (the settings `markers`, `overviewPage`, `allPictures`).</summary>
public sealed record GuideOptions
{
    /// <summary>The marker types drawn on pictures (letters of <see cref="Markers.All"/>). The text always keeps its markers.</summary>
    public string PictureMarkers { get; init; } = Markers.All;
    public bool Overview { get; init; } = true;
    /// <summary>Every picture of the step under its composed picture.</summary>
    public bool AllPictures { get; init; }
}

public sealed class GuideDoc
{
    public string Title { get; init; } = "";
    /// <summary>"Created 2026-12-24, with AutoCAD 2026, ..." (StepWording.MetaLine).</summary>
    public string Meta { get; init; } = "";
    /// <summary>What has to be there before step 1, one line each: the AutoCAD release, the start drawing, commands that are not AutoCAD's own, files the test opens.</summary>
    public List<string> Needs { get; } = new();
    public List<GuideProduct> Products { get; } = new();
    public List<string> NewLayers { get; } = new();
    /// <summary>The picture of the drawing at the end (absolute path of a clean picture) and the part of it to show; null = none.</summary>
    public GuidePicture? Finished { get; set; }
    /// <summary>True when the test makes or changes nothing: the overview then says "How it should look at the end", not "What you will make".</summary>
    public bool MakesNothing { get; set; }
    public List<GuideStage> Stages { get; } = new();
    /// <summary>The markers that occur in the steps, for the legend.</summary>
    public string UsedMarkers { get; set; } = "";
    /// <summary>"Model space has 14 objects, 2 layers, 2 layouts" or null.</summary>
    public string? EndCheck { get; set; }
    public IEnumerable<GuideStep> Steps => Stages.SelectMany(s => s.Steps);
}

/// <summary>A row of "You get". <see cref="Change"/>: "new", "changed" or "erased". <see cref="Steps"/>: the steps that did it, empty when the recording does not say.</summary>
public sealed record GuideProduct(int Count, string Object, string Layer, string Change, IReadOnlyList<int> Steps);

public sealed class GuideStage
{
    public int Number { get; init; }
    /// <summary>The checkpoint's name when a person gave it one, else the commands of the stage ("Rectangle, DRAWGRID"); "" when the test has no checkpoints (then there is one stage and no stage headings).</summary>
    public string Title { get; init; } = "";
    /// <summary>The clean picture for the contents, or null.</summary>
    public GuidePicture? Picture { get; set; }
    public List<GuideStep> Steps { get; } = new();
}

public sealed class GuideStep
{
    /// <summary>The step number of steps.md (ScriptWriter): results, evidence files and replay messages name it.</summary>
    public int Number { get; init; }
    public bool IsCheck { get; init; }
    /// <summary>The line in the contents: "Click Rectangle", "Type DRAWGRID", "Check".</summary>
    public string Title { get; init; } = "";
    /// <summary>What the step uses, for the small box: "Rectangle", "20", "HOLES", "1 point".</summary>
    public List<string> Use { get; } = new();
    public List<GuideAction> Actions { get; } = new();
    /// <summary>One sentence under the picture: "Type DRAWGRID, fill in the dialog, then pick the lower-left point."</summary>
    public string Caption { get; init; } = "";
    /// <summary>Small print: where the control is, the exact coordinates, notes and limits.</summary>
    public string Detail { get; init; } = "";
    /// <summary>check: what a person called the checkpoint, "" for an automatic name; and what the drawing holds.</summary>
    public string CheckName { get; init; } = "";
    public string CheckState { get; init; } = "";
    /// <summary>The composed picture (absolute path, a PNG) and its size; null when it could not be composed: the writers then use <see cref="Raw"/>.</summary>
    public (string File, int Width, int Height)? Composed { get; set; }
    /// <summary>The picture to show without a composer: the step's most telling clean picture(s), at most two.</summary>
    public List<string> Raw { get; } = new();
    /// <summary>Every picture of the step in order (absolute path, caption), for <see cref="GuideOptions.AllPictures"/>.</summary>
    public List<(string File, string Caption)> All { get; } = new();
    /// <summary>The list of actions has to be printed beside the picture: more values than fit as bubbles, or marks with no place on it.</summary>
    public bool ListActions { get; set; }
}

/// <summary>One thing to do. <see cref="Order"/> counts within the step (c1, i2, p3); null for a result.</summary>
public sealed record GuideAction(char Marker, int? Order, string Text, string? Value = null, long? EventN = null, string? Key = null)
{
    public string Label => Marker + (Order?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "");
}

/// <summary>A part of a picture on disk.</summary>
public sealed record GuidePicture(string File, PxRect Crop);
