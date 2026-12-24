# guide-harness

Writes `steps.md`, `steps.docx` and `steps.xlsx` of test folders the way the plugin does, outside AutoCAD, with the plugin's own picture renderer.
A development tool: not part of `Retrace.sln`, not in the bundle. It needs Windows (WPF) and the .NET 8 SDK or newer.

```
dotnet build -c Release
bin\Release\net8.0-windows\GuideHarness.exe <test folder> [<test folder> ...] [--all-pictures] [--markers ciper] [--no-overview]
```

Each folder must hold a `recording.jsonl` and its `screenshots`. The documents are written next to the recording, so work on a copy.
`--all-pictures` shows every picture of each step, `--markers` is the list of marker letters drawn (`ciper`, or none with an empty value), `--no-overview` leaves out the overview page.
The exit code is the number of folders that failed.
