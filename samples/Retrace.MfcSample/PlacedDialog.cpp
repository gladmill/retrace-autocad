// PlacedDialog.cpp: a plain Win32 dialog (no MFC) in the sample DLL that has the properties of a native dialog whose fields Retrace cannot tell apart by label or id:
//  - a tab control and one child dialog (#32770) per tab page, a few windows down: top > Static > a window of a registered class ("ATL:..." in its name) > Static > { SysTabControl32, page, page };
//  - every edit and combo on a page has the same control id (IDC_SHARED), and so has the Static that shows the computed area; two check boxes outside the tabs have no text and id 0;
//  - the labels are painted in WM_PAINT: no Static holds a label, one label sits left of its box and one above it;
//  - the first combo (Model) destroys some of the boxes that depend on it (Length, Finish, Pattern) and makes them again, with another count per model (the new windows come last in the window list; Width and Height keep their windows,
//    so a value written by the count of the old layout can land in a box that is another one now), the second combo (Type) lists items that depend on the model and sets the width box to the type width;
//  - the Height edit reformats on kill focus: 0 becomes 0" (a number gets the inch mark);
//  - the parent tells the boxes apart by window handle, never by id.
// The Compute button shows the area in the value Static; OK returns one line per value (the sample command draws a TEXT for each, so a checkpoint tells a missed or misplaced value). All names are made up.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <commctrl.h>
#include <string>
#include <vector>
#include <cwchar>
#include <cstdio>
#include <cstdlib>

#pragma comment(lib, "comctl32.lib")
#pragma comment(lib, "user32.lib")
#pragma comment(lib, "gdi32.lib")

