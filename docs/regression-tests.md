# Regression tests in code (`Retrace.Testing`)

A recording can be run from your own AutoCAD add-in, with code that checks what the add-in did. One click on a ribbon button (or one command) runs all your tests unattended and shows which passed. `Retrace.dll` holds the public classes; the tests run through the same engine as [test suites](suite.md), so each has a drawing of its own that is closed without saving, a step timeout and a result file, and one summary is written at the end.

`samples/Retrace.RegressionSample` is a complete add-in with these tests, for commands with badly behaved message boxes.

## Setting up

Install `Retrace.bundle` on the machine, and refer to its dll from your project without copying it:

```xml
<Reference Include="Retrace">
  <HintPath>$(AppData)\Autodesk\ApplicationPlugins\Retrace.bundle\Contents\2026\Retrace.dll</HintPath>
  <Private>false</Private>
</Reference>
```

Use `Contents\2024\Retrace.dll` for an add-in for AutoCAD 2024. AutoCAD loads `Retrace.dll` itself at start; without the bundle your test code cannot load, so keep the tests in a dll of their own and not in the add-in you ship.

## A test

Record it first (`RETRACERECORD`, press Checkpoint at each result worth checking). Then:

```csharp
using Retrace.Core;
using Retrace.Testing;

class AddPart : RegressionTest
{
    public AddPart() : base(@"C:\tests\add-part")          // the test folder, or its recording.jsonl
    {
        RequiredCheckpoints.Add("after add");
        Alerts.Expect("Part * saved");                     // must come up; OK is pressed
        Alerts.Allow("Layer * already exists");            // may come up
        Alerts.Fail("*error*");                            // must not
    }

    protected override void OnCheckpoint(RegressionContext c, string name) =>
        c.Equal(1, c.CountInModelSpace("INSERT"), "parts in the drawing");
}

public class App : IExtensionApplication
{
    public void Initialize() => RegressionRunner.AddButton("My tests", "Parts", "Run tests", () => new RegressionTest[] { new AddPart() });
    public void Terminate() { }
}
```

`RegressionRunner.Run(...)` does the same from a command (`CommandFlags.Session`), and `TryRun(...)` hands the summary to your code. A recording needs no code at all: `new RegressionTest(@"C:\tests\add-part")` compares the drawing with its checkpoints.

| Override | Called |
|---|---|
| `Arrange` | before the first step |
| `OnStep` | after each step, once AutoCAD is quiet |
| `OnCheckpoint` | at each checkpoint, by name |
| `Assert` | after the last step |
| `Cleanup` | at the end, however the test ended |
| `OnUnexpectedAlert` | for a message box nobody knows; the default fails the test |

They run on AutoCAD's main thread with the drawing locked. An exception fails the test.

| Property | |
|---|---|
| `StartDrawing` | Start in a temporary copy of this drawing. |
| `OnlyButton` | Run one ribbon button of the recording (its id), with the dialogs and checkpoints right after it. |
| `Values["Quantity"] = "12"` | Another value for a dialog or palette field, by its label. |
| `CompareDrawing` | Compare with the drawing state in the recording. Off by default with `OnlyButton` or `Values`: the drawing is then meant to differ, and only your own checks verify something. |
| `RibbonClicks` | `Run` (default) runs the button; `Mouse` moves the mouse to it and clicks, which needs an unlocked desktop. |
| `StepTimeout` | Instead of the setting `suiteStepTimeoutSeconds`. |
| `UnchangedVariables` | System variables the test must leave alone. One that changed fails the test and is put back. |
| `FailOnLispError` | On by default, see below. |
| `CloseDialogWith(...)` | Names the button of a dialog whose closing press is missing in the recording. |

A test that asks for something its recording does not have (a checkpoint, a field, a button) does not start: `NOT-RUN`, with the reason.

## Ribbon buttons

The button itself is run, on the tab that was showing when it was recorded. A button that is missing, disabled or on a hidden tab, or that starts no command where the recording has one, fails the test. Its macro is not typed instead, which an ordinary replay would do. One exception, in mode `Run`: input that cannot be given to a running command (an object pick) needs the typed macro, and the result says so. `RunOnly` and `Mouse` fail there.

## Message boxes

A box is found by listing AutoCAD's windows, so it does not matter whether it is behind the AutoCAD window, off the screen, shown by another thread, or not announced by AutoCAD.

1. A `Fail` rule ends the test.
2. A box the recording has at this point, with the same title and text, is answered as recorded. With another text it is not the same box: "Part saved" and "Part not found" both have the title "AutoCAD Message".
3. An `Expect` or `Allow` rule presses its button. Patterns match the whole text or the whole title: `*` is any text, `?` one character.
4. Anything else goes to `OnUnexpectedAlert`.

A box that fails a test is in the result with its text and a picture. It is then closed with Cancel, Close or its only button. A box with nothing but choices (Yes / No) is left open, because either answer could do something: the run stops there.

## LISP

A line `; error: ...` on the command line, or a cancelled routine, fails the test (`FailOnLispError`). A routine with an `*error*` function of its own prints what it likes: look for that in `RegressionContext.CommandLine`, the command-line text since the last step.

## Limits

- Tried in AutoCAD 2026. The AutoCAD 2024 build compiles and was not run.
- A frozen AutoCAD cannot be helped from inside: Retrace runs on the same thread. The run then never ends.
- Only boxes made of Windows texts and buttons are read as message boxes. A task dialog (command links, "Do not show again") or a WPF window is an ordinary dialog: the recording has to have it.
- A message box without an owner window is not announced by AutoCAD, so a recording has no step for it. Name it with a rule.
- The LISP error text is recognized in an English AutoCAD.
- With `SDI` = 1 the first step of a test can lose the first word it runs, when the button sends its text without a leading Esc or runs a LISP with a `(command ...)` call ("unknown command", or no command at all). Every Retrace replay has this, not only these tests. Use `SDI` = 0 for them, or start the button's text with Esc (`^C^C`).
- A test needs a recording.
