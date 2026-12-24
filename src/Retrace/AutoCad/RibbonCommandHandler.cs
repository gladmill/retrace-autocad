using System.Windows;
using System.Windows.Media;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.Windows;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace Retrace.AutoCad;

/// <summary>What a click does: types the button's macro (CommandParameter) into the active drawing. "^C" becomes Esc, ";" Enter.</summary>
public sealed class RibbonCommandHandler : System.Windows.Input.ICommand
{
    public bool CanExecute(object? parameter) => true;

    public event EventHandler? CanExecuteChanged { add { } remove { } }

    public void Execute(object? parameter)
    {
        try
        {
            if (parameter is not RibbonButton button) return;
            Run(button.Id, button.CommandParameter as string);
        }
        catch (System.Exception ex) { Log.Error("ribbon click", ex); }
    }

    /// <summary>Types the macro of the button with this id into the active drawing (the ribbon's buttons; the Quick Access checkpoint button does not use it).</summary>
    public static void Run(string id, string? macro)
    {
        try
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            if (string.IsNullOrWhiteSpace(macro)) macro = "_" + id + " ";
            if (RibbonPrompts.IsPaired(id))   // the Prompts toggle: Settings, Training doc, Map and Stop run their command-line form
                macro = RibbonPrompts.Macro(id, macro, Ask.UiSetting() ? PromptStyles.Ui : PromptStyles.CommandLine);
            var text = macro.Replace("^C", "\u001b").Replace(";", "\n");
            StatusBoardHost.UserClicked(macro);   // a person clicked: the run this starts is the user's (status board owner)
            SdiDocs.Send(doc, text, true, false, false);
        }
        catch (System.Exception ex) { Log.Error("ribbon click", ex); }
    }
}

/// <summary>A click on a Quick Access Toolbar button leaves the keyboard with that button: what is typed next is lost, and its Enter or Space presses the button again.</summary>
static class QatFocus
{
    /// <summary>Gives the keyboard back to the drawing, so the next command can be typed. Called at the end of every click on one of Retrace's own toolbar buttons;
    /// does nothing while a replay runs, which decides itself what has the keyboard.</summary>
    public static void ToDrawing()
    {
        if (Replayer.Current != null || TestQueue.Active != null) return;
        try { Autodesk.AutoCAD.Internal.Utils.SetFocusToDwgView(); }
        catch (System.Exception ex) { Log.Error("focus to the drawing", ex); }
    }
}

/// <summary>The Quick Access Toolbar's checkpoint button: a click only sets a flag; the next Idle takes the checkpoint the way the checkpoint shortcut does (no ^C^C: a running command is not cancelled). Its id starts with RETRACE,
/// so a recording sees no click on it, only the checkpoint.</summary>
public sealed class MarkQatHandler : System.Windows.Input.ICommand
{
    public bool CanExecute(object? parameter) => true;

    public event EventHandler? CanExecuteChanged { add { } remove { } }

    public void Execute(object? parameter)
    {
        try
        {
            Recorder.Instance.DisownInput();   // the click answers no prompt
            RibbonInstaller.MarkClicked();
            QatFocus.ToDrawing();
        }
        catch (System.Exception ex) { Log.Error("checkpoint button click", ex); }
    }
}

/// <summary>The Quick Access Toolbar's start and stop buttons: the command of the tab's Record / Stop button, unless <see cref="RecordClick"/> says otherwise. Their ids start with RETRACE, so a recording sees no click on them.</summary>
public sealed class RecordQatHandler : System.Windows.Input.ICommand
{
    readonly bool _start;
    public RecordQatHandler(bool start) => _start = start;

    public bool CanExecute(object? parameter) => true;

    public event EventHandler? CanExecuteChanged { add { } remove { } }

    public void Execute(object? parameter)
    {
        try
        {
            Recorder.Instance.DisownInput();   // the click answers no prompt
            switch (RecordClick.Decide(_start, Replayer.Current != null || TestQueue.Active != null || Commands.TestPending, Recorder.Instance.IsRecording))
            {
                case RecordClickAction.Nothing: Log.Info(QatRules.RecordReplayLine); break;   // nothing on the command line, which a replay reads
                case RecordClickAction.PrintAlreadyRecording: Commands.Print(QatRules.AlreadyRecordingLine); break;
                case RecordClickAction.PrintNotRecording: Commands.Print(QatRules.NotRecordingLine); break;
                case RecordClickAction.Run:
                    RibbonCommandHandler.Run(_start ? "RETRACERECORD" : "RETRACESTOP", _start ? "^C^C_RETRACERECORD " : "^C^C_RETRACESTOP ");
                    break;
            }
            QatFocus.ToDrawing();
        }
        catch (System.Exception ex) { Log.Error(_start ? "start button click" : "stop button click", ex); }
    }
}

