using System.Runtime.InteropServices;
using System.Text;
using Retrace.Core;

namespace Retrace.AutoCad;

/// <summary>The folder a file dialog shows. A file clicked in its list puts only the name in the file name box, so a replay whose dialog opens in another folder would not find it. Three dialogs, all of this process and thread.</summary>
static class FileDialogs
{
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr l);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)] static extern IntPtr SendText(IntPtr h, uint m, IntPtr w, StringBuilder l, uint flags, uint ms, out IntPtr res);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")] static extern IntPtr SendNum(IntPtr h, uint m, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr res);
    [DllImport("user32.dll")] static extern bool IsWindowUnicode(IntPtr h);

    const uint WM_GETTEXT = 0x0D, CB_GETCOUNT = 0x146, CB_GETCURSEL = 0x147, CB_GETLBTEXT = 0x148, CB_GETLBTEXTLEN = 0x149, CDM_GETFOLDERPATH = 0x400 + 100 + 2;

    /// <summary>The full path of the folder <paramref name="dialog"/> shows; null when it is no file dialog, or shows a place that is no folder (This PC). Never throws.</summary>
    /// <param name="isFileDialog">true when it is a file dialog that could be read, whatever it shows</param>
    public static string? Folder(IntPtr dialog, out bool isFileDialog)
    {
        isFileDialog = false;
        try
        {
            if (Native.ClassOf(dialog) != "#32770" || !Native.OwnedByThisThread(dialog)) return null;
            IntPtr address = IntPtr.Zero, lookIn = IntPtr.Zero, oldLookIn = IntPtr.Zero; bool oldName = false;
            EnumChildWindows(dialog, (h, _) =>
            {
                int id = DialogReader.GetDlgCtrlID(h);
                if (id == 1001 && address == IntPtr.Zero && Native.ClassOf(h) == "ToolbarWindow32" && Native.ClassOf(DialogReader.GetParent(h)) == "Breadcrumb Parent") address = h;
                else if (id == 13001 && Native.ClassOf(h) == "ComboBox") lookIn = h;
                else if (id == 1137) oldLookIn = h;
                else if (id is 1148 or 1152) oldName = true;
                return true;
            }, IntPtr.Zero);
            // the Windows dialog: "Address: C:\parts"
            isFileDialog = address != IntPtr.Zero || lookIn != IntPtr.Zero || (oldLookIn != IntPtr.Zero && oldName);
            if (address != IntPtr.Zero) return FileDialogFolder.FromAddress(Text(address, WM_GETTEXT, IntPtr.Zero));
            // AutoCAD's own: the drop-down of Look in lists the way from the desktop to the folder
            if (lookIn != IntPtr.Zero)
            {
                int n = (int)Num(lookIn, CB_GETCOUNT, IntPtr.Zero), cur = (int)Num(lookIn, CB_GETCURSEL, IntPtr.Zero);
                if (cur < 0 || cur >= n || n > 200) return null;
                var way = new List<string>();
                for (int i = 0; i <= cur; i++)
                {
                    if (Num(lookIn, CB_GETLBTEXTLEN, (IntPtr)i) is < 0 or > 500) return null;
                    way.Add(Text(lookIn, CB_GETLBTEXT, (IntPtr)i));
                }
                return FileDialogFolder.FromWay(way);
            }
            // the classic Windows dialog (getfiled) answers the question itself
            if (oldLookIn != IntPtr.Zero && oldName && IsWindowUnicode(dialog)) return FileDialogFolder.FromAddress(Text(dialog, CDM_GETFOLDERPATH, (IntPtr)1000));
        }
        catch (Exception ex) { Log.Error("file dialog folder", ex); }
        return null;
    }

    static string Text(IntPtr h, uint msg, IntPtr w)
    {
        var b = new StringBuilder(1100);
        SendText(h, msg, msg == WM_GETTEXT ? (IntPtr)1000 : w, b, 2, 100, out _);
        return b.ToString();
    }

    static long Num(IntPtr h, uint msg, IntPtr w) => SendNum(h, msg, w, IntPtr.Zero, 2, 100, out var r) == IntPtr.Zero ? -1 : r.ToInt64();
}