namespace
{
const int IDC_SHARED = 203;
const int IDC_COMPUTE = 301;
const int TAB_ID = 1000;

enum class Box { None, Model, Type, Value, Width, Length, Height, Finish, Pattern, Grade, Note, PaneEdit, PaneMode, Round, Lock, ListAll, Notify, Log };

struct Item
{
    HWND h = nullptr;
    Box kind = Box::None;
    std::wstring label;   // painted next to the box; empty for a box with its own text
    int lx = 0, ly = 0;   // where the label is painted (dialog units of the page, or of the top dialog)
    int anchor = 0, px = 0, py = 0;   // 1 = moves down with the dialog, 2 = moves right (pixels moved)
};

struct State
{
    HWND top = nullptr, tab = nullptr, page1 = nullptr, page2 = nullptr, holder = nullptr;
    std::vector<Item> p1, p2, outside;   // the boxes of page 1, page 2 and outside the tabs
    int model = 0;                        // 0 = Model A, 1 = Model B (the dialog remembers the last one chosen when it was closed with OK)
    std::wstring result;
    bool ok = false;
    bool scaled = false;                  // DRAWMFCPLACEDPX: the boxes and the pages are placed in pixels scaled by S (the font size), not in dialog units
    double S = 1.0; int pt = 9;           // the font size of the pages (read from C:\temp\retrace-placed-pt.txt for the scaled variant) and the scale it gives
    HWND paneWnd[2] = { nullptr, nullptr };
    std::vector<Item> pane[2];            // the boxes of the two panes on page 2 (child dialogs made from one template)
};

State* G = nullptr;
int Remembered = 0;

HINSTANCE Inst() { return (HINSTANCE)GetModuleHandleW(nullptr); }

// ---- an in-memory dialog template: a title, a font and nothing else (the controls are made in code) ------------------------------------------------------

struct Tpl
{
    std::vector<BYTE> b;
    void Align() { while (b.size() % 4) b.push_back(0); }
    void W(WORD w) { b.push_back((BYTE)(w & 0xFF)); b.push_back((BYTE)(w >> 8)); }
    void D(DWORD d) { W((WORD)(d & 0xFFFF)); W((WORD)(d >> 16)); }
    void S(const wchar_t* s) { do { W((WORD)*s); } while (*s++); }
};

std::vector<BYTE> Template(DWORD style, int cx, int cy, const wchar_t* title, int items)
{
    Tpl t;
    t.D(style | DS_SETFONT); t.D(0);
    t.W((WORD)items); t.W(0); t.W(0); t.W((WORD)cx); t.W((WORD)cy);
    t.W(0); t.W(0); t.S(title);
    t.W((WORD)(G ? G->pt : 9)); t.S(L"Segoe UI");
    return t.b;
}

void AddButtonItem(Tpl& t, const wchar_t* text, int id, int x, int y, int cx, int cy, DWORD style)
{
    t.Align();
    t.D(style | WS_CHILD | WS_VISIBLE | WS_TABSTOP); t.D(0);
    t.W((WORD)x); t.W((WORD)y); t.W((WORD)cx); t.W((WORD)cy); t.W((WORD)id);
    t.W(0xFFFF); t.W(0x0080);   // the Button class
    t.S(text); t.W(0);
}

RECT Units(HWND dlg, int x, int y, int w, int h)
{
    if (G && G->scaled)
    {
        // the program places its boxes in pixels it scaled itself (2 px per unit at 100 %), the way a host that lays out in code does: another font size shows other places in dialog units
        auto px = [](int u) { return (int)(u * 2 * G->S + 0.5); };
        RECT q = { px(x), px(y), px(x + w), px(y + h) };
        return q;
    }
    RECT r = { x, y, x + w, y + h };
    MapDialogRect(dlg, &r);
    return r;
}

HFONT FontOf(HWND dlg) { HFONT f = (HFONT)SendMessageW(dlg, WM_GETFONT, 0, 0); return f ? f : (HFONT)GetStockObject(DEFAULT_GUI_FONT); }

HWND Make(HWND parent, const wchar_t* cls, const wchar_t* text, DWORD style, int x, int y, int w, int h, int id, DWORD ex = 0)
{
    RECT r = Units(parent, x, y, w, h);
    HWND c = CreateWindowExW(ex, cls, text, style | WS_CHILD | WS_VISIBLE, r.left, r.top, r.right - r.left, r.bottom - r.top, parent, (HMENU)(INT_PTR)id, Inst(), nullptr);
    SendMessageW(c, WM_SETFONT, (WPARAM)FontOf(parent), TRUE);
    return c;
}

std::wstring TextOf(HWND h)
{
    int n = GetWindowTextLengthW(h);
    std::wstring s(n + 1, L'\0');
    GetWindowTextW(h, &s[0], n + 1);
    s.resize(n);
    return s;
}

double Num(const std::wstring& s) { return _wtof(s.c_str()); }

std::wstring Inch(const std::wstring& s)
{
    std::wstring t = s;
    while (!t.empty() && (t.back() == L'"' || t.back() == L' ')) t.pop_back();
    wchar_t buf[64];
    swprintf_s(buf, L"%g\"", Num(t));
    return buf;
}

Item* Find(std::vector<Item>& v, HWND h) { for (auto& i : v) if (i.h == h) return &i; return nullptr; }
Item* FindKind(std::vector<Item>& v, Box k) { for (auto& i : v) if (i.kind == k) return &i; return nullptr; }

void AddItems(HWND combo, std::initializer_list<const wchar_t*> items)
{
    for (auto s : items) SendMessageW(combo, CB_ADDSTRING, 0, (LPARAM)s);
    SendMessageW(combo, CB_SETCURSEL, 0, 0);
}

int TypeWidth(const std::wstring& type)
{
    if (type == L"Heavy") return 14;
    if (type == L"Light") return 6;
    if (type == L"Medium") return 8;
    if (type == L"Custom") return 12;
    return 10;
}

// ---- page 1: the boxes ------------------------------------------------------------------------------------------------------------------------------------

void FillTypes(HWND type, int model)
{
    SendMessageW(type, CB_RESETCONTENT, 0, 0);
    if (model == 0) AddItems(type, { L"Standard", L"Heavy" });
    else AddItems(type, { L"Light", L"Medium", L"Heavy", L"Custom" });
}

// destroys the boxes that depend on the model and makes them again (they come last in the window list); the count and the layout differ per model
// the dependent boxes: Width and Height are made once; Length, Finish and (Model B only) Pattern depend on the model, so a change of the model destroys them and makes them again, last in the window list.
// Width and Height keep their windows (the model only resets their text), so after a change the count of boxes in the order the dialog lists them differs from the count before it while some of the old windows are still there.
void BuildDependents(HWND page, std::vector<Item>& items, int model, bool first)
{
    for (size_t i = 0; i < items.size();)
    {
        auto k = items[i].kind;
        if (k == Box::Length || k == Box::Finish || k == Box::Pattern) { DestroyWindow(items[i].h); items.erase(items.begin() + i); }
        else i++;
    }
    InvalidateRect(page, nullptr, TRUE);
    auto edit = [&](Box k, const wchar_t* label, const wchar_t* text, int x) {
        Item it; it.kind = k; it.label = label; it.lx = x; it.ly = 22;
        it.h = Make(page, L"EDIT", text, WS_BORDER | WS_TABSTOP | ES_AUTOHSCROLL, x, 32, 40, 12, IDC_SHARED, WS_EX_CLIENTEDGE);
        items.push_back(it);
    };
    auto combo = [&](Box k, const wchar_t* label, int x, int w, std::initializer_list<const wchar_t*> list) {
        Item it; it.kind = k; it.label = label; it.lx = x; it.ly = 22;
        it.h = Make(page, L"COMBOBOX", L"", WS_TABSTOP | WS_VSCROLL | CBS_DROPDOWNLIST, x, 32, w, 60, IDC_SHARED);
        AddItems(it.h, list);
        items.push_back(it);
    };
    if (first) { edit(Box::Width, L"Width", model == 0 ? L"10" : L"6", 6); }
    else if (Item* w = FindKind(items, Box::Width)) SetWindowTextW(w->h, model == 0 ? L"10" : L"6");
    edit(Box::Length, L"Length", model == 0 ? L"20" : L"12", 56);
    if (first) edit(Box::Height, L"Height", L"0\"", 106);
    else if (Item* h = FindKind(items, Box::Height)) SetWindowTextW(h->h, L"0\"");
    if (model == 0) combo(Box::Finish, L"Finish", 156, 60, { L"Plain", L"Anodized", L"Painted" });
    else { combo(Box::Finish, L"Finish", 156, 60, { L"None", L"Plain", L"Polished" }); combo(Box::Pattern, L"Pattern", 224, 50, { L"Solid", L"Dotted" }); }
    if (Item* type = FindKind(items, Box::Type)) FillTypes(type->h, model);
}


void BuildPage1(HWND page, std::vector<Item>& items)
{
    items.clear();
    Item model; model.kind = Box::Model; model.label = L"Model"; model.lx = 6; model.ly = 6;
    model.h = Make(page, L"COMBOBOX", L"", WS_TABSTOP | WS_VSCROLL | CBS_DROPDOWNLIST, 36, 4, 60, 60, IDC_SHARED);
    AddItems(model.h, { L"Model A", L"Model B" });
    SendMessageW(model.h, CB_SETCURSEL, Remembered, 0);
    G->model = Remembered;
    items.push_back(model);
    Item type; type.kind = Box::Type; type.label = L"Type"; type.lx = 108; type.ly = 6;
    type.h = Make(page, L"COMBOBOX", L"", WS_TABSTOP | WS_VSCROLL | CBS_DROPDOWNLIST, 132, 4, 70, 60, IDC_SHARED);
    FillTypes(type.h, Remembered);
    items.push_back(type);
    Item value; value.kind = Box::Value;   // a Static that holds a value, not a label; it has the shared id too
    value.h = Make(page, L"STATIC", L"Area: 0", SS_LEFT, 226, 55, 50, 10, IDC_SHARED);   // right of the last check box of its row and below every box: no box takes its text for a label
    items.push_back(value);
    // Grade is made before the boxes that depend on the model (so it keeps its place in the window list); those come after it the first time and last after a change
    Item grade; grade.kind = Box::Grade; grade.label = L"Grade"; grade.lx = 6; grade.ly = 74;
    grade.h = Make(page, L"COMBOBOX", L"", WS_TABSTOP | WS_VSCROLL | CBS_DROPDOWNLIST, 36, 72, 60, 60, IDC_SHARED);
    AddItems(grade.h, { L"Grade 1", L"Grade 2", L"Grade 3" });
    items.push_back(grade);
    BuildDependents(page, items, Remembered, true);
    Item round; round.kind = Box::Round;
    round.h = Make(page, L"BUTTON", L"Round edges", WS_TABSTOP | BS_AUTOCHECKBOX, 6, 54, 70, 10, IDC_SHARED); items.push_back(round);
    Item lock; lock.kind = Box::Lock;
    lock.h = Make(page, L"BUTTON", L"Lock", WS_TABSTOP | BS_AUTOCHECKBOX, 90, 54, 40, 10, IDC_SHARED); items.push_back(lock);
    Item all; all.kind = Box::ListAll;
    all.h = Make(page, L"BUTTON", L"List all", WS_TABSTOP | BS_AUTOCHECKBOX, 140, 54, 50, 10, IDC_SHARED); items.push_back(all);
}

// page 2: two panes made from one child dialog template, side by side: the same ids, the same labels, the same places in each; they differ by the page they sit on
INT_PTR CALLBACK PaneDlg(HWND pane, UINT msg, WPARAM wp, LPARAM lp);

void BuildPage2(HWND page, std::vector<Item>& items)
{
    (void)items;
    auto tpl = Template(WS_CHILD | DS_CONTROL | WS_VISIBLE | WS_CLIPCHILDREN, 130, 60, L"", 0);
    for (int i = 0; i < 2; i++)
    {
        HWND pane = CreateDialogIndirectParamW(Inst(), (LPCDLGTEMPLATEW)tpl.data(), page, PaneDlg, (LPARAM)i);
        RECT r = Units(page, i == 0 ? 4 : 140, 4, 130, 60);
        SetWindowPos(pane, nullptr, r.left, r.top, r.right - r.left, r.bottom - r.top, SWP_NOZORDER);
    }
}

void PaintLabels(HWND page, const std::vector<Item>& items)
{
    PAINTSTRUCT ps;
    HDC dc = BeginPaint(page, &ps);
    SelectObject(dc, FontOf(page));
    SetBkMode(dc, TRANSPARENT);
    for (auto& i : items)
        if (!i.label.empty())
        {
            RECT r = Units(page, i.lx, i.ly, 0, 0);
            r.left += i.px; r.top += i.py;
            TextOutW(dc, r.left, r.top, i.label.c_str(), (int)i.label.size());
        }
    EndPaint(page, &ps);
}

void Compute()
{
    Item* w = FindKind(G->p1, Box::Width); Item* l = FindKind(G->p1, Box::Length); Item* v = FindKind(G->p1, Box::Value);
    if (!w || !l || !v) return;
    wchar_t buf[64];
    swprintf_s(buf, L"Area: %g", Num(TextOf(w->h)) * Num(TextOf(l->h)));
    SetWindowTextW(v->h, buf);
}

LRESULT CALLBACK PageProc1(HWND page, UINT msg, WPARAM wp, LPARAM lp)
{
    switch (msg)
    {
    case WM_PAINT: PaintLabels(page, G->p1); return 0;
    case WM_ERASEBKGND: return 0;
    case WM_COMMAND:
    {
        HWND from = (HWND)lp;   // the boxes are told apart by their window handle: all of them have the same id
        int code = HIWORD(wp);
        Item* it = Find(G->p1, from);
        if (!it) break;
        if (it->kind == Box::Model && code == CBN_SELCHANGE)
        {
            G->model = (int)SendMessageW(from, CB_GETCURSEL, 0, 0);
            BuildDependents(page, G->p1, G->model, false);
            if (Item* t = FindKind(G->p1, Box::Type)) if (Item* w = FindKind(G->p1, Box::Width))
            {
                wchar_t buf[64]; GetWindowTextW(t->h, buf, 64);
                SetWindowTextW(w->h, std::to_wstring(TypeWidth(buf)).c_str());
            }
            InvalidateRect(page, nullptr, TRUE);
        }
        else if (it->kind == Box::Type && code == CBN_SELCHANGE)
        {
            // the type sets the width (the width box is reset to the type's width)
            wchar_t buf[64]; int sel = (int)SendMessageW(from, CB_GETCURSEL, 0, 0);
            if (sel >= 0 && SendMessageW(from, CB_GETLBTEXT, sel, (LPARAM)buf) > 0)
                if (Item* w = FindKind(G->p1, Box::Width)) SetWindowTextW(w->h, std::to_wstring(TypeWidth(buf)).c_str());
        }
        else if (it->kind == Box::Height && code == EN_KILLFOCUS)
        {
            auto t = TextOf(from);
            auto f = Inch(t);
            if (f != t) SetWindowTextW(from, f.c_str());
        }
        break;
    }
    }
    return 0;
}

INT_PTR CALLBACK PageDlg1(HWND page, UINT msg, WPARAM wp, LPARAM lp)
{
    if (msg == WM_INITDIALOG) { G->page1 = page; BuildPage1(page, G->p1); return TRUE; }
    if (msg == WM_PAINT || msg == WM_ERASEBKGND || msg == WM_COMMAND) { LRESULT r = PageProc1(page, msg, wp, lp); if (msg == WM_ERASEBKGND) return FALSE; (void)r; return msg == WM_PAINT; }
    return FALSE;
}

INT_PTR CALLBACK PageDlg2(HWND page, UINT msg, WPARAM wp, LPARAM lp)
{
    (void)wp; (void)lp;
    if (msg == WM_INITDIALOG) { G->page2 = page; BuildPage2(page, G->p2); return TRUE; }
    if (msg == WM_PAINT) { PaintLabels(page, G->p2); return TRUE; }
    return FALSE;
}

INT_PTR CALLBACK PaneDlg(HWND pane, UINT msg, WPARAM wp, LPARAM lp)
{
    (void)wp;
    if (msg == WM_INITDIALOG)
    {
        int i = (int)lp;
        G->paneWnd[i] = pane;
        Item e; e.kind = Box::PaneEdit; e.label = L"Offset"; e.lx = 4; e.ly = 6;
        e.h = Make(pane, L"EDIT", i == 0 ? L"1" : L"2", WS_BORDER | WS_TABSTOP | ES_AUTOHSCROLL, 36, 4, 40, 12, IDC_SHARED, WS_EX_CLIENTEDGE);
        G->pane[i].push_back(e);
        Item m; m.kind = Box::PaneMode; m.label = L"Mode"; m.lx = 4; m.ly = 26;
        m.h = Make(pane, L"COMBOBOX", L"", WS_TABSTOP | WS_VSCROLL | CBS_DROPDOWNLIST, 36, 24, 60, 60, IDC_SHARED);
        AddItems(m.h, { L"Mode 1", L"Mode 2" });
        G->pane[i].push_back(m);
        return TRUE;
    }
    if (msg == WM_PAINT) { for (int i = 0; i < 2; i++) if (G->paneWnd[i] == pane) PaintLabels(pane, G->pane[i]); return TRUE; }
    return FALSE;
}

// ---- the container windows ---------------------------------------------------------------------------------------------------------------------------

LRESULT CALLBACK HolderProc(HWND h, UINT m, WPARAM w, LPARAM l)
{
    if (m == WM_NOTIFY)
    {
        auto* n = (NMHDR*)l;
        if (n->hwndFrom == G->tab && n->code == TCN_SELCHANGE)
        {
            int sel = TabCtrl_GetCurSel(G->tab);
            ShowWindow(G->page1, sel == 0 ? SW_SHOW : SW_HIDE);
            ShowWindow(G->page2, sel == 1 ? SW_SHOW : SW_HIDE);
            return 0;
        }
    }
    return DefWindowProcW(h, m, w, l);
}

const wchar_t* HolderClass = L"ATL:5a1f0c11";

void RegisterHolder()
{
    WNDCLASSW wc = {};
    wc.lpfnWndProc = HolderProc; wc.hInstance = Inst(); wc.lpszClassName = HolderClass; wc.hbrBackground = (HBRUSH)(COLOR_BTNFACE + 1);
    RegisterClassW(&wc);   // fails with "already exists" the second time: harmless
}

std::wstring Describe()
{
    std::wstring s;
    auto add = [&](const wchar_t* k, const std::wstring& v) { s += std::wstring(k) + L"=" + v + L"\n"; };
    auto text = [&](std::vector<Item>& v, Box k) { Item* i = FindKind(v, k); return i ? TextOf(i->h) : std::wstring(L""); };
    auto comboText = [&](std::vector<Item>& v, Box k) { Item* i = FindKind(v, k); if (!i) return std::wstring(L""); wchar_t b[128] = {}; int sel = (int)SendMessageW(i->h, CB_GETCURSEL, 0, 0); if (sel >= 0) SendMessageW(i->h, CB_GETLBTEXT, sel, (LPARAM)b); return std::wstring(b); };
    auto check = [&](std::vector<Item>& v, Box k) { Item* i = FindKind(v, k); return std::wstring(i && SendMessageW(i->h, BM_GETCHECK, 0, 0) == BST_CHECKED ? L"yes" : L"no"); };
    add(L"model", comboText(G->p1, Box::Model)); add(L"type", comboText(G->p1, Box::Type));
    add(L"width", text(G->p1, Box::Width)); add(L"length", text(G->p1, Box::Length)); add(L"height", text(G->p1, Box::Height));
    add(L"finish", comboText(G->p1, Box::Finish)); add(L"pattern", comboText(G->p1, Box::Pattern)); add(L"grade", comboText(G->p1, Box::Grade));
    add(L"round", check(G->p1, Box::Round)); add(L"lock", check(G->p1, Box::Lock)); add(L"listall", check(G->p1, Box::ListAll));
    add(L"area", text(G->p1, Box::Value));
    for (int i = 0; i < 2; i++) { std::wstring n = L"pane" + std::to_wstring(i + 1); add((n + L".offset").c_str(), text(G->pane[i], Box::PaneEdit)); add((n + L".mode").c_str(), comboText(G->pane[i], Box::PaneMode)); }
    add(L"notify", check(G->outside, Box::Notify)); add(L"log", check(G->outside, Box::Log));
    return s;
}

INT_PTR CALLBACK TopProc(HWND dlg, UINT msg, WPARAM wp, LPARAM lp)
{
    switch (msg)
    {
    case WM_INITDIALOG:
    {
        G->top = dlg;
        RegisterHolder();
        // top > Static > ATL-class window > Static > { tab control, page, page }
        HWND outer = Make(dlg, L"STATIC", L"", SS_LEFT | WS_CLIPCHILDREN, 4, 4, 300, 130, 0, WS_EX_CONTROLPARENT);   // the windows between the dialog and the page are control parents (as ATL hosts make them): without it a click on a combo box spins the dialog manager
        RECT ro; GetClientRect(outer, &ro);
        HWND atl = CreateWindowExW(WS_EX_CONTROLPARENT, HolderClass, L"", WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN, 0, 0, ro.right, ro.bottom, outer, nullptr, Inst(), nullptr);
        RECT ra; GetClientRect(atl, &ra);
        HWND inner = CreateWindowExW(WS_EX_CONTROLPARENT, L"STATIC", L"", WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | SS_LEFT, 0, 0, ra.right, ra.bottom, atl, nullptr, Inst(), nullptr);
        G->holder = atl;
        // the holder gets the tab notifications: the inner Static forwards them (a Static has no notify handling of its own)
        SetWindowSubclass(inner, [](HWND h, UINT m, WPARAM w, LPARAM l, UINT_PTR, DWORD_PTR) -> LRESULT {
            if (m == WM_NOTIFY) return SendMessageW(G->holder, m, w, l);
            return DefSubclassProc(h, m, w, l);
        }, 1, 0);
        RECT ri; GetClientRect(inner, &ri);
        G->tab = CreateWindowExW(0, WC_TABCONTROLW, L"", WS_CHILD | WS_VISIBLE | WS_TABSTOP | WS_CLIPSIBLINGS, 0, 0, ri.right, ri.bottom, inner, (HMENU)(INT_PTR)TAB_ID, Inst(), nullptr);
        SendMessageW(G->tab, WM_SETFONT, (WPARAM)FontOf(dlg), TRUE);
        TCITEMW ti = {}; ti.mask = TCIF_TEXT;
        ti.pszText = const_cast<wchar_t*>(L"Setup"); TabCtrl_InsertItem(G->tab, 0, &ti);
        ti.pszText = const_cast<wchar_t*>(L"Options"); TabCtrl_InsertItem(G->tab, 1, &ti);
        RECT pr = { 0, 0, ri.right, ri.bottom };
        TabCtrl_AdjustRect(G->tab, FALSE, &pr);
        auto t1 = Template(WS_CHILD | DS_CONTROL | WS_VISIBLE | WS_CLIPCHILDREN, 280, 100, L"", 0);
        auto t2 = Template(WS_CHILD | DS_CONTROL | WS_CLIPCHILDREN, 280, 100, L"", 0);
        HWND p1 = CreateDialogIndirectParamW(Inst(), (LPCDLGTEMPLATEW)t1.data(), inner, PageDlg1, 0);
        HWND p2 = CreateDialogIndirectParamW(Inst(), (LPCDLGTEMPLATEW)t2.data(), inner, PageDlg2, 0);
        SetWindowPos(p1, nullptr, pr.left, pr.top, pr.right - pr.left, pr.bottom - pr.top, SWP_NOZORDER);
        SetWindowPos(p2, nullptr, pr.left, pr.top, pr.right - pr.left, pr.bottom - pr.top, SWP_NOZORDER);
        if (G->scaled)
        {
            // the pages are sized in the same scaled pixels as their boxes (a host that lays out in code): their size in dialog units changes with the scale, which the recording keeps
            int pw = (int)(520 * G->S + 0.5), ph = (int)(210 * G->S + 0.5);
            SetWindowPos(p1, nullptr, pr.left, pr.top, pw, ph, SWP_NOZORDER);
            SetWindowPos(p2, nullptr, pr.left, pr.top, pw, ph, SWP_NOZORDER);
        }
        // two check boxes with no text and id 0, outside the tabs, one per row; their words are painted by this dialog
        Item n; n.kind = Box::Notify; n.label = L"Notify"; n.lx = 18; n.ly = 144;
        n.h = Make(dlg, L"BUTTON", L"", WS_TABSTOP | BS_AUTOCHECKBOX, 6, 142, 10, 10, 0); G->outside.push_back(n);
        Item g; g.kind = Box::Log; g.label = L"Log"; g.lx = 18; g.ly = 158;
        g.h = Make(dlg, L"BUTTON", L"", WS_TABSTOP | BS_AUTOCHECKBOX, 6, 156, 10, 10, 0); G->outside.push_back(g);
        return TRUE;
    }
    case WM_PAINT:
        PaintLabels(dlg, G->outside);
        return TRUE;
    case WM_COMMAND:
        if (LOWORD(wp) == IDC_COMPUTE) { Compute(); return TRUE; }
        if (LOWORD(wp) == IDOK) { G->result = Describe(); G->ok = true; EndDialog(dlg, IDOK); return TRUE; }
        if (LOWORD(wp) == IDCANCEL) { EndDialog(dlg, IDCANCEL); return TRUE; }
        break;
    }
    return FALSE;
}
}   // namespace

