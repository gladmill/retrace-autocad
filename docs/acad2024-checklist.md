# First run in AutoCAD 2024: checklist

The AutoCAD 2024 build (R24.3, .NET Framework 4.8) is built and tested without AutoCAD by us. A user has run the 0.6.17 build in an AutoCAD 2024 vertical product and reported that it loads from the new folder layout, that the record-start tab switch and the centred windows work there, and that the Excel links are gone (no detailed results); nothing new in 0.6.19 to 0.6.30 (the evidence pictures, the document wording, the late palette box, the removal of the word "recorded" from the documents, the `sdi` fields of the recording header and the result file, the typing after an SDI switch, the start of a test over COM under SDI, the setting `sdiDiscardChanges`, the dialog state, the live checklist of Step mode at a dialog, boxes with no label told by place, the Quick Access Toolbar buttons and the hidden Retrace tab, the `RETRACEFOLDER` form of the Tests, Captures and Docs buttons, green arrows at the clicks in the pictures of the drawing, the picks of a distance or angle, selection results left out of the steps, a LISP button as one step) has been run there.
Whoever has AutoCAD 2024 can settle that in about half an hour with the steps below. Write down what differs; "it worked" is a result too.
Close AutoCAD before each install step; use a test drawing and generic names only.

## 1. Install

