using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.Json;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Retrace.Engine.Guide;
using Retrace.Engine.Recordings;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace Retrace.Tests;

/// <summary>steps.md, steps.docx and steps.xlsx written from the assembly guide, on the example test (a plate with holes). The guide source is a static, so these tests run one at a time.</summary>
[Collection("GuideSource")]
public class GuideWritersTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("retrace-test-guidewriters").FullName;
    public void Dispose() { GuideSource.Factory = _original; try { Directory.Delete(_root, true); } catch (IOException) { } }
    readonly Func<string, GuideOptions?, GuideDoc> _original = GuideSource.Factory;

    /// <summary>A copy of the example folder with a picture for every `shot` of the recording.</summary>
    string Folder([CallerFilePath] string? here = null)
    {
        var dir = Path.Combine(_root, Guid.NewGuid().ToString("N")[..6], "Plate-with-holes");
        Directory.CreateDirectory(dir);
        var rec = Path.Combine(dir, "recording.jsonl");
        File.Copy(Path.Combine(Path.GetDirectoryName(here!)!, "GuideFixture", "example-marks.jsonl"), rec);
        foreach (var line in File.ReadLines(rec).Where(l => l.Contains("\"shot\"")))
        {
            using var d = JsonDocument.Parse(line);
            var f = d.RootElement.GetProperty("file").GetString()!;
            int w = 800, h = 500;
            if (d.RootElement.TryGetProperty("size", out var sz)) { w = sz[0].GetInt32(); h = sz[1].GetInt32(); }
            GuideSamples.Png(Path.Combine(dir, Path.GetDirectoryName(f)!), Path.GetFileName(f), w, h);
        }
        return dir;
    }

    /// <summary>A factory that builds the guide as usual and gives every step a composed picture (a plain PNG in screenshots/guide), like the plugin's renderer does.</summary>
    void ComposeLikeThePlugin()
    {
        GuideSource.Factory = (file, o) =>
        {
            var s = RecordingReader.Load(Path.GetFullPath(file));
            RecordingAnalysis.Run([s], null);
            var g = GuideBuilder.Build(s, o ?? new GuideOptions());
            var dir = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(file))!, "screenshots", "guide");
            foreach (var st in g.Steps) st.Composed = (GuideSamples.Png(dir, $"step-{st.Number:D2}.png", 600, 400), 600, 400);
            return g;
        };
    }

    static List<string> Tree(string dir) => Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(dir, f).Replace('\\', '/')).Where(f => !f.Contains("/.") && !f.StartsWith(".") && !f.EndsWith(".docx") && !f.EndsWith(".xlsx") && !f.EndsWith(".stamp")).OrderBy(f => f, StringComparer.Ordinal).ToList();

    static string Steps(string dir) => File.ReadAllText(Path.Combine(dir, "steps.md"));

    [Fact]
    public void Steps_md_has_the_overview_before_the_steps_markers_and_one_picture_per_step()
    {
        ComposeLikeThePlugin();
        var dir = Folder();
        var r = EngineRunner.WriteSteps(Path.Combine(dir, "recording.jsonl"), options: new GuideOptions());
        Assert.True(r.Success, r.Error);
        var md = Steps(dir);
        Assert.True(md.IndexOf("## Overview", StringComparison.Ordinal) is var o && o > 0 && o < md.IndexOf("## Steps", StringComparison.Ordinal));
        Assert.Contains("**You need**", md);
        Assert.Contains("**[c1]** Click **Rectangle**", md);
        Assert.Contains("Type `DRAWGRID` and press Enter", md);
        Assert.Contains("(screenshots/guide/step-01.png)", md);
        var pictures = md.Split('\n').Count(l => l.TrimStart().StartsWith("![", StringComparison.Ordinal));
        Assert.Equal(6, pictures);   // one per step (six steps)
        Assert.DoesNotContain("recorded", md, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void StepsDoc_reads_a_new_file_like_the_old_one_without_markers()
    {
        var oldDir = Folder();
        Assert.True(EngineRunner.WriteSteps(Path.Combine(oldDir, "recording.jsonl")).Success);
        var plain = StepsDoc.Load(Path.Combine(oldDir, "steps.md"));
        ComposeLikeThePlugin();
        var newDir = Folder();
        Assert.True(EngineRunner.WriteSteps(Path.Combine(newDir, "recording.jsonl"), options: new GuideOptions()).Success);
        var guided = StepsDoc.Load(Path.Combine(newDir, "steps.md"));
        Assert.Equal(plain.Name, guided.Name);
        Assert.Equal(plain.StartWith, guided.StartWith);
        Assert.Equal(plain.EndCheck, guided.EndCheck);
        Assert.Equal(plain.Steps.Select(s => (s.Number, s.Action, s.Details, s.Check, s.Where)), guided.Steps.Select(s => (s.Number, s.Action, s.Details, s.Check, s.Where)));
        Assert.Equal(plain.Rows.Select(x => (x.Label, x.Action, x.Where, x.Details, x.Expected, x.Filled)), guided.Rows.Select(x => (x.Label, x.Action, x.Where, x.Details, x.Expected, x.Filled)));
        Assert.All(plain.Rows, x => Assert.Equal("", x.Marker));
        Assert.Contains(guided.Rows, x => x.Marker == "c1");
        Assert.Contains(guided.Rows, x => x.Marker.StartsWith("i"));
        Assert.False(guided.Overview.IsEmpty);
        Assert.True(plain.Overview.IsEmpty);
        Assert.Equal(2, guided.Overview.Stages.Count);
        Assert.Contains(guided.Overview.Products, p => p[1] == "Point");
        // the rows the evidence workbook places pictures on are the same
        Assert.Equal(EvidenceRows.RowCounts(plain, plain.Steps.Count), EvidenceRows.RowCounts(guided, guided.Steps.Count));
        // each step's own row shows the composed picture
        Assert.EndsWith("step-01.png", guided.Rows.First(x => x.Label == "1").Pictures[0]);
    }

    [Fact]
    public void An_old_steps_md_with_the_recorded_wording_still_reads_the_same()
    {
        var dir = Folder();
        Assert.True(EngineRunner.WriteSteps(Path.Combine(dir, "recording.jsonl")).Success);
        var md = Steps(dir);
        var older = OlderStepsWording.ToOlder(md);
        var a = new StepsDoc(md, dir); var b = new StepsDoc(older, dir);
        Assert.Equal(a.Rows.Select(x => (x.Label, x.Action, x.Details)), b.Rows.Select(x => (x.Label, x.Action, x.Details)));
    }

    [Fact]
    public void Writing_again_with_the_same_options_changes_nothing()
    {
        ComposeLikeThePlugin();
        var dir = Folder();
        var rec = Path.Combine(dir, "recording.jsonl");
        Assert.True(EngineRunner.WriteSteps(rec, true, true, new GuideOptions()).Success);
        var md1 = Steps(dir); var tree1 = Tree(dir); var rec1 = File.ReadAllText(rec);
        Assert.True(EngineRunner.WriteSteps(rec, true, true, new GuideOptions()).Success);
        Assert.Equal(md1, Steps(dir));
        Assert.Equal(tree1, Tree(dir));
        Assert.Equal(rec1, File.ReadAllText(rec));
    }

    [Fact]
    public void Switching_all_pictures_on_and_off_works_both_ways_and_nothing_is_lost()
    {
        ComposeLikeThePlugin();
        var dir = Folder();
        var rec = Path.Combine(dir, "recording.jsonl");
        var shots = Directory.EnumerateFiles(Path.Combine(dir, "screenshots")).Count();
        Assert.True(EngineRunner.WriteSteps(rec, true, false, new GuideOptions()).Success);
        var md1 = Steps(dir);
        Assert.Equal(6, md1.Split('\n').Count(l => l.TrimStart().StartsWith("![", StringComparison.Ordinal)));
        var tree1 = Tree(dir);
        Assert.True(Directory.Exists(Path.Combine(dir, "screenshots", "unused")));
        var kept = Directory.EnumerateFiles(Path.Combine(dir, "screenshots"), "*", SearchOption.AllDirectories).Count(f => !Path.GetRelativePath(dir, f).Replace('\\', '/').StartsWith("screenshots/guide/"));
        Assert.Equal(shots, kept);   // every picture of the recording is still there

        Assert.True(EngineRunner.WriteSteps(rec, true, false, new GuideOptions { AllPictures = true }).Success);
        var md2 = Steps(dir);
        Assert.True(md2.Split('\n').Count(l => l.TrimStart().StartsWith("![", StringComparison.Ordinal)) >= shots);
        Assert.False(Directory.Exists(Path.Combine(dir, "screenshots", "unused")) && Directory.EnumerateFiles(Path.Combine(dir, "screenshots", "unused")).Any());
        Assert.True(EngineRunner.WriteSteps(rec, true, false, new GuideOptions { AllPictures = true }).Success);
        Assert.Equal(md2, Steps(dir));   // twice: nothing changes

        Assert.True(EngineRunner.WriteSteps(rec, true, false, new GuideOptions()).Success);
        Assert.Equal(md1, Steps(dir));
        Assert.Equal(tree1, Tree(dir));
    }

    [Fact]
    public void The_word_document_is_the_guide_and_is_valid_and_has_no_product_name()
    {
        ComposeLikeThePlugin();
        var dir = Folder();
        var r = EngineRunner.WriteSteps(Path.Combine(dir, "recording.jsonl"), true, true, new GuideOptions());
        Assert.True(r.Success, r.Error);
        Assert.Empty(r.Warnings);
        var docx = Path.Combine(dir, "steps.docx");
        using (var pkg = WordprocessingDocument.Open(docx, false))
            Assert.Empty(new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Office2019).Validate(pkg).Select(e => e.Description));
        Assert.Contains("It should look like this", DocNameGuard.AllXml(docx));
        DocNameGuard.AssertNoName(docx);
        DocNameGuard.AssertNoName(Path.Combine(dir, "steps.xlsx"));
    }

    [Fact]
    public void Excel_has_the_overview_second_markers_and_the_composed_picture_in_the_first_row()
    {
        ComposeLikeThePlugin();
        var dir = Folder();
        Assert.True(EngineRunner.WriteSteps(Path.Combine(dir, "recording.jsonl"), false, true, new GuideOptions()).Success);
        using var xl = SpreadsheetDocument.Open(Path.Combine(dir, "steps.xlsx"), false);
        var sheets = xl.WorkbookPart!.Workbook!.Sheets!.Elements<S.Sheet>().Select(s => s.Name!.Value).ToList();
        Assert.Equal(["Steps", "Overview", "Info"], sheets);
        Assert.Empty(new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Office2019).Validate(xl).Select(e => e.Description));
        var steps = (WorksheetPart)xl.WorkbookPart.GetPartById(xl.WorkbookPart.Workbook!.Sheets!.Elements<S.Sheet>().First().Id!);
        var text = string.Join("|", steps.Worksheet.Descendants<S.InlineString>().Select(i => i.Text?.Text));
        Assert.Contains("[c1] Click Rectangle", text);
        Assert.Contains("[i", text);
        Assert.NotNull(steps.DrawingsPart);
        var over = (WorksheetPart)xl.WorkbookPart.GetPartById(xl.WorkbookPart.Workbook.Sheets!.Elements<S.Sheet>().ElementAt(1).Id!);
        var otext = string.Join("|", over.Worksheet.Descendants<S.InlineString>().Select(i => i.Text?.Text));
        Assert.Contains("You need", otext);
        Assert.Contains("Stage 1", otext);
    }

    [Fact]
    public void A_guide_that_cannot_be_built_gives_the_plain_documents_and_a_warning()
    {
        GuideSource.Factory = (_, _) => throw new InvalidOperationException("boom");
        var dir = Folder();
        var r = EngineRunner.WriteSteps(Path.Combine(dir, "recording.jsonl"), true, true, new GuideOptions());
        Assert.True(r.Success, r.Error);
        Assert.Contains(r.Warnings, w => w.Contains("boom"));
        var md = Steps(dir);
        Assert.DoesNotContain("## Overview", md);
        Assert.DoesNotContain("**[", md);
        Assert.True(File.Exists(Path.Combine(dir, "steps.docx")));
        Assert.DoesNotContain("It should look like this", DocNameGuard.AllXml(Path.Combine(dir, "steps.docx")));
    }

    [Fact]
    public void Look_at_the_example_md()
    {
        var o = Environment.GetEnvironmentVariable("RETRACE_GUIDE_OUT");
        if (string.IsNullOrEmpty(o)) return;
        ComposeLikeThePlugin();
        var dir = Folder();
        EngineRunner.WriteSteps(Path.Combine(dir, "recording.jsonl"), true, true, new GuideOptions());
        Directory.CreateDirectory(o);
        foreach (var f in new[] { "steps.md", "steps.docx", "steps.xlsx" }) File.Copy(Path.Combine(dir, f), Path.Combine(o, "ex-" + f), true);
    }

    [Fact]
    public void Without_a_picture_renderer_the_documents_use_the_pictures_as_they_are()
    {
        var dir = Folder();
        var r = EngineRunner.WriteSteps(Path.Combine(dir, "recording.jsonl"), true, true, new GuideOptions());
        Assert.True(r.Success, r.Error);
        Assert.Empty(r.Warnings);
        var md = Steps(dir);
        Assert.Contains("## Overview", md);
        Assert.Contains("(screenshots/step-01-click.png)", md);   // nothing composed: all the pictures, as before
        using var pkg = WordprocessingDocument.Open(Path.Combine(dir, "steps.docx"), false);
        Assert.Empty(new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Office2019).Validate(pkg).Select(e => e.Description));
    }

    static void Edit(string dir) => File.AppendAllText(Path.Combine(dir, "steps.md"), "\nA note a person added: CHECK THE TORQUE.\n");

    [Fact]
    public void Export_follows_an_edited_steps_md_with_the_plain_layout_and_says_so()
    {
        ComposeLikeThePlugin();
        var dir = Folder();
        var o = new GuideOptions();
        Assert.True(EngineRunner.WriteSteps(Path.Combine(dir, "recording.jsonl"), true, true, o).Success);
        var r0 = EngineRunner.Export(dir, true, false, null, o);
        Assert.Empty(r0.Warnings);
        Assert.Contains("It should look like this", DocNameGuard.AllXml(Path.Combine(dir, "steps.docx")));   // not edited: the guide
        Edit(dir);
        var r = EngineRunner.Export(dir, true, false, null, o);
        Assert.True(r.Success, r.Error);
        Assert.Contains(r.Warnings, w => w.Contains("steps.md was edited") && w.Contains("Write documents again"));
        var xml = DocNameGuard.AllXml(Path.Combine(dir, "steps.docx"));
        Assert.DoesNotContain("It should look like this</w:t>", xml);   // the guide's heading (the picture's alt text may say it)
        Assert.Contains("CHECK THE TORQUE", xml);
    }

    [Fact]
    public void A_steps_md_without_a_stamp_counts_as_not_edited()
    {
        ComposeLikeThePlugin();
        var dir = Folder();
        var o = new GuideOptions();
        Assert.True(EngineRunner.WriteSteps(Path.Combine(dir, "recording.jsonl"), true, false, o).Success);
        Edit(dir);
        foreach (var f in Directory.EnumerateFiles(dir, ".steps.md.*")) File.Delete(f);   // an older version's file: no stamp
        var r = EngineRunner.Export(dir, true, false, null, o);
        Assert.DoesNotContain(r.Warnings, w => w.Contains("edited"));
        Assert.Contains("It should look like this", DocNameGuard.AllXml(Path.Combine(dir, "steps.docx")));
        Assert.False(Exporter.EditedSince(Path.Combine(dir, "steps.md")));
    }

    [Fact]
    public void Writing_again_keeps_an_edited_steps_md_as_a_copy_and_only_then()
    {
        ComposeLikeThePlugin();
        var dir = Folder();
        var rec = Path.Combine(dir, "recording.jsonl");
        var o = new GuideOptions();
        Assert.True(EngineRunner.WriteSteps(rec, true, false, o).Success);
        var again0 = EngineRunner.WriteAgain(rec, true, false, o);
        Assert.DoesNotContain(again0.Warnings, w => w.Contains("edited"));
        Assert.False(File.Exists(Path.Combine(dir, "steps (edited).md")));
        Edit(dir);
        var again = EngineRunner.WriteAgain(rec, true, false, o);
        Assert.True(again.Success, again.Error);
        Assert.Contains(again.Warnings, w => w.Contains("steps (edited).md"));
        Assert.Contains("CHECK THE TORQUE", File.ReadAllText(Path.Combine(dir, "steps (edited).md")));
        Assert.DoesNotContain("CHECK THE TORQUE", Steps(dir));
        Assert.Contains("It should look like this", DocNameGuard.AllXml(Path.Combine(dir, "steps.docx")));
        var third = EngineRunner.WriteAgain(rec, true, false, o);   // the rewritten file is Retrace's again: no more copies
        Assert.DoesNotContain(third.Warnings, w => w.Contains("edited"));
        Assert.Single(Directory.EnumerateFiles(dir, "steps (edited*).md"));
    }

    [Fact]
    public void Export_of_a_folder_with_no_steps_md_writes_the_guide_with_the_options_given()
    {
        ComposeLikeThePlugin();
        var dir = Folder();
        var r = EngineRunner.Export(dir, true, true, null, new GuideOptions());
        Assert.True(r.Success, r.Error);
        Assert.Contains("## Overview", Steps(dir));
        Assert.Contains("It should look like this", DocNameGuard.AllXml(Path.Combine(dir, "steps.docx")));
    }

    [Fact]
    public void The_replay_still_counts_dialog_steps_with_markers_in_front()
    {
        var md = "1. Click **Rectangle**\n   - **[c1]** Click **OK**\n2. **[c1]** A dialog opens: **Draw grid**. x\n3. Type `X`\n   - Fill in the **Y** dialog\n   - **[i1]** Set **A** to `1`\n";
        Assert.Equal(2, Retrace.Core.ScriptRef.DialogStepNumber(md, 1));
        Assert.Equal(3, Retrace.Core.ScriptRef.DialogStepNumber(md, 2));
    }
}

[CollectionDefinition("GuideSource", DisableParallelization = true)]
public class GuideSourceCollection { }