static int RunPlaced(HWND owner, wchar_t* result, int cap, bool scaled)
{
    INITCOMMONCONTROLSEX icc = { sizeof(icc), ICC_TAB_CLASSES | ICC_STANDARD_CLASSES };
    InitCommonControlsEx(&icc);
    State st;
    st.scaled = scaled;
    if (scaled)
    {
        // the font size of the pages, from a file (so a test can ask for another "scale" without changing the display): 9 when there is none
        FILE* f = nullptr; int pt = 9;
        if (_wfopen_s(&f, L"C:\\temp\\retrace-placed-pt.txt", L"r") == 0 && f) { if (fscanf_s(f, "%d", &pt) != 1) pt = 9; fclose(f); }
        if (pt < 6 || pt > 24) pt = 9;
        st.pt = pt; st.S = pt / 9.0;
    }
    G = &st;
    Tpl t;
    auto head = Template(WS_POPUP | WS_CAPTION | WS_SYSMENU | DS_MODALFRAME | DS_CENTER | WS_VISIBLE, 316, 190, scaled ? L"Placed fields sample (scaled)" : L"Placed fields sample", 3);
    t.b = head;
    AddButtonItem(t, L"Compute", IDC_COMPUTE, 150, 142, 50, 14, BS_PUSHBUTTON);
    AddButtonItem(t, L"OK", IDOK, 206, 168, 50, 14, BS_DEFPUSHBUTTON);
    AddButtonItem(t, L"Cancel", IDCANCEL, 260, 168, 50, 14, BS_PUSHBUTTON);
    t.Align();
    INT_PTR r = DialogBoxIndirectParamW(Inst(), (LPCDLGTEMPLATEW)t.b.data(), owner, TopProc, 0);
    int ret = r == IDOK && st.ok ? 1 : r == IDCANCEL ? 0 : -1;
    if (ret == 1 && result && cap > 0) wcsncpy_s(result, cap, st.result.c_str(), _TRUNCATE);
    if (ret == 1) Remembered = st.model;
    G = nullptr;
    return ret;
}

