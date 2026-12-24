# scene-harness

Draws the composed step pictures of the test document (`Scene`, see `src/Retrace/Engine/Guide/Scene.cs`) with the plugin's own renderer
(`src/Retrace/AutoCad/SceneRender.cs`), outside AutoCAD. A development tool: not part of `Retrace.sln`, not in the bundle.
It needs Windows (WPF) and the .NET 8 SDK or newer, and links only the contract files and the renderer (no Autodesk types).

```
dotnet build -c Release
bin\Release\net8.0-windows\SceneHarness.exe samples <folder with the example's screenshots> <out folder>
bin\Release\net8.0-windows\SceneHarness.exe json scene.json out.png
```

`samples` draws the example's scenes at the positions of the approved mock-up, a copy of them on a light drawing background (`light\`, colours inverted) and the
robustness cases (an op that cannot be drawn is skipped; a scene with nothing drawable throws). The scene file format is described above `SceneJson` in `Program.cs`.
