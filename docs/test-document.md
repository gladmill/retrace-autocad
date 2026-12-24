# The test document

Retrace writes every recorded test as a document that works like an assembly guide: one big picture for each step, with markers on it that say what to click, type or pick.
The same guide comes as `steps.md` (plain text), `steps.docx` (Word, to print or read) and `steps.xlsx` (Excel, to sign off).
This page says what is in it, how to shape it and what it cannot do.

## What the Word document looks like

The page is US Letter, landscape.

- **Overview page.** The test's name, the finished drawing, a box "You need" (the AutoCAD release, the start drawing, commands that are not AutoCAD's own, files the test opens), a table "You get" (how many objects of which type on which layer, and the steps that made them), the legend of the markers, and the stages. Each stage has a small picture and the list of its steps. A step in the list is a link to its page.
- **Step pages.** Two steps side by side. Each has its big number, a "Use" box (the commands, names and values the step uses), the picture, one bold sentence ("Type DRAWGRID, fill in the dialog, then pick the lower-left point.") and a grey line of details (where the control is, exact coordinates).
  A line at the top shows the stage and the steps as numbered dots, the steps on this page dark. With more than 12 steps it says "Step 14 of 120" instead.
- **Check pages.** "It should look like this", a large picture, the name of the check, what the drawing holds, and boxes Pass and Fail. With up to five checks in a test each check has a page. With more, two checks that follow each other share a page. A check between two steps has its own page.
- **The end.** A box with Overall, Tester and Date, under the last page.

![A step: a typed command, a dialog with its values, a click, a picked point and what the step made](pictures/guide-step-markers.png)

If a step has more actions than fit as bubbles on the picture, or an action has no place on it, the actions are also listed under the picture, each with its marker, its text and its value. A list that is too long for the page gets pages of its own.
A step that Retrace could not draw a picture for (see Limits) shows the clean pictures of the step, and always lists the actions.

With the setting `allPictures` the other pictures taken during a step follow on pages of their own, small, each with a caption.
With `overviewPage` off there is no overview page, and the legend of the markers is a line on top of the first step page.

The Word file has no fields, no page numbers and no table of contents field, so Word never asks to update anything.
`steps.md` and `steps.xlsx` hold the same content: an overview (Excel: the sheet "Overview", after the sheet "Steps"), each action with its marker in front (`[c1] Click Rectangle`), and the step's picture.

## The five markers

Every marker is a coloured bubble with its letter, so it still reads in black and white.

| Marker | Colour | Means |
|---|---|---|
| `c` | blue | click a control (ribbon button, dialog button, palette item, status bar item, menu item) |
| `i` | orange | type or choose a value (a field, a prompt answer, the command you type). A bare Enter or Esc is an `i` too |
| `p` | green | pick a point in the drawing |
| `e` | purple | select an object that is already there |
| `r` | teal | what the step made or changed ("12 points", "1 text") |

The number after the letter counts the actions of one step, in the order they were done: `c1`, `p2`, `p3`. Results (`r`) have no number.
An Enter that ends a selection or an input is part of that action ("then press Enter"). New things are drawn bright, older things pale.
The steps in `steps.md` and Excel carry the same labels, so a person can follow the text and the picture together.

![A step with a typed label, a picked point and the new text](pictures/guide-step-text.png)

## Stages: name your checkpoints

A stage is the steps up to and including a checkpoint. The stage is named after the checkpoint. A checkpoint you did not name gets the commands of the stage as its name ("Rectangle, DRAWGRID"). A test with no checkpoint is one stage with no title.
Open the Checkpoints window (`RETRACECHECKPOINTS`, or it opens when you stop a recording) and give each checkpoint a short name: "plate and holes" reads better than "checkpoint1_draw_grid_button_ok". Saving the names writes the documents again.

## Settings