1. Unzip `Retrace-<version>.zip`. Copy `Retrace.bundle` (and, if you want it, `AcadStatus.bundle`, which does not load in 2024) to `%APPDATA%\Autodesk\ApplicationPlugins\`.
2. Check the folder holds `Retrace.bundle\PackageContents.xml`, `Contents\2026\Retrace.dll` (the AutoCAD 2026 build, unused in 2024) and `Contents\2024\` with `Retrace.dll`,
   `System.Text.Json.dll` and nine more dlls. No dll sits loose in `Contents\`. If you update an older install, delete the old `Retrace.bundle` folder first (0.6.16 kept the 2026 dll in `Contents\`).
3. Either start AutoCAD 2024 once and answer its security prompt with **Load Once** or **Always Load**, or, with AutoCAD closed, run
   `powershell -NoProfile -ExecutionPolicy Bypass -File "%APPDATA%\Autodesk\ApplicationPlugins\Retrace.bundle\Contents\trust-retrace.ps1" -Folder "%APPDATA%\Autodesk\ApplicationPlugins\Retrace.bundle"`
   (it trusts the folder in every AutoCAD 2024 and 2026 profile of your Windows user).

## 2. Loads

4. Start AutoCAD 2024. Expected: no "Security - Unsigned Executable File" prompt after step 3 (or one prompt, if you skipped it), no error on the command line.
5. A **Retrace** tab appears in the ribbon, right of Home. Note any error text on the command line.
6. Run `RETRACESTATUS`. Expected: `Retrace <version>` and the folders under `C:\temp\retrace`.
7. Where to look when something is wrong: `C:\temp\retrace\retrace.log` (a line per error, with the exception; send it along). Also note whether
   `NETLOAD` of `...\Retrace.bundle\Contents\2024\Retrace.dll` works when the autoloader did not load it.

## 3. Record and write the steps

8. Click **Record** on the Retrace tab (or run `RETRACERECORD`), give it a test name.
9. Draw a `LINE` from the ribbon (two points).
10. Open any dialog that has a few fields (for example `UNITS`, or a command of your own) and change a value, then close it with OK.
11. Click a button on any docked palette (for example `DESIGNCENTER` or the tool palettes).
12. Stop with `-RETRACESTOP` (or the Stop button).
13. Open the test folder (`C:\temp\retrace\tests\<date>_<time>_<name>\`). Expected: `recording.jsonl`, `steps.md`, pictures; with Word and Excel export on (default),
    `steps.docx` and `steps.xlsx`. Open all three. Note whether the pictures are there and look right.

## 4. Replay

14. Start from a new drawing. Run `RETRACERUN` and pick the test. Expected: it replays the line, the dialog value and the palette click, and ends with verdict PASS.
15. Run `RETRACEREPLAY` in the current drawing as well and note the verdict.

## 4b. Status bar and auto-hide palettes

Only with an add-in of yours that puts an item into the status bar (or the samples, `STATUSBARADD`, which are built for 2026; any add-in with a `Pane` that opens a dialog or runs a command will do):
a. Record, click that item (it opens a dialog), Cancel the dialog, stop. Expected: steps.md has "Click **<text>** on the status bar" with a picture of the bar (a green box on the item) before the dialog step. If the click is missing, send `retrace.log`: it holds one `status bar probe:` line (written at the first click near the bottom of the window: how the bar was found, its class and
   rectangle, the window chain and the WPF elements under the mouse) and a `status bar click not recorded: ...` line saying why (the 2024 status bar may differ from 2026); `status bar click N: ...` appears when it is recorded.
b. `RETRACERUN` that test. Expected: the item is clicked for real, the dialog opens and closes, verdict PASS.
c. Open a palette set that has Auto-hide on from a Quick Access Toolbar or ribbon button while a recording runs. Expected: its end picture has a green box (the strip, or the palette) and the caption "The **X** palette opens ..." in steps.md; otherwise `retrace.log` says
   `end picture N: ...` with the reason and the state it read.

## 5. Windows

16. `RETRACESETTINGS`: the Settings window opens. Change one value, Save, close, open it again: the value is kept, and `C:\temp\retrace\settings.json` has it.
    Use a folder button: the folder dialog opens (the old Windows folder browser, one folder at a time on 2024) and puts the chosen folder in the box.
17. Open the guide palette from the Retrace tab. Expected: the page shows (it needs the Microsoft Edge WebView2 Runtime). If it stays blank, send `retrace.log`.
18. `RETRACEMAP`: the Map window opens; add a folder with "Add folders" (one per click on 2024) and run it. Expected: a result list, or a clear message.
19. Ribbon repair: `RIBBONLOSS` is only in the samples; without it, hide the tab with the ribbon right-click menu "Show Tabs" and type `RETRACERIBBON`: the tab is back and active, with one or two lines on the command line. Switching workspace (`WSCURRENT`) and back keeps the tab without any command.

## 5b. Discarding unsaved changes under SDI (setting `sdiDiscardChanges`)

20. Only with `SDI` = 1 (set it, restart AutoCAD). Open a drawing, draw a line (do not save), set `sdiDiscardChanges` on in `RETRACESETTINGS`, run `RETRACERUN` on any test. Expected: the command line says `SDI: the unsaved changes in <name>.dwg were discarded (setting "sdiDiscardChanges" is on)`, no "Save changes?" question, the test starts, the first drawing's file on disk is unchanged. If it stops instead, the message names the reason (for example that `acdb24.dll` has no `acdbSetDbmod` export): send it. With the setting off the same test must stop and name the setting. The 2024 build calls `acdb24.dll`; this has not been run in AutoCAD 2024.

## 5c. Step mode at a dialog (`RETRACESTEP`)

21. Record a test that opens a dialog with a few buttons or tabs (for example `UNITS`: change a value, press OK). Run `RETRACESTEP`, pick the test and press Next until the step before the dialog: the replay window says that a dialog follows. Press Next: the replay runs the command and the dialog opens. Do the dialog by hand. Expected: the window lists the parts of the recording with a `→` on each line still to do and a `✓` once the dialog has it; change the value and press the buttons in the recorded order and the list moves on; a wrong press is said under the current part; when the dialog closes the step is done with no second Next. The list reads the dialog with the same readers the recorder uses; this has not been run in AutoCAD 2024. Send what the window said if it differs.

## 5d. A dialog whose boxes have no label (`place`)

22. Only if you have a native (C++) dialog that paints its labels itself, gives every edit and drop-down list of a page one control id and makes its boxes again when a drop-down list changes (the MFC sample's `DRAWMFCPLACED` is such a dialog; see the README, "Dialogs whose boxes have no label"). Record a test that changes the drop-down list that decides the others first, then a few of the boxes it made, and press OK. Expected: the `dialog_values` line of `recording.jsonl` has `place`, `page`, `pageAt` and `order` per field and `rebuilt` on the event; `RETRACERUN` passes with every value in its own box, and a value the dialog refuses stops the replay with words that name the box by where it is (for example "the 2nd drop-down list in row 1"). The recorder reads boxes with the same window calls on 2024; this has not been run in AutoCAD 2024. Send the `dialog_values` line and what the replay said if it differs.

## 5e. The Quick Access Toolbar buttons and the hidden tab

23. Start AutoCAD 2024 with the new build. Expected: the Quick Access Toolbar holds four Retrace buttons next to each other (the tab button, a green circle, a red circle and a green check), once each; `-RETRACETAB` with `Hide`, `Show` and `Toggle` hides and shows the Retrace tab, and so does a click on the tab button. Remove a button (right-click, Remove from Quick Access Toolbar): it is back within about 30 seconds. Start a recording with the green circle: the tab hides (setting `hideTabWhileRecording`, on by default); click the green circle again: "Already recording. Stop this recording first."; click the green check twice with a command in between, stop with the red circle: the tab is back and active, the recording has two checkpoints and no click event from the buttons. With no recording running a click on the green check or the red circle prints "Not recording. Use RETRACERECORD.". None of this has been run in AutoCAD 2024. Send what differs and `C:\temp\retrace\retrace.log`.

## 5f. Drawing click arrows, distance picks, selection noise, LISP buttons, the folder buttons

24. With the new build, in AutoCAD 2024: (a) set `Prompts` to `Window` in the Settings and click the ribbon's Tests, Captures and Docs buttons: the folder opens and the command line shows no `Unknown command "TESTS"`. (b) Record `LINE` with three clicks in the drawing and Enter, then `CIRCLE` by two clicks, then `RETRACESTOP` and open `steps.md` and the Word file: the pictures of the clicks carry a green `p` bubble at each click and the pictures of other steps carry none; with the setting `markers` without `p` they carry none. (c) If you have a LISP `getdist` (or OFFSET), answer it by two clicks: `recording.jsonl` has `picks` with two points and the test document says "Pick two points ... (distance ...; picked at ...)"; a typed number says "Enter ...". (d) Record OPEN of a drawing and then click a ribbon button: the test document has no "Press Enter" row that nobody pressed. (e) Click a ribbon button that runs a LISP function (a macro such as `^C^CFOO`) and answer its prompts: the recording and the test document show one step for it, and `RETRACERUN` runs the LISP once. None of this has been run in AutoCAD 2024. Send what differs and `C:\temp\retrace\retrace.log`.

## 5g. Regression tests in code

25. Only if you have an add-in of your own to test or can build `samples/Retrace.RegressionSample`: load it and type `RSTEST`. Expected: every test passes and the summary window lists them; `RSTESTBAD` runs 12 tests that are wrong on purpose, and none of them passes. The part most likely to differ on 2024 is a message box or dialog behind AutoCAD's window: the test must find it, not wait for a person. Send the result file and `retrace.log` if it differs.

## 5h. The test document as an assembly guide (0.6.29)

26. With the new build, in AutoCAD 2024, record a short test: a ribbon click, a command with a dialog, three picks in the drawing, a selection, two checkpoints that you name. Stop, set `exportDocx` and `exportXlsx` on and write the documents again (Open test > Write documents again). Expected: (a) `steps.md` has `## Overview` before `## Steps`, a marker such as `**[c1]**` in front of each action and one picture per step under `screenshots\guide`; the pictures in `screenshots\` have nothing drawn into them. (b) `steps.docx` opens in Word without a repair question and without a request to update fields: an overview page, two steps per page, a check page for each checkpoint with Pass and Fail boxes, no empty page, every page inside the margins; the links in the overview list jump to the steps. (c) `steps.xlsx` opens in Excel with the sheets Steps, Overview and Info, the marker in front of each action and the picture in the first row of each step. (d) Turn `markers` to `none`, `overviewPage` off and `allPictures` on in the Settings window, write the documents again: no bubbles on the pictures, no overview page, the other pictures after each step. Turn them back: the first look returns and `screenshots\unused` holds only what is not shown. (e) Set `recordZoom` to `lastEntity:40`, record `CIRCLE` and stop: the step picture shows the circle in the context of the drawing. (f) `-RETRACESETTINGS` asks `markers`, `overviewPage` and `allPictures` (last). None of this has been run in AutoCAD 2024. Send what differs, the Word file if a page looks wrong, and `C:\temp\retrace\retrace.log`.

## 6. Report

Send: what worked, what differed, `C:\temp\retrace\retrace.log`, and the AutoCAD build (`VER` on the command line, and Help > About).
Known and expected on 2024: layout `psltscale` and viewport `off` are left out of the behavior snapshot; the folder dialog takes one folder at a time.

What this checklist settles, for the record (open questions in the pull request that added the AutoCAD 2024 build): how AutoCAD loads `Contents\2024\Retrace.dll` and
whether anything redirects the bundled System.Text.Json, System.Memory and OpenXml names; whether AutoCAD 2024 ships its own WebView2, System.Memory or OpenXml; the
WinForms folder dialog opened from a WPF window; whether the Trusted Location covers `Contents\2024` under `SECURELOAD`; whether the autoloader takes two `Components`
blocks with one application name.

## 5i. Inserts, saves and selections (0.6.30)

1. Record: insert a drawing from the Blocks palette, insert another with `CLASSICINSERT`, `QSAVE` under a new name, make some objects with your LISP, select them at a prompt of a LISP routine, stop.
2. Run it with `RETRACERUN`, once with `SDI` 0 and once with 1: no dialog of AutoCAD's opens, every step is `ok`.
3. Rename the inserted drawing and run it again: `FAIL`, and `firstFailure` names the path.