// ---- a dialog that opens the placed dialog from one of its buttons (the placed dialog is then a nested dialog, found by its window, and its close is taken after its window is gone) -----------------------------------

namespace
{
std::wstring LauncherResult;

INT_PTR CALLBACK LauncherProc(HWND dlg, UINT msg, WPARAM wp, LPARAM)
{
    if (msg == WM_COMMAND)
    {
        if (LOWORD(wp) == 401)
        {
            wchar_t buf[8192] = {};
            if (RunPlaced(dlg, buf, 8192, false) == 1) LauncherResult = buf;
            return TRUE;
        }
        if (LOWORD(wp) == IDOK) { EndDialog(dlg, IDOK); return TRUE; }
        if (LOWORD(wp) == IDCANCEL) { EndDialog(dlg, IDCANCEL); return TRUE; }
    }
    return FALSE;
}
}   // namespace

extern "C" __declspec(dllexport) int __cdecl RetracePlacedLauncher(HWND owner, wchar_t* result, int cap)
{
    LauncherResult.clear();
    Tpl t;
    t.b = Template(WS_POPUP | WS_CAPTION | WS_SYSMENU | DS_MODALFRAME | DS_CENTER | WS_VISIBLE, 160, 60, L"Launcher sample", 3);
    AddButtonItem(t, L"Open placed...", 401, 10, 10, 80, 14, BS_PUSHBUTTON);
    AddButtonItem(t, L"Close", IDOK, 50, 40, 50, 14, BS_DEFPUSHBUTTON);
    AddButtonItem(t, L"Cancel", IDCANCEL, 104, 40, 50, 14, BS_PUSHBUTTON);
    t.Align();
    INT_PTR r = DialogBoxIndirectParamW(Inst(), (LPCDLGTEMPLATEW)t.b.data(), owner, LauncherProc, 0);
    if (r == IDOK && !LauncherResult.empty() && result && cap > 0) { wcsncpy_s(result, cap, LauncherResult.c_str(), _TRUNCATE); return 1; }
    return r == IDCANCEL ? 0 : -1;
}