/// <summary>The Prompts toggle click: flips promptStyle, saves settings.json and shows the new state.</summary>
public sealed class PromptToggleHandler : System.Windows.Input.ICommand
{
    public bool CanExecute(object? parameter) => true;

    public event EventHandler? CanExecuteChanged { add { } remove { } }

    public void Execute(object? parameter)
    {
        try
        {
            // the button flipped itself on the click: every refusal below puts it back to what it showed
            if ((Ask.ActiveBits() ?? 0) != 0)
            {
                Commands.Print("Prompts: a command is running; finish or cancel it first. Nothing changed.");
                RibbonInstaller.ShowPromptStyle(RibbonInstaller.ShownPromptStyle);
                return;
            }
            if (!RetraceSettings.TryLoad(out var s))
            {
                Commands.Print("Prompts: settings.json could not be read, so it was not changed. Fix or delete " + Paths.SettingsFile() + ".");
                RibbonInstaller.ShowPromptStyle(RibbonInstaller.ShownPromptStyle);
                return;
            }
            // the toggle still works (refusing would lock the person out of a harmless switch, and the unreadable value was ignored anyway), but it says what the rewrite does to those keys
            if (s.UnreadableNotice() is { } note) Commands.Print("Prompts: " + note);
            s.PromptStyle = RibbonPrompts.Flip(s.PromptStyle);
            if (!s.Save(out var why))
            {
                Commands.Print("Prompts: could not save settings.json: " + why);
                RibbonInstaller.ShowPromptStyle(RibbonInstaller.ShownPromptStyle);
                return;
            }
            RibbonInstaller.RefreshFromSettings(true);
        }
        catch (System.Exception ex) { Log.Error("prompts toggle", ex); }
    }
}

/// <summary>The Quick Access Toolbar button: shows or hides the Retrace tab. It is no step of a recording (its id starts with RETRACE) and runs no command.</summary>
public sealed class TabToggleHandler : System.Windows.Input.ICommand
{
    public bool CanExecute(object? parameter) => true;

    public event EventHandler? CanExecuteChanged { add { } remove { } }

    public void Execute(object? parameter)
    {
        try
        {
            Recorder.Instance.DisownInput();   // the click answers no prompt
            RibbonInstaller.ToggleFromButton();
            QatFocus.ToDrawing();
        }
        catch (System.Exception ex) { Log.Error("tab toggle click", ex); }
    }
}

/// <summary>The FILEDIA indicator click: sets FILEDIA to 0 or 1 with SetSystemVariable (a profile variable, no command: nothing typed on the command line is
/// disturbed and a recording sees no step), unless a command runs. FILEDIA is not undone by U. The button is a toggle that flips itself on a click, so every path ends
/// with <see cref="RibbonInstaller.RefreshFileDia"/>, which un-presses it.</summary>
public sealed class FileDiaHandler : System.Windows.Input.ICommand
{
    public bool CanExecute(object? parameter) => true;

    public event EventHandler? CanExecuteChanged { add { } remove { } }

    public void Execute(object? parameter)
    {
        try
        {
            if (AcApp.DocumentManager.MdiActiveDocument == null)
            {
                Commands.Print("FILEDIA: no drawing is open. Nothing changed.");
            }
            else if (Ask.FileDia() is not { } now)
            {
                Commands.Print("FILEDIA: its value could not be read. Nothing changed.");
            }
            else if ((Ask.ActiveBits() ?? 0) != 0)
            {
                Commands.Print("FILEDIA: a command is running; finish or cancel it first. Nothing changed.");
            }
            else
            {
                AcApp.SetSystemVariable("FILEDIA", (short)RibbonFileDia.Flip(now));
            }
        }
        catch (System.Exception ex) { Log.Error("filedia click", ex); }
        RibbonInstaller.RefreshFileDia();
    }
}
