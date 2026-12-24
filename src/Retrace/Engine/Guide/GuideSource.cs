// Where the writers get their GuideDoc from: the recording of a test folder, built by GuideBuilder (and composed pictures by the plugin's renderer when it is there).
using Retrace.Engine.Recordings;

namespace Retrace.Engine.Guide;

public static class GuideSource
{
    /// <summary>Builds the guide for a recording file. Null (with a warning) when it cannot be built: the writers then write the plain document. Replaceable (the plugin sets the factory that also composes pictures).</summary>
    public static Func<string, GuideOptions?, GuideDoc> Factory { get; set; } = (file, o) => GuideFactory.Create(file, o ?? new GuideOptions());

    public static GuideDoc? Create(string recordingFile, GuideOptions? options, List<string> warnings)
    {
        try { return Factory(recordingFile, options); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            warnings.Add($"the picture-first document could not be built ({ex.GetType().Name}: {ex.Message}); the plain document was written");
            return null;
        }
    }

    /// <summary>The same guide with every picture path passed through <paramref name="map"/> (after the pictures were renamed or moved).</summary>
    public static void Remap(GuideDoc g, Func<string, string> map)
    {
        if (g.Finished != null) g.Finished = g.Finished with { File = map(g.Finished.File) };
        foreach (var st in g.Stages)
        {
            if (st.Picture != null) st.Picture = st.Picture with { File = map(st.Picture.File) };
            foreach (var s in st.Steps)
            {
                for (int i = 0; i < s.Raw.Count; i++) s.Raw[i] = map(s.Raw[i]);
                for (int i = 0; i < s.All.Count; i++) s.All[i] = (map(s.All[i].File), s.All[i].Caption);
            }
        }
    }
}
