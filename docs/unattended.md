# Tests that run without help

What a test run (`RETRACERUN`, `-RETRACESUITE`, a regression test) does itself, how it checks each step, and what it says when a step went wrong. Nothing here needs a change in the recording.

## Inserting a drawing

AutoCAD's own insert (`INSERT` with the Blocks palette, `CLASSICINSERT`, `-INSERT`) is not replayed click by click: the run inserts the same file at the same place, with the same scale, angle and attribute values, and shows neither the palette nor the file dialog. The test document still describes the dialog.

- The drawing is read **from the path it had when you made the test**. It is not copied into the test folder. If it is not there, the run stops: `the drawing to insert is not there: C:\parts\bracket.dwg`.
- If the file changed, the changed file is inserted.
- An insert typed at the command line with the block's name is typed again, as before.
- A test made with 0.6.29 or earlier does not hold everything. The run takes the file from the dialog or the palette and the point from the command. When the scale is not known either, it takes 1 (angle 0) and the step gets the status `unverified`.
- There is no need to turn `FILEDIA` off in a test.

## Saving

`QSAVE`, `SAVEAS` or `SAVE` that asked for a name saves under that name in `%TEMP%\retrace-saves\<time>\`, without the dialog. Your own file is never written. When a later step inserts or opens the file the test saved, it gets the one this run saved. The same with `SDI` 0 and 1. Retrace does not delete these files. A save as `.dxf`, `.dwt` or `.dws` still opens its dialog, which the run fills in.

## Selecting objects

An object that a test makes gets another handle in every run. So:

| The object | How the run selects it |
|---|---|
| was in the drawing when the test started | by its handle |
| was made by an earlier step, which made as many objects of that kind as in the recording | by the handle of the object made in its place ("the 2nd circle step 4 made") |
| anything else | by the clicks of the recording, in the view they were made in |

A LISP routine that asks for objects (`ssget`, `entsel`) takes no handles from outside: AutoCAD selects nothing. There the run always clicks. When the recording has no clicks, or the objects are not where they were clicked, it selects them before the routine starts and answers `P` (previous); that works for the first selection of a routine.

A run never selects only some of the objects. When it cannot select all of them, it stops before the step.

## What is checked, and the status of a step

After a step the run compares:

- **a selection:** how many objects, and of which kinds;
- **an insert:** the block, its place, scale and angle;
- **a save:** that the file is there.

A difference ends the run at that step with `FAIL`. Later steps would work on the wrong objects.

| `status` | Meaning |
|---|---|
| `ok` | the step ran; an insert, a save or a selection did what it did in the recording |
| `unverified` | the step ran, but Retrace could not check it, or had to assume something (`message` says what). It does not change the verdict |
| `failed` | the step did not do what it did in the recording |

This does not check what a command writes into a file or shows in a window. A command that makes a report gets a check of its own in a [regression test](regression-tests.md).

## The first thing that went wrong

`firstFailure` is near the top of every result that is not `PASS`:

```json
"verdict": "FAIL",
"firstFailure": {
  "step": 21,
  "title": "Click Tools > Output > Part Report",
  "reason": "selected nothing, expected 3 CIRCLE: AutoCAD still asks for objects (3 CIRCLE by clicks (a LISP prompt takes no handles))"
}
```

## Where this does not apply

- `RETRACEREPLAY` and `RETRACESTEP` work in your own drawing: AutoCAD's insert and save dialogs are left to you. Selections work as above; in Step mode a difference is a warning.
- A training document run (`RETRACETDOC`) shows the dialogs, because its pictures are about them. Only a block from the Blocks palette is inserted by the run itself, as in a test.
- Dialogs of add-ins, their file dialogs too, are part of what you test: they open and are filled in. A file that was clicked in the list is given with its folder. An add-in's save dialog writes to the path of the recording: Retrace cannot redirect it.
