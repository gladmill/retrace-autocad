using System.Runtime.InteropServices;

namespace Retrace.AutoCad;

/// <summary>Where a control sits on its page (<see cref="FieldPlace"/>), read with window messages that touch no control: the client origin and size of the page and its dialog unit.</summary>
static partial class DialogReader
{
    [StructLayout(LayoutKind.Sequential)] struct PT { public int X, Y; }
    [DllImport("user32.dll")] static extern bool MapDialogRect(IntPtr dlg, ref RECT r);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref PT p);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);

    /// <summary>Works out the place of the controls of one scan. The page of a control is its nearest ancestor that is a dialog (<c>#32770</c>, a tab page or the dialog itself): the place is then in the dialog units of that
    /// page (<c>MapDialogRect</c> of a 4 x 8 rectangle gives the pixels of 4 x 8 units, the page's font included), relative to the page's client area; the page's client size is kept in the same units (a program that places its
    /// boxes in scaled pixels shows another place at another scale, and the page's size changes with it). A control with no dialog above it (a WinForms form, a custom page) is placed in pixels at 96 dpi relative to the client
    /// area of the window that is read: the documented fallback (a font scale is not taken out there); a <c>#32770</c> page whose dialog unit cannot be read is placed in pixels at 96 dpi relative to that page.
    /// The control's rectangle, the page's origin and size and the top window's origin are read together, in one call per control, so a dialog that is dragged during a scan does not shift one read.</summary>
    sealed class PlaceReader
    {
        readonly IntPtr _dialog;
        readonly Dictionary<IntPtr, Ctl> _gathered;
        readonly int _dpi;
        readonly PT _top;                 // the top window's client origin, its dialog unit and its dpi: read once per scan
        readonly int _tx, _ty;

        public PlaceReader(IntPtr dialog, Dictionary<IntPtr, Ctl> gathered)
        {
            _dialog = dialog; _gathered = gathered;
            var top = new PT(); ClientToScreen(dialog, ref top); _top = top;
            (_tx, _ty) = ClassOf(dialog) == "#32770" ? UnitOf(dialog) : (0, 0);
            _dpi = (int)GetDpiForWindow(dialog);
        }

        string ClassAt(IntPtr h) => _gathered.TryGetValue(h, out var c) ? c.Cls : ClassOf(h);

        IntPtr PageOf(IntPtr h)
        {
            var p = GetParent(h);
            for (int n = 0; n < 40 && p != IntPtr.Zero; n++)
            {
                if (ClassAt(p) == "#32770") return p;
                if (p == _dialog) break;
                p = GetParent(p);
            }
            return IntPtr.Zero;
        }

        static (int Ux, int Uy) UnitOf(IntPtr dlg)
        {
            var unit = new RECT { Left = 0, Top = 0, Right = 4, Bottom = 8 };
            return MapDialogRect(dlg, ref unit) && unit.Right > 0 && unit.Bottom > 0 ? (unit.Right, unit.Bottom) : (0, 0);
        }

        /// <summary>The place of the control <paramref name="h"/> and the page it is on (zero: the window that is read); null when it cannot be worked out. <c>At</c> is the page's own place in the units of the top window.</summary>
        public (FieldPlace Place, IntPtr Page, int AX, int AY)? Of(IntPtr h)
        {
            try
            {
                var page = PageOf(h);
                var anchor = page == IntPtr.Zero ? _dialog : page;
                var origin = new PT(); ClientToScreen(anchor, ref origin);
                GetWindowRect(h, out var r);
                GetClientRect(anchor, out var cr);
                var (ux, uy) = page != IntPtr.Zero ? UnitOf(page) : (0, 0);
                int left = r.Left - origin.X, top2 = r.Top - origin.Y, w = r.Right - r.Left, ht = r.Bottom - r.Top;
                int ax = origin.X - _top.X, ay = origin.Y - _top.Y;
                var at = _tx > 0 ? (FieldPlace.Units(ax, _tx, 4), FieldPlace.Units(ay, _ty, 8)) : (FieldPlace.P96(ax, _dpi), FieldPlace.P96(ay, _dpi));
                FieldPlace place = ux > 0
                    ? FieldPlace.FromPixels(left, top2, w, ht, ux, uy) with { PW = FieldPlace.Units(cr.Right, ux, 4), PH = FieldPlace.Units(cr.Bottom, uy, 8) }
                    : FieldPlace.FromPixels96(left, top2, w, ht, _dpi) with { PW = FieldPlace.P96(cr.Right, _dpi), PH = FieldPlace.P96(cr.Bottom, _dpi) };
                return (place, page, at.Item1, at.Item2);
            }
            catch (Exception) { return null; }
        }
    }
}