// ---- a resizable dialog: unlabelled boxes (one id) directly on the dialog, anchored left and top; the size comes from C:\temp\retrace-resize.txt (extra width and height in dialog units, 0 0 when there is none) --------------

namespace
{
struct RS { HWND box[7] = {}, chk[4] = {}; std::vector<Item> items; int dx = 0, dy = 0; HWND ok = nullptr, cancel = nullptr; std::wstring result; bool done = false; };
RS* R = nullptr;

void Layout(HWND dlg)
{
    RECT c; GetClientRect(dlg, &c);
    RECT base = Units(dlg, 0, 0, 240, 150);
    R->dx = c.right - base.right; R->dy = c.bottom - base.bottom;   // what the user (or the size file) added to the base size, in pixels
    for (int i = 4; i < 7; i++) if (R->box[i]) { RECT r = Units(dlg, 40, 88 + (i - 4) * 18, 60, 12); SetWindowPos(R->box[i], nullptr, r.left, r.top + R->dy, 0, 0, SWP_NOZORDER | SWP_NOSIZE); }   // anchored to the bottom
    for (int i = 2; i < 4; i++) if (R->chk[i]) { RECT r = Units(dlg, 134 + (i - 2) * 40, 44, 10, 10); SetWindowPos(R->chk[i], nullptr, r.left + R->dx, r.top, 0, 0, SWP_NOZORDER | SWP_NOSIZE); }   // anchored to the right
    for (auto& it : R->items) { if (it.anchor == 1) it.py = R->dy; if (it.anchor == 2) it.px = R->dx; }
    InvalidateRect(dlg, nullptr, TRUE);
    RECT ok = Units(dlg, 0, 0, 50, 14);
    int w = ok.right - ok.left, h = ok.bottom - ok.top, gap = (int)((Units(dlg, 0, 0, 4, 4).right));
    if (R->cancel) SetWindowPos(R->cancel, nullptr, c.right - w - gap, c.bottom - h - gap, w, h, SWP_NOZORDER);
    if (R->ok) SetWindowPos(R->ok, nullptr, c.right - 2 * w - 2 * gap, c.bottom - h - gap, w, h, SWP_NOZORDER);
}

INT_PTR CALLBACK ResizeProc(HWND dlg, UINT msg, WPARAM wp, LPARAM)
{
    switch (msg)
    {
    case WM_INITDIALOG:
    {
        R->ok = GetDlgItem(dlg, IDOK); R->cancel = GetDlgItem(dlg, IDCANCEL);
        for (int i = 0; i < 4; i++)
        {
            Item it; it.label = std::wstring(L"Row ") + std::to_wstring(i + 1); it.lx = 6; it.ly = 10 + i * 18;
            it.h = Make(dlg, L"EDIT", std::to_wstring(i + 1).c_str(), WS_BORDER | WS_TABSTOP | ES_AUTOHSCROLL, 40, 8 + i * 18, 60, 12, IDC_SHARED, WS_EX_CLIENTEDGE);
            R->box[i] = it.h; R->items.push_back(it);
        }
        for (int i = 0; i < 2; i++)
        {
            Item it; it.label = i == 0 ? L"Alpha" : L"Beta"; it.lx = 128; it.ly = 10 + i * 18;
            it.h = Make(dlg, L"BUTTON", L"", WS_TABSTOP | BS_AUTOCHECKBOX, 114, 8 + i * 18, 10, 10, 0);
            R->chk[i] = it.h; R->items.push_back(it);
        }
        for (int i = 4; i < 7; i++)
        {
            Item it; it.label = std::wstring(L"Low ") + std::to_wstring(i - 3); it.lx = 6; it.ly = 90 + (i - 4) * 18; it.anchor = 1;
            it.h = Make(dlg, L"EDIT", std::to_wstring(i + 1).c_str(), WS_BORDER | WS_TABSTOP | ES_AUTOHSCROLL, 40, 88 + (i - 4) * 18, 60, 12, IDC_SHARED, WS_EX_CLIENTEDGE);
            R->box[i] = it.h; R->items.push_back(it);
        }
        for (int i = 2; i < 4; i++)
        {
            Item it; it.label = i == 2 ? L"Gamma" : L"Delta"; it.lx = 134 + (i - 2) * 40 + 14; it.ly = 46; it.anchor = 2;
            it.h = Make(dlg, L"BUTTON", L"", WS_TABSTOP | BS_AUTOCHECKBOX, 134 + (i - 2) * 40, 44, 10, 10, 0);
            R->chk[i] = it.h; R->items.push_back(it);
        }
        Layout(dlg);
        return TRUE;
    }
    case WM_SIZE: Layout(dlg); return TRUE;
    case WM_PAINT: PaintLabels(dlg, R->items); return TRUE;
    case WM_COMMAND:
        if (LOWORD(wp) == IDOK)
        {
            for (int i = 0; i < 7; i++) R->result += (i < 4 ? L"row" + std::to_wstring(i + 1) : L"low" + std::to_wstring(i - 3)) + L"=" + TextOf(R->box[i]) + L"\n";
            R->result += std::wstring(L"alpha=") + (SendMessageW(R->chk[0], BM_GETCHECK, 0, 0) == BST_CHECKED ? L"yes" : L"no") + L"\n";
            R->result += std::wstring(L"beta=") + (SendMessageW(R->chk[1], BM_GETCHECK, 0, 0) == BST_CHECKED ? L"yes" : L"no") + L"\n";
            R->result += std::wstring(L"gamma=") + (SendMessageW(R->chk[2], BM_GETCHECK, 0, 0) == BST_CHECKED ? L"yes" : L"no") + L"\n";
            R->result += std::wstring(L"delta=") + (SendMessageW(R->chk[3], BM_GETCHECK, 0, 0) == BST_CHECKED ? L"yes" : L"no") + L"\n";
            R->done = true; EndDialog(dlg, IDOK); return TRUE;
        }
        if (LOWORD(wp) == IDCANCEL) { EndDialog(dlg, IDCANCEL); return TRUE; }
        break;
    }
    return FALSE;
}
}   // namespace