All are in the Settings window, group "Test document", and in `settings.json`. See the [README](../README.md#settings) for the full table.

| Setting | Default | What it does |
|---|---|---|
| `markers` | `ciper` | Which markers are drawn on the pictures (letters; `none` for no markers). The text always keeps its markers. |
| `overviewPage` | `true` | The overview page. |
| `allPictures` | `false` | Also show every picture taken during the step. |
| `exportDocx` | `false` | Also write `steps.docx` when a recording stops. |
| `exportXlsx` | `false` | Also write `steps.xlsx` when a recording stops. |

The pictures are saved clean while you record: nothing is drawn into them. The markers are drawn when a document is written. So you can change `markers`, `overviewPage` or `allPictures` later and write the documents again: nothing is lost.
Settings made with 0.6.28 or older keep working: `testDocArrows` and `drawingClickArrows` are read once and turned into `markers`, and never written again.

## Write documents again

Open test (`RETRACEOPEN`), pick a test, click "Write documents again". Retrace writes `steps.md`, and `steps.docx` and `steps.xlsx` when they exist or the settings ask for them, with the current settings.
A Word or Excel file that a person changed after Retrace wrote it (results filled in) is kept, and a warning says so. In code: `EngineRunner.WriteAgain(recording, docx, xlsx, options)`.

Pictures that a document does not show move to `screenshots\unused`. When a later run shows them (for example with `allPictures`), they come back under their step names. Writing twice with the same settings changes nothing.

## Zoom options and the pictures

Two settings change the view of model space while you record and when a test is replayed (README: `recordZoom`, `postTestZoom`).

- `lastEntity` zooms to the newest object the step made and fills the view with it.
- `lastEntity:NN` (NN is 10, 20, 30, 40, 50, 75, 80, 90 or 100) centres on that object and shows NN % of the width and height of the drawing's extents. If the object is larger, the window grows until the object is whole. So the object is seen in the context of the drawing.
- `extents` shows the whole drawing. `none` leaves the view alone.

With `recordZoom` set to anything but `none`, the picture of the step shows the whole view as it was zoomed, not a crop around the new object.

![A step recorded with lastEntity:40: the new circle in the context of the drawing](pictures/guide-step-zoom40.png)

The zoom is a view change, not a command. It is not a step and does not change a verdict. See the README for how it behaves in layouts and when it is skipped.

## Older recordings

A recording made before 0.6.29 has no marks and no object lists.

- The documents still work: steps, text and the Pass / Fail boxes are the same.
- The actions are listed as text, with no bubbles on the pictures. "You get" is worked out from the start and the end of the drawing, without the steps, and there are no `r` markers.
- The pictures are the ones taken then. They already have the old green frames and arrows in them. Retrace cannot take them out.
- Stages, the overview and the new layout are made from what the recording holds. The finished picture is the last picture of the test.
- Write the documents again to get the new look. Nothing in the recording changes.

## Limits

- **A marker is left out when its place is not certain.** This is a layout with a floating viewport active, a perspective view, a view that changed since the click, a box outside the picture, an unreadable view. Retrace never draws a wrong box.
- More than 60 new or changed objects in a step get one box around all, with no names. More than 5000 changed objects: only the counts. More than 20000: no list.
- Erased objects get no `r` marker. An object that the step changed before the picture was taken has no `e` marker.
- Fields of a dialog or palette get an `i` marker only for Win32, WinForms, WPF and .NET palettes that Retrace reads. Other controls are in the action list.
- The composed pictures are drawn by the plugin (Windows, WPF). Where there is no renderer (unit tests, other machines) the documents use the clean pictures and list the actions.
- The Word file is only checked against the file format, not opened in Word by the tests. If Word shows a page break in a strange place, tell us which page.
- If the guide cannot be built for any reason, Retrace writes the plain document of 0.6.28 and says so in a warning.

## Where the files are

Each test has a folder under `C:\temp\retrace\tests\`.

```
recording.jsonl              the recording
steps.md                     the guide as text (overview, steps, result)
steps.docx, steps.xlsx       optional Word and Excel versions
screenshots\step-02-end.png  clean pictures, named after the step that shows them
screenshots\guide\step-02.png   the composed picture of each step; rewritten each time
screenshots\unused\          clean pictures the documents do not show now
```

See [recording-format.md](recording-format.md) for the fields behind the marks.
