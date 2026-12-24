// The one call a document writer makes: a recording file in, the guide with its composed pictures out.
using Retrace.Engine.Recordings;

namespace Retrace.Engine.Guide;

public static class GuideFactory
{
    /// <summary>The folder of the composed pictures, under the test folder.</summary>
    public static string PictureFolder(string recordingFile) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(recordingFile)) ?? "", "screenshots", "guide");

    /// <summary>Loads the recording, builds the guide, and composes every step's picture to `screenshots/guide/step-NN.png` through <see cref="SceneRenderer.Render"/> when it is set.
    /// A step that cannot be composed (or whose renderer fails) keeps <see cref="GuideStep.Composed"/> null and uses <see cref="GuideStep.Raw"/>. Stale `step-*.png` files of earlier runs in that folder are deleted (nothing else).</summary>
    public static GuideDoc Create(string recordingFile, GuideOptions o)
    {
        var s = RecordingReader.Load(Path.GetFullPath(recordingFile));
        RecordingAnalysis.Run([s], null);
        var doc = GuideBuilder.Build(s, o);
        var folder = PictureFolder(recordingFile);
        try
        {
            if (Directory.Exists(folder))
                foreach (var f in Directory.GetFiles(folder, "step-*.png")) { try { File.Delete(f); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        foreach (var step in doc.Steps)
        {
            Scene? scene = null;
            try { scene = SceneLayout.Compose(step, o); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { step.ListActions = true; }
            if (scene == null || SceneRenderer.Render is not { } render) continue;
            try
            {
                Directory.CreateDirectory(folder);
                var file = Path.Combine(folder, $"step-{step.Number:00}.png");
                var (w, h) = render(scene, file);
                if (w > 0 && h > 0 && File.Exists(file)) step.Composed = (file, w, h);
                else step.ListActions = true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { step.ListActions = true; }
        }
        return doc;
    }
}
