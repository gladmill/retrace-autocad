// GuideHarness <test folder> [<test folder> ...] [--all-pictures] [--markers ciper] [--no-overview]: steps.md, steps.docx and steps.xlsx of each folder, written as the plugin writes them.
using Retrace.Engine;
using Retrace.Engine.Guide;

SceneRenderer.Render = Retrace.AutoCad.SceneRender.Render;
var o = new GuideOptions();
var folders = new List<string>();
for (int i = 0; i < args.Length; i++)
    switch (args[i])
    {
        case "--all-pictures": o = o with { AllPictures = true }; break;
        case "--no-overview": o = o with { Overview = false }; break;
        case "--markers": o = o with { PictureMarkers = args[++i] }; break;
        default: folders.Add(args[i]); break;
    }
int bad = 0;
foreach (var f in folders)
{
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var r = EngineRunner.WriteSteps(Path.Combine(f, "recording.jsonl"), true, true, o);
    if (!r.Success) bad++;
    Console.WriteLine($"{(r.Success ? "ok  " : "FAIL")} {sw.ElapsedMilliseconds,6} ms  {f}");
    foreach (var l in r.Warnings.Concat(r.Error is { } e ? [e] : [])) Console.WriteLine("       " + l);
}
return bad;