extern "C" __declspec(dllexport) int __cdecl RetraceResizableDialog(HWND owner, wchar_t* result, int cap)
{
    int dw = 0, dh = 0;
    FILE* f = nullptr;
    if (_wfopen_s(&f, L"C:\\temp\\retrace-resize.txt", L"r") == 0 && f) { if (fscanf_s(f, "%d %d", &dw, &dh) != 2) dw = dh = 0; fclose(f); }
    dw = dw < 0 || dw > 400 ? 0 : dw; dh = dh < 0 || dh > 300 ? 0 : dh;
    RS rs; R = &rs;
    Tpl t;
    t.b = Template(WS_POPUP | WS_CAPTION | WS_SYSMENU | WS_THICKFRAME | DS_MODALFRAME | DS_CENTER | WS_VISIBLE, 240 + dw, 150 + dh, L"Resizable fields sample", 2);
    AddButtonItem(t, L"OK", IDOK, 90, 130, 50, 14, BS_DEFPUSHBUTTON);
    AddButtonItem(t, L"Cancel", IDCANCEL, 144, 130, 50, 14, BS_PUSHBUTTON);
    t.Align();
    INT_PTR r = DialogBoxIndirectParamW(Inst(), (LPCDLGTEMPLATEW)t.b.data(), owner, ResizeProc, 0);
    int ret = r == IDOK && rs.done ? 1 : r == IDCANCEL ? 0 : -1;
    if (ret == 1 && result && cap > 0) wcsncpy_s(result, cap, rs.result.c_str(), _TRUNCATE);
    R = nullptr;
    return ret;
}

extern "C" __declspec(dllexport) int __cdecl RetracePlacedDialog(HWND owner, wchar_t* result, int cap) { return RunPlaced(owner, result, cap, false); }
extern "C" __declspec(dllexport) int __cdecl RetracePlacedDialogScaled(HWND owner, wchar_t* result, int cap) { return RunPlaced(owner, result, cap, true); }
